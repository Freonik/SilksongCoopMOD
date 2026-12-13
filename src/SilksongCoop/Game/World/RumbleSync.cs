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
/// Los temblores del mundo (<c>WorldRumbleManager</c>: el global de la cámara y los de algunas salas, como las tormentas de
/// polvo) a la vez en todas las pantallas de una sala. Cada PC decidía por su cuenta cuándo temblar, cuál de los temblores
/// del grupo, con qué sonido y cuánto dura (azar y temporizador locales): en el acto 3 cada uno temblaba a destiempo.
/// <list type="bullet">
/// <item>Con compañeros en la sala, solo el dueño de la sala (<see cref="GameSession.IsLocalSceneOwner"/>) tiembla por su
/// temporizador: antes de cada temblor siembra el azar (<see cref="LootSeeds"/>) y manda la semilla.</item>
/// <item>Los demás no tiemblan por su temporizador (su bucle sigue, esperando) y, al llegar la semilla, hacen el mismo
/// temblor con ella: el mismo temblor del grupo, el mismo sonido y la misma duración. La sacudida de cada frame sigue
/// siendo del PC (es azar por frame), pero empieza, dura y suena igual.</item>
/// <item>Solo en la sala, o sin sesión, nada cambia.</item>
/// </list>
/// </summary>
internal sealed class RumbleSync {
    /// <summary>Un temblor del mundo que empieza (dueño de la sala → la sala).</summary>
    public const MessageType Message = (MessageType) 106;

    private const string GlobalPath = "(cámara)";
    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    /// <summary>Lo que espera el bucle del juego en un PC que no decide antes de volver a preguntar.</summary>
    private const float FollowerWait = 2f;

    private static RumbleSync _active;
    private static bool _applying;
    private static MethodInfo _doNewRumble;
    private static FieldInfo _isInScene;
    private static FieldInfo _group;
    private static int _sent;
    private static int _applied;
    private static int _skipped;

    private GameSession _session;

    static RumbleSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var type = AccessTools.TypeByName("WorldRumbleManager");
        _doNewRumble = type != null ? AccessTools.Method(type, "DoNewRumble", Type.EmptyTypes) : null;
        _isInScene = type != null ? AccessTools.Field(type, "isInScene") : null;
        _group = type != null ? AccessTools.Field(type, "sceneRumbleGroup") : null;
        RoomIndex.Track(type);
        if (_doNewRumble == null || _doNewRumble.ReturnType != typeof(float)) {
            Log.Warn("Temblores: no se encontró WorldRumbleManager.DoNewRumble; cada PC temblará por su cuenta");
            _doNewRumble = null;
            return;
        }

        harmony.Patch(_doNewRumble, prefix: new HarmonyMethod(typeof(RumbleSync), nameof(DoNewRumblePrefix)),
            finalizer: new HarmonyMethod(typeof(RumbleSync), nameof(DoNewRumbleFinalizer)));
        Log.Info("Temblores del mundo compartidos en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = _doNewRumble != null ? this : null;
        _sent = _applied = _skipped = 0;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        _applying = false;
    }

    /// <summary>Si hay otro jugador en la sala de este PC.</summary>
    private bool PartnersHere() {
        var local = _session?.LocalPlayer;
        if (local == null || string.IsNullOrEmpty(local.Scene)) {
            return false;
        }

        foreach (var player in _session.Players) {
            if (player != null && !player.IsLocal && player.Scene == local.Scene) {
                return true;
            }
        }

        return false;
    }

    private static string PathOf(Component manager) {
        try {
            return _isInScene != null && _isInScene.GetValue(manager) is true ? LootSeeds.RoomPath(manager.transform) : GlobalPath;
        } catch (Exception) {
            return GlobalPath;
        }
    }

    private static bool DoNewRumblePrefix(Component __instance, ref float __result, out LootSeeds.Scope __state) {
        __state = default;
        try {
            var sync = _active;
            if (sync == null || _applying || sync._session == null || !sync._session.CanSend || !sync.PartnersHere()) {
                return true;
            }

            if (!sync._session.IsLocalSceneOwner) {
                // Decide el dueño de la sala: este PC espera su aviso
                _skipped++;
                __result = FollowerWait;
                return false;
            }

            var path = PathOf(__instance);
            __state = LootSeeds.Begin("rumble|" + path);
            if (__state.Active) {
                sync.Send(path, __state.Seed);
            }
        } catch (Exception e) {
            Log.Warn($"Temblores: no se pudo decidir el temblor ({e.GetType().Name}: {e.Message}); tiembla por su cuenta");
        }

        return true;
    }

    private static Exception DoNewRumbleFinalizer(Exception __exception, Component __instance, float __result, LootSeeds.Scope __state) {
        __state.Dispose();
        if (__state.Active && _sent <= 20) {
            Log.Info($"Temblores: aquí suena {Clip(__instance)} (siguiente en {__result:0.0} s)");
        }

        return __exception;
    }

    private static FieldInfo _source;
    private static PropertyInfo _activeSoundSource;
    private static bool _activeLooked;

    /// <summary>
    /// El sonido del temblor que suena (para comparar los PC en el registro). Desde la 1.1.33339 suena por
    /// <c>ActiveSoundSource.audioSource</c> (con fundido entre fuentes); antes, por <c>source</c>.
    /// </summary>
    private static string Clip(Component manager) {
        try {
            if (!_activeLooked) {
                _activeLooked = true;
                _activeSoundSource = AccessTools.Property(manager.GetType(), "ActiveSoundSource");
            }

            var active = _activeSoundSource?.GetValue(manager);
            if (active != null) {
                var audio = Traverse.Create(active).Field("audioSource").GetValue() ??
                            Traverse.Create(active).Property("audioSource").GetValue();
                if (audio is AudioSource { clip: { } activeClip }) {
                    return activeClip.name;
                }
            }

            _source ??= AccessTools.Field(manager.GetType(), "source");
            return _source?.GetValue(manager) is AudioSource { clip: { } clip } ? clip.name : "(sin sonido)";
        } catch (Exception) {
            return "?";
        }
    }

    private void Send(string path, int seed) {
        var scene = LootSeeds.SceneName();
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(path) > MaxPathBytes || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return;
        }

        try {
            var writer = _session.Begin(Message);
            writer.WriteString(scene);
            writer.WriteString(path);
            writer.WriteInt(seed);
            _session.End();
        } catch (Exception e) {
            Log.Error($"Temblores: no se pudo enviar el temblor de {scene}/{path}", e);
            return;
        }

        _sent++;
        if (_sent <= 20) {
            Log.Info($"Temblores: tiembla {scene}/{path} (semilla {seed}); se avisa a la sala");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var seed = reader.ReadInt();
        if (from == null || from.IsLocal || scene != LootSeeds.SceneName() || path.Length == 0) {
            return;
        }

        var manager = Find(path);
        if (manager == null || !manager.isActiveAndEnabled || _group?.GetValue(manager) == null) {
            return;
        }

        _applying = true;
        var scope = LootSeeds.Exact(seed);
        try {
            _doNewRumble.Invoke(manager, null);
            _applied++;
            if (_applied <= 20) {
                Log.Info($"Temblores: tiembla aquí {scene}/{path} con la semilla de {from.Id}; suena {Clip(manager)}");
            }
        } catch (Exception e) {
            Log.Warn($"Temblores: no se pudo repetir el temblor de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            scope.Dispose();
            _applying = false;
        }
    }

    private static readonly List<Component> FindFound = new();

    private static Behaviour Find(string path) {
        var type = _doNewRumble.DeclaringType;
        if (path == GlobalPath) {
            var cameras = GameCameras.instance;
            if (cameras != null) {
                var field = AccessTools.Field(typeof(GameCameras), "worldRumbleManager");
                if (field?.GetValue(cameras) is Behaviour global) {
                    return global;
                }
            }

            return null;
        }

        foreach (var obj in RoomIndex.ActiveNow(type, FindFound)) {
            if (obj is Behaviour b && b != null && PathOf(b) == path) {
                return b;
            }
        }

        return null;
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() => $"temblores: enviados={_sent} repetidos={_applied} esperando al dueño={_skipped}";
}
