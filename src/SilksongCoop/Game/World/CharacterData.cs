using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.UnityConverters;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo que es de cada jugador dentro de un mundo coop: su estado (vida, seda, geo, banco de reaparición, capullo), su
/// aguja, sus habilidades, sus herramientas y blasones, su inventario, sus compras en las tiendas y su mapa personal
/// (mapas comprados, alfileres y marcadores). Lo demás es del mundo y se comparte: jefes, puertas, palancas, misiones,
/// personajes, y las salas visitadas y dibujadas del mapa (mapa compartido; con el ajuste «Mapa compartido» en No son de
/// cada personaje, en la propiedad <c>_map</c> de su JSON).
/// </summary>
internal static class CharacterData {
    // Los campos del personaje se agrupan por tema. Los que no existan en PlayerData (otra versión del juego) se avisan una
    // vez en el registro y se ignoran: lo que no está aquí es del mundo.

    private static readonly string[] StateFields = {
        "playTime", "health", "maxHealth", "maxHealthBase", "healthBlue", "prevHealth", "heartPieces", "geo", "silk",
        "silkMax", "silkRegenMax", "silkParts", "silkSpoolParts", "IsSilkSpoolBroken", "ShellShards", "TempGeoStore",
        "TempShellShardStore"
    };

    private static readonly string[] RespawnFields = {
        "respawnScene", "mapZone", "extraRestZone", "respawnMarkerName", "respawnType", "tempRespawnScene",
        "tempRespawnMarker", "tempRespawnType", "nonLethalRespawnScene", "nonLethalRespawnMarker", "nonLethalRespawnType",
        "hazardRespawnLocation", "hazardRespawnFacing", "nextScene", "currentArea", "environmentType", "previousDarkness",
        "dreamReturnScene", "bossReturnEntryGate", "PreMemoryState", "HasStoredMemoryState",
        // Sea of Sorrow: el viaje en submarino o en lancha que está haciendo cada uno (de dónde salió y adónde va)
        "BaySubEnteredFromScene", "BayBoatbugTargetScene", "BayBoatbugTravelDirection"
    };

    private static readonly string[] CocoonFields = {
        "HeroCorpseScene", "HeroDeathScenePos", "HeroDeathSceneSize", "HeroCorpseMarkerGuid", "HeroCorpseType",
        "HeroCorpseMoneyPool"
    };

    private static readonly string[] NeedleFields = {
        "nailRange", "beamDamage", "nailUpgrades", "silkSpecialLevel", "attunement", "attunementLevel"
    };

    private static readonly string[] AbilityFields = {
        "hasSilkSpecial", "hasNeedleThrow", "hasThreadSphere", "hasParry", "hasHarpoonDash", "hasSilkCharge",
        "hasSilkBomb", "hasSilkBossNeedle", "hasNeedolin", "hasNeedolinMemoryPowerup", "hasDash", "hasBrolly",
        "hasWalljump", "hasDoubleJump", "hasChargeSlash", "hasSuperJump"
    };

    private static readonly string[] TutorialFields = {
        "HasSeenDash", "HasSeenWalljump", "HasSeenSuperJump", "HasSeenNeedolin", "HasSeenNeedolinUp",
        "HasSeenNeedolinDown", "HasSeenHarpoon", "HasSeenEvaHeal", "HasSeenSilkHearts", "SeenBindPrompt",
        "SeenToolGetPrompt", "SeenToolWeaponGetPrompt", "SeenToolEquipPrompt", "SeenToolUsePrompt", "HasSeenGeo",
        "HasSeenGeoMid", "HasSeenGeoBig", "HasSeenShellShards", "HasSeenRation", "seenMateriumMsg", "seenJournalMsg",
        "seenJournalQuestUpdateMsg", "seenReelbugMsg", "HasSeenGeoBigSmooth"
    };

    private static readonly string[] CrestAndToolFields = {
        "CurrentCrestID", "PreviousCrestID", "IsCurrentCrestTemp", "ToolEquips", "ExtraToolEquips", "Tools", "ToolLiquids",
        "ToolPouchUpgrades", "ToolKitUpgrades", "LightningToolToggle", "ToolPaneHasNew", "InvNailHasNew",
        "JournalPaneHasNew", "UnlockedExtraBlueSlot", "UnlockedExtraYellowSlot", "completedMemory_reaper",
        "completedMemory_wanderer", "completedMemory_beast", "completedMemory_witch", "completedMemory_toolmaster",
        "completedMemory_shaman",
        // Sea of Sorrow: el blasón del marinero (su recuerdo y su mejora) y la caña con sus cebos
        "completedMemory_seafarer", "upgradedSeafarerCrest", "LinecasterToolState", "hasLavaLure", "HasLocketLure"
    };

    // collectedWardBossKey no va aquí: solo decide si Ward_02 carga la pelea del Conductor (WillLoadWardBoss) y la sala
    // tiene que ser la misma para todos; con él por jugador, el invitado sin él entraba a una sala sin jefe
    private static readonly string[] InventoryFields = {
        "Collectables", "Relics", "MateriumCollected", "EnemyJournalKillData", "hasJournal", "hasQuill", "QuillState",
        "hasGodfinder", "HasSlabKeyA", "HasSlabKeyB", "HasSlabKeyC", "CollectedDustCageKey", "collectedWardKey",
        // Los corazones (CollectedHeartFlower, Coral, Hunter, Clover) no van aquí: son del mundo y los tienen todos
        // (SharedUniqueItems). Con ellos por jugador, el corazón que el anfitrión ya tenía seguía en el suelo del invitado
        "CollectedMementoGrey", "CollectedMementoSprintmaster", "gotPickledRoachEgg",
        "GotGourmandReward", "tookRestroomRosaries", "tookGreymoor17Spool", "pilgrimQuestSpoolCollected",
        "CollectedToolMetal"
    };

    /// <summary>Compras en las tiendas: cada jugador compra lo suyo (las tiendas personales).</summary>
    private static readonly string[] PurchaseFields = {
        "PurchasedBonebottomToolMetal", "PurchasedPilgrimsRestToolPouch", "PurchasedBelltownToolPouch",
        "PurchasedForgeToolKit", "purchasedGrindleToolKit", "PurchasedArchitectToolKit", "PurchasedBonebottomHeartPiece",
        "PurchasedBelltownSpoolSegment", "purchasedGrindleSpoolPiece", "MerchantEnclaveSpoolPiece",
        "PurchasedBonebottomFaithToken", "PurchasedPilgrimsRestMemoryLocket", "PurchasedBelltownShellFragment",
        "PurchasedBelltownMemoryLocket", "purchasedGrindleSimpleKey", "purchasedGrindleMemoryLocket",
        "PurchasedArchitectKey", "MerchantEnclaveWardKey", "MerchantEnclaveSimpleKey", "MerchantEnclaveToolMetal",
        "PurchasedBayMemoryLocket", "PurchasedBaySimpleKey", "PurchasedBayTreasureTracker"
    };

    /// <summary>
    /// Pines y marcadores del mapa. Los mapas comprados (<c>Has*Map</c>) se añaden por reflexión. Las salas visitadas y
    /// dibujadas (<c>scenesVisited</c>, <c>scenesMapped</c>) no están: son del mundo, o del personaje en <see cref="MapLists"/> con el mapa sin compartir.
    /// </summary>
    private static readonly string[] MapFields = {
        "hasPinBench", "hasPinCocoon", "hasPinShop", "hasPinSpa", "hasPinStag", "hasPinTube", "hasPinFleaMarrowlands",
        "hasPinFleaMidlands", "hasPinFleaBlastedlands", "hasPinFleaCitadel", "hasPinFleaPeaklands", "hasPinFleaMucklands",
        "hasMarker", "hasMarker_a", "hasMarker_b", "hasMarker_c", "hasMarker_d", "hasMarker_e", "placedMarkers",
        // Sea of Sorrow: los marcadores puestos en los mapas aparte de las islas
        "PlacedMarkersIsolatedSceneGroups"
    };

    /// <summary>
    /// Minijuegos de cada uno (audit §11): la banca contra el peregrino de los dados (cada uno juega contra él con sus
    /// rosarios y puede vencerlo aunque otro ya lo hiciera) y los récords de los juegos de las pulgas, que deciden el premio
    /// y el título de campeón de cada uno.
    /// </summary>
    private static readonly string[] MinigameFields = {
        "dicePilgrimBank", "dicePilgrimDefeated", "fleaGames_bouncing_highscore", "fleaGames_dodging_highscore",
        "fleaGames_juggling_highscore",
        // Sea of Sorrow: la banca de cada uno en los dados de la taberna
        "TavernDiceGameBank"
    };

    /// <summary>
    /// Escenas de la historia que cada uno vive al cargar: el despertar del acto 3 (<c>IsAct3IntroQueued</c> =
    /// <c>blackThreadWorld</c> y no <c>act3_wokeUp</c>). Si fuera del mundo, quien se une después del despertar del
    /// anfitrión no lo vería nunca; así, al cargar el mundo en el acto 3, el juego le pone su propio despertar. Un
    /// personaje guardado antes de este cambio no lo tiene y lo verá una vez.
    /// </summary>
    private static readonly string[] StoryFields = { "act3_wokeUp" };

    /// <summary>Propiedad del JSON del personaje con su propio mapa (ver <see cref="MapLists"/>).</summary>
    private const string MapProperty = "_map";

    /// <summary>Máximo de salas por lista del mapa aceptadas de otro PC (el juego tiene unas 500).</summary>
    private const int MaxMapScenes = 2000;

    /// <summary>
    /// Listas del mapa: las salas visitadas y las ya dibujadas. Con el mapa compartido (por defecto) son del mundo; si el
    /// anfitrión lo desactiva («Mapa compartido»), de cada jugador. El personaje guarda siempre las suyas para que al dejar de
    /// compartirlo cada uno conserve lo que llevaba.
    /// </summary>
    public static readonly string[] MapLists = { "scenesVisited", "scenesMapped" };

    private static readonly Regex MapOwnedPattern = new(@"^Has\w+Map$", RegexOptions.Compiled);

    /// <summary>
    /// Principios de nombre de los objetos de sala que cada jugador recoge por su cuenta (lo que recoge uno no desaparece
    /// para el otro): los fragmentos de máscara («Heart Piece», «Heart Piece (1)») y de carrete («Silk Spool»), medidos en
    /// los datos de sala del juego. Lo que da cada uno (vida, seda) ya es del personaje.
    /// </summary>
    private static readonly string[] IndividualItemPrefixes = { "Heart Piece", "Silk Spool" };

    /// <summary>Los objetos individuales que recogió el personaje («sala|id»).</summary>
    private const string ItemsProperty = "_items";

    /// <summary>Propiedad del JSON del personaje con sus misiones propias (<see cref="IndividualQuests"/>).</summary>
    private const string QuestsProperty = "_quests";

    /// <summary>
    /// Misiones del grupo que ya estaban terminadas la última vez que se guardó el personaje. Las que el mundo tenga
    /// terminadas y no estén aquí se terminaron sin él: al volver recibe su recompensa (<see cref="MissedQuests"/>).
    /// </summary>
    private const string QuestsDoneProperty = "_questsDone";

    private const int MaxQuestNames = 500;

    private const int MaxIndividualItems = 400;

    /// <summary>Campos que se toman del host para un personaje nuevo: empieza donde reaparece el host.</summary>
    private static readonly string[] FromHostForNew = {
        "respawnScene", "mapZone", "respawnMarkerName", "respawnType", "extraRestZone", "nextScene", "currentArea",
        "environmentType"
    };

    private static readonly Dictionary<string, FieldInfo> Fields = BuildFields();

    /// <summary><c>PlayerData.SetupNewPlayerData(bool addEditorOverrides)</c>, privado: prepara una partida nueva.</summary>
    private static readonly MethodInfo SetupNewPlayerData =
        HarmonyLib.AccessTools.Method(typeof(PlayerData), "SetupNewPlayerData", new[] { typeof(bool) });

    /// <summary>Serializador igual al del guardado del juego (convertidores de Unity), sin nombres de tipo.</summary>
    internal static readonly JsonSerializer Serializer = BuildSerializer();

    private static JsonSerializer BuildSerializer() {
        var serializer = JsonSerializer.Create(UnityConverterInitializer.defaultUnityConvertersSettings);
        serializer.DefaultValueHandling = DefaultValueHandling.Populate;
        serializer.ReferenceLoopHandling = ReferenceLoopHandling.Ignore;
        serializer.NullValueHandling = NullValueHandling.Ignore;
        serializer.MissingMemberHandling = MissingMemberHandling.Ignore;
        serializer.TypeNameHandling = TypeNameHandling.None;
        return serializer;
    }

    private static Dictionary<string, FieldInfo> BuildFields() {
        var fields = new Dictionary<string, FieldInfo>();
        var names = StateFields.Concat(RespawnFields).Concat(CocoonFields).Concat(NeedleFields).Concat(AbilityFields)
            .Concat(TutorialFields).Concat(CrestAndToolFields).Concat(InventoryFields).Concat(PurchaseFields)
            .Concat(MapFields).Concat(MinigameFields).Concat(StoryFields)
            .Concat(typeof(PlayerData).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.FieldType == typeof(bool) && MapOwnedPattern.IsMatch(f.Name)).Select(f => f.Name));
        foreach (var name in names) {
            var field = typeof(PlayerData).GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field == null) {
                Log.Warn($"PlayerData no tiene el campo {name} (se ignora)");
                continue;
            }

            fields[name] = field;
        }

        return fields;
    }

    /// <summary>Si un campo es del personaje (no se comparte).</summary>
    public static bool IsCharacterField(string name) => Fields.ContainsKey(name);

    /// <summary>Si un objeto de sala lo recoge cada jugador por su cuenta (no se comparte).</summary>
    public static bool IsIndividualItem(string id) {
        if (string.IsNullOrEmpty(id)) {
            return false;
        }

        foreach (var prefix in IndividualItemPrefixes) {
            if (id.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Si la lectura rápida de los campos simples (ver <see cref="FastToken"/>) da lo mismo que la del serializador: null
    /// hasta comprobarlo con la primera lectura. La completa costaba 3–5 ms en el hilo del juego en cada guardado del
    /// invitado (cada 30 s), casi todo en sí/no, números y textos.
    /// </summary>
    private static bool? _fastFieldsOk;

    /// <summary>El valor de un campo simple tal cual (sin el serializador); null si no es de esos tipos.</summary>
    private static JToken FastToken(object value) =>
        value is bool or int or float or double or long or string ? new JValue(value) : null;

    /// <summary>Saca del <see cref="PlayerData"/> los campos del personaje (un valor nulo se guarda como nulo explícito).</summary>
    /// <summary>Si todavía no se comprobó la lectura rápida ni se hizo la primera lectura (ver <see cref="WarmExtract"/>).</summary>
    public static bool FastFieldsUnchecked => _fastFieldsOk == null || !_extractWarmed;

    private static bool _extractWarmed;

    /// <summary>
    /// Con la pantalla a negro: la comprobación de la lectura rápida y una primera lectura completa, que se descarta. La
    /// primera de verdad, jugando, tardaba 8 ms (las siguientes, 3).
    /// </summary>
    public static void WarmExtract(PlayerData playerData) {
        if (playerData == null) {
            return;
        }

        CheckFastFields(playerData);
        if (!_extractWarmed) {
            _extractWarmed = true;
            Extract(playerData);
        }
    }

    /// <summary>
    /// Compara la lectura rápida de los campos simples con la completa, con la pantalla a negro (~15 ms): si se dejaba para
    /// el primer guardado del invitado, ese cuadro tardaba 20 ms jugando.
    /// </summary>
    public static void CheckFastFields(PlayerData playerData) {
        if (_fastFieldsOk != null || playerData == null) {
            return;
        }

        string mismatch = null;
        foreach (var pair in Fields) {
            var value = pair.Value.GetValue(playerData);
            if (value == null || FastToken(value) is not { } fast) {
                continue;
            }

            var full = JToken.FromObject(value, Serializer);
            if (!JToken.DeepEquals(fast, full) || fast.ToString(Formatting.None) != full.ToString(Formatting.None)) {
                mismatch = $"{pair.Key} ({value.GetType().Name}: {full.ToString(Formatting.None)} / {fast.ToString(Formatting.None)})";
                break;
            }
        }

        _fastFieldsOk = mismatch == null;
        if (mismatch == null) {
            Log.Info($"Personaje: la lectura rápida de los campos simples da lo mismo que la completa ({Fields.Count} campos)");
        } else {
            Log.Warn($"Personaje: la lectura rápida difiere en {mismatch}; se usa siempre la completa");
        }
    }

    public static JObject Extract(PlayerData playerData) {
        var data = new JObject();
        var check = _fastFieldsOk == null;
        string mismatch = null;
        foreach (var pair in Fields) {
            var value = pair.Value.GetValue(playerData);
            if (value == null) {
                data[pair.Key] = JValue.CreateNull();
                continue;
            }

            if (_fastFieldsOk == true) {
                data[pair.Key] = FastToken(value) ?? JToken.FromObject(value, Serializer);
                continue;
            }

            var full = JToken.FromObject(value, Serializer);
            data[pair.Key] = full;
            if (check && mismatch == null && FastToken(value) is { } fast &&
                (!JToken.DeepEquals(fast, full) || fast.ToString(Formatting.None) != full.ToString(Formatting.None))) {
                mismatch = $"{pair.Key} ({value.GetType().Name}: {full.ToString(Formatting.None)} / {fast.ToString(Formatting.None)})";
            }
        }

        if (check) {
            // La primera vez se lee de las dos maneras y se compara: si algo difiere, siempre la completa
            _fastFieldsOk = mismatch == null;
            if (mismatch == null) {
                Log.Info($"Personaje: la lectura rápida de los campos simples da lo mismo que la completa ({Fields.Count} campos)");
            } else {
                Log.Warn($"Personaje: la lectura rápida difiere en {mismatch}; se usa siempre la completa");
            }
        }

        var map = new JObject();
        foreach (var name in MapLists) {
            map[name] = new JArray(ReadList(playerData, name).Cast<object>().ToArray());
        }

        data[MapProperty] = map;
        data[ItemsProperty] = new JArray(IndividualItemsTaken().Cast<object>().ToArray());
        var quests = IndividualQuests.DataType != null
            ? typeof(PlayerData).GetField(IndividualQuests.Field)?.GetValue(playerData)
            : null;
        var questsJson = quests != null ? JToken.FromObject(quests, Serializer) : null;
        data[QuestsProperty] = questsJson != null ? IndividualQuests.Extract(questsJson) : new JArray();
        // Las que aún esperan su recompensa no se anotan: al volver, el anfitrión las cuenta como perdidas y la recibe
        var done = CompletedGroupQuests(questsJson);
        var waiting = QuestRewardSync.PendingQuestNames();
        if (waiting.Count > 0) {
            var keep = new JArray(done.Where(t => !waiting.Contains((string) t, StringComparer.Ordinal)));
            if (keep.Count != done.Count) {
                Log.Info($"Personaje: {done.Count - keep.Count} misión(es) con la recompensa sin dar no se anotan como terminadas");
            }

            done = keep;
        }

        data[QuestsDoneProperty] = done;
        return data;
    }

    /// <summary>
    /// Saca el personaje de quien guardó una partida completa (su JSON), como <see cref="Extract"/> pero sin la partida
    /// cargada: campos, mapa y objetos individuales salen del propio JSON. Null si no tiene <c>playerData</c>.
    /// </summary>
    public static JObject ExtractFromSave(JObject worldJson) {
        if (worldJson["playerData"] is not JObject playerJson) {
            return null;
        }

        var data = new JObject();
        ApplyFields(data, playerJson, keepNulls: true);
        var map = new JObject();
        foreach (var name in MapLists) {
            map[name] = CleanMapList(playerJson[name]);
        }

        data[MapProperty] = map;
        var taken = new JArray();
        if (worldJson["sceneData"]?["persistentBools"]?["serializedList"] is JArray list) {
            foreach (var token in list) {
                if (token is JObject entry && entry["ID"]?.Type == JTokenType.String && entry["SceneName"]?.Type == JTokenType.String &&
                    IsTrue(entry, "Value") && !IsTrue(entry, "IsSemiPersistent") && IsIndividualItem((string) entry["ID"])) {
                    taken.Add((string) entry["SceneName"] + "|" + (string) entry["ID"]);
                }
            }
        }

        data[ItemsProperty] = CleanItemList(taken);
        data[QuestsProperty] = IndividualQuests.Clean(IndividualQuests.Extract(playerJson[IndividualQuests.Field]));
        data[QuestsDoneProperty] = CompletedGroupQuests(playerJson[IndividualQuests.Field]);
        return data;
    }

    /// <summary>Nombres de las misiones del grupo terminadas en un JSON de misiones (<c>QuestCompletionData</c>).</summary>
    private static JArray CompletedGroupQuests(JToken questData) {
        var names = new JArray();
        if (questData?["savedData"] is not JArray list) {
            return names;
        }

        foreach (var entry in list) {
            if (entry is JObject obj && obj["Name"]?.Type == JTokenType.String && !IndividualQuests.Is((string) obj["Name"]) &&
                obj["Data"]?["IsCompleted"]?.Type == JTokenType.Boolean && (bool) obj["Data"]["IsCompleted"] &&
                names.Count < MaxQuestNames) {
                names.Add((string) obj["Name"]);
            }
        }

        return names;
    }

    private static JArray CleanQuestNames(JToken token) {
        var clean = new JArray();
        if (token is not JArray list) {
            return clean;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in list.Take(MaxQuestNames)) {
            if (entry.Type == JTokenType.String && (string) entry is { Length: > 0 and <= 128 } name && seen.Add(name)) {
                clean.Add(name);
            }
        }

        return clean;
    }

    /// <summary>
    /// Misiones del grupo que el mundo tiene terminadas y el personaje no tenía la última vez que se guardó: se terminaron
    /// mientras no estaba. Vacío para un personaje nuevo o guardado antes de que se llevara la cuenta (no se sabe).
    /// </summary>
    public static List<string> MissedQuests(JObject character, PlayerData world) {
        var missed = new List<string>();
        if (character?[QuestsDoneProperty] is not JArray done || world == null) {
            return missed;
        }

        var had = new HashSet<string>(CleanQuestNames(done).Select(t => (string) t), StringComparer.Ordinal);
        var quests = typeof(PlayerData).GetField(IndividualQuests.Field)?.GetValue(world);
        if (quests == null) {
            return missed;
        }

        foreach (var name in CompletedGroupQuests(JToken.FromObject(quests, Serializer))) {
            if (!had.Contains((string) name)) {
                missed.Add((string) name);
            }
        }

        return missed;
    }

    /// <summary>
    /// Misiones del grupo que el personaje tenía terminadas (con su recompensa ya dada) la última vez que se guardó. Vacío
    /// si no lleva la cuenta.
    /// </summary>
    public static HashSet<string> QuestsDone(JObject character) =>
        new(CleanQuestNames(character?[QuestsDoneProperty]).Select(t => (string) t), StringComparer.Ordinal);

    /// <summary>Segundos jugados de un personaje guardado (0 si no los lleva).</summary>
    public static float PlayTimeOf(JObject character) =>
        character?["playTime"] is JValue { Type: JTokenType.Float or JTokenType.Integer } value ? (float) value : 0f;

    /// <summary>Los objetos individuales recogidos en esta partida («sala|id»), de los datos de sala.</summary>
    private static List<string> IndividualItemsTaken() {
        var taken = new List<string>();
        var scenes = SceneData.instance;
        scenes?.PersistentBools.Mutate(item => {
            if (item.Value && !item.IsSemiPersistent && IsIndividualItem(item.ID) && taken.Count < MaxIndividualItems) {
                taken.Add(item.SceneName + "|" + item.ID);
            }
        });
        return taken;
    }

    /// <summary>Entradas válidas de la lista de objetos individuales recibida (solo de los tipos individuales, sin repetir).</summary>
    private static JArray CleanItemList(JToken token) {
        var clean = new JArray();
        if (token is not JArray list) {
            return clean;
        }

        var seen = new HashSet<string>();
        foreach (var entry in list.Take(MaxIndividualItems)) {
            if (entry.Type != JTokenType.String || (string) entry is not { Length: > 2 and <= 256 } text) {
                continue;
            }

            var bar = text.IndexOf('|');
            if (bar > 0 && bar < text.Length - 1 && IsIndividualItem(text.Substring(bar + 1)) && seen.Add(text)) {
                clean.Add(text);
            }
        }

        return clean;
    }

    private static IEnumerable<string> ReadList(PlayerData playerData, string name) =>
        typeof(PlayerData).GetField(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(playerData) as IEnumerable<string> ??
        Array.Empty<string>();

    /// <summary>Salas válidas de una lista del mapa recibida (texto corto, sin repetir, con límite).</summary>
    private static JArray CleanMapList(JToken token) {
        var clean = new JArray();
        if (token is not JArray list) {
            return clean;
        }

        var seen = new HashSet<string>();
        foreach (var entry in list.Take(MaxMapScenes)) {
            if (entry.Type == JTokenType.String && (string) entry is { Length: > 0 and <= 128 } scene && seen.Add(scene)) {
                clean.Add(scene);
            }
        }

        return clean;
    }

    /// <summary>
    /// Con el mapa compartido, el anfitrión junta en su partida las salas del mapa que el personaje que entra tenía y el
    /// mundo no (las exploró con el mapa de cada uno). La comparación del progreso compartido las envía después a todos.
    /// Devuelve cuántas añadió.
    /// </summary>
    public static int MergeMapInto(PlayerData playerData, JObject character) {
        if (character?[MapProperty] is not JObject map) {
            return 0;
        }

        var added = 0;
        foreach (var name in MapLists) {
            var field = typeof(PlayerData).GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field?.GetValue(playerData) is not HashSet<string> set) {
                continue;
            }

            foreach (var scene in CleanMapList(map[name])) {
                if (set.Add((string) scene)) {
                    added++;
                }
            }
        }

        return added;
    }

    /// <summary>
    /// Personaje nuevo para este mundo: inventario y estado de una partida nueva (sin tocar <c>PlayerData.instance</c>),
    /// con la vida y la seda llenas y empezando donde reaparece el host.
    /// </summary>
    public static JObject CreateNew(PlayerData host) {
        WarmNew();
        var data = (JObject) _freshTemplate.DeepClone();
        // Sin objetos individuales recogidos: cada uno recoge los suyos. Antes se tomaban de los datos de sala en marcha, que
        // son los del anfitrión (o los de la última partida, desde el menú), y el personaje nuevo ya no podía recoger esos
        // fragmentos de máscara y de carrete
        data[ItemsProperty] = new JArray();
        if (host != null) {
            foreach (var name in FromHostForNew) {
                if (Fields.TryGetValue(name, out var field)) {
                    var value = field.GetValue(host);
                    data[name] = value == null ? JValue.CreateNull() : JToken.FromObject(value, Serializer);
                }
            }
        }

        return data;
    }

    /// <summary>
    /// Partida nueva ya leída, para copiarla: armarla costaba unos 14 ms en el hilo del juego, y el anfitrión los pagaba cada
    /// vez que entraba alguien. Solo depende del juego, así que se arma una vez (con la pantalla a negro, al cargar el mundo).
    /// </summary>
    private static JObject _freshTemplate;

    /// <summary>Arma la partida nueva de <see cref="CreateNew"/> si aún no está (mejor llamarlo durante una carga).</summary>
    public static void WarmNew() {
        if (_freshTemplate != null) {
            return;
        }

        // Una instancia aparte: PlayerData.CreateNewSingleton cambiaría el singleton de la partida en marcha
        // Como PlayerData.CreateNewSingleton: leer "{}" deja nulos los campos sin valor por defecto (la lectura del juego
        // rellena lo que falta con el valor por defecto del tipo), así que se vuelve a preparar como partida nueva. Sin esto
        // el invitado nuevo llegaba sin herramientas ni blasones (null) y el juego fallaba al cargar
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var fresh = SaveDataUtility.DeserializeSaveData<PlayerData>("{}");
        if (SetupNewPlayerData == null) {
            Log.Error("No se encontró PlayerData.SetupNewPlayerData: el personaje nuevo puede llegar incompleto");
        }

        SetupNewPlayerData?.Invoke(fresh, new object[] { false });
        fresh.SetupExistingPlayerData();
        var data = Extract(fresh);
        // Vida y seda llenas (el juego pone la seda a 0 al cargar; la llena cuando se descansa en un banco)
        data["health"] = fresh.maxHealthBase;
        data["maxHealth"] = fresh.maxHealthBase;
        data["silk"] = fresh.silkMax;
        _freshTemplate = data;
        Log.Info($"Personaje nuevo preparado: {watch.Elapsed.TotalMilliseconds:0.0} ms");
    }

    /// <summary>
    /// Lo que mide cuánto ha avanzado un personaje y puede igualar «Ponerme al nivel del host» (ver
    /// <see cref="Features.MatchHostLevel"/>): máscaras, seda, aguja, habilidades, blasones y herramientas con sus mejoras,
    /// las memorias de blasón hechas y los avisos de ayuda ya vistos. No incluye lo que es suyo de verdad: rosarios,
    /// fragmentos, inventario, compras, mapas, el capullo ni las escenas que vive cada uno (el despertar del acto 3).
    /// </summary>
    private static readonly string[] HostLevelFields = StateLevelFields().Concat(NeedleFields).Concat(AbilityFields)
        .Concat(TutorialFields).Concat(new[] {
            "CurrentCrestID", "PreviousCrestID", "ToolEquips", "ExtraToolEquips", "Tools", "ToolLiquids",
            "ToolPouchUpgrades", "ToolKitUpgrades", "LightningToolToggle", "UnlockedExtraBlueSlot",
            "UnlockedExtraYellowSlot", "completedMemory_reaper", "completedMemory_wanderer", "completedMemory_beast",
            "completedMemory_witch", "completedMemory_toolmaster", "completedMemory_shaman", "completedMemory_seafarer",
            "upgradedSeafarerCrest", "LinecasterToolState", "hasLavaLure", "HasLocketLure"
        }).ToArray();

    private static IEnumerable<string> StateLevelFields() =>
        new[] { "maxHealth", "maxHealthBase", "heartPieces", "silkMax", "silkRegenMax", "silkSpoolParts", "IsSilkSpoolBroken" };

    /// <summary>
    /// Lo de <see cref="HostLevelFields"/> que no se iguala con la regla general (mayor / «lo tiene cualquiera»): lo
    /// equipado y las preferencias se quedan como las tenga cada uno (también el blasón Maldito: la maldición es de quien la
    /// recibe, ver <see cref="Features.SharedCurse"/>); máscaras y seda van por parejas y las herramientas y blasones por
    /// nombre.
    /// </summary>
    private static readonly HashSet<string> HostLevelSpecial = new() {
        "CurrentCrestID", "PreviousCrestID", "ExtraToolEquips", "ToolLiquids", "LightningToolToggle", "IsSilkSpoolBroken",
        "maxHealth", "maxHealthBase", "heartPieces", "silkMax", "silkRegenMax", "silkSpoolParts", "ToolEquips", "Tools"
    };

    /// <summary>Lo que cambiaría (o cambió) en un personaje al ponerlo al nivel del host.</summary>
    public sealed class HostLevelChange {
        /// <summary>Campos del personaje con su valor nuevo (solo los que cambian).</summary>
        public readonly JObject Fields = new();

        public int Masks;
        public int SilkSpools;
        public int NeedleUpgrades;
        public int Abilities;
        public int Tools;
        public int Crests;

        /// <summary>Otras mejoras: huecos de blasón, bolsas de herramientas, memorias y avisos de ayuda.</summary>
        public int Other;

        public bool Any => Fields.Count > 0;
    }

    /// <summary>Los campos de <see cref="HostLevelFields"/> de un personaje (lo que el host manda a quien lo pide).</summary>
    public static JObject ExtractHostLevel(PlayerData player) {
        var all = Extract(player);
        var data = new JObject();
        foreach (var name in HostLevelFields) {
            if (all[name] != null && all[name].Type != JTokenType.Null) {
                data[name] = all[name];
            }
        }

        return data;
    }

    private static int IntOf(JObject data, string name) =>
        // El valor puede venir de la red (long) o de los datos del propio personaje (int): Convert sirve para los dos
        data[name] is JValue { Type: JTokenType.Integer } value ? (int) Convert.ToInt64(value.Value) : 0;

    /// <summary>Si la pareja (principal, parte) del host es mayor que la del personaje (3 máscaras y media > 3).</summary>
    private static bool Beats(JObject host, JObject mine, string main, string part) =>
        IntOf(host, main) > IntOf(mine, main) || IntOf(host, main) == IntOf(mine, main) && IntOf(host, part) > IntOf(mine, part);

    /// <summary>
    /// Lo que ganaría <paramref name="local"/> con los datos de nivel de un host (de <see cref="ExtractHostLevel"/>): nadie
    /// pierde nada. De cada número se queda el mayor, de cada habilidad o aviso el que tenga cualquiera de los dos, y de las
    /// herramientas y blasones se suman los que el host tiene y el personaje aún no. Lo equipado no se toca.
    /// </summary>
    public static HostLevelChange MergeHostLevel(JObject host, PlayerData local) {
        var change = new HostLevelChange();
        var mine = ExtractHostLevel(local);
        if (Beats(host, mine, "maxHealthBase", "heartPieces")) {
            change.Masks = Math.Max(0, IntOf(host, "maxHealthBase") - IntOf(mine, "maxHealthBase"));
            change.Fields["maxHealthBase"] = IntOf(host, "maxHealthBase");
            change.Fields["heartPieces"] = IntOf(host, "heartPieces");
            change.Fields["maxHealth"] = Math.Max(IntOf(host, "maxHealth"), IntOf(mine, "maxHealth"));
        }

        if (Beats(host, mine, "silkMax", "silkSpoolParts")) {
            change.SilkSpools = Math.Max(0, IntOf(host, "silkMax") - IntOf(mine, "silkMax"));
            change.Fields["silkMax"] = IntOf(host, "silkMax");
            change.Fields["silkSpoolParts"] = IntOf(host, "silkSpoolParts");
            change.Fields["silkRegenMax"] = Math.Max(IntOf(host, "silkRegenMax"), IntOf(mine, "silkRegenMax"));
        }

        foreach (var name in HostLevelFields) {
            if (HostLevelSpecial.Contains(name) || host[name] is not JValue hostValue || mine[name] is not JValue mineValue) {
                continue;
            }

            if (hostValue.Type == JTokenType.Boolean && mineValue.Type == JTokenType.Boolean) {
                if ((bool) hostValue && !(bool) mineValue) {
                    change.Fields[name] = true;
                    if (Array.IndexOf(AbilityFields, name) >= 0) {
                        change.Abilities++;
                    } else if (Array.IndexOf(TutorialFields, name) < 0) {
                        change.Other++;
                    }
                }
            } else if (hostValue.Type is JTokenType.Integer or JTokenType.Float &&
                       mineValue.Type is JTokenType.Integer or JTokenType.Float &&
                       Convert.ToDouble(hostValue.Value) > Convert.ToDouble(mineValue.Value)) {
                change.Fields[name] = hostValue.DeepClone();
                if (name == "nailUpgrades") {
                    change.NeedleUpgrades = Convert.ToInt32(hostValue.Value) - Convert.ToInt32(mineValue.Value);
                } else if (name is "ToolPouchUpgrades" or "ToolKitUpgrades") {
                    change.Other++;
                }
            }
        }

        MergeNamed(host["Tools"], mine["Tools"], change, "Tools", added => change.Tools += added, (hostData, mineData) => {
            // Una herramienta que el host tiene y el personaje no: se copia desbloqueada
            return IsTrue(hostData, "IsUnlocked") && !IsTrue(mineData, "IsUnlocked") ? hostData : null;
        });
        MergeNamed(host["ToolEquips"], mine["ToolEquips"], change, "ToolEquips", added => change.Crests += added,
            MergeCrest, skipName: name => name.IndexOf("Curse", StringComparison.OrdinalIgnoreCase) >= 0, otherCount: slots => change.Other += slots);
        return change;
    }

    private static bool IsTrue(JToken data, string field) => data?[field] is JValue { Type: JTokenType.Boolean } value && (bool) value;

    /// <summary>
    /// Un blasón del host frente al del personaje: si el personaje no lo tiene, el del host sin nada equipado; si lo tiene,
    /// el suyo con los huecos que el host desbloqueó. Null si no hay nada que ganar.
    /// </summary>
    private static JToken MergeCrest(JToken hostData, JToken mineData) {
        if (!IsTrue(hostData, "IsUnlocked")) {
            return null;
        }

        var result = hostData.DeepClone();
        if (result["Slots"] is JArray clearing) {
            foreach (var slot in clearing) {
                slot["EquippedTool"] = null;
            }
        }

        if (!IsTrue(mineData, "IsUnlocked")) {
            result["DisplayNewIndicator"] = true;
            return result;
        }

        var mineSlots = mineData["Slots"] as JArray;
        var hostSlots = hostData["Slots"] as JArray;
        if (mineSlots == null || hostSlots == null) {
            return null;
        }

        var merged = (JObject) mineData.DeepClone();
        var changed = false;
        for (var i = 0; i < Math.Min(mineSlots.Count, hostSlots.Count); i++) {
            if (IsTrue(hostSlots[i], "IsUnlocked") && !IsTrue(mineSlots[i], "IsUnlocked")) {
                merged["Slots"][i]["IsUnlocked"] = true;
                changed = true;
            }
        }

        return changed ? merged : null;
    }

    /// <summary>
    /// Suma a una lista con nombre del personaje (<c>savedData</c>: nombre + datos) lo que el host tiene de más.
    /// <paramref name="pick"/> devuelve los datos nuevos de una entrada, o null si no hay nada que ganar.
    /// </summary>
    private static void MergeNamed(JToken host, JToken mine, HostLevelChange change, string field, Action<int> count,
        Func<JToken, JToken, JToken> pick, Func<string, bool> skipName = null, Action<int> otherCount = null) {
        if (host?["savedData"] is not JArray hostList) {
            return;
        }

        var result = mine?["savedData"] is JArray ? (JObject) mine.DeepClone() : new JObject { ["savedData"] = new JArray() };
        var list = (JArray) result["savedData"];
        var added = 0;
        var other = 0;
        foreach (var entry in hostList) {
            var name = entry?["Name"]?.Value<string>();
            if (string.IsNullOrEmpty(name) || skipName != null && skipName(name) || entry["Data"] == null) {
                continue;
            }

            var existing = list.FirstOrDefault(e => e?["Name"]?.Value<string>() == name);
            var picked = pick(entry["Data"], existing?["Data"]);
            if (picked == null) {
                continue;
            }

            if (existing == null) {
                list.Add(new JObject { ["Name"] = name, ["Data"] = picked });
                added++;
            } else {
                var wasUnlocked = IsTrue(existing["Data"], "IsUnlocked");
                existing["Data"] = picked;
                if (wasUnlocked) {
                    other++;
                } else {
                    added++;
                }
            }
        }

        if (added + other > 0) {
            change.Fields[field] = result;
            count(added);
            otherCount?.Invoke(other);
        }
    }

    /// <summary>
    /// Pone en <paramref name="local"/> los campos de <paramref name="fields"/> (los de <see cref="HostLevelChange.Fields"/>
    /// o los de una copia de seguridad), cada uno leído con su tipo; lo que no se pueda leer se salta. Devuelve cuántos
    /// puso. No guarda la partida ni refresca el HUD: eso lo hace quien llama.
    /// </summary>
    public static int ApplyHostLevel(JObject fields, PlayerData local) {
        var applied = 0;
        foreach (var property in fields.Properties()) {
            if (Array.IndexOf(HostLevelFields, property.Name) < 0 || !Fields.TryGetValue(property.Name, out var field)) {
                continue;
            }

            try {
                field.SetValue(local, property.Value.ToObject(field.FieldType, Serializer));
                applied++;
            } catch (Exception e) when (e is JsonException or ArgumentException or FormatException or InvalidCastException) {
                Log.Warn($"Dato de nivel no válido en {property.Name}: se ignora");
            }
        }

        return applied;
    }

    /// <summary>
    /// Deja solo lo válido de un personaje recibido de otro PC: campos conocidos que se leen con su tipo. Lo demás se
    /// descarta (nombres desconocidos, valores de otro tipo).
    /// </summary>
    public static JObject Sanitize(JObject character) {
        var clean = new JObject();
        ApplyFields(clean, character, keepNulls: true);
        if (character[MapProperty] is JObject map) {
            var cleanMap = new JObject();
            foreach (var name in MapLists) {
                cleanMap[name] = CleanMapList(map[name]);
            }

            clean[MapProperty] = cleanMap;
        }

        if (character[ItemsProperty] != null) {
            clean[ItemsProperty] = CleanItemList(character[ItemsProperty]);
        }

        if (character[QuestsProperty] != null) {
            clean[QuestsProperty] = IndividualQuests.Clean(character[QuestsProperty]);
        }

        if (character[QuestsDoneProperty] != null) {
            clean[QuestsDoneProperty] = CleanQuestNames(character[QuestsDoneProperty]);
        }

        return clean;
    }

    /// <summary>
    /// Pone un personaje en el JSON de una partida completa (<c>playerData</c>): sus campos en lugar de los de quien
    /// guardó la partida. Lo que falte se toma de <paramref name="defaults"/> (un personaje guardado con otra versión del
    /// mod).
    /// </summary>
    /// <param name="sharedMap">
    /// Si el mapa es del mundo. Si no, el personaje lleva el suyo (uno nuevo, vacío; uno guardado antes de este ajuste, sin
    /// mapa propio, se queda con el del mundo).
    /// </param>
    public static void ApplyToWorld(JObject worldJson, JObject character, JObject defaults, bool sharedMap) {
        if (worldJson["playerData"] is not JObject playerJson) {
            return;
        }

        if (defaults != null && character != defaults) {
            ApplyFields(playerJson, defaults, keepNulls: false);
        }

        ApplyFields(playerJson, character, keepNulls: false);
        if (!sharedMap && character[MapProperty] is JObject map) {
            foreach (var name in MapLists) {
                playerJson[name] = CleanMapList(map[name]);
            }
        }

        ApplyIndividualItems(worldJson, character);
        // Las misiones de cada jugador: las suyas, no las de quien guardó el mundo. Un personaje de antes de este cambio las
        // tiene terminadas si ya recibió su habilidad
        if (playerJson[IndividualQuests.Field] is JObject quests) {
            IndividualQuests.Put(quests, character[QuestsProperty] is JArray own
                ? IndividualQuests.WithMissing(IndividualQuests.Clean(own), quests, playerJson)
                : IndividualQuests.FromAbilities(playerJson));
        }
    }

    /// <summary>
    /// Los objetos individuales del mundo que se manda a un jugador son los suyos: se quitan los que recogió quien guardó la
    /// partida y se ponen los de su personaje. Un personaje guardado antes (sin la lista) se queda con los del mundo, como
    /// hasta ahora: así no recoge otra vez lo que ya tenía.
    /// </summary>
    private static void ApplyIndividualItems(JObject worldJson, JObject character) {
        if (character[ItemsProperty] is not JArray items ||
            worldJson["sceneData"]?["persistentBools"]?["serializedList"] is not JArray list) {
            return;
        }

        for (var i = list.Count - 1; i >= 0; i--) {
            if (list[i] is JObject entry && entry["ID"]?.Type == JTokenType.String && IsIndividualItem((string) entry["ID"])) {
                list.RemoveAt(i);
            }
        }

        foreach (var token in CleanItemList(items)) {
            var text = (string) token;
            var bar = text.IndexOf('|');
            list.Add(new JObject {
                ["SceneName"] = text.Substring(0, bar), ["ID"] = text.Substring(bar + 1), ["Value"] = true, ["Mutator"] = 0
            });
        }
    }

    /// <param name="keepNulls">
    /// Con true un nulo se copia como nulo (guardar el personaje); con false se quita del destino, y al leer la partida el
    /// campo queda con su valor de partida nueva (el JSON del juego no lleva nulos).
    /// </param>
    private static void ApplyFields(JObject target, JObject source, bool keepNulls) {
        foreach (var property in source.Properties()) {
            if (!Fields.TryGetValue(property.Name, out var field)) {
                continue;
            }

            try {
                if (property.Value.Type == JTokenType.Null) {
                    if (field.FieldType.IsValueType) {
                        continue;
                    }

                    if (keepNulls) {
                        target[property.Name] = JValue.CreateNull();
                    } else {
                        target.Remove(property.Name);
                    }

                    continue;
                }

                // Se comprueba que el valor se puede leer con el tipo del campo antes de copiarlo
                property.Value.ToObject(field.FieldType, Serializer);
                target[property.Name] = property.Value.DeepClone();
            } catch (Exception e) when (e is JsonException or ArgumentException or FormatException or InvalidCastException) {
                Log.Warn($"Dato de personaje no válido en {property.Name}: se ignora");
            }
        }
    }
}
