using System;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// El cuadro de «Sí/No» del juego (<c>DialogueYesNoBox</c>: pagar una máquina de peaje, usar una llave). Lo que se paga lo
/// cobra el propio cuadro al decir «Sí», así que si un compañero compra o abre lo mismo mientras el de aquí lo tiene abierto,
/// se cierra como un «No» (sin cobrar y devolviendo el control) antes de abrirlo como en su PC.
/// </summary>
internal static class YesNoPrompt {
    private static readonly FieldInfo InstanceField = AccessTools.Field(typeof(DialogueYesNoBox), "_instance");
    private static readonly FieldInfo PaneField = AccessTools.Field(typeof(YesNoBox), "pane");

    /// <summary>Si el cuadro está abierto (o cerrándose) en este PC.</summary>
    public static bool IsOpen() {
        try {
            return InstanceField?.GetValue(null) is DialogueYesNoBox box && box != null &&
                   PaneField?.GetValue(box) is InventoryPaneBase pane && pane != null && pane.IsPaneActive;
        } catch (Exception e) {
            Log.Warn($"Cuadro de sí/no: no se pudo mirar si está abierto ({e.GetType().Name})");
            return false;
        }
    }

    /// <summary>
    /// Lo cierra como un «No»: el juego llama a lo que haría al cancelar. Con <c>SelectNo</c> y no con
    /// <c>DialogueYesNoBox.ForceClose</c>: ese cierra con la última respuesta elegida, que no se borra al abrir otra
    /// pregunta, así que tras un «Sí» anterior pagaría o aceptaría. Devuelve si lo cerró.
    /// </summary>
    public static bool CloseAsNo(string what) {
        if (!IsOpen()) {
            return false;
        }

        Log.Info($"{what}: el cuadro de sí/no de aquí se cierra como un «No», sin cobrar");
        try {
            if (InstanceField?.GetValue(null) is DialogueYesNoBox box && box != null) {
                box.SelectNo();
                return true;
            }
        } catch (Exception e) {
            Log.Warn($"{what}: no se pudo cerrar el cuadro de sí/no: {e.GetType().Name}: {e.Message}");
        }

        return false;
    }
}
