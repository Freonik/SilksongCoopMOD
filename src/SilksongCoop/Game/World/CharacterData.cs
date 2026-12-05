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
        "dreamReturnScene", "bossReturnEntryGate", "PreMemoryState", "HasStoredMemoryState"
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
        "seenJournalQuestUpdateMsg"
    };

    private static readonly string[] CrestAndToolFields = {
        "CurrentCrestID", "PreviousCrestID", "IsCurrentCrestTemp", "ToolEquips", "ExtraToolEquips", "Tools", "ToolLiquids",
        "ToolPouchUpgrades", "ToolKitUpgrades", "LightningToolToggle", "ToolPaneHasNew", "InvNailHasNew",
        "JournalPaneHasNew", "UnlockedExtraBlueSlot", "UnlockedExtraYellowSlot", "completedMemory_reaper",
        "completedMemory_wanderer", "completedMemory_beast", "completedMemory_witch", "completedMemory_toolmaster",
        "completedMemory_shaman"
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
        "PurchasedArchitectKey", "MerchantEnclaveWardKey", "MerchantEnclaveSimpleKey", "MerchantEnclaveToolMetal"
    };

    /// <summary>
    /// Pines y marcadores del mapa. Los mapas comprados (<c>Has*Map</c>) se añaden por reflexión. Las salas visitadas y
    /// dibujadas (<c>scenesVisited</c>, <c>scenesMapped</c>) no están: son del mundo, o del personaje en <see cref="MapLists"/> con el mapa sin compartir.
    /// </summary>
    private static readonly string[] MapFields = {
        "hasPinBench", "hasPinCocoon", "hasPinShop", "hasPinSpa", "hasPinStag", "hasPinTube", "hasPinFleaMarrowlands",
        "hasPinFleaMidlands", "hasPinFleaBlastedlands", "hasPinFleaCitadel", "hasPinFleaPeaklands", "hasPinFleaMucklands",
        "hasMarker", "hasMarker_a", "hasMarker_b", "hasMarker_c", "hasMarker_d", "hasMarker_e", "placedMarkers"
    };

    /// <summary>
    /// Minijuegos de cada uno (audit §11): la banca contra el peregrino de los dados (cada uno juega contra él con sus
    /// rosarios y puede vencerlo aunque otro ya lo hiciera) y los récords de los juegos de las pulgas, que deciden el premio
    /// y el título de campeón de cada uno.
    /// </summary>
    private static readonly string[] MinigameFields = {
        "dicePilgrimBank", "dicePilgrimDefeated", "fleaGames_bouncing_highscore", "fleaGames_dodging_highscore",
        "fleaGames_juggling_highscore"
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
    /// para el otro). Vacía por ahora: falta medir en el juego qué identificadores usan los objetos de Silksong. Hasta
    /// entonces todos los objetos de sala son del mundo.
    /// </summary>
    private static readonly string[] IndividualItemPrefixes = Array.Empty<string>();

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

    /// <summary>Saca del <see cref="PlayerData"/> los campos del personaje (un valor nulo se guarda como nulo explícito).</summary>
    public static JObject Extract(PlayerData playerData) {
        var data = new JObject();
        foreach (var pair in Fields) {
            var value = pair.Value.GetValue(playerData);
            data[pair.Key] = value == null ? JValue.CreateNull() : JToken.FromObject(value, Serializer);
        }

        var map = new JObject();
        foreach (var name in MapLists) {
            map[name] = new JArray(ReadList(playerData, name).Cast<object>().ToArray());
        }

        data[MapProperty] = map;
        return data;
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
        // Una instancia aparte: PlayerData.CreateNewSingleton cambiaría el singleton de la partida en marcha
        // Como PlayerData.CreateNewSingleton: leer "{}" deja nulos los campos sin valor por defecto (la lectura del juego
        // rellena lo que falta con el valor por defecto del tipo), así que se vuelve a preparar como partida nueva. Sin esto
        // el invitado nuevo llegaba sin herramientas ni blasones (null) y el juego fallaba al cargar
        var fresh = SaveDataUtility.DeserializeSaveData<PlayerData>("{}");
        if (SetupNewPlayerData == null) {
            Log.Error("No se encontró PlayerData.SetupNewPlayerData: el personaje nuevo puede llegar incompleto");
        }

        SetupNewPlayerData?.Invoke(fresh, new object[] { false });
        fresh.SetupExistingPlayerData();
        var data = Extract(fresh);
        if (host != null) {
            var hostData = Extract(host);
            foreach (var name in FromHostForNew) {
                if (hostData[name] != null) {
                    data[name] = hostData[name];
                }
            }
        }

        // Vida y seda llenas (el juego pone la seda a 0 al cargar; la llena cuando se descansa en un banco)
        data["health"] = fresh.maxHealthBase;
        data["maxHealth"] = fresh.maxHealthBase;
        data["silk"] = fresh.silkMax;
        return data;
    }

    /// <summary>
    /// Lo que copia del host un personaje nuevo «al nivel del host»: lo que mide cuánto ha avanzado (máscaras, seda,
    /// aguja, habilidades, blasones y herramientas con sus mejoras, las memorias de blasón hechas) y los avisos de ayuda
    /// ya vistos. No copia lo que es suyo de verdad: rosarios, fragmentos, inventario, compras, mapas, el capullo ni las
    /// escenas que vive cada uno (el despertar del acto 3).
    /// </summary>
    private static readonly string[] HostLevelFields = StateLevelFields().Concat(NeedleFields).Concat(AbilityFields)
        .Concat(TutorialFields).Concat(new[] {
            "CurrentCrestID", "PreviousCrestID", "ToolEquips", "ExtraToolEquips", "Tools", "ToolLiquids",
            "ToolPouchUpgrades", "ToolKitUpgrades", "LightningToolToggle", "UnlockedExtraBlueSlot",
            "UnlockedExtraYellowSlot", "completedMemory_reaper", "completedMemory_wanderer", "completedMemory_beast",
            "completedMemory_witch", "completedMemory_toolmaster", "completedMemory_shaman"
        }).ToArray();

    private static IEnumerable<string> StateLevelFields() =>
        new[] { "maxHealth", "maxHealthBase", "heartPieces", "silkMax", "silkRegenMax", "silkSpoolParts", "IsSilkSpoolBroken" };

    /// <summary>
    /// Personaje nuevo al nivel del host (lo elige el invitado al unirse): como <see cref="CreateNew"/>, con lo que mide
    /// el avance copiado del host. Si el host lleva el blasón maldito, el nuevo empieza con el de partida: la maldición es
    /// de quien la recibe (ver <see cref="Features.SharedCurse"/>).
    /// </summary>
    public static JObject CreateAtHostLevel(PlayerData host) {
        var data = CreateNew(host);
        if (host == null) {
            return data;
        }

        var hostData = Extract(host);
        foreach (var name in HostLevelFields) {
            if (hostData[name] != null && hostData[name].Type != JTokenType.Null) {
                data[name] = hostData[name].DeepClone();
            }
        }

        if (host.IsAnyCursed) {
            var fresh = CreateNew(null);
            data["CurrentCrestID"] = fresh["CurrentCrestID"];
            data["PreviousCrestID"] = fresh["PreviousCrestID"];
        }

        // Vida y seda llenas con las del host
        data["health"] = host.maxHealthBase;
        data["maxHealth"] = host.maxHealthBase;
        data["silk"] = host.silkMax;
        return data;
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
