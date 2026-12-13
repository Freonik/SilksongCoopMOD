using System;
using System.Collections;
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
/// Las plataformas de manivela (<c>CrankPlat</c>: las de pinchos de la Cuna y de tres memorias) igual en todas las pantallas.
/// Cada golpe a la manivela empuja la plataforma por su recorrido y, si se deja de golpear, vuelve sola; la física es del
/// propio objeto, con <c>Time.deltaTime</c>, y solo se movía en el PC de quien golpeaba.
/// <list type="bullet">
/// <item>Cada golpe (<c>DoHit</c>) se repite en los demás con la misma dirección.</item>
/// <item>Mientras se mueve, el dueño de la sala manda su progreso y su velocidad diez veces por segundo (y al pararse): los
/// demás los ponen y su propia física sigue entre medias, así no se separan por los fotogramas de cada PC.</item>
/// <item>Quien entra en la sala recibe dónde está cada una.</item>
/// </list>
/// </summary>
internal sealed class CrankPlatSync {
    /// <summary>Golpe a la manivela o estado de una plataforma de manivela (PC → la sala).</summary>
    public const MessageType Message = (MessageType) 121;

    private const byte KindHit = 0;
    private const byte KindState = 1;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const float StateSeconds = 0.1f;

    private static CrankPlatSync _active;
    private static bool _applying;
    private static Type _type;
    private static MethodInfo _doHit;
    private static MethodInfo _hitRoutine;
    private static MethodInfo _updatePos;
    private static MethodInfo _setComplete;
    private static FieldInfo _posT;
    private static FieldInfo _speed;
    private static FieldInfo _routine;
    private static FieldInfo _hitDir;
    private static FieldInfo _complete;
    private static int _sent;
    private static int _applied;

    private GameSession _session;
    private float _nextState;
    private readonly HashSet<Component> _moving = new();
    private readonly List<Component> _stopped = new();

    static CrankPlatSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        _type = AccessTools.TypeByName("CrankPlat");
        if (_type == null) {
            Log.Warn("Plataformas de manivela: no se encontró CrankPlat; cada PC moverá la suya");
            return;
        }

        RoomIndex.Track(_type);

        _doHit = AccessTools.Method(_type, "DoHit", Type.EmptyTypes);
        _hitRoutine = AccessTools.Method(_type, "HitRoutine", Type.EmptyTypes);
        _updatePos = AccessTools.Method(_type, "UpdatePos", Type.EmptyTypes);
        _setComplete = AccessTools.Method(_type, "SetComplete", Type.EmptyTypes);
        _posT = AccessTools.Field(_type, "posT");
        _speed = AccessTools.Field(_type, "speed");
        _routine = AccessTools.Field(_type, "hitRoutine");
        _hitDir = AccessTools.Field(_type, "crankHitDir");
        _complete = AccessTools.Field(_type, "isComplete");
        if (_doHit == null || _hitRoutine == null || _updatePos == null || _setComplete == null || _posT == null || _speed == null ||
            _routine == null || _hitDir == null || _complete == null) {
            Log.Warn("Plataformas de manivela: CrankPlat no es como se esperaba; cada PC moverá la suya");
            _type = null;
            return;
        }

        harmony.Patch(_doHit, postfix: new HarmonyMethod(typeof(CrankPlatSync), nameof(DoHitPostfix)));
        Log.Info("Plataformas de manivela compartidas en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = _type != null ? this : null;
        _sent = _applied = 0;
        _moving.Clear();
        session.On(Message, OnMessage);
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
        _applying = false;
        _moving.Clear();
    }

    private static void DoHitPostfix(Component __instance) {
        var sync = _active;
        if (sync == null || _applying || __instance == null || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            sync._moving.Add(__instance);
            sync.Send(__instance, KindHit);
        } catch (Exception e) {
            Log.Warn($"Plataformas de manivela: no se pudo avisar del golpe ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Cada frame: el dueño de la sala manda el progreso de las que se mueven, y el final al pararse.</summary>
    public void Update() {
        if (_type == null || _session == null || !_session.CanSend || _moving.Count == 0) {
            return;
        }

        if (!_session.IsLocalSceneOwner) {
            _moving.Clear();
            return;
        }

        if (Time.unscaledTime < _nextState) {
            return;
        }

        _nextState = Time.unscaledTime + StateSeconds;
        _stopped.Clear();
        foreach (var plat in _moving) {
            if (plat == null) {
                _stopped.Add(plat);
                continue;
            }

            try {
                Send(plat, KindState);
                if (_routine.GetValue(plat) == null) {
                    _stopped.Add(plat);
                }
            } catch (Exception e) {
                Log.Warn($"Plataformas de manivela: no se pudo mandar el estado de {plat.name} ({e.Message})");
                _stopped.Add(plat);
            }
        }

        foreach (var plat in _stopped) {
            _moving.Remove(plat);
        }
    }

    private void Send(Component plat, byte kind) {
        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(plat.transform);
        if (!Fits(scene, path)) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteString(scene);
        writer.WriteString(path);
        writer.WriteFloat((float) _hitDir.GetValue(plat));
        writer.WriteFloat((float) _posT.GetValue(plat));
        writer.WriteFloat((float) _speed.GetValue(plat));
        writer.WriteByte(_complete.GetValue(plat) is true ? (byte) 1 : (byte) 0);
        _session.End();
        _sent++;
        if (kind == KindHit && _sent <= 40) {
            Log.Info($"Plataforma de manivela: golpe a {scene}/{plat.name} (t={(float) _posT.GetValue(plat):0.00}); se repite en la sala");
        }
    }

    /// <summary>Alguien entra en la sala de este PC: el dueño le dice dónde está cada plataforma.</summary>
    private readonly List<Component> _stateFound = new();

    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        if (_type == null || player == null || player.IsLocal || local == null || !_session.CanSend || !_session.IsLocalSceneOwner ||
            string.IsNullOrEmpty(local.Scene) || player.Scene != local.Scene) {
            return;
        }

        // Hasta que el índice tenga esta sala, se espera a él en vez de buscar en toda la escena (y se vuelve a comprobar)
        if (!RoomIndex.IsReady(_type)) {
            RoomIndex.WhenReady(_type, () => OnPlayerSceneChanged(player));
            return;
        }

        foreach (var obj in RoomIndex.ActiveNow(_type, _stateFound)) {
            if (obj is Component plat && plat != null && (_posT.GetValue(plat) is float t && t > 0f || _complete.GetValue(plat) is true)) {
                try {
                    Send(plat, KindState);
                } catch (Exception e) {
                    Log.Warn($"Plataformas de manivela: no se pudo mandar el estado de {plat.name} ({e.Message})");
                }
            }
        }
    }

    private static bool Fits(string scene, string path) =>
        scene.Length > 0 && path.Length > 0 && Encoding.UTF8.GetByteCount(path) <= MaxPathBytes &&
        Encoding.UTF8.GetByteCount(scene) <= MaxSceneBytes;

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var dir = reader.ReadFloat();
        var posT = reader.ReadFloat();
        var speed = reader.ReadFloat();
        var complete = reader.ReadByte() == 1;
        if (from == null || from.IsLocal || kind > KindState || scene != LootSeeds.SceneName() || path.Length == 0 ||
            !Finite(dir, 2f) || !Finite(posT, 2f) || !Finite(speed, 1000f)) {
            return;
        }

        var plat = Find(path);
        if (plat == null) {
            return;
        }

        _applying = true;
        try {
            if (kind == KindHit) {
                _hitDir.SetValue(plat, dir < 0f ? -1f : 1f);
                _doHit.Invoke(plat, null);
                if (_session != null && _session.IsLocalSceneOwner) {
                    // El dueño corrige también lo que empujó otro
                    _moving.Add(plat);
                }
            } else {
                ApplyState(plat, posT, speed, complete);
            }

            _applied++;
        } catch (Exception e) {
            Log.Warn($"Plataformas de manivela: no se pudo repetir lo de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    private static void ApplyState(Component plat, float posT, float speed, bool complete) {
        if (complete) {
            if (_complete.GetValue(plat) is not true) {
                _setComplete.Invoke(plat, null);
                Log.Info($"Plataforma de manivela: {plat.name} llega al final como en el PC del dueño");
            }

            _posT.SetValue(plat, 1f);
            _speed.SetValue(plat, 0f);
            _updatePos.Invoke(plat, null);
            return;
        }

        _posT.SetValue(plat, Mathf.Clamp01(posT));
        _speed.SetValue(plat, speed);
        _updatePos.Invoke(plat, null);
        // Si aquí estaba quieta, su propia rutina sigue el movimiento (sin el empujón de un golpe)
        if (_routine.GetValue(plat) == null && posT > 0f && plat is MonoBehaviour behaviour && behaviour.isActiveAndEnabled &&
            _hitRoutine.Invoke(plat, null) is IEnumerator routine) {
            _routine.SetValue(plat, behaviour.StartCoroutine(routine));
        }
    }

    private static bool Finite(float value, float limit) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) <= limit;

    private static readonly List<Component> FindPathFound = new();

    private static Component Find(string path) {
        foreach (var obj in RoomIndex.ActiveNow(_type, FindPathFound)) {
            if (obj is Component c && c != null && LootSeeds.RoomPath(c.transform) == path) {
                return c;
            }
        }

        return null;
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() => $"manivelas: enviados={_sent} repetidos={_applied}";
}
