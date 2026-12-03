using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo lanzado por los enemigos después de salir: cada PC tiene su copia, que vuela con su propia física, y cada una
/// podría explotar en otro momento (choca con la Hornet de ese PC, se queda quieta antes, el tiempo corre con los fps de
/// cada uno). Para que sea lo mismo en todas las pantallas:
/// <list type="bullet">
/// <item>la copia que explota primero, en cualquier PC, avisa con su posición, y en los demás PC su copia va a ese punto y
/// explota (<c>Break</c>);</item>
/// <item>si una Hornet la devuelve de un golpe, los demás PC reciben la nueva posición y velocidad.</item>
/// </list>
/// Cada lanzamiento se reconoce por quién lo lanzó y un número suyo, no por el objeto: el pool reutiliza los objetos.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Algo lanzado explotó o cambió de rumbo en un PC.</summary>
    public const MessageType LaunchedEvent = (MessageType) 70;

    private const int MaxLaunched = 256;

    /// <summary>Cuánto se sigue algo lanzado que ya no está activo (por si se enciende tarde) antes de olvidarlo.</summary>
    private const float LaunchedGrace = 2f;

    private enum LaunchedKind : byte {
        End = 0,
        Redirect = 1
    }

    private sealed class Launched {
        public uint Key;
        public GameObject Go;
        public Rigidbody2D Body;
        public FireballProjectile Fireball;
        public SimpleProjectile Simple;
        public bool Ended;
        public float SeenActiveAt;
    }

    private readonly Dictionary<uint, Launched> _launched = new();
    private readonly Dictionary<int, Launched> _launchedByObject = new();
    private readonly List<uint> _launchedGone = new();
    private ushort _launchSeq;
    private float _nextLaunchedSweep;
    private int _launchedEnds;
    private int _launchedForced;

    /// <summary>Se está aplicando lo que mandó otro PC: no se vuelve a avisar.</summary>
    private static bool _applyingLaunched;

    private static uint LaunchedKey(ushort launcher, ushort seq) => ((uint) launcher << 16) | seq;

    private static void InstallLaunched(Harmony harmony) {
        foreach (var type in new[] { typeof(FireballProjectile), typeof(SimpleProjectile) }) {
            var method = AccessTools.Method(type, "Break", Type.EmptyTypes);
            if (method != null) {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(EnemySync), nameof(BreakPostfix)));
            } else {
                Log.Warn($"No se encontró {type.Name}.Break: lo que lancen los enemigos podría explotar a destiempo");
            }
        }

        var hit = AccessTools.Method(typeof(FireballProjectile), nameof(FireballProjectile.Hit));
        if (hit != null) {
            harmony.Patch(hit, prefix: new HarmonyMethod(typeof(EnemySync), nameof(LaunchedHitPrefix)),
                postfix: new HarmonyMethod(typeof(EnemySync), nameof(LaunchedHitPostfix)));
        } else {
            Log.Warn("No se encontró FireballProjectile.Hit: una bomba devuelta de un golpe no se verá igual en los otros PC");
        }
    }

    /// <summary>Lo que este PC acaba de mandar crear en los demás: se sigue con el número que viaja.</summary>
    private ushort TrackLaunchedLocal(GameObject go) {
        var seq = ++_launchSeq;
        TrackLaunched(LaunchedKey(_session.LocalId, seq), go);
        return seq;
    }

    private void TrackLaunched(uint key, GameObject go) {
        if (go == null || _launched.Count >= MaxLaunched) {
            return;
        }

        // Solo lo que explota con un método que se pueda forzar
        var fireball = go.GetComponent<FireballProjectile>();
        var simple = go.GetComponent<SimpleProjectile>();
        if (fireball == null && simple == null) {
            return;
        }

        // El pool reutiliza objetos: el lanzamiento anterior de este objeto ya terminó
        var objectId = go.GetInstanceID();
        if (_launchedByObject.TryGetValue(objectId, out var previous)) {
            _launched.Remove(previous.Key);
        }

        var launched = new Launched {
            Key = key,
            Go = go,
            Body = go.GetComponent<Rigidbody2D>(),
            Fireball = fireball,
            Simple = simple,
            SeenActiveAt = Time.unscaledTime
        };
        _launched[key] = launched;
        _launchedByObject[objectId] = launched;
    }

    /// <summary>Olvida lo lanzado que ya no existe o lleva un rato apagado.</summary>
    private void SweepLaunched(float now) {
        if (now < _nextLaunchedSweep || _launched.Count == 0) {
            return;
        }

        _nextLaunchedSweep = now + 1f;
        _launchedGone.Clear();
        foreach (var entry in _launched) {
            var go = entry.Value.Go;
            if (go != null && go.activeInHierarchy) {
                entry.Value.SeenActiveAt = now;
            } else if (go == null || now - entry.Value.SeenActiveAt > LaunchedGrace) {
                _launchedGone.Add(entry.Key);
            }
        }

        foreach (var key in _launchedGone) {
            if (_launched.TryGetValue(key, out var launched)) {
                _launched.Remove(key);
                if (launched.Go != null && _launchedByObject.TryGetValue(launched.Go.GetInstanceID(), out var same) &&
                    same == launched) {
                    _launchedByObject.Remove(launched.Go.GetInstanceID());
                }
            }
        }
    }

    private void ClearLaunched() {
        _launched.Clear();
        _launchedByObject.Clear();
    }

    private Launched LaunchedOf(Component component) {
        if (component == null || _launched.Count == 0) {
            return null;
        }

        return _launchedByObject.TryGetValue(component.gameObject.GetInstanceID(), out var launched) && launched.Go != null
            ? launched
            : null;
    }

    // =====================================================================================================
    // Ganchos
    // =====================================================================================================

    private static void BreakPostfix(Component __instance) {
        var sync = _current;
        if (sync == null || _applyingLaunched) {
            return;
        }

        try {
            var launched = sync.LaunchedOf(__instance);
            if (launched == null || launched.Ended) {
                return;
            }

            launched.Ended = true;
            sync.SendLaunched(launched, LaunchedKind.End);
        } catch (Exception e) {
            Log.Warn($"Avisar de que explotó {__instance.name}: {e.Message}");
        }
    }

    private static void LaunchedHitPrefix(FireballProjectile __instance, out Vector2 __state) {
        var body = _current?.LaunchedOf(__instance)?.Body;
        __state = body != null ? body.linearVelocity : Vector2.zero;
    }

    private static void LaunchedHitPostfix(FireballProjectile __instance, Vector2 __state) {
        var sync = _current;
        if (sync == null || _applyingLaunched) {
            return;
        }

        try {
            var launched = sync.LaunchedOf(__instance);
            if (launched == null || launched.Ended || launched.Body == null ||
                (launched.Body.linearVelocity - __state).sqrMagnitude < 0.01f) {
                return;
            }

            sync.SendLaunched(launched, LaunchedKind.Redirect);
        } catch (Exception e) {
            Log.Warn($"Avisar de que se devolvió {__instance.name}: {e.Message}");
        }
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    private void SendLaunched(Launched launched, LaunchedKind kind) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var t = launched.Go.transform;
        var velocity = launched.Body != null ? launched.Body.linearVelocity : Vector2.zero;
        var writer = _session.Begin(LaunchedEvent);
        writer.WriteUShort(_sceneHash);
        writer.WriteUInt(launched.Key);
        writer.WriteByte((byte) kind);
        writer.WriteFloat(t.position.x);
        writer.WriteFloat(t.position.y);
        writer.WriteFloat(velocity.x);
        writer.WriteFloat(velocity.y);
        _session.End();
        if (kind == LaunchedKind.End) {
            _launchedEnds++;
        }
    }

    private void OnLaunched(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var key = reader.ReadUInt();
        var kind = (LaunchedKind) reader.ReadByte();
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        var vx = reader.ReadFloat();
        var vy = reader.ReadFloat();
        if (!InMyScene(from, sceneHash) || kind is not (LaunchedKind.End or LaunchedKind.Redirect) || !Sane(x) || !Sane(y) ||
            !Sane(vx) || !Sane(vy) || !_launched.TryGetValue(key, out var launched) || launched.Ended ||
            launched.Go == null || !launched.Go.activeInHierarchy) {
            return;
        }

        var t = launched.Go.transform;
        var position = new Vector3(x, y, t.position.z);
        _applyingLaunched = true;
        try {
            t.position = position;
            if (launched.Body != null) {
                launched.Body.position = position;
                launched.Body.linearVelocity = new Vector2(vx, vy);
            }

            if (kind == LaunchedKind.End) {
                launched.Ended = true;
                if (launched.Fireball != null) {
                    launched.Fireball.Break();
                } else if (launched.Simple != null) {
                    launched.Simple.Break();
                }

                _launchedForced++;
            }
        } catch (Exception e) {
            Log.Warn($"Aplicar lo que pasó con «{launched.Go.name}» en el PC de {from.Id}: {e.Message}");
        } finally {
            _applyingLaunched = false;
        }
    }
}
