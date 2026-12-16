using System;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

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

        var fixedUpdate = AccessTools.Method(typeof(HeroController), "FixedUpdate");
        if (fixedUpdate != null) {
            harmony.Patch(fixedUpdate, postfix: new HarmonyMethod(typeof(PauseKeepsRunning), nameof(FixedUpdatePostfix)));
        } else {
            Log.Warn("No se encontró HeroController.FixedUpdate: con la pausa abierta Hornet puede seguir deslizándose");
        }

        var toggle = AccessTools.Method(typeof(GameManager), nameof(GameManager.PauseGameToggle), new[] { typeof(bool) });
        if (toggle != null) {
            harmony.Patch(toggle, prefix: new HarmonyMethod(typeof(PauseKeepsRunning), nameof(TogglePrefix)));
        } else {
            Log.Warn("No se encontró GameManager.PauseGameToggle: la pausa puede no cerrarse tras una charla");
        }

        var die = Revive.FindHeroDie();
        if (die != null) {
            harmony.Patch(die, prefix: new HarmonyMethod(typeof(PauseKeepsRunning), nameof(DiePrefix)));
        } else {
            Log.Warn("No se encontró HeroController.Die: la pausa no se cerrará sola al morir");
        }
    }

    /// <summary>Si ahora la pausa no para el juego (hay partida coop y el anfitrión no lo cambió).</summary>
    public static bool Active => CoopRunner.Instance?.Session != null && !HostSettings.PauseStops;

    /// <summary>La partida en la que ya se avisó de que la pausa no para el juego (el aviso sale una vez por partida).</summary>
    private static object _warnedSession;

    private static void SetPausedPostfix(bool value) {
        try {
            if (value && Active) {
                TimeManager.TimeScale = 1f;
                var session = CoopRunner.Instance?.Session;
                if (!ReferenceEquals(_warnedSession, session)) {
                    _warnedSession = session;
                    UI.Notice.Show(UI.Lang.T("En coop la pausa no detiene el juego: tu Hornet sigue en el mundo",
                        "In co-op, pausing does not stop the game: your Hornet stays in the world"), 7f);
                }
            } else if (!value) {
                UI.SessionMenu.OnUnpaused();
            }
        } catch (Exception e) {
            Log.Error("La pausa en coop", e);
        }
    }

    /// <summary>
    /// Con el juego en marcha durante la pausa, lo que sigue corriendo (el final de una charla, la vuelta del bote de la
    /// pesca) pone el estado en PLAYING sin quitar la pausa. El juego solo la quita desde PAUSED: el botón de pausa volvía a
    /// pausar en vez de cerrarla, y durante la charla no había forma de cerrarla (comprobado al volver de la pesca). Si la
    /// pausa sigue abierta con el estado en PLAYING, se devuelve a PAUSED para que la pulsación la cierre.
    /// </summary>
    private static void TogglePrefix(GameManager __instance) {
        try {
            if (__instance != null && __instance.isPaused && __instance.GameState == GameState.PLAYING) {
                Log.Info("Pausa abierta con el juego en PLAYING (lo cambió algo que siguió en marcha): se cierra la pausa");
                __instance.SetState(GameState.PAUSED);
            }
        } catch (Exception e) {
            Log.Error("Quitar la pausa en coop", e);
        }
    }

    /// <summary>
    /// Con la pausa abierta el juego no mueve a Hornet (le quita los botones y no anima), pero con el tiempo en marcha
    /// conservaba la velocidad que llevaba: si iba corriendo, seguía deslizándose quieta por el suelo. Se para en seco a lo
    /// ancho; si está en el aire, cae recta. No se toca si una escena o el coop la mueven (sin mando), ni en una
    /// transición de sala.
    /// </summary>
    private static void FixedUpdatePostfix(HeroController __instance) {
        try {
            var gm = GameManager.instance;
            if (_fixedFailed || gm == null || !gm.isPaused || !Active || __instance.controlReqlinquished || __instance.cState.dead ||
                __instance.cState.transitioning || __instance.Body == null) {
                return;
            }

            var velocity = __instance.Body.linearVelocity;
            if (velocity.x != 0f) {
                __instance.Body.linearVelocity = new Vector2(0f, velocity.y);
            }
        } catch (Exception e) {
            Log.Error("Parar a Hornet con la pausa abierta", e);
            _fixedFailed = true;
        }
    }

    /// <summary>Si falló una vez, no se vuelve a intentar (es cada paso de física: no llenar el registro).</summary>
    private static bool _fixedFailed;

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
