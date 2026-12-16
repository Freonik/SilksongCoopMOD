using System;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Que el HUD del juego (máscaras y carrete de seda) no se quede escondido para siempre. El juego lo esconde mientras
/// <c>PlayerData.bindCutscenePlayed</c> está en false: al empezar la partida y al pasar al acto 3 (<c>StartAct3</c>), y solo
/// lo vuelven a poner en true las intros (Tut_01, Song_Tower_Destroyed, Shellwood_25b), que además mandan
/// <c>HUD APPEAR RESET</c>. Las máscaras («First Pause») y el carrete («Wait for Intro») miran el bool una vez al entrar en
/// la sala.
/// <para>
/// En coop un invitado puede quedar con el bool en false fuera de esas intros: entra en un mundo del acto 3 (el juego le
/// prepara su despertar y lo apaga) y sale de allí con el grupo, viajando juntos o reapareciendo con el anfitrión, sin
/// llegar a ver la intro. Se quedaba sin HUD hasta el final, sin forma de encenderlo. Ahora, si el bool sigue en false con
/// Hornet ya manejable unos segundos en una sala que no es una de esas intros ni una escena de vídeo, se pone en true y se
/// manda lo mismo que mandan las intros.
/// </para>
/// <para>
/// El bool no se comparte entre los PC (<c>SharedProgress.Excluded</c>): el true que pone esto en un invitado llegaba al
/// anfitrión mientras su despertar del acto 3 lo tenía en false.
/// </para>
/// </summary>
internal static class HudGuard {
    /// <summary>Las salas cuya intro enciende el HUD: allí se espera a que lo haga ella.</summary>
    private static readonly string[] IntroScenes = { "Tut_01", "Song_Tower_Destroyed", "Shellwood_25b", "Opening_Sequence" };

    /// <summary>Lo que Hornet tiene que llevar manejable antes de encenderlo (las intros tienen el mando quitado).</summary>
    private const float ControlSeconds = 3f;

    private const float CheckInterval = 0.5f;

    private static float _nextCheck;
    private static float _controlSince = -1f;
    private static int _fixed;

    /// <summary>Cada frame, durante una partida coop.</summary>
    public static void Update(string scene) {
        var now = Time.unscaledTime;
        if (now < _nextCheck) {
            return;
        }

        _nextCheck = now + CheckInterval;
        try {
            var pd = PlayerData.instance;
            var gm = GameManager.instance;
            var hero = HeroController.instance;
            if (pd == null || gm == null || hero == null || pd.bindCutscenePlayed || gm.IsInSceneTransition ||
                gm.GameState != GlobalEnums.GameState.PLAYING || string.IsNullOrEmpty(scene) ||
                Array.IndexOf(IntroScenes, scene) >= 0 || gm.IsCinematicScene() || !hero.acceptingInput ||
                hero.cState.dead) {
                _controlSince = -1f;
                return;
            }

            if (_controlSince < 0f) {
                _controlSince = now;
                return;
            }

            if (now - _controlSince < ControlSeconds) {
                return;
            }

            pd.bindCutscenePlayed = true;
            EventRegister.SendEvent("HUD APPEAR RESET");
            _controlSince = -1f;
            _fixed++;
            Log.Info($"HUD: estaba escondido fuera de una intro (bindCutscenePlayed en false) en {scene}; se vuelve a mostrar");
        } catch (Exception e) {
            Log.Warn($"HUD: no se pudo comprobar ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Para la orden de pruebas.</summary>
    public static string Describe() => $"hud: arreglado {_fixed} veces";
}
