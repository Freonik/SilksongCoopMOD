using System;
using System.Collections.Generic;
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
/// <para>
/// Con cada línea viaja también la clave del nombre del personaje: el que el juego muestra arriba al hablarle
/// (<c>NpcDialogueTitle</c>, elegido por el evento de la línea como lo hace el juego). Así quien mira sabe con quién habla
/// su compañero, en su propio idioma. Si el personaje no tiene nombre, el panel dice solo de quién es la charla.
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

    /// <summary>Tras cerrarse la charla propia, lo que se sigue sin mostrar la del compañero (otra charla puede seguir).</summary>
    private const float LocalGrace = 2f;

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
    private string _speaker;
    private int _line = -1;

    private bool _panelShown;
    private string _lastSpeaker;
    private string _panelScene;
    private float _panelAt;

    /// <summary>De quién es la charla que muestra el panel (el fin de charla de otro no la oculta).</summary>
    private ushort _panelOwner;

    public int Sent { get; private set; }
    public int Shown { get; private set; }

    static PartnerConversations() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
        RoomIndex.Track<NpcDialogueTitle>();
        RoomIndex.Track<NPCControlBase>();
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

        // El nombre que el juego muestra arriba al hablar (de un NpcDialogueTitle o de una acción de FSM)
        var show = AccessTools.Method(typeof(NpcDialogueTitle), "Show");
        if (show != null) {
            harmony.Patch(show, postfix: new HarmonyMethod(typeof(PartnerConversations), nameof(TitleShowPostfix)));
        }

        var npcTitleAction = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.DisplayNPCTitle");
        var npcTitleEnter = npcTitleAction != null ? AccessTools.Method(npcTitleAction, "OnEnter") : null;
        if (npcTitleEnter != null) {
            harmony.Patch(npcTitleEnter, postfix: new HarmonyMethod(typeof(PartnerConversations), nameof(DisplayNpcTitlePostfix)));
        }

        if (show == null || npcTitleEnter == null) {
            Log.Warn("Charlas de los compañeros: no se encontró dónde muestra el juego el nombre del personaje; se busca a mano");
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
        // Con una charla propia abierta (o recién cerrada, entre dos seguidas) se lee la propia: la del compañero no se ve
        if (_panelShown && (scene != _panelScene || Time.unscaledTime - _panelAt > IdleTimeout ||
                            LocalDialogue.OpenRecently(LocalGrace) || !OwnerStillHere())) {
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

    /// <summary>
    /// La clave del nombre que el juego mostró arriba la última vez, y cuándo. Suele mostrarlo justo antes de abrir el
    /// cuadro (la FSM de la NPC lo pone y luego habla), así que vale si es de poco antes de la charla o de durante.
    /// </summary>
    private static string _shownTitle;

    private static float _shownAt = -100f;

    private static float _conversationAt;

    /// <summary>Cuánto antes de abrir la charla puede mostrarse su nombre.</summary>
    private const float TitleBeforeSeconds = 5f;

    private static void TitleShowPostfix(NpcDialogueTitle __instance, DialogueBox.DialogueLine firstLine) {
        try {
            var key = TitleKeyOf(__instance, firstLine.Event);
            if (!string.IsNullOrEmpty(key)) {
                _shownTitle = key;
                _shownAt = Time.unscaledTime;
            }
        } catch (Exception e) {
            Log.Warn($"Charlas de los compañeros: no se pudo leer el nombre mostrado ({e.GetType().Name})");
        }
    }

    private static void DisplayNpcTitlePostfix(object __instance) {
        try {
            if (FsmText(__instance, "npcTitle") is { Length: > 0 } key) {
                _shownTitle = key;
                _shownAt = Time.unscaledTime;
            }
        } catch (Exception e) {
            Log.Warn($"Charlas de los compañeros: no se pudo leer el nombre de la FSM ({e.GetType().Name})");
        }
    }

    private static void StartConversationPrefix(string text) {
        if (_active != null) {
            _active._speaker = null;
        }

        _conversationAt = Time.unscaledTime;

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

    private static void NewLinePostfix(NPCControlBase __instance, DialogueBox.DialogueLine line) {
        var active = _active;
        if (active == null || !active._localOpen) {
            return;
        }

        try {
            active._line++;
            active._speaker = SpeakerKey(__instance, line) ?? active._speaker;
            if (active._speaker == null && _shownTitle != null && _shownAt >= _conversationAt - TitleBeforeSeconds) {
                // El que el juego mostró al abrir esta charla
                active._speaker = _shownTitle;
            }

            if (active._speaker == null && active._line == 0 && __instance != null &&
                Enemies.EnemySync.InBossScene(__instance.transform)) {
                // Sin nombre de personaje, pero es la charla con la que empieza la pelea (la Viuda): su título de jefe
                active._speaker = Enemies.EnemySync.BossTitleKey ?? Enemies.EnemySync.FindRoomBossTitle();
            }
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
        active._speaker = null;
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
        writer.WriteString(_speaker ?? string.Empty);
        _session.End();
    }

    // =====================================================================================================
    // El nombre del personaje
    // =====================================================================================================

    private static FieldInfo _titlesField;
    private static FieldInfo _titleField;
    private static FieldInfo _speakerEventField;
    private static FieldInfo _npcControlsField;
    private static bool _titleFieldsRead;

    /// <summary>
    /// La clave del nombre que el juego muestra al hablar con ese personaje (<c>NpcDialogueTitle</c> en el mismo objeto,
    /// un padre o un hijo; si no, el que tenga ese personaje en su lista). Entre varios nombres, el del evento de la línea
    /// y, si ninguno coincide, el primero, igual que el juego. Si no se encuentra, vale el que el juego muestre al abrir la
    /// charla (<see cref="TitleShowPostfix"/>, <see cref="DisplayNpcTitlePostfix"/>).
    /// </summary>
    private static readonly List<NpcDialogueTitle> TitleFound = new();

    private static string SpeakerKey(NPCControlBase npc, DialogueBox.DialogueLine line) {
        if (npc == null) {
            return null;
        }

        ReadTitleFields();
        if (_titleField == null) {
            return null;
        }

        var title = npc.GetComponent<NpcDialogueTitle>() ?? npc.GetComponentInParent<NpcDialogueTitle>() ??
                    npc.GetComponentInChildren<NpcDialogueTitle>(true);
        if (title == null && _npcControlsField != null) {
            foreach (var candidate in RoomIndex.Active(TitleFound)) {
                if (_npcControlsField.GetValue(candidate) is NPCControlBase[] controls && Array.IndexOf(controls, npc) >= 0) {
                    title = candidate;
                    break;
                }
            }
        }

        return title != null ? TitleKeyOf(title, line.Event) : null;
    }

    private static void ReadTitleFields() {
        if (!_titleFieldsRead) {
            _titleFieldsRead = true;
            _titlesField = AccessTools.Field(typeof(NpcDialogueTitle), "titles");
            _npcControlsField = AccessTools.Field(typeof(NpcDialogueTitle), "npcControls");
            var element = _titlesField?.FieldType.GetElementType();
            _titleField = element != null ? AccessTools.Field(element, "Title") : null;
            _speakerEventField = element != null ? AccessTools.Field(element, "SpeakerEvent") : null;
            if (_titleField == null) {
                Log.Warn("Charlas de los compañeros: NpcDialogueTitle no es como se esperaba; el panel no dirá con quién se habla");
            }
        }
    }

    /// <summary>El nombre de un <c>NpcDialogueTitle</c> para ese evento de hablante, elegido como lo elige el juego: el
    /// primero, salvo que otro tenga ese evento.</summary>
    private static string TitleKeyOf(NpcDialogueTitle title, string speakerEvent) {
        ReadTitleFields();
        if (_titleField == null || title == null || _titlesField.GetValue(title) is not Array titles || titles.Length == 0) {
            return null;
        }

        string chosen = null;
        foreach (var entry in titles) {
            if (entry == null) {
                continue;
            }

            if (chosen == null || _speakerEventField?.GetValue(entry) as string == speakerEvent) {
                chosen = _titleField.GetValue(entry) as string;
            }
        }

        return string.IsNullOrEmpty(chosen) ? null : chosen;
    }

    /// <summary>El nombre del personaje en el idioma de este PC (los nombres viven en la hoja «Titles», como los de las zonas).</summary>
    private static string SpeakerName(string key, string sheet) {
        if (string.IsNullOrEmpty(key)) {
            return null;
        }

        foreach (var (k, s) in new[] { (key + "_MAIN", "Titles"), (key, "Titles"), (key, sheet) }) {
            if (string.IsNullOrEmpty(s)) {
                continue;
            }

            try {
                var text = TeamCherry.Localization.Language.Get(k, s);
                if (!string.IsNullOrWhiteSpace(text) && !text.Contains("#!#") && text != k) {
                    return Clean(text.Replace("<br>", " "));
                }
            } catch (Exception) {
                // Se prueba la siguiente
            }
        }

        return null;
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

    /// <summary>
    /// Estados de NPC que esperan escondidas o dormidas a que la Hornet local hable con ellas, y el de espera despierta al que
    /// pasan: el vendedor de reliquias con solo la cola fuera o rebuscando (→ «Idle»), y Pinstress dormida sentada tras el
    /// duelo (→ «Sitting Awake 2»). Si un compañero habla con ella, aquí seguía escondida o dormida mientras hablaba.
    /// </summary>
    private static readonly (string From, string To)[] HiddenNpcStates = {
        ("Tail Out", "Idle"), ("Rummaging", "Idle"), ("Rummaging Idle", "Idle"), ("Sitting Asleep", "Sitting Awake 2")
    };

    private const float WakeNpcRange = 8f;

    /// <summary>La NPC escondida o dormida junto a quien habla pasa a su espera despierta, sin abrir la charla aquí.</summary>
    private static readonly List<NPCControlBase> WakeFound = new();

    private static void WakeHiddenNpc(SessionPlayer from) {
        try {
            if (from == null || !Coop.TryGetPartnerPosition(from.Id, out var partner)) {
                return;
            }

            foreach (var npc in RoomIndex.ActiveNow(WakeFound)) {
                if (npc == null || Vector2.Distance(npc.transform.position, partner) > WakeNpcRange) {
                    continue;
                }

                foreach (var fsm in npc.GetComponents<PlayMakerFSM>()) {
                    if (fsm == null || !fsm.enabled) {
                        continue;
                    }

                    foreach (var (hidden, to) in HiddenNpcStates) {
                        if (fsm.ActiveStateName == hidden && fsm.Fsm?.GetState(to) != null) {
                            Log.Info($"{npc.name} estaba escondida o dormida ({hidden}) y un compañero habla con ella: aquí pasa a {to}");
                            fsm.SetState(to);
                            break;
                        }
                    }
                }
            }
        } catch (Exception e) {
            Log.Warn($"Al despertar a la NPC con la que habla un compañero: {e.Message}");
        }
    }

    private void OnLine(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(128);
        var line = reader.ReadByte();
        var isPlayer = reader.ReadBool();
        var sheet = reader.ReadString(64);
        var key = reader.ReadString(128);
        var raw = reader.ReadString(MaxTextBytes);
        // El nombre del personaje es un texto más (los mensajes de antes no lo traían)
        var speakerKey = reader.Remaining > 0 ? reader.ReadString(128) : string.Empty;
        var gm = GameManager.instance;
        if (from.IsLocal || gm == null || gm.sceneName != scene) {
            return;
        }

        if (line == EndLine) {
            if (!_panelShown || _panelOwner == from.Id) {
                HidePanel();
            }

            return;
        }

        if (_localOpen || LocalDialogue.OpenRecently(LocalGrace) || line >= MaxLines) {
            return;
        }

        var text = LineText(sheet, key, raw, line);
        if (string.IsNullOrEmpty(text)) {
            return;
        }

        var name = from.Name.Length > 0 ? from.Name : Lang.F("jugador {0}", "player {0}", from.Id);
        var speaker = SpeakerName(speakerKey, sheet);
        if (speaker != _lastSpeaker) {
            _lastSpeaker = speaker;
            Log.Info($"Charla de {from.Id}: con {speaker ?? "(sin nombre)"} (clave «{speakerKey}»)");
            WakeHiddenNpc(from);
        }

        string header;
        if (speaker == null) {
            header = isPlayer ? name : Lang.F("Charla de {0}", "{0}'s conversation", name);
        } else {
            header = isPlayer
                ? Lang.F("{0} (con {1})", "{0} (with {1})", name, speaker)
                : Lang.F("{0} (con {1})", "{0} (with {1})", speaker, name);
        }

        ConversationSubtitle.Show(header, text);
        _panelShown = true;
        _panelScene = scene;
        _panelOwner = from.Id;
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

    /// <summary>Si el dueño del panel sigue en la partida y en la sala de la charla.</summary>
    private bool OwnerStillHere() =>
        _session != null && _session.TryGetPlayer(_panelOwner, out var owner) && owner.Scene == _panelScene;

    private void HidePanel() {
        if (_panelShown) {
            ConversationSubtitle.Hide();
        }

        _panelShown = false;
    }

    public string Describe() => $"charlas[propia={_localOpen} hoja={_sheet ?? "-"} clave={_key ?? "-"} línea={_line} " +
                                $"enviadas={Sent} vistas={Shown} panel={_panelShown}]";
}
