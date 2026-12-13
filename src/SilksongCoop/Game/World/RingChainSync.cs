using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los aros colgados de una cadena (<c>HarpoonRingChain</c>, los del arpón en el Monte Fay) se balancean igual en todas las
/// pantallas. Son física de Unity: cada enganche, suelta o golpe le da un impulso al aro (<c>ApplyImpulse</c>, con el signo
/// según el lado de la Hornet de ese PC) y, mientras Hornet cuelga, su peso lo mueve. En el PC del compañero la marioneta no
/// pesa ni dispara esos impulsos, y el aro se quedaba quieto.
/// <list type="bullet">
/// <item>El PC cuya Hornet le da un impulso al aro lo lleva: mientras se mueve (o Hornet sigue cerca) manda a la sala, 20
/// veces por segundo, dónde está el aro, su giro y su velocidad.</item>
/// <item>Los demás lo ponen así; los eslabones lo siguen por sus uniones. Si llega uno del otro PC mientras este lo llevaba,
/// manda el último que lo tocó.</item>
/// </list>
/// </summary>
internal sealed class RingChainSync {
    /// <summary>Dónde está un aro con cadena que mueve un PC (PC → su sala).</summary>
    public const MessageType Message = (MessageType) 114;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const float SendInterval = 1f / 20f;

    /// <summary>Se deja de mandar tras este tiempo quieto y con Hornet lejos.</summary>
    private const float CalmSeconds = 2f;

    private const float CalmSpeed = 0.05f;
    private const float NearDistance = 3f;

    /// <summary>Tras un aviso de otro PC, este no lo lleva aunque su Hornet esté cerca.</summary>
    private const float RemoteHoldSeconds = 0.6f;

    private static RingChainSync _active;
    private static Type _type;
    private static FieldInfo _ringBody;
    private static bool _applying;

    private sealed class Ring {
        public Component Chain;
        public Rigidbody2D Body;
        public string Path;
        public bool Leading;
        public float CalmSince = -1f;
        public float RemoteAt = -100f;
    }

    private readonly Dictionary<Component, Ring> _rings = new();
    private GameSession _session;
    private float _nextSend;
    private int _sent;
    private int _applied;

    static RingChainSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: false);
    }

    public static void Install(Harmony harmony) {
        _type = AccessTools.TypeByName("HarpoonRingChain");
        var impulse = _type != null ? AccessTools.Method(_type, "ApplyImpulse", new[] { typeof(Vector2) }) : null;
        _ringBody = _type != null ? AccessTools.Field(_type, "ringBody") : null;
        if (impulse == null || _ringBody == null) {
            Log.Warn("Aros con cadena: no se encontró HarpoonRingChain como se esperaba; cada PC moverá el suyo");
            _type = null;
            return;
        }

        RoomIndex.Track(_type);
        harmony.Patch(impulse, prefix: new HarmonyMethod(typeof(RingChainSync), nameof(ApplyImpulsePrefix)));
        Log.Info("Aros con cadena compartidos en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = _type != null ? this : null;
        _rings.Clear();
        _sent = _applied = 0;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        _rings.Clear();
    }

    /// <summary>Un impulso de este PC (enganche, suelta o golpe de su Hornet): este PC lleva el aro.</summary>
    private static void ApplyImpulsePrefix(Component __instance) {
        var sync = _active;
        if (sync == null || _applying || __instance == null) {
            return;
        }

        try {
            var ring = sync.RingOf(__instance);
            if (ring == null) {
                return;
            }

            if (!ring.Leading) {
                Log.Info($"Aro con cadena {ring.Path}: lo mueve este PC; se manda a la sala");
            }

            ring.Leading = true;
            ring.CalmSince = -1f;
            ring.RemoteAt = -100f;
        } catch (Exception e) {
            Log.Warn($"Aros con cadena: {e.GetType().Name}: {e.Message}");
        }
    }

    private Ring RingOf(Component chain) {
        if (_rings.TryGetValue(chain, out var ring) && ring.Body != null) {
            return ring;
        }

        var body = _ringBody.GetValue(chain) as Rigidbody2D;
        if (body == null) {
            return null;
        }

        ring = new Ring { Chain = chain, Body = body, Path = LootSeeds.RoomPath(chain.transform) };
        _rings[chain] = ring;
        return ring;
    }

    /// <summary>Cada frame.</summary>
    public void Update() {
        if (_session == null || _rings.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        if (now < _nextSend || !_session.CanSend) {
            return;
        }

        _nextSend = now + SendInterval;
        var hero = HeroController.instance;
        List<Component> gone = null;
        foreach (var pair in _rings) {
            var ring = pair.Value;
            if (ring.Chain == null || ring.Body == null) {
                (gone ??= new List<Component>()).Add(pair.Key);
                continue;
            }

            if (!ring.Leading) {
                continue;
            }

            if (now - ring.RemoteAt < RemoteHoldSeconds) {
                // Otro PC lo tocó después: ahora lo lleva él
                ring.Leading = false;
                continue;
            }

            var near = hero != null && Vector2.Distance(hero.transform.position, ring.Body.position) < NearDistance;
            var calm = ring.Body.linearVelocity.magnitude < CalmSpeed && Mathf.Abs(ring.Body.angularVelocity) < CalmSpeed * 10f;
            if (calm && !near) {
                if (ring.CalmSince < 0f) {
                    ring.CalmSince = now;
                } else if (now - ring.CalmSince > CalmSeconds) {
                    ring.Leading = false;
                    continue;
                }
            } else {
                ring.CalmSince = -1f;
            }

            Send(ring);
        }

        if (gone != null) {
            foreach (var key in gone) {
                _rings.Remove(key);
            }
        }
    }

    private void Send(Ring ring) {
        var scene = LootSeeds.SceneName();
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes ||
            Encoding.UTF8.GetByteCount(ring.Path) > MaxPathBytes) {
            return;
        }

        var body = ring.Body;
        var writer = _session.Begin(Message);
        writer.WriteString(scene);
        writer.WriteString(ring.Path);
        writer.WriteFloat(body.position.x);
        writer.WriteFloat(body.position.y);
        writer.WriteFloat(body.rotation);
        writer.WriteFloat(body.linearVelocity.x);
        writer.WriteFloat(body.linearVelocity.y);
        writer.WriteFloat(body.angularVelocity);
        _session.End();
        _sent++;
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        var rotation = reader.ReadFloat();
        var vx = reader.ReadFloat();
        var vy = reader.ReadFloat();
        var spin = reader.ReadFloat();
        if (from == null || from.IsLocal || scene != LootSeeds.SceneName() || path.Length == 0 || !Finite(x, y, rotation) ||
            !Finite(vx, vy, spin) || Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f || Mathf.Abs(vx) > 1000f ||
            Mathf.Abs(vy) > 1000f) {
            return;
        }

        var ring = Find(path);
        if (ring == null) {
            return;
        }

        ring.RemoteAt = Time.unscaledTime;
        if (ring.Leading) {
            ring.Leading = false;
        }

        _applying = true;
        try {
            var body = ring.Body;
            body.position = new Vector2(x, y);
            body.rotation = rotation;
            body.linearVelocity = new Vector2(vx, vy);
            body.angularVelocity = spin;
            _applied++;
            if (_applied == 1 || _applied % 200 == 0) {
                Log.Info($"Aro con cadena {path}: como en el PC de {from.Id}");
            }
        } catch (Exception e) {
            Log.Warn($"Aro con cadena {path}: no se pudo poner ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    private readonly List<Component> _findFound = new();

    private Ring Find(string path) {
        foreach (var ring in _rings.Values) {
            if (ring.Path == path && ring.Body != null) {
                return ring;
            }
        }

        foreach (var obj in RoomIndex.ActiveNow(_type, _findFound)) {
            if (obj is Component chain && chain != null && LootSeeds.RoomPath(chain.transform) == path) {
                return RingOf(chain);
            }
        }

        return null;
    }

    private static bool Finite(float a, float b, float c) =>
        !float.IsNaN(a) && !float.IsNaN(b) && !float.IsNaN(c) && !float.IsInfinity(a) && !float.IsInfinity(b) &&
        !float.IsInfinity(c);

    /// <summary>Contadores para la orden de pruebas.</summary>
    public string Describe() => $"aros: seguidos={_rings.Count} enviados={_sent} puestos={_applied}";
}
