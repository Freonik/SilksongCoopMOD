using System;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// El prólogo también para quien se une: un invitado con personaje nuevo en el mundo (sin tiempo de juego) entraba
/// directo donde reaparece el anfitrión, sin ver la introducción del juego. Ahora la ve antes de entrar.
/// <para>
/// Es el mismo camino que usa el juego en el acto 3: al cargar la partida, en vez de reaparecer
/// (<c>GameManager.ReadyForRespawn</c>) se pasa por la escena <c>Opening_Sequence</c>, y su <c>OpeningSequence</c>, con
/// <c>loadSave</c> encendido, al acabar lleva a la sala de reaparición de la partida (la del anfitrión) en vez de a
/// Tut_01. Se puede saltar como siempre. Solo pasa una vez: quien vuelve a entrar ya tiene tiempo de juego.
/// </para>
/// </summary>
internal static class GuestPrologue {
    private const string PrologueScene = "Opening_Sequence";

    /// <summary>Por debajo de esto el personaje se da por nuevo (el juego suma algo de tiempo al cargar).</summary>
    private const float NewCharacterSeconds = 5f;

    private static AccessTools.FieldRef<OpeningSequence, bool> _loadSave;
    private static bool _queued;
    private static bool _redirect;

    public static void Install(Harmony harmony) {
        var respawn = AccessTools.Method(typeof(GameManager), "ReadyForRespawn");
        var start = AccessTools.Method(typeof(OpeningSequence), "Start");
        try {
            _loadSave = AccessTools.FieldRefAccess<OpeningSequence, bool>("loadSave");
        } catch (Exception e) {
            Log.Warn($"Prólogo de los invitados: no está OpeningSequence.loadSave ({e.Message})");
        }

        if (respawn == null || start == null || _loadSave == null) {
            Log.Warn("Prólogo de los invitados: faltan partes del juego; los invitados nuevos entrarán sin verlo");
            return;
        }

        harmony.Patch(respawn, prefix: new HarmonyMethod(typeof(GuestPrologue), nameof(RespawnPrefix)));
        harmony.Patch(start, prefix: new HarmonyMethod(typeof(GuestPrologue), nameof(StartPrefix)));
        Log.Info("Prólogo de los invitados: listo");
    }

    /// <summary>Si el prólogo está por verse o en marcha (hasta entonces no se va al punto del anfitrión).</summary>
    public static bool Pending => _queued || _redirect;

    /// <summary>Lo llama quien entra en el mundo de otro, justo antes de cargarlo.</summary>
    public static void QueueIfNew(SaveGameData world) {
        _queued = false;
        _redirect = false;
        if (world?.playerData == null || world.playerData.playTime >= NewCharacterSeconds) {
            return;
        }

        _queued = _loadSave != null;
        Log.Info(_queued ? "Personaje nuevo en el mundo: verá el prólogo antes de entrar" : "Personaje nuevo, pero sin prólogo");
    }

    /// <summary>
    /// Se olvida el prólogo pendiente (lo llama <see cref="CoopSaves"/> al dejar el mundo coop: vuelta al menú, carga que no
    /// llegó a hacerse o partida normal empezada con el mundo aún activo). Si una entrada al mundo del host se cortaba
    /// antes de reaparecer, <c>_queued</c> seguía encendido y la siguiente partida normal o nueva acababa en el prólogo.
    /// </summary>
    public static void Reset() {
        if (Pending) {
            Log.Info("Prólogo de los invitados: se olvida el pendiente al dejar el mundo coop");
        }

        _queued = false;
        _redirect = false;
    }

    private static bool RespawnPrefix(GameManager __instance) {
        if (!_queued) {
            return true;
        }

        _queued = false;
        _redirect = true;
        Log.Info("Prólogo de los invitados: se pasa por el prólogo antes de reaparecer");
        __instance.BeginSceneTransition(new GameManager.SceneLoadInfo {
            AlwaysUnloadUnusedAssets = true,
            IsFirstLevelForPlayer = true,
            PreventCameraFadeOut = true,
            WaitForSceneTransitionCameraFade = false,
            SceneName = PrologueScene,
            Visualization = GameManager.SceneLoadVisualizations.Custom
        });
        return false;
    }

    private static void StartPrefix(OpeningSequence __instance) {
        if (!_redirect || __instance == null || __instance.gameObject.scene.name != PrologueScene) {
            return;
        }

        _redirect = false;
        _loadSave(__instance) = true;
        Log.Info("Prólogo de los invitados: al acabar va a la sala de reaparición del mundo");
    }
}
