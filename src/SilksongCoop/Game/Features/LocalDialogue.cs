using System;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Si en este PC hay una charla abierta: el cuadro de diálogo del juego (<c>DialogueBox</c>, campos privados
/// <c>_instance</c>, <c>isBoxOpen</c> e <c>isDialogueRunning</c>). Muchas NPC encadenan varias charlas seguidas y entre una
/// y otra el cuadro se cierra un instante: por eso también cuenta «hace poco», para no tratar ese hueco como el final.
/// </summary>
internal static class LocalDialogue {
    private static readonly FieldInfo InstanceField = AccessTools.Field(typeof(DialogueBox), "_instance");
    private static readonly FieldInfo BoxOpenField = AccessTools.Field(typeof(DialogueBox), "isBoxOpen");
    private static readonly FieldInfo RunningField = AccessTools.Field(typeof(DialogueBox), "isDialogueRunning");

    private static float _lastOpenAt = float.NegativeInfinity;
    private static int _checkedFrame = -1;
    private static bool _open;
    private static bool _warned;

    /// <summary>Si el cuadro de diálogo está abierto ahora (se mira una vez por frame).</summary>
    public static bool IsOpen {
        get {
            if (_checkedFrame == Time.frameCount) {
                return _open;
            }

            _checkedFrame = Time.frameCount;
            _open = false;
            try {
                if (InstanceField?.GetValue(null) is DialogueBox box && box != null) {
                    _open = BoxOpenField?.GetValue(box) is true || RunningField?.GetValue(box) is true;
                }
            } catch (Exception e) {
                if (!_warned) {
                    _warned = true;
                    Log.Warn($"No se pudo saber si hay una charla abierta: {e.Message}");
                }
            }

            if (_open) {
                _lastOpenAt = Time.unscaledTime;
            }

            return _open;
        }
    }

    /// <summary>Si está abierto o se cerró hace menos de <paramref name="seconds"/> (el hueco entre dos charlas seguidas).</summary>
    public static bool OpenRecently(float seconds) => IsOpen || Time.unscaledTime - _lastOpenAt < seconds;
}
