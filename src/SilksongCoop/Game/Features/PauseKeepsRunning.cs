using System;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Con «La pausa para el juego» en No (lo de por defecto en coop), abrir la pausa en una partida coop no para el tiempo en
/// ese PC: el juego lo pone a 0 al pausar (<c>GameManager.SetPausedState</c>), y así pausar en mitad de un combate dejaba
/// a salvo y los demás veían a esa Hornet congelada en el aire. Hornet sigue sin moverse (el juego le quita los botones al
/// pausar) y el menú funciona igual, pero el mundo sigue y los golpes llegan. Si muere con la pausa abierta, la pausa se
/// cierra sola para no tapar la muerte. Al quitar la pausa, también se cierra el panel «Multijugador» si estaba abierto.
/// </summary>
internal static class PauseKeepsRunning {
    private static bool _installed;

    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        var setPaused = AccessTools.Method(typeof(GameManager), "SetPausedState", new[] { typeof(bool) });
        if (setPaused != null) {
            harmony.Patch(setPaused, postfix: new HarmonyMethod(typeof(PauseKeepsRunning), nameof(SetPausedPostfix)));
        } else {
            Log.Error("No se encontró GameManager.SetPausedState: en coop la pausa parará el juego");
        }

        var die = AccessTools.Method(typeof(HeroController), "Die", new[] { typeof(bool), typeof(bool) });
        if (die != null) {
            harmony.Patch(die, prefix: new HarmonyMethod(typeof(PauseKeepsRunning), nameof(DiePrefix)));
        } else {
            Log.Warn("No se encontró HeroController.Die: la pausa no se cerrará sola al morir");
        }
    }

    /// <summary>Si ahora la pausa no para el juego (hay partida coop y el anfitrión no lo cambió).</summary>
    public static bool Active => CoopRunner.Instance?.Session != null && !HostSettings.PauseStops;

    private static void SetPausedPostfix(bool value) {
        try {
            if (value && Active) {
                TimeManager.TimeScale = 1f;
            } else if (!value) {
                UI.SessionMenu.OnUnpaused();
            }
        } catch (Exception e) {
            Log.Error("La pausa en coop", e);
        }
    }

    private static void DiePrefix() {
        try {
            var gm = GameManager.instance;
            var ui = UIManager.instance;
            if (gm == null || ui == null || !gm.isPaused || gm.GameState != GameState.PAUSED || !Active) {
                return;
            }

            Log.Info("Hornet murió con la pausa abierta: se cierra la pausa");
            ui.TogglePauseGame();
        } catch (Exception e) {
            Log.Error("Cerrar la pausa al morir", e);
        }
    }
}
