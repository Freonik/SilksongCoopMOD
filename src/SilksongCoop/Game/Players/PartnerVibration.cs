using System;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Players;

/// <summary>
/// La vibración del mando es de cada jugador: lo que hace un compañero no hace vibrar el mando de aquí. Los golpes de otro
/// PC se aplican aquí a los enemigos (y sus efectos se ven en las marionetas), y el juego hacía vibrar el mando con cada
/// uno como si pegara la Hornet de aquí (un jugador contó que su mando vibraba cuando pegaba su amigo). Mientras se aplica
/// algo de otro PC (<see cref="Mute"/>), las vibraciones que pide el juego no suenan; lo demás del golpe sí.
/// </summary>
internal static class PartnerVibration {
    private static int _muted;

    /// <summary>Vibraciones que pidió el juego por algo de otro PC y no sonaron (para el diagnóstico).</summary>
    public static int Skipped { get; private set; }

    /// <summary>Lo que se hace dentro de <paramref name="action"/> no hace vibrar el mando.</summary>
    public static void Mute(Action action) {
        _muted++;
        try {
            action();
        } finally {
            _muted--;
        }
    }

    public static void Install(Harmony harmony) {
        var type = AccessTools.TypeByName("VibrationManager");
        if (type == null) {
            Log.Warn("Vibración: no está VibrationManager; los golpes de los compañeros pueden hacer vibrar el mando");
            return;
        }

        var prefix = new HarmonyMethod(typeof(PartnerVibration), nameof(SkipWhileMuted));
        var patched = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(type)) {
            if (method.Name == "PlayVibrationClipOneShot" && method.IsStatic) {
                harmony.Patch(method, prefix: prefix);
                patched++;
            }
        }

        Log.Info($"Vibración: {patched} entradas del juego vigiladas (los golpes de los compañeros no hacen vibrar el mando)");
    }

    /// <summary>Con la vibración callada, el juego recibe «no sonó» (null), como con la vibración apagada en sus opciones.</summary>
    private static bool SkipWhileMuted(ref VibrationEmission __result) {
        if (_muted <= 0) {
            return true;
        }

        Skipped++;
        __result = null;
        return false;
    }
}
