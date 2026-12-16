using System;
using GlobalEnums;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.UI;

/// <summary>
/// Texto discreto abajo en el menú principal cuando el mod se apagó por una versión del juego no comprobada: sin él, el
/// jugador no ve «Multijugador» y no sabe por qué. Va con IMGUI (<c>OnGUI</c>) a propósito: con el mod apagado no hay
/// parches ni lienzos, y esto es lo mínimo que funciona solo. Todo va en try/catch: si algo no existe, no se dibuja nada.
/// Si hay una versión nueva del mod publicada (<see cref="Game.UpdateCheck.BeginDisabled"/>), también lo dice.
/// </summary>
internal sealed class DisabledNotice : MonoBehaviour {
    private string _text;

    /// <summary>El texto con el aviso de versión nueva, cuando se sepa (<see cref="Game.UpdateCheck.BeginDisabled"/>).</summary>
    private string _withNewer;
    private GUIStyle _style;
    private GUIStyle _shadow;
    private bool _failed;

    public static void Create(GameObject host) {
        try {
            var notice = host.AddComponent<DisabledNotice>();
            notice._text = Lang.T(
                "Coop de Silksong apagado: esta versión del juego aún no está comprobada. Busca una versión nueva del mod.",
                "Silksong Co-op is off: this game version has not been checked yet. Look for a newer version of the mod.");
        } catch (Exception e) {
            Log.Error("No se pudo crear el aviso de mod apagado", e);
        }
    }

    private void OnGUI() {
        if (_failed || Event.current.type != EventType.Repaint) {
            return;
        }

        try {
            var gm = GameManager.instance;
            if (gm == null || gm.GameState != GameState.MAIN_MENU) {
                return;
            }

            if (_style == null) {
                _style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.LowerCenter, wordWrap = true };
                _style.normal.textColor = new Color(1f, 1f, 1f, 0.75f);
                // La letra de texto del juego (Perpetua, la de los avisos del mod), para que no parezca de otro programa
                foreach (var font in Resources.FindObjectsOfTypeAll<Font>()) {
                    if (font != null && font.name.Contains("Perpetua")) {
                        _style.font = font;
                        break;
                    }
                }

                _shadow = new GUIStyle(_style);
                _shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }

            var text = _text;
            if (Game.UpdateCheck.NewerAvailable) {
                _withNewer ??= _text + "\n" + Lang.F(
                    "Hay una versión nueva del mod, la {0} (tienes la {1}): puede que funcione con esta versión del juego. Descárgala de GitHub.",
                    "A newer mod version is out, {0} (you have {1}): it may work with this game version. Download it from GitHub.",
                    Game.UpdateCheck.Latest, Plugin.CoopPlugin.ModVersion);
                text = _withNewer;
            }

            var size = Mathf.Max(14, Mathf.RoundToInt(Screen.height / 45f));
            _style.fontSize = _shadow.fontSize = size;
            // Con la versión nueva son dos párrafos: más alto, para que no se corte
            var lines = ReferenceEquals(text, _text) ? 4f : 7f;
            var rect = new Rect(Screen.width * 0.1f, Screen.height - size * lines - Screen.height * 0.03f, Screen.width * 0.8f, size * lines);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, _shadow);
            GUI.Label(rect, text, _style);
        } catch (Exception e) {
            _failed = true;
            Log.Error("Dibujar el aviso de mod apagado", e);
        }
    }
}
