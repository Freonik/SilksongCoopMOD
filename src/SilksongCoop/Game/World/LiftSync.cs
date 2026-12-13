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
/// Ascensores (<c>LiftControl</c>: Greymoor_03, Library_11, Ward_01, Shellwood…) iguales en todas las pantallas de una
/// sala. Cada PC movía el suyo: quien subía bajaba solo en su pantalla y, para el compañero, el ascensor seguía arriba y la
/// Hornet del otro flotaba en el hueco.
/// <list type="bullet">
/// <item>Todo viaje pasa por <c>MoveToStop(parada, cámara)</c> (la puerta que se cierra, el botón, las placas de llamada).
/// Cuando empieza uno en un PC se avisa a la sala con la parada de destino y la altura de salida.</item>
/// <item>Los demás ponen su ascensor en esa altura y hacen el mismo viaje con la lógica del juego (sin mover la cámara):
/// sus puertas, su sonido, y su Hornet, si está dentro, va con él como en una partida normal.</item>
/// <item>Quien entra en la sala recibe de los que ya están en qué parada está cada ascensor (y si va de camino).</item>
/// </list>
/// </summary>
internal sealed class LiftSync {
    /// <summary>Un ascensor empieza un viaje, o el estado de los ascensores para quien entra (PC → la sala).</summary>
    public const MessageType Message = (MessageType) 110;

    private const byte KindMove = 0;
    private const byte KindState = 1;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const int MaxStops = 64;

    private static LiftSync _active;
    private static bool _applying;
    private static Type _liftType;
    private static MethodInfo _moveToStop;
    private static MethodInfo _setInitialPos;
    private static FieldInfo _currentStop;
    private static FieldInfo _moveRoutine;
    private static FieldInfo _isUnlocked;
    private static FieldInfo _stops;
    private static int _sent;
    private static int _applied;

    private GameSession _session;

    static LiftSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        _liftType = AccessTools.TypeByName("LiftControl");
        _moveToStop = _liftType != null ? AccessTools.Method(_liftType, "MoveToStop", new[] { typeof(int), typeof(bool) }) : null;
        _setInitialPos = _liftType != null ? AccessTools.Method(_liftType, "SetInitialPos", Type.EmptyTypes) : null;
        _currentStop = _liftType != null ? AccessTools.Field(_liftType, "currentStop") : null;
        _moveRoutine = _liftType != null ? AccessTools.Field(_liftType, "moveRoutine") : null;
        _isUnlocked = _liftType != null ? AccessTools.Field(_liftType, "isUnlocked") : null;
        _stops = _liftType != null ? AccessTools.Field(_liftType, "stops") : null;
        RoomIndex.Track(_liftType);
        if (_moveToStop == null || _currentStop == null || _currentStop.FieldType != typeof(int)) {
            Log.Warn("Ascensores: no se encontró LiftControl.MoveToStop; cada PC moverá su ascensor por su cuenta");
            _moveToStop = null;
            return;
        }

        harmony.Patch(_moveToStop, prefix: new HarmonyMethod(typeof(LiftSync), nameof(MoveToStopPrefix)),
            postfix: new HarmonyMethod(typeof(LiftSync), nameof(MoveToStopPostfix)));
        Log.Info("Ascensores compartidos en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = _moveToStop != null ? this : null;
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

    private struct MoveState {
        public int Stop;
        public float Y;
    }

    private static void MoveToStopPrefix(Component __instance, out MoveState __state) {
        __state = new MoveState { Stop = -1, Y = 0f };
        try {
            __state.Stop = (int) _currentStop.GetValue(__instance);
            __state.Y = __instance.transform.position.y;
        } catch (Exception) {
            __state.Stop = -1;
        }
    }

    private static void MoveToStopPostfix(Component __instance, int stopIndex, MoveState __state) {
        var sync = _active;
        if (sync == null || _applying || __state.Stop < 0 || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            // Solo un viaje que empieza (la parada cambió); lo que ya estaba en su parada solo reabre las puertas
            if ((int) _currentStop.GetValue(__instance) == __state.Stop || !Moving(__instance)) {
                return;
            }

            sync.SendMove(__instance, stopIndex, __state.Y);
        } catch (Exception e) {
            Log.Warn($"Ascensores: no se pudo avisar del viaje ({e.GetType().Name}: {e.Message})");
        }
    }

    private static bool Moving(Component lift) => _moveRoutine != null && _moveRoutine.GetValue(lift) != null;

    private static bool Unlocked(Component lift) => _isUnlocked == null || _isUnlocked.GetValue(lift) is true;

    private void SendMove(Component lift, int stop, float y) {
        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(lift.transform);
        if (!Fits(scene, path)) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(KindMove);
        writer.WriteString(scene);
        writer.WriteString(path);
        writer.WriteByte((byte) stop);
        writer.WriteFloat(y);
        writer.WriteByte(Unlocked(lift) ? (byte) 1 : (byte) 0);
        _session.End();
        _sent++;
        if (_sent <= 30) {
            Log.Info($"Ascensores: {scene}/{lift.name} va a la parada {stop} desde y={y:0.0}; se avisa a la sala");
        }
    }

    /// <summary>
    /// Si la Hornet de este PC va montada en el ascensor (por posición: dentro de su ancho y entre un poco por debajo y el
    /// alto de la cabina). Sirve para no teletransportarlo de golpe mientras la lleva.
    /// </summary>
    internal static bool HeroAboard(Transform platform) {
        var hero = HeroController.instance;
        if (hero == null || platform == null) {
            return false;
        }

        var at = hero.transform.position;
        var lift = platform.position;
        return Mathf.Abs(at.x - lift.x) <= 4f && at.y >= lift.y - 1.5f && at.y <= lift.y + 4f;
    }

    /// <summary>Alguien entra en la sala de este PC: el dueño de la sala le dice dónde está cada ascensor (uno solo, sin pisarse).</summary>
    private readonly List<Component> _stateFound = new();

    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        if (_moveToStop == null || player == null || player.IsLocal || local == null || !_session.CanSend ||
            !_session.IsLocalSceneOwner || string.IsNullOrEmpty(local.Scene) || player.Scene != local.Scene) {
            return;
        }

        // Hasta que el índice tenga esta sala, se espera a él en vez de buscar en toda la escena (y se vuelve a comprobar)
        if (!RoomIndex.IsReady(_liftType)) {
            RoomIndex.WhenReady(_liftType, () => OnPlayerSceneChanged(player));
            return;
        }

        var scene = LootSeeds.SceneName();
        foreach (var obj in RoomIndex.ActiveNow(_liftType, _stateFound)) {
            if (obj is not Component lift || lift == null) {
                continue;
            }

            var path = LootSeeds.RoomPath(lift.transform);
            if (!Fits(scene, path)) {
                continue;
            }

            try {
                var writer = _session.Begin(Message);
                writer.WriteByte(KindState);
                writer.WriteString(scene);
                writer.WriteString(path);
                writer.WriteByte((byte) (int) _currentStop.GetValue(lift));
                writer.WriteFloat(lift.transform.position.y);
                writer.WriteByte((byte) ((Unlocked(lift) ? 1 : 0) | (Moving(lift) ? 2 : 0)));
                _session.End();
            } catch (Exception e) {
                Log.Warn($"Ascensores: no se pudo mandar el estado de {lift.name} ({e.Message})");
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
        var stop = reader.ReadByte();
        var y = reader.ReadFloat();
        var flags = reader.ReadByte();
        if (from == null || from.IsLocal || kind > KindState || scene != LootSeeds.SceneName() || path.Length == 0 ||
            stop >= MaxStops || float.IsNaN(y) || float.IsInfinity(y) || Mathf.Abs(y) > 100000f) {
            return;
        }

        var lift = Find(path);
        if (lift == null || stop >= StopCount(lift)) {
            return;
        }

        _applying = true;
        try {
            if ((flags & 1) != 0 && !Unlocked(lift)) {
                // Desbloqueado allí (placa o receptáculo): aquí también, si no, MoveToStop no hace nada
                AccessTools.Method(_liftType, "SetUnlocked", new[] { typeof(bool) })?.Invoke(lift, new object[] { true });
            }

            var here = (int) _currentStop.GetValue(lift);
            var aboard = HeroAboard(lift.transform);
            var fromOwner = _session != null && _session.OwnerOf(_session.LocalPlayer?.Scene) == from.Id;
            if (kind == KindMove && Moving(lift) && here != stop) {
                // Dos PC pidieron destinos distintos casi a la vez: manda el dueño de la sala
                if (_session != null && _session.IsLocalSceneOwner) {
                    Log.Info($"Ascensores: {scene}/{lift.name} ya va a la parada {here}; el viaje a {stop} de {from.Id} no cuenta, " +
                             "se le vuelve a decir el del dueño");
                    SendMove(lift, here, lift.transform.position.y);
                    return;
                }

                if (!fromOwner) {
                    return;
                }

                Log.Info($"Ascensores: {scene}/{lift.name} cambia a la parada {stop} porque lo decide el dueño de la sala ({from.Id})");
                aboard = true; // a medio camino no se recoloca la altura: sigue desde donde está
            }

            if (kind == KindState && (flags & 2) == 0) {
                // Quieto en su parada: se coloca allí sin viajar (como al cargar la sala)
                if (aboard && here != stop) {
                    // La Hornet va montada: viaja con el ascensor en vez de saltar de golpe
                    _moveToStop.Invoke(lift, new object[] { (int) stop, false });
                    Log.Info($"Ascensores: {scene}/{lift.name} va a la parada {stop} con la Hornet montada, como en el PC de {from.Id}");
                    return;
                }

                if (here != stop || Mathf.Abs(lift.transform.position.y - y) > 0.05f) {
                    _currentStop.SetValue(lift, (int) stop);
                    _setInitialPos?.Invoke(lift, null);
                    Log.Info($"Ascensores: {scene}/{lift.name} en la parada {stop}, como en el PC de {from.Id}");
                }

                return;
            }

            if (kind == KindState && here == stop && Moving(lift)) {
                return;
            }

            // El mismo viaje desde la misma altura
            var position = lift.transform.position;
            if (!aboard) {
                lift.transform.position = new Vector3(position.x, y, position.z);
            }

            _moveToStop.Invoke(lift, new object[] { (int) stop, false });
            _applied++;
            if (_applied <= 30) {
                Log.Info($"Ascensores: {scene}/{lift.name} va a la parada {stop} desde y={y:0.0}, como en el PC de {from.Id}");
            }
        } catch (Exception e) {
            Log.Warn($"Ascensores: no se pudo repetir el viaje de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    private static int StopCount(Component lift) => _stops?.GetValue(lift) is Array stops ? stops.Length : 0;

    private static readonly List<Component> FindPathFound = new();

    private static Component Find(string path) {
        foreach (var obj in RoomIndex.ActiveNow(_liftType, FindPathFound)) {
            if (obj is Component c && c != null && LootSeeds.RoomPath(c.transform) == path) {
                return c;
            }
        }

        return null;
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() => $"ascensores: enviados={_sent} repetidos={_applied}";
}
