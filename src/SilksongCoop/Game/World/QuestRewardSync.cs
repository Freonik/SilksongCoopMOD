using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Las misiones son del grupo (decisión del 02/12): uno las entrega y cada uno recibe la recompensa. El juego da la
/// recompensa a quien entrega (el tablón en C#, las NPC con su FSM: <c>GetQuestReward</c> + <c>SavedItemGet</c>) y marca la
/// misión con <c>FullQuestBase.TryEndQuest</c>, que es por donde pasan todas. Al terminar una misión en un PC se avisa a
/// todos y cada uno recibe en su PC la recompensa de esa misión (<c>RewardItem</c> × <c>RewardCount</c>), salvo que ya no
/// pueda tener más (una herramienta o un objeto único que ya tiene). Lo que gasta la entrega (objetos, rosarios) sale solo
/// del inventario de quien entrega, como en el juego.
/// <para>
/// Las misiones que dan una habilidad son de cada jugador (<see cref="IndividualQuests"/>): no se avisa al terminarlas, y
/// cada pocos segundos se borran las que este personaje tiene terminadas sin su habilidad, para que su NPC se la ofrezca.
/// </para>
/// <para>
/// Algunas misiones no tienen <c>RewardItem</c>: el premio lo da la FSM del NPC, solo a quien entrega (<see cref="NpcRewards"/>:
/// la primera mejora de la aguja, las herramientas del Druida y del Caballero de la Canción, la pieza de carrete de Sherma
/// y la llave de la casa de Bellhart). A los demás se les da lo mismo aquí. Lo mismo con los trueques que cambian una
/// herramienta por otra cuando el contador del trueque es del mundo (<see cref="TradedTools"/>): si uno lo completa, los
/// demás ya no pueden.
/// </para>
/// </summary>
internal sealed class QuestRewardSync {
    /// <summary>Un jugador terminó una misión (jugador → todos): su nombre.</summary>
    public const MessageType Message = (MessageType) 117;

    private const int MaxNameBytes = 128;

    /// <summary>Recompensas en espera como mucho (las de quien vuelve tras muchas misiones incluidas).</summary>
    private const int MaxPending = 64;

    /// <summary>Premio de misión que no es un objeto: la mejora de la aguja (<c>nailUpgrades</c>).</summary>
    private const string NeedleUpgrade = "#needle";

    /// <summary>Premio de misión que no es un objeto: media pieza de carrete de seda (prefab «Silk Spool Instant»).</summary>
    private const string SpoolPiece = "#spool";

    /// <summary>Aviso global al que el carrete del HUD responde alargándose (FSM «Animate» de Spool).</summary>
    private const string SpoolMaxUpEvent = "SPOOL MAX UP";

    /// <summary>Prefijo del aviso de un trueque: lo sigue el nombre de la herramienta conseguida.</summary>
    private const string TradePrefix = "#trade:";

    /// <summary>Tope de mejoras de la aguja (la FSM del herrero no pasa de 4).</summary>
    private const int MaxNeedleUpgrades = 4;

    /// <summary>
    /// Misiones cuyo premio da la FSM del NPC (sin <c>RewardItem</c>): misión → objeto (por su nombre) o premio especial.
    /// <list type="bullet">
    /// <item>«A Pinsmiths Tools»: el herrero de Bellhart sube la aguja (las siguientes mejoras se pagan, cada uno las
    /// suyas).</item>
    /// <item>«Mossberry Collection 1»: el Druida da «Mosscreep Tool 1».</item>
    /// <item>«Song Knight»: el caballero da «Reserve Bind» tras su diálogo.</item>
    /// <item>«Save Sherma»: Sherma da media pieza de carrete (después de cerrar la misión).</item>
    /// <item>«Belltown House Mid»: con las dos misiones de la casa, el recepcionista de Bellhart da la llave.</item>
    /// </list>
    /// </summary>
    private static readonly Dictionary<string, string> NpcRewards = new(StringComparer.Ordinal) {
        ["A Pinsmiths Tools"] = NeedleUpgrade,
        ["Mossberry Collection 1"] = "Mosscreep Tool 1",
        ["Song Knight"] = "Reserve Bind",
        ["Save Sherma"] = SpoolPiece,
        ["Belltown House Mid"] = "Belltown House Key"
    };

    /// <summary>
    /// Herramientas de un trueque del mundo → la que sustituyen: el Druida cambia «Mosscreep Tool 1» por la 2 al cuarto
    /// fruto (<c>druidMossBerriesSold</c> es del mundo, así que solo puede hacerlo uno).
    /// </summary>
    private static readonly Dictionary<string, string> TradedTools = new(StringComparer.Ordinal) {
        ["Mosscreep Tool 2"] = "Mosscreep Tool 1"
    };

    /// <summary>Cada cuánto se mira si hay una misión de cada jugador terminada sin su habilidad.</summary>
    private const float AbilityCheckInterval = 5f;

    private static QuestRewardSync _active;
    private static bool _applying;

    /// <summary>Cuándo terminó aquí una misión de cada jugador (su habilidad llega con el diálogo del NPC, después).</summary>
    private static float _localIndividualEnd = float.NegativeInfinity;

    private const float IndividualEndGrace = 120f;
    private static PropertyInfo _rewardItem;
    private static PropertyInfo _rewardCount;
    private static PropertyInfo _isCompleted;
    private static MethodInfo _getMany;
    private static MethodInfo _getOne;
    private static PropertyInfo _canGetMore;

    /// <summary>Una recompensa en espera: <c>Checked</c> es cuándo se miró por primera vez si la misión ya figura terminada.</summary>
    private sealed class PendingReward {
        public string Name;
        public float Checked = -1f;
    }

    /// <summary>Segundos que se espera a que la misión figure terminada aquí (el JSON de misiones llega cada ~1 s) antes de descartar el aviso.</summary>
    private const float CompletionWait = 10f;

    /// <summary>Recompensas que quedaron en espera al salir de la sesión: siguen sin darse, así que su misión no debe anotarse como terminada.</summary>
    private static readonly List<string> _orphaned = new();

    /// <summary>
    /// Misiones cuya recompensa el personaje que se carga ya cobró (lo recuperado de su copia local, más reciente que lo que el
    /// anfitrión tenía guardado): el aviso de «terminada sin ti» que mande el anfitrión se ignora una vez.
    /// </summary>
    private static readonly HashSet<string> _alreadyHad = new(StringComparer.Ordinal);

    /// <summary>
    /// Hasta cuándo vale <see cref="_alreadyHad"/>: solo para el lote de «terminadas sin ti», que el anfitrión manda junto al
    /// mundo. Después, una misión repetible que el grupo termina en vivo (los encargos) vuelve a dar su premio.
    /// </summary>
    private static float _alreadyHadUntil;

    private const float AlreadyHadSeconds = 30f;

    /// <summary>Marca las misiones que el personaje recuperado ya tenía cobradas (ver <see cref="_alreadyHad"/>).</summary>
    public static void SetAlreadyHad(IEnumerable<string> names) {
        _alreadyHad.Clear();
        _alreadyHadUntil = Time.unscaledTime + AlreadyHadSeconds;
        if (names == null) {
            return;
        }

        foreach (var name in names) {
            if (_alreadyHad.Count < MaxPending * 10 && !string.IsNullOrEmpty(name)) {
                _alreadyHad.Add(name);
            }
        }

        // Los avisos pueden haber llegado ya (el mundo se lee en otro hilo y tarda unos cuadros en entrar)
        _active?._pending.RemoveAll(p => !p.Name.StartsWith(TradePrefix, StringComparison.Ordinal) && _alreadyHad.Contains(p.Name));
    }

    private GameSession _session;
    private readonly List<PendingReward> _pending = new();
    /// <summary>
    /// Cuándo se dio por última vez el premio de cada misión. El mismo aviso repetido dentro de <see cref="RepeatWindow"/>
    /// se ignora; pasado ese tiempo vale otra vez, porque hay misiones repetibles (los encargos de las tiendas).
    /// </summary>
    private readonly Dictionary<string, float> _givenAt = new(StringComparer.Ordinal);

    /// <summary>Segundos en los que el mismo premio no se da dos veces (repetir una misión lleva mucho más).</summary>
    private const float RepeatWindow = 60f;
    private readonly Dictionary<string, FullQuestBase> _quests = new();
    private int _given;
    private float _nextAbilityCheck;

    static QuestRewardSync() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var end = AccessTools.Method(typeof(FullQuestBase), "TryEndQuest");
        _rewardItem = AccessTools.Property(typeof(FullQuestBase), "RewardItem");
        _rewardCount = AccessTools.Property(typeof(FullQuestBase), "RewardCount");
        _isCompleted = AccessTools.Property(typeof(FullQuestBase), "IsCompleted");
        _getMany = AccessTools.Method(typeof(SavedItem), "Get", new[] { typeof(int), typeof(bool) });
        _getOne = AccessTools.Method(typeof(SavedItem), "Get", new[] { typeof(bool) });
        _canGetMore = AccessTools.Property(typeof(SavedItem), "CanGetMore") is { } property ? property : null;
        if (end == null || _rewardItem == null) {
            Log.Warn("Recompensas de misión: no se encontró FullQuestBase.TryEndQuest o RewardItem; solo la recibe quien entrega");
            return;
        }

        harmony.Patch(end, prefix: new HarmonyMethod(typeof(QuestRewardSync), nameof(EndPrefix)),
            postfix: new HarmonyMethod(typeof(QuestRewardSync), nameof(EndPostfix)));

        var unlock = AccessTools.Method(typeof(ToolItem), nameof(ToolItem.Unlock));
        if (unlock == null) {
            Log.Warn("Recompensas de misión: no se encontró ToolItem.Unlock; los trueques del Druida solo los recibe quien los hace");
            return;
        }

        harmony.Patch(unlock, prefix: new HarmonyMethod(typeof(QuestRewardSync), nameof(UnlockPrefix)),
            postfix: new HarmonyMethod(typeof(QuestRewardSync), nameof(UnlockPostfix)));
    }

    private static void UnlockPrefix(ToolItem __instance, out bool __state) {
        try {
            __state = __instance != null && __instance.IsUnlocked;
        } catch (Exception) {
            __state = true;
        }
    }

    /// <summary>Una herramienta de trueque conseguida aquí (no por el mod): se avisa a los demás para que la reciban.</summary>
    private static void UnlockPostfix(ToolItem __instance, bool __state) {
        var sync = _active;
        if (sync == null || _applying || __state || __instance == null || !TradedTools.ContainsKey(__instance.name) ||
            sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            var writer = sync._session.Begin(Message);
            writer.WriteString(TradePrefix + __instance.name);
            sync._session.End();
            Log.Info($"Trueque hecho aquí: «{__instance.name}»; los demás la reciben en lugar de «{TradedTools[__instance.name]}»");
        } catch (Exception e) {
            Log.Warn($"Recompensas de misión: al avisar del trueque: {e.GetType().Name}: {e.Message}");
        }
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _pending.Clear();
        _givenAt.Clear();
        _orphaned.Clear();
        _nextAbilityCheck = 0f;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        // Las que no se llegaron a dar se recuerdan: el guardado del personaje no debe anotar su misión como terminada
        // (si no, al volver el anfitrión no se la contaría como perdida y nunca recibiría el premio)
        foreach (var pending in _pending) {
            if (!pending.Name.StartsWith(TradePrefix, StringComparison.Ordinal)) {
                _orphaned.Add(pending.Name);
            }
        }

        _pending.Clear();
        _givenAt.Clear();
        _alreadyHad.Clear();
    }

    /// <summary>
    /// Misiones cuya recompensa sigue sin darse (en espera aquí o de una sesión ya cerrada). El personaje no las anota
    /// como terminadas al guardarse, para que <see cref="CharacterData.MissedQuests"/> las cuente al volver. Sin trueques.
    /// </summary>
    public static List<string> PendingQuestNames() {
        var names = new List<string>(_orphaned);
        var sync = _active;
        if (sync != null) {
            foreach (var pending in sync._pending) {
                if (!pending.Name.StartsWith(TradePrefix, StringComparison.Ordinal)) {
                    names.Add(pending.Name);
                }
            }
        }

        return names;
    }

    private static bool IsCompleted(FullQuestBase quest) {
        try {
            return _isCompleted?.GetValue(quest) is true;
        } catch (Exception) {
            return false;
        }
    }

    private static void EndPrefix(FullQuestBase __instance, out bool __state) => __state = __instance != null && IsCompleted(__instance);

    /// <summary>Si la misión pasó a terminada aquí (y no la terminó el mod), se avisa a los demás.</summary>
    private static void EndPostfix(FullQuestBase __instance, bool __state) {
        var sync = _active;
        if (sync == null || _applying || __instance == null || __state || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            if (_isCompleted != null && !IsCompleted(__instance)) {
                return;
            }

            var name = __instance.name;
            if (string.IsNullOrEmpty(name) || System.Text.Encoding.UTF8.GetByteCount(name) > MaxNameBytes) {
                return;
            }

            if (IndividualQuests.Is(name)) {
                // Su NPC da la habilidad unos instantes después (tras el diálogo): mientras, no se toma por una de antes
                _localIndividualEnd = Time.unscaledTime;
                Log.Info($"Misión «{name}» terminada aquí: es de cada jugador, los demás la hacen en su partida");
                return;
            }

            var writer = sync._session.Begin(Message);
            writer.WriteString(name);
            sync._session.End();
            Log.Info($"Misión «{name}» terminada aquí: cada uno recibe su recompensa");
        } catch (Exception e) {
            Log.Warn($"Recompensas de misión: al avisar: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Anfitrión: a un jugador que vuelve, las misiones que el grupo terminó sin él, para que reciba sus recompensas (las
    /// recibe al tener el mando en el mundo, como las de una misión que entrega un compañero).
    /// </summary>
    public static void SendMissed(SessionPlayer target, List<string> names) {
        var sync = _active;
        if (sync?._session == null || target == null || names == null || names.Count == 0 || !sync._session.IsHost) {
            return;
        }

        var sent = 0;
        foreach (var name in names) {
            if (sent >= MaxPending || string.IsNullOrEmpty(name) || System.Text.Encoding.UTF8.GetByteCount(name) > MaxNameBytes) {
                continue;
            }

            var writer = sync._session.BeginTo(target, Message);
            writer.WriteString(name);
            sync._session.EndTo();
            sent++;
        }

        Log.Info($"Al jugador {target.Id} le faltan las recompensas de {sent} misión(es) terminadas sin él: {string.Join(", ", System.Linq.Enumerable.Take(names, MaxPending))}");
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var name = reader.ReadString(MaxNameBytes);
        if (from == null || from.IsLocal || string.IsNullOrEmpty(name) || _pending.Count >= MaxPending) {
            return;
        }

        if (!name.StartsWith(TradePrefix, StringComparison.Ordinal) && Time.unscaledTime < _alreadyHadUntil &&
            _alreadyHad.Remove(name)) {
            Log.Info($"Recompensa de la misión «{name}» ignorada: el personaje recuperado de la copia local ya la había cobrado");
            return;
        }

        _pending.Add(new PendingReward { Name = name });
    }

    /// <summary>Cada frame: las recompensas pendientes, cuando Hornet está en una sala y con el mando.</summary>
    public void Update() {
        if (_pending.Count == 0 && Time.unscaledTime < _nextAbilityCheck) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        // Solo jugando en el mundo: al volver a entrar, el aviso llega con el juego aún en el menú, y el Hornet y la partida
        // del menú (los de la sesión anterior) se tiraban al cargar el mundo
        if (hero == null || gm == null || gm.IsInSceneTransition || CoopSaves.ActiveWorld == null ||
            gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        // Revisar las misiones no necesita el mando (al cargar, Hornet está sentada en el banco)
        if (Time.unscaledTime >= _nextAbilityCheck) {
            _nextAbilityCheck = Time.unscaledTime + AbilityCheckInterval;
            CheckAbilities();
        }

        if (_pending.Count == 0 || !hero.acceptingInput) {
            return;
        }

        // La primera lista para darse; las de misiones que aún no figuran terminadas esperan un poco (el JSON llega aparte)
        for (var i = 0; i < _pending.Count; i++) {
            var pending = _pending[i];
            var name = pending.Name;
            if (!name.StartsWith(TradePrefix, StringComparison.Ordinal)) {
                var quest = Quest(name);
                if (quest != null && !IndividualQuests.Is(name) && !IsCompleted(quest)) {
                    if (pending.Checked < 0f) {
                        pending.Checked = Time.unscaledTime;
                    }

                    if (Time.unscaledTime - pending.Checked < CompletionWait) {
                        continue;
                    }

                    _pending.RemoveAt(i);
                    Log.Warn($"Recompensa de la misión «{name}» descartada: tras {CompletionWait:0} s aquí no figura terminada");
                    return;
                }
            }

            _pending.RemoveAt(i);
            if (_givenAt.TryGetValue(name, out var givenAt) && Time.unscaledTime - givenAt < RepeatWindow) {
                Log.Info($"Recompensa de la misión «{name}» ya dada hace menos de {RepeatWindow:0} s: se ignora");
                return;
            }

            _givenAt[name] = Time.unscaledTime;

            Give(name);
            return;
        }
    }

    /// <summary>Las misiones de cada jugador terminadas aquí sin su habilidad se borran (ver <see cref="IndividualQuests"/>).</summary>
    private void CheckAbilities() {
        if (_session != null && Time.unscaledTime - _localIndividualEnd > IndividualEndGrace) {
            SharedProgress.DropQuestsWithoutAbility();
        }
    }

    private FullQuestBase Quest(string name) {
        if (_quests.TryGetValue(name, out var cached) && cached != null) {
            return cached;
        }

        foreach (var found in Resources.FindObjectsOfTypeAll<FullQuestBase>()) {
            if (found != null && found.name == name) {
                _quests[name] = found;
                return found;
            }
        }

        return null;
    }

    private void Give(string name) {
        if (name.StartsWith(TradePrefix, StringComparison.Ordinal)) {
            GiveTrade(name.Substring(TradePrefix.Length));
            return;
        }

        var quest = Quest(name);
        if (quest == null) {
            Log.Warn($"Recompensa de la misión «{name}»: no se encontró la misión");
            return;
        }

        if (IndividualQuests.Is(name)) {
            Log.Info($"Misión «{name}» terminada por un compañero: es de cada jugador, aquí sigue como estaba");
            return;
        }

        _applying = true;
        try {
            var item = _rewardItem.GetValue(quest) as SavedItem;
            var count = _rewardCount?.GetValue(quest) is int amount ? Math.Max(1, amount) : 1;
            if (item == null && NpcRewards.TryGetValue(name, out var npcReward)) {
                switch (npcReward) {
                    case NeedleUpgrade:
                        GiveNeedleUpgrade(name, quest);
                        return;
                    case SpoolPiece:
                        GiveSpoolPiece(name, quest);
                        return;
                }

                item = FindItem(npcReward);
                count = 1;
                if (item == null) {
                    Log.Warn($"Recompensa de la misión «{name}» que da su NPC: no se encontró «{npcReward}»");
                    return;
                }
            }

            if (item == null) {
                Log.Info($"La misión «{name}» no tiene recompensa de objeto: nada que dar aquí");
                return;
            }

            if (_canGetMore?.GetValue(item) is false) {
                Log.Info($"Recompensa de «{name}» ({item.name}): ya la tienes (no se puede tener más)");
                return;
            }

            if (_getMany != null) {
                _getMany.Invoke(item, new object[] { count, true });
            } else if (_getOne != null) {
                for (var i = 0; i < count; i++) {
                    _getOne.Invoke(item, new object[] { true });
                }
            }

            Log.Info($"Recompensa de la misión «{name}» que entregó un compañero: {item.name} × {count}");
            Notify(quest, name);
        } catch (Exception e) {
            Log.Warn($"Recompensa de la misión «{name}»: {e.GetType().Name}: {e.Message}");
        } finally {
            _applying = false;
        }
    }

    /// <summary>Un objeto por su nombre: herramienta (lista del juego) u otro objeto guardable cargado.</summary>
    private static SavedItem FindItem(string itemName) {
        try {
            if (ToolItemManager.GetToolByName(itemName) is { } tool) {
                return tool;
            }
        } catch (Exception) {
            // Sin el gestor de herramientas: se busca entre los objetos cargados
        }

        foreach (var found in Resources.FindObjectsOfTypeAll<SavedItem>()) {
            if (found != null && found.name == itemName) {
                return found;
            }
        }

        return null;
    }

    private void Notify(FullQuestBase quest, string name) {
        _given++;
        SilksongCoop.UI.Notice.Show(SilksongCoop.UI.Lang.F("Recompensa de «{0}»", "Reward for \"{0}\"", QuestTitle(quest, name)), 4f);
    }

    /// <summary>La mejora de la aguja del herrero (lo que hace su objeto «Needle Upgrade»: sube <c>nailUpgrades</c>).</summary>
    private void GiveNeedleUpgrade(string name, FullQuestBase quest) {
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return;
        }

        if (playerData.nailUpgrades >= MaxNeedleUpgrades) {
            Log.Info($"Recompensa de «{name}»: la aguja ya está al máximo ({playerData.nailUpgrades})");
            return;
        }

        playerData.nailUpgrades++;
        playerData.InvNailHasNew = true;
        playerData.InvPaneHasNew = true;
        Log.Info($"Recompensa de la misión «{name}» que entregó un compañero: mejora de la aguja ({playerData.nailUpgrades})");
        Notify(quest, name);
    }

    /// <summary>Media pieza de carrete, como la pantalla «Silk Spool UI»: la segunda mitad sube la seda máxima.</summary>
    private void GiveSpoolPiece(string name, FullQuestBase quest) {
        var playerData = PlayerData.instance;
        var hero = HeroController.instance;
        if (playerData == null || hero == null) {
            return;
        }

        if (playerData.silkSpoolParts < 1) {
            playerData.silkSpoolParts = 1;
        } else {
            hero.AddToMaxSilk(1);
            playerData.silkSpoolParts = 0;
            try {
                // El HUD alarga el carrete con este aviso, el mismo que manda la pantalla del carrete del juego
                EventRegister.SendEvent(SpoolMaxUpEvent);
            } catch (Exception e) {
                Log.Warn($"Recompensa de «{name}»: carrete del HUD: {e.GetType().Name}: {e.Message}");
            }
        }

        try {
            GameManager.instance?.CheckSilkSpoolAchievements();
        } catch (Exception e) {
            Log.Warn($"Recompensa de «{name}»: logros del carrete: {e.GetType().Name}: {e.Message}");
        }

        Log.Info($"Recompensa de la misión «{name}» que entregó un compañero: pieza de carrete (seda máxima {playerData.silkMax}, piezas {playerData.silkSpoolParts})");
        Notify(quest, name);
    }

    /// <summary>Un compañero hizo un trueque del mundo: aquí se cambia la herramienta igual (la vieja queda oculta, como en el juego).</summary>
    private void GiveTrade(string toolName) {
        if (!TradedTools.TryGetValue(toolName, out var replaced)) {
            Log.Warn($"Trueque desconocido de un compañero: «{toolName}»");
            return;
        }

        _applying = true;
        try {
            var tool = ToolItemManager.GetToolByName(toolName);
            if (tool == null) {
                Log.Warn($"Trueque de un compañero: no se encontró «{toolName}»");
                return;
            }

            if (tool.IsUnlocked) {
                Log.Info($"Trueque de un compañero: «{toolName}» ya la tienes");
                return;
            }

            var old = ToolItemManager.GetToolByName(replaced);
            if (old != null && old.IsUnlocked) {
                old.Lock();
            }

            tool.Unlock();
            _given++;
            Log.Info($"Trueque que hizo un compañero: «{toolName}» en lugar de «{replaced}»");
        } catch (Exception e) {
            Log.Warn($"Trueque de un compañero «{toolName}»: {e.GetType().Name}: {e.Message}");
        } finally {
            _applying = false;
        }
    }

    private static string QuestTitle(FullQuestBase quest, string fallback) {
        try {
            var display = AccessTools.Property(quest.GetType(), "DisplayName")?.GetValue(quest);
            var text = display?.ToString();
            return string.IsNullOrEmpty(text) ? fallback : text;
        } catch (Exception) {
            return fallback;
        }
    }

    public string Describe() => $"recompensas[dadas={_given} pendientes={_pending.Count}]";
}
