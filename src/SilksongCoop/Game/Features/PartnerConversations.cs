using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Lo que un compañero lee al hablar con un personaje lo leen también los demás de su sala, en un panel tipo subtítulo
/// abajo de la pantalla (como en el coop de Hollow Knight). No bloquea nada: pueden moverse, abrir el chat o el menú
/// mientras tanto, y nadie se pierde la historia aunque no sea quien habla.
/// <para>
/// El cuadro de diálogo (<c>DialogueBox</c>) solo se abre en el PC de quien habla. Cada línea que empieza
/// (<c>NPCControlBase.NewLineStarted</c>) se envía a la sala con la hoja y la clave del texto y el número de línea: el texto
/// no viaja, cada PC lo saca en su idioma y lo parte en líneas como el juego (<c>DialogueBox.ParseTextForDialogueLines</c>).
/// Si la charla no viene de una hoja y clave (textos ya hechos), viaja la línea tal cual. Al acabar se envía el fin. El
/// panel también se oculta al cambiar de sala, si pasan unos segundos sin línea nueva o si empieza una charla propia.
/// </para>
/// </summary>
internal sealed class PartnerConversations {
    /// <summary>Una línea de la charla de un compañero (→ su sala); número de línea 255 = fin.</summary>
    public const MessageType Message = (MessageType) 108;

    private const byte EndLine = 255;
    private const int MaxLines = 200;
    private const int MaxTextBytes = 1200;

    /// <summary>Segundos sin línea nueva tras los que el panel se oculta solo.</summary>
    private const float IdleTimeout = 15f;

    private static PartnerConversations _active;

    /// <summary>Hoja y clave que una acción de diálogo de FSM acaba de preparar (en este frame).</summary>
    private static string _pendingSheet;

    private static string _pendingKey;
    private static int _pendingFrame = -1;

    private GameSession _session;
    private bool _localOpen;
    private string _sheet;
    private string _key;
    private string _rawText;
    private int _line = -1;

    private bool _panelShown;
    private string _panelScene;
    private float _panelAt;

    public int Sent { get; private set; }
    public int Shown { get; private set; }

    static PartnerConversations() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var patched = 0;
        var runDialogue = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.RunDialogueBase");
        var startDialogue = runDialogue != null ? AccessTools.Method(runDialogue, "StartDialogue") : null;
        if (startDialogue != null) {
            harmony.Patch(startDialogue, prefix: new HarmonyMethod(typeof(PartnerConversations), nameof(StartDialoguePrefix)));
            patched++;
        }

        var start = AccessTools.GetDeclaredMethods(typeof(DialogueBox)).FirstOrDefault(m =>
            m.IsStatic && m.Name == "StartConversation" && m.GetParameters().Length > 1 &&
            m.GetParameters()[0].ParameterType == typeof(string));
        if (start != null) {
            harmony.Patch(start, prefix: new HarmonyMethod(typeof(PartnerConversations), nameof(StartConversationPrefix)));
            patched++;
        }

        var newLine = AccessTools.Method(typeof(NPCControlBase), "NewLineStarted");
        if (newLine != null) {
            harmony.Patch(newLine, postfix: new HarmonyMethod(typeof(PartnerConversations), nameof(NewLinePostfix)));
            patched++;
        }

        var end = AccessTools.Method(typeof(DialogueBox), "EndConversation");
        if (end != null) {
            harmony.Patch(end, postfix: new HarmonyMethod(typeof(PartnerConversations), nameof(EndPostfix)));
            patched++;
        }

        if (patched < 4) {
            Log.Warn($"Charlas de los compañeros: {patched} de 4 ganchos; puede que los demás no vean alguna charla");
        } else {
            Log.Info("Charlas de los compañeros en subtítulo: listas");
        }
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        session.On(Message, OnLine);
        _localOpen = false;
        _line = -1;
    }

    public void Detach() {
        _session?.On(Message, null);
        _session = null;
        if (_active == this) {
            _active = null;
        }

        HidePanel();
    }

    public void Update(string scene) {
        if (_panelShown && (scene != _panelScene || Time.unscaledTime - _panelAt > IdleTimeout)) {
            HidePanel();
        }
    }

    // =====================================================================================================
    // Quien habla
    // =====================================================================================================

    /// <summary>Una acción de diálogo de FSM va a abrir el cuadro: se apunta su hoja y su clave (el cuadro recibe el texto ya traducido).</summary>
    private static void StartDialoguePrefix(object __instance) {
        try {
            var custom = FsmText(__instance, "CustomText");
            var sheet = FsmText(__instance, "Sheet");
            var key = FsmText(__instance, "Key");
            if (string.IsNullOrEmpty(custom) && !string.IsNullOrEmpty(sheet) && !string.IsNullOrEmpty(key)) {
                _pendingSheet = sheet;
                _pendingKey = key;
                _pendingFrame = Time.frameCount;
            }
        } catch (Exception e) {
            Log.Warn($"Charlas de los compañeros: no se pudo leer la hoja y la clave ({e.GetType().Name})");
        }
    }

    private static string FsmText(object action, string field) {
        var info = action.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance);
        return info?.GetValue(action) switch {
            FsmString fsm => fsm.Value,
            string text => text,
            _ => null
        };
    }

    private static void StartConversationPrefix(string text) {
        var active = _active;
        if (active == null) {
            return;
        }

        var fromFsm = _pendingFrame == Time.frameCount;
        active._localOpen = true;
        active._sheet = fromFsm ? _pendingSheet : null;
        active._key = fromFsm ? _pendingKey : null;
        active._rawText = text;
        active._line = -1;
        _pendingFrame = -1;
        // Una charla propia tapa la del compañero
        active.HidePanel();
    }

    private static void NewLinePostfix(DialogueBox.DialogueLine line) {
        var active = _active;
        if (active == null || !active._localOpen) {
            return;
        }

        try {
            active._line++;
            active.SendLine(line);
        } catch (Exception e) {
            Log.Warn($"Charlas de los compañeros: no se pudo enviar la línea ({e.GetType().Name}: {e.Message})");
        }
    }

    private static void EndPostfix() {
        var active = _active;
        if (active == null || !active._localOpen) {
            return;
        }

        active._localOpen = false;
        if (active._line >= 0) {
            active.Write(EndLine, false, null);
        }

        active._line = -1;
    }

    private void SendLine(DialogueBox.DialogueLine line) {
        if (_line < 0 || _line >= MaxLines) {
            return;
        }

        // Sin hoja y clave viaja la línea tal cual (en el idioma de quien habla)
        var raw = _key == null ? Clip(line.Text) : null;
        if (_key == null && string.IsNullOrEmpty(raw)) {
            return;
        }

        Write((byte) _line, line.IsPlayer, raw);
        Sent++;
    }

    private void Write(byte line, bool isPlayer, string raw) {
        var gm = GameManager.instance;
        if (_session == null || !_session.CanSend || gm == null || string.IsNullOrEmpty(gm.sceneName)) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteString(gm.sceneName);
        writer.WriteByte(line);
        writer.WriteBool(isPlayer);
        writer.WriteString(_sheet ?? string.Empty);
        writer.WriteString(_key ?? string.Empty);
        writer.WriteString(raw ?? string.Empty);
        _session.End();
    }

    private static string Clip(string text) {
        if (string.IsNullOrEmpty(text)) {
            return text;
        }

        return text.Length > MaxTextBytes / 2 ? text.Substring(0, MaxTextBytes / 2) : text;
    }

    // =====================================================================================================
    // Los demás de la sala
    // =====================================================================================================

    private void OnLine(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(128);
        var line = reader.ReadByte();
        var isPlayer = reader.ReadBool();
        var sheet = reader.ReadString(64);
        var key = reader.ReadString(128);
        var raw = reader.ReadString(MaxTextBytes);
        var gm = GameManager.instance;
        if (from.IsLocal || gm == null || gm.sceneName != scene) {
            return;
        }

        if (line == EndLine) {
            HidePanel();
            return;
        }

        if (_localOpen || line >= MaxLines) {
            return;
        }

        var text = LineText(sheet, key, raw, line);
        if (string.IsNullOrEmpty(text)) {
            return;
        }

        var name = from.Name.Length > 0 ? from.Name : Lang.F("jugador {0}", "player {0}", from.Id);
        ConversationSubtitle.Show(isPlayer ? name : Lang.F("Charla de {0}", "{0}'s conversation", name), text);
        _panelShown = true;
        _panelScene = scene;
        _panelAt = Time.unscaledTime;
        Shown++;
    }

    /// <summary>El texto de esa línea en el idioma de este PC (o el que llegó tal cual), partido como lo parte el juego.</summary>
    private static string LineText(string sheet, string key, string raw, int line) {
        if (key.Length == 0) {
            return Clean(raw);
        }

        string full;
        try {
            full = TeamCherry.Localization.Language.Get(key, sheet);
        } catch (Exception) {
            return null;
        }

        if (string.IsNullOrEmpty(full) || full == key) {
            return null;
        }

        var lines = DialogueBox.ParseTextForDialogueLines(full);
        return lines != null && line < lines.Count ? Clean(lines[line].Text) : null;
    }

    /// <summary>Sin las etiquetas de formato del texto (el panel es texto simple).</summary>
    private static string Clean(string text) =>
        string.IsNullOrEmpty(text) ? text : System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", string.Empty).Trim();

    private void HidePanel() {
        if (_panelShown) {
            ConversationSubtitle.Hide();
        }

        _panelShown = false;
    }

    public string Describe() => $"charlas[propia={_localOpen} hoja={_sheet ?? "-"} clave={_key ?? "-"} línea={_line} " +
                                $"enviadas={Sent} vistas={Shown} panel={_panelShown}]";
}
