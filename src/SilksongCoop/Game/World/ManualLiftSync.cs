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
/// El ascensor manual (<c>ManualLift</c>: el carro de huesos de Bone_16) igual en todas las pantallas de una sala. Se
/// mueve mientras se pisa uno de sus botones o se llama con una placa, y cada PC lo movía solo con su Hornet: el compañero
/// lo veía quieto y al cargar la sala cada PC lo ponía en el extremo más cercano a su propia Hornet.
/// <list type="bullet">
/// <item>Cuando cambia de dirección en el PC de quien pisa el botón (<c>UpdateDirection</c>), se avisa a la sala con la
/// dirección, la posición (0 a 1 en su recorrido) y la velocidad; los demás ponen lo mismo y siguen con la física del
/// juego, que es la misma en todos.</item>
/// <item>Al pararse (<c>StopMoving</c>) va la posición final, que corrige lo que se haya desviado.</item>
/// <item>Quien entra en la sala recibe dónde está y si está desbloqueado.</item>
/// </list>
/// </summary>
internal sealed class ManualLiftSync {
    /// <summary>El ascensor manual cambia de dirección, se para, o su estado para quien entra (PC → la sala).</summary>
    public const MessageType Message = (MessageType) 112;

    private const byte KindMove = 0;
    private const byte KindStop = 1;
    private const byte KindState = 2;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    private static ManualLiftSync _active;
    private static bool _applying;
    private static Type _type;
    private static MethodInfo _updateDirection;
    private static MethodInfo _stopMoving;
    private static MethodInfo _updatePosition;
    private static FieldInfo _posT;
    private static FieldInfo _velocity;
    private static FieldInfo _called;
    private static FieldInfo _target;
    private static FieldInfo _unlocked;
    private static int _sent;
    private static int _applied;

    private GameSession _session;

    static ManualLiftSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        _type = AccessTools.TypeByName("ManualLift");
        if (_type == null) {
            Log.Warn("Ascensor manual: no se encontró ManualLift; cada PC moverá el suyo");
            return;
        }

        RoomIndex.Track(_type);

        _updateDirection = AccessTools.Method(_type, "UpdateDirection", new[] { typeof(bool) });
        _stopMoving = AccessTools.Method(_type, "StopMoving", new[] { typeof(bool) });
        _updatePosition = AccessTools.Method(_type, "UpdatePosition", Type.EmptyTypes);
        _posT = AccessTools.Field(_type, "currentPosT");
        _velocity = AccessTools.Field(_type, "currentVelocity");
        _called = AccessTools.Field(_type, "calledDirection");
        _target = AccessTools.Field(_type, "targetTDirection");
        _unlocked = AccessTools.Field(_type, "isUnlocked");
        if (_updateDirection == null || _stopMoving == null || _updatePosition == null || _posT == null || _velocity == null ||
            _called == null || _target == null) {
            Log.Warn("Ascensor manual: ManualLift no es como se esperaba; cada PC moverá el suyo");
            _type = null;
            return;
        }

        harmony.Patch(_updateDirection, prefix: new HarmonyMethod(typeof(ManualLiftSync), nameof(UpdateDirectionPrefix)),
            postfix: new HarmonyMethod(typeof(ManualLiftSync), nameof(UpdateDirectionPostfix)));
        harmony.Patch(_stopMoving, postfix: new HarmonyMethod(typeof(ManualLiftSync), nameof(StopMovingPostfix)));
        Log.Info("Ascensor manual compartido en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = _type != null ? this : null;
        _sent = _applied = 0;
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
    }

    private static float Target(Component lift) => _target.GetValue(lift) is float value ? value : 0f;

    private static void UpdateDirectionPrefix(Component __instance, out float __state) {
        __state = 0f;
        try {
            __state = Target(__instance);
        } catch (Exception) {
            // Sin el estado anterior se avisa igual
        }
    }

    private static void UpdateDirectionPostfix(Component __instance, float __state) {
        var sync = _active;
        if (sync == null || _applying || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            var target = Target(__instance);
            if (Mathf.Approximately(target, __state) || Mathf.Approximately(target, 0f)) {
                // Sin cambio, o parado (eso lo avisa StopMoving)
                return;
            }

            sync.Send(__instance, KindMove, (sbyte) Mathf.RoundToInt(target));
        } catch (Exception e) {
            Log.Warn($"Ascensor manual: no se pudo avisar del movimiento ({e.GetType().Name}: {e.Message})");
        }
    }

    private static void StopMovingPostfix(Component __instance, bool hardStop) {
        var sync = _active;
        if (sync == null || _applying || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            sync.Send(__instance, KindStop, (sbyte) (hardStop ? 1 : 0));
        } catch (Exception e) {
            Log.Warn($"Ascensor manual: no se pudo avisar de la parada ({e.GetType().Name}: {e.Message})");
        }
    }

    private void Send(Component lift, byte kind, sbyte value) {
        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(lift.transform);
        if (!Fits(scene, path)) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteString(scene);
        writer.WriteString(path);
        writer.WriteByte((byte) value);
        writer.WriteFloat((float) _posT.GetValue(lift));
        writer.WriteFloat((float) _velocity.GetValue(lift));
        writer.WriteByte(_unlocked == null || _unlocked.GetValue(lift) is true ? (byte) 1 : (byte) 0);
        _session.End();
        _sent++;
        if (_sent <= 30) {
            var what = kind switch {
                KindMove => value < 0 ? "va a la izquierda" : "va a la derecha",
                KindStop => "se para",
                _ => "estado para quien entra"
            };
            Log.Info($"Ascensor manual: {scene}/{lift.name} {what} en t={(float) _posT.GetValue(lift):0.00}; se avisa a la sala");
        }
    }

    /// <summary>Alguien entra en la sala de este PC: el dueño de la sala le dice dónde está cada ascensor manual y hacia dónde va.</summary>
    private readonly List<Component> _stateFound = new();

    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        if (_type == null || player == null || player.IsLocal || local == null || !_session.CanSend ||
            !_session.IsLocalSceneOwner || string.IsNullOrEmpty(local.Scene) || player.Scene != local.Scene) {
            return;
        }

        // Hasta que el índice tenga esta sala, se espera a él en vez de buscar en toda la escena (y se vuelve a comprobar)
        if (!RoomIndex.IsReady(_type)) {
            RoomIndex.WhenReady(_type, () => OnPlayerSceneChanged(player));
            return;
        }

        foreach (var obj in RoomIndex.ActiveNow(_type, _stateFound)) {
            if (obj is Component lift && lift != null) {
                try {
                    Send(lift, KindState, (sbyte) Mathf.RoundToInt(Target(lift)));
                } catch (Exception e) {
                    Log.Warn($"Ascensor manual: no se pudo mandar el estado de {lift.name} ({e.Message})");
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
        var value = (sbyte) reader.ReadByte();
        var posT = reader.ReadFloat();
        var velocity = reader.ReadFloat();
        var unlocked = reader.ReadByte() == 1;
        if (from == null || from.IsLocal || kind > KindState || scene != LootSeeds.SceneName() || path.Length == 0 ||
            float.IsNaN(posT) || float.IsNaN(velocity) || float.IsInfinity(velocity) || Mathf.Abs(velocity) > 1000f ||
            value < -1 || value > 1) {
            return;
        }

        var lift = Find(path);
        if (lift == null) {
            return;
        }

        _applying = true;
        try {
            if (unlocked && _unlocked != null && _unlocked.GetValue(lift) is false) {
                // Desbloqueado allí (su placa): aquí también, si no, no se mueve
                _unlocked.SetValue(lift, true);
            }

            var wanted = Mathf.Clamp01(posT);
            if (!(_posT.GetValue(lift) is float current && Mathf.Abs(current - wanted) < 0.25f && LiftSync.HeroAboard(lift.transform))) {
                // Con la Hornet montada y una diferencia pequeña no se recoloca: el ascensor no da un salto bajo sus pies
                _posT.SetValue(lift, wanted);
            }

            _velocity.SetValue(lift, velocity);
            if (kind == KindStop || (kind == KindState && value == 0)) {
                _stopMoving.Invoke(lift, new object[] { kind == KindStop && value == 1 });
                _velocity.SetValue(lift, 0f);
            } else {
                _called.SetValue(lift, (int) value);
                _updateDirection.Invoke(lift, new object[] { false });
            }

            _updatePosition.Invoke(lift, null);
            _applied++;
            if (kind != KindState && _session != null && _session.CanSend && _session.IsLocalSceneOwner) {
                // El dueño de la sala fija el estado final: si dos PC lo movieron a la vez, todos acaban donde él
                Send(lift, KindState, (sbyte) Mathf.RoundToInt(Target(lift)));
                if (_applied <= 30) {
                    Log.Info($"Ascensor manual: {scene}/{lift.name} lo movió {from.Id}; el dueño de la sala manda su estado final");
                }
            }

            if (_applied <= 30) {
                Log.Info($"Ascensor manual: {scene}/{lift.name} en t={posT:0.00} como en el PC de {from.Id} " +
                         $"({(kind == KindStop || value == 0 ? "parado" : value < 0 ? "a la izquierda" : "a la derecha")})");
            }
        } catch (Exception e) {
            Log.Warn($"Ascensor manual: no se pudo repetir lo de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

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
    public static string Describe() => $"ascensor manual: enviados={_sent} repetidos={_applied}";
}
