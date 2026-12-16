using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.UnityConverters;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// El mundo compartido en directo dentro de un mundo coop (el diseño de HK, con las piezas de Silksong):
/// <list type="bullet">
/// <item>Campos del mundo de <c>PlayerData</c> (sí/no, números y enums, textos): cada 0,2 s se comparan con una copia
/// mediante lectores compilados y lo que cambió se envía. El juego escribe muchos directamente (sin <c>SetBool</c>), así
/// que no basta un gancho: hace falta comparar.</item>
/// <item>Conjuntos y listas de nombres (salas visitadas y dibujadas, bancos y capullos vistos, salas de jefe): se envían
/// las entradas nuevas.</item>
/// <item>Datos con clase propia del mundo (misiones, rumores...): cada segundo se comparan como JSON y, si cambiaron, van
/// enteros por el canal de mensajes grandes.</item>
/// <item>Objetos de las salas (<see cref="SceneData"/>): ver <c>SharedProgress.Scene.cs</c>.</item>
/// </list>
/// Lo del personaje (<see cref="CharacterData.IsCharacterField"/>) queda fuera. Los cambios van al host, que los aplica y
/// los reenvía a los demás: así su mundo guardado tiene lo que hizo cada uno, aunque estuviera solo en otra sala.
/// </summary>
internal sealed partial class SharedProgress {
    /// <summary>Un cambio del mundo (jugador → host → los demás).</summary>
    public const MessageType WorldChange = (MessageType) 83;

    /// <summary>Clase del canal de mensajes grandes para un dato con clase propia (nombre del campo y su JSON).</summary>
    public const byte LargeField = 3;

    private const float DiffInterval = 0.2f;
    private const float JsonInterval = 1f;
    private const int MaxJsonChars = 1024 * 1024;

    private enum Kind : byte {
        Bool = 1,
        Int = 2,
        Text = 3,
        SetAdd = 4,
        SceneBool = 5,
        SceneInt = 6,
        GeoRock = 7,

        /// <summary>Un contador: lo que subió (o bajó) en ese PC, que se suma al de cada uno.</summary>
        IntAdd = 8,

        /// <summary>Una máscara de bits: los bits de ese PC se unen a los de cada uno.</summary>
        IntOr = 9,

        /// <summary>Un decimal de <see cref="SharedFloats"/> (sus bits en <c>Value</c>).</summary>
        Float = 10,

        /// <summary>
        /// Una máscara de 64 bits (los orbes de memoria de Clover_18 y Clover_19): los bits de ese PC se unen a los de cada
        /// uno. La mitad baja va en <c>Value</c> y la alta en <c>High</c>.
        /// </summary>
        LongOr = 11
    }

    private struct Change {
        public Kind Kind;
        public ushort Index;
        public int Value;
        public int High;
        public string Scene;
        public string Id;
        public ushort Origin;
    }

    /// <summary>
    /// Campos que no se comparten aunque no sean del personaje: de la sesión, de la interfaz o del momento de cada uno.
    /// Los que acaban en <c>HasNew</c> (el aviso de algo nuevo en el inventario) tampoco.
    /// </summary>
    private static readonly HashSet<string> Excluded = new() {
        "version", "RevisionBreak", "profileID", "completionPercentage", "isFirstGame", "isInvincible", "infiniteAirJump",
        "invinciTest", "disablePause", "disableInventory", "disableSaveQuit", "isInventoryOpen", "atBench", "StoryEvents",
        "showHealthUI", "showGeoUI", "promptFocus", "travelling", "isInvincibleTool",
        // Lo escribe el juego en cada SetBool/SetInt (sería un cambio continuo) y la fecha del guardado
        "LastSetFieldName", "date",
        // Interfaz y avisos del mapa de cada uno
        "currentInvPane", "mapKeyPref", "HasSeenMapMarkerUpdated", "HasSeenMapUpdated", "mapUpdateQueued", "act3MapUpdated",
        "mapAllRooms",
        // Del momento o del cuerpo de cada Hornet: viajando, el olor de la capa, los gusanos encima
        "IsTeleporting", "cloakOdour_slabFly", "MaggotCharmHits", "WasInPinChallenge",
        // El laberinto depende del camino que hace cada uno por sus puertas
        "CorrectMazeDoorsEntered", "IncorrectMazeDoorsEntered", "MazeEntranceDoor", "MazeEntranceInitialDoor",
        "MazeEntranceInitialScene", "MazeEntranceScene", "PreviousMazeDoor", "PreviousMazeScene", "PreviousMazeTargetDoor",
        // Hacia dónde pasea un personaje: cada PC mueve su copia y lo apunta (rebotaría entre los dos sin cambiar nada)
        "FisherWalkerDirection",
        // Sea of Sorrow: solo en memoria ([NonSerialized]). El último punto de reaparición es un componente de la sala de
        // cada uno, los líquidos de herramientas «prestados» los pone el juego un momento y la puntuación del juego de
        // pesca del bote es la de quien está jugando
        "lastMarker", "ToolLiquidsOverride", "BoatbugGameScore",
        // Si cada uno ya vio la intro que enciende su HUD: en un invitado lo vuelve a poner en true HudGuard (se quedaba sin
        // HUD fuera de las intros) y, compartido, llegaba al anfitrión en mitad de su despertar del acto 3 (StartAct3 lo
        // pone en false hasta que acaba la intro)
        "bindCutscenePlayed"
    };

    /// <summary>
    /// Contadores del mundo: si dos jugadores los suben casi a la vez (cada uno en su PC), con «gana el último» se perdería
    /// una subida. Viajan como lo que cambió y cada PC lo suma al suyo.
    /// </summary>
    private static readonly HashSet<string> Counters = new() {
        "BlueAssistantBloodCount", "GrubFarmerSilkGrubsSold", "HalfwayDrinksPurchased", "bonetownPilgrimHornedCount",
        "bonetownPilgrimRoundCount", "druidMossBerriesSold", "garmondEncounters_act3", "pilbyFriendship",
        "pinGalleriesCompleted", "songChevalierEncounters", "vampireGnatDeaths", "PinGalleryWallet",
        // Sea of Sorrow: los viajes en la lancha (la FSM lo incrementa en cada viaje y el saludo cambia si hay más de uno)
        "BoatbugTrips"
    };

    /// <summary>
    /// Máscaras de bits del mundo: lo comprado al mensajero y los finales vistos (<c>CompletionState</c>: A=1, D=2, C=4,
    /// E=8). Los bits de cada uno se unen.
    /// </summary>
    private static readonly HashSet<string> BitMasks = new() { "BelltownCouriersPurchasedDlgBitmask", "CompletedEndings" };

    /// <summary>
    /// Decimales del mundo que sí se comparten (los demás son temporizadores o del momento de cada uno). Son posiciones
    /// que el juego guarda al acabar algo y usa al volver a la sala: dónde quedó el cadáver de Lace (Song_Tower_01) y hacia
    /// dónde mira, dónde cayó la espada del Guerrero Gris (Coral_39) y hacia dónde viaja la caravana de la araña. Sin
    /// compartirlos, en el PC que no movía al jefe el cadáver o la espada salían en 0 (fuera de la sala). Gana el último.
    /// </summary>
    private static readonly HashSet<string> SharedFloats = new(StringComparer.Ordinal) {
        "laceCorpsePosX", "laceCorpseScaleX", "greyWarriorDeathX", "CaravanSpiderTravelDirection",
        // Sea of Sorrow: dónde quedó el jefe pirata vencido y el atajo de la plataforma del cañón de Bay_Fort_06 (de 0 a 1;
        // con 1 está bajado para todos)
        "bayPirateBossDefeated_posX", "Bay_Fort_06_shortcut_progress"
    };

    private static readonly FieldInfo[] BoolFields;
    private static readonly Func<PlayerData, bool>[] BoolGetters;
    private static readonly Action<PlayerData, bool>[] BoolSetters;
    private static readonly FieldInfo[] IntFields;
    private static readonly Func<PlayerData, int>[] IntGetters;
    private static readonly Action<PlayerData, int>[] IntSetters;
    private static readonly FieldInfo[] TextFields;
    private static readonly FieldInfo[] SetFields;
    private static readonly FieldInfo[] JsonFields;
    private static readonly FieldInfo[] FloatFields;

    /// <summary>
    /// Máscaras de 64 bits del mundo (<c>ulong</c>): los orbes de memoria recogidos en Clover_18 (A–E) y Clover_19. Sin esto
    /// no se compartían: lo que recogía un invitado no llegaba al mundo y se perdía al volver a entrar.
    /// </summary>
    private static readonly FieldInfo[] LongFields;

    /// <summary>Qué listas de <see cref="SetFields"/> son las del mapa (ver <see cref="CharacterData.MapLists"/>).</summary>
    private static readonly bool[] MapSetFlags;

    private static bool IsMapSet(int index) => index < MapSetFlags.Length && MapSetFlags[index];

    /// <summary>Si el mapa se compartía en la última comparación (para notar cuando el anfitrión lo vuelve a compartir).</summary>
    private bool _mapShared = true;

    private GameSession _session;
    private readonly MessageHandler _onChange;
    private bool _active;
    private PlayerData _snapshotOwner;
    private bool[] _bools = Array.Empty<bool>();
    private int[] _ints = Array.Empty<int>();
    private float[] _floats = Array.Empty<float>();
    private ulong[] _longs = Array.Empty<ulong>();
    private string[] _texts = Array.Empty<string>();
    private HashSet<string>[] _sets = Array.Empty<HashSet<string>>();
    private string[] _jsons = Array.Empty<string>();
    private float _nextDiff;
    private float _nextJson;
    private bool _applying;
    private bool _loggedJsonCost;
    private readonly HashSet<string> _firstChangeLogged = new();

    /// <summary>Cambios que llegaron mientras aún se cargaba el mundo (se aplican al entrar).</summary>
    private readonly List<Change> _pending = new();

    private readonly List<(string Field, string Json)> _pendingJson = new();

    private static SharedProgress _hooked;

    static SharedProgress() {
        MessageRoutes.Register(WorldChange, Route.Server, reliable: true);
        var fields = typeof(PlayerData).GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => !f.IsInitOnly && !Excluded.Contains(f.Name) && !f.Name.EndsWith("HasNew", StringComparison.Ordinal) &&
                        !CharacterData.IsCharacterField(f.Name))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToArray();
        BoolFields = fields.Where(f => f.FieldType == typeof(bool)).ToArray();
        IntFields = fields.Where(f => f.FieldType == typeof(int) || f.FieldType.IsEnum && Enum.GetUnderlyingType(f.FieldType) == typeof(int))
            .ToArray();
        TextFields = fields.Where(f => f.FieldType == typeof(string)).ToArray();
        SetFields = fields.Where(f => f.FieldType == typeof(HashSet<string>) || f.FieldType == typeof(List<string>)).ToArray();
        MapSetFlags = SetFields.Select(f => Array.IndexOf(CharacterData.MapLists, f.Name) >= 0).ToArray();
        FloatFields = fields.Where(f => f.FieldType == typeof(float) && SharedFloats.Contains(f.Name)).ToArray();
        LongFields = fields.Where(f => f.FieldType == typeof(ulong)).ToArray();
        JsonFields = fields.Where(f => !f.FieldType.IsPrimitive && !f.FieldType.IsEnum && f.FieldType != typeof(string) &&
                                       !SetFields.Contains(f) && f.FieldType.IsClass).ToArray();
        BoolGetters = BoolFields.Select(Getter<bool>).ToArray();
        BoolSetters = BoolFields.Select(Setter<bool>).ToArray();
        IntGetters = IntFields.Select(Getter<int>).ToArray();
        IntSetters = IntFields.Select(Setter<int>).ToArray();
    }

    public SharedProgress() {
        _onChange = OnChange;
    }

    /// <summary>Lector compilado del campo (los enums se leen como su número).</summary>
    private static Func<PlayerData, T> Getter<T>(FieldInfo field) {
        var target = Expression.Parameter(typeof(PlayerData));
        Expression read = Expression.Field(target, field);
        if (read.Type != typeof(T)) {
            read = Expression.Convert(read, typeof(T));
        }

        return Expression.Lambda<Func<PlayerData, T>>(read, target).Compile();
    }

    private static Action<PlayerData, T> Setter<T>(FieldInfo field) {
        var target = Expression.Parameter(typeof(PlayerData));
        var value = Expression.Parameter(typeof(T));
        Expression assigned = value;
        if (field.FieldType != typeof(T)) {
            assigned = Expression.Convert(value, field.FieldType);
        }

        return Expression.Lambda<Action<PlayerData, T>>(Expression.Assign(Expression.Field(target, field), assigned),
            target, value).Compile();
    }

    /// <summary>Número de campos compartidos (para el registro).</summary>
    public static string Describe() =>
        $"{BoolFields.Length} sí/no, {IntFields.Length} números, {LongFields.Length} máscaras de 64 bits, " +
        $"{FloatFields.Length} decimales, {TextFields.Length} textos, " +
        $"{SetFields.Length} listas y " +
        $"{JsonFields.Length} datos con clase ({string.Join(", ", JsonFields.Select(f => f.Name))})";

    /// <summary>Todos los campos compartidos por tipo, uno por línea (diagnóstico).</summary>
    public static string ListFields() =>
        string.Join("\n", BoolFields.Select(f => "bool " + f.Name)
            .Concat(IntFields.Select(f => "int " + f.Name))
            .Concat(LongFields.Select(f => "ulong " + f.Name))
            .Concat(FloatFields.Select(f => "float " + f.Name))
            .Concat(TextFields.Select(f => "text " + f.Name))
            .Concat(SetFields.Select(f => "set " + f.Name))
            .Concat(JsonFields.Select(f => "json " + f.Name)));

    private static string[] _digestKeys;

    /// <summary>
    /// Entradas del detector de desincronía: el valor de cada campo compartido tal como se comparó por última vez (los
    /// conjuntos, su número de entradas; los datos con clase, una huella de su JSON). Lo que ya cambió aquí y aún no llegó
    /// al otro difiere un momento: el detector solo avisa si sigue distinto en la comparación siguiente.
    /// </summary>
    public void CollectDigest(List<DigestEntry> into) {
        if (!_active || PlayerData.instance != _snapshotOwner || _bools.Length != BoolFields.Length) {
            return;
        }

        _digestKeys ??= BoolFields.Select(f => "wb:" + f.Name)
            .Concat(IntFields.Select(f => "wi:" + f.Name))
            .Concat(LongFields.Select(f => "wl:" + f.Name))
            .Concat(TextFields.Select(f => "wt:" + f.Name))
            .Concat(SetFields.Select(f => "ws:" + f.Name))
            .Concat(JsonFields.Select(f => "wj:" + f.Name))
            .ToArray();
        var k = 0;
        for (var i = 0; i < _bools.Length; i++) {
            into.Add(new DigestEntry(_digestKeys[k++], _bools[i] ? 1 : 0));
        }

        for (var i = 0; i < _ints.Length; i++) {
            into.Add(new DigestEntry(_digestKeys[k++], _ints[i]));
        }

        for (var i = 0; i < LongFields.Length; i++) {
            var value = i < _longs.Length ? _longs[i] : 0UL;
            into.Add(new DigestEntry(_digestKeys[k++], unchecked((int) (value ^ (value >> 32)))));
        }

        for (var i = 0; i < _texts.Length; i++) {
            into.Add(new DigestEntry(_digestKeys[k++], Fnv(_texts[i])));
        }

        for (var i = 0; i < _sets.Length; i++) {
            // El mapa de cada uno no se compara: sin compartir, cada PC tiene el suyo
            into.Add(new DigestEntry(_digestKeys[k++], IsMapSet(i) && !_mapShared ? 0 : _sets[i].Count));
        }

        for (var i = 0; i < _jsons.Length; i++) {
            into.Add(new DigestEntry(_digestKeys[k++], Fnv(_jsons[i])));
        }
    }

    /// <summary>
    /// El detector de desincronía encontró un dato del mundo distinto en un invitado y sigue igual en la comparación
    /// siguiente: el anfitrión le manda su valor. Pasa con datos que el juego cambia al cargar la partida en un PC (antes
    /// de la primera comparación, así que nunca se mandaban): «CrowCourtInSession», «farmer_grubGrown_1» y
    /// «mortKeptWeightedAnklet» salían distintos en cada sesión.
    /// </summary>
    internal static void ResendTo(SessionPlayer target, string digestKey) {
        var progress = _hooked;
        var session = progress?._session;
        var playerData = PlayerData.instance;
        if (session == null || !session.IsHost || !progress._active || target == null || target.IsLocal ||
            playerData == null || string.IsNullOrEmpty(digestKey) || digestKey.Length < 4) {
            return;
        }

        var name = digestKey.Substring(3);
        if (digestKey.StartsWith("wj:", StringComparison.Ordinal)) {
            // Un dato con clase distinto: se le manda entero el del anfitrión (antes no se corregía y la diferencia seguía
            // hasta volver a entrar)
            var info = Array.Find(JsonFields, f => f.Name == name);
            var json = info != null ? ToJson(info.GetValue(playerData)) : null;
            if (json == null) {
                return;
            }

            session.SendLargeTo(target, LargeField, GzipText.Compress(name + "\n" + json));
            Log.Info($"Mundo: {name} distinto en el jugador {target.Id}; se le manda el del anfitrión ({json.Length} caracteres)");
            return;
        }

        Change change;
        switch (digestKey.Substring(0, 3)) {
            case "wb:": {
                var index = Array.FindIndex(BoolFields, f => f.Name == name);
                if (index < 0) {
                    return;
                }

                change = new Change { Kind = Kind.Bool, Index = (ushort) index, Value = BoolGetters[index](playerData) ? 1 : 0 };
                break;
            }
            case "wi:": {
                var index = Array.FindIndex(IntFields, f => f.Name == name);
                if (index < 0) {
                    return;
                }

                change = new Change { Kind = Kind.Int, Index = (ushort) index, Value = IntGetters[index](playerData) };
                break;
            }
            case "wt:": {
                var index = Array.FindIndex(TextFields, f => f.Name == name);
                if (index < 0) {
                    return;
                }

                change = new Change { Kind = Kind.Text, Index = (ushort) index, Id = TextFields[index].GetValue(playerData) as string ?? string.Empty };
                break;
            }
            default:
                return;
        }

        change.Origin = session.LocalId;
        var writer = session.BeginTo(target, WorldChange);
        Write(writer, change);
        session.EndTo();
        Log.Info($"Mundo: {name} distinto en el jugador {target.Id}; se le manda el valor del anfitrión");
    }

    /// <summary>Huella FNV-1a de un texto (la misma en todos los PC, a diferencia de <c>GetHashCode</c>).</summary>
    private static int Fnv(string text) {
        if (text == null) {
            return 0;
        }

        unchecked {
            var hash = (int) 2166136261;
            foreach (var c in text) {
                hash = (hash ^ c) * 16777619;
            }

            return hash;
        }
    }

    /// <summary>El JSON de un dato con clase del mundo, tal como se compara y se envía (diagnóstico).</summary>
    public static string JsonOf(string field) {
        var info = Array.Find(JsonFields, f => f.Name == field);
        return info == null || PlayerData.instance == null ? null : ToJson(info.GetValue(PlayerData.instance));
    }

    public void Attach(GameSession session) {
        _session = session;
        session.On(WorldChange, _onChange);
        session.LargeMessage += OnLarge;
        _active = false;
        _snapshotOwner = null;
        _pending.Clear();
        _pendingJson.Clear();
        _hooked = this;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(WorldChange, null);
            _session.LargeMessage -= OnLarge;
        }

        _session = null;
        _active = false;
        _snapshotOwner = null;
        _pending.Clear();
        _pendingJson.Clear();
        if (_hooked == this) {
            _hooked = null;
        }
    }

    // =====================================================================================================
    // Detección
    // =====================================================================================================

    /// <summary>
    /// Compara ya, sin esperar (antes de que el invitado guarde o salga): lo último también llega. Con
    /// <paramref name="spread"/> (el guardado automático), los datos con clase empiezan una ronda, uno por cuadro: todos de
    /// golpe eran ~3 ms dentro del cuadro del guardado.
    /// </summary>
    public static void FlushNow(bool spread = false) {
        var progress = _hooked;
        var playerData = PlayerData.instance;
        if (progress != null && progress._active && playerData != null && playerData == progress._snapshotOwner) {
            progress.Diff(playerData);
            if (!spread) {
                progress.DiffJson(playerData);
            } else if (progress._jsonCursor < 0 && JsonFields.Length > 0) {
                progress._nextJson = Time.unscaledTime + JsonInterval;
                progress._jsonCursor = 0;
            }
        }
    }

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        _active = IsActive();
        if (!_active) {
            return;
        }

        var playerData = PlayerData.instance;
        if (playerData != _snapshotOwner) {
            // Partida recién cargada: lo pendiente se aplica y lo actual pasa a ser la referencia (no se envía)
            _snapshotOwner = playerData;
            TakeSnapshot(playerData);
            foreach (var change in _pending) {
                Apply(change);
            }

            foreach (var (field, json) in _pendingJson) {
                ApplyJson(field, json);
            }

            _pending.Clear();
            _pendingJson.Clear();
            Log.Info($"Mundo compartido activo: {Describe()}");
            try {
                Loaded?.Invoke();
            } catch (Exception e) {
                Log.Warn($"Mundo: al avisar de que se cargó: {e.GetType().Name}: {e.Message}");
            }

            return;
        }

        var now = Time.unscaledTime;
        if (now >= _nextDiff) {
            _nextDiff = now + DiffInterval;
            Diff(playerData);
        }

        // Los datos con clase, uno por cuadro: pasarlos todos a texto en el mismo cuadro eran ~2,3 ms cada segundo (y picos
        // de 6 ms)
        if (_jsonCursor < 0 && now >= _nextJson && JsonFields.Length > 0) {
            _nextJson = now + JsonInterval;
            _jsonCursor = 0;
        }

        // Si el cuadro ya va cargado, el campo espera al siguiente (como mucho unos cuadros: la ronda no se para)
        if (_jsonCursor >= 0 && FrameCost.SpentMs > FrameCost.DeferrableStartMs && _jsonWaits < MaxJsonWaits) {
            _jsonWaits++;
        } else if (_jsonCursor >= 0) {
            _jsonWaits = 0;
            var start = Stopwatch.GetTimestamp();
            DiffJsonField(playerData, _jsonCursor++);
            if (!_loggedJsonCost) {
                var ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                _jsonRoundMs += ms;
                _jsonWorstMs = Math.Max(_jsonWorstMs, ms);
            }

            if (_jsonCursor >= JsonFields.Length) {
                _jsonCursor = -1;
                if (!_loggedJsonCost) {
                    _loggedJsonCost = true;
                    Log.Info($"Mundo: comparar los datos con clase cuesta {_jsonRoundMs:0.00} ms cada {JsonInterval} s, uno por " +
                             $"cuadro (el más lento, {_jsonWorstMs:0.00} ms)");
                }
            }
        }

        SaveRoom(now);
    }

    private bool IsActive() {
        var session = _session;
        if (session == null || CoopSaves.ActiveWorld == null || HeroController.instance == null ||
            PlayerData.instance == null) {
            return false;
        }

        return session.IsHost ? CoopSaves.IsHostWorld : session.IsActive && !CoopSaves.IsHostWorld;
    }

    private void TakeSnapshot(PlayerData playerData) {
        _bools = new bool[BoolGetters.Length];
        _ints = new int[IntGetters.Length];
        _floats = new float[FloatFields.Length];
        _longs = new ulong[LongFields.Length];
        _texts = new string[TextFields.Length];
        _sets = new HashSet<string>[SetFields.Length];
        _jsons = new string[JsonFields.Length];
        for (var i = 0; i < BoolGetters.Length; i++) {
            _bools[i] = BoolGetters[i](playerData);
        }

        for (var i = 0; i < IntGetters.Length; i++) {
            _ints[i] = IntGetters[i](playerData);
        }

        for (var i = 0; i < FloatFields.Length; i++) {
            _floats[i] = (float) FloatFields[i].GetValue(playerData);
        }

        for (var i = 0; i < LongFields.Length; i++) {
            _longs[i] = (ulong) LongFields[i].GetValue(playerData);
        }

        for (var i = 0; i < TextFields.Length; i++) {
            _texts[i] = TextFields[i].GetValue(playerData) as string;
        }

        for (var i = 0; i < SetFields.Length; i++) {
            _sets[i] = new HashSet<string>(Entries(SetFields[i].GetValue(playerData)), StringComparer.Ordinal);
        }

        for (var i = 0; i < JsonFields.Length; i++) {
            _jsons[i] = ToJson(JsonFields[i].GetValue(playerData));
        }

        _mapShared = Features.HostSettings.SharedMap;
        TakeSceneSnapshot();
    }

    private static IEnumerable<string> Entries(object value) => value as IEnumerable<string> ?? Array.Empty<string>();

    private static int CountOf(object value) => value switch {
        HashSet<string> set => set.Count,
        List<string> list => list.Count,
        _ => 0
    };

    private void Diff(PlayerData playerData) {
        for (var i = 0; i < BoolGetters.Length; i++) {
            var value = BoolGetters[i](playerData);
            if (value != _bools[i]) {
                _bools[i] = value;
                NoteFirst(BoolFields[i].Name, value ? "sí" : "no");
                Send(new Change { Kind = Kind.Bool, Index = (ushort) i, Value = value ? 1 : 0 });
            }
        }

        for (var i = 0; i < IntGetters.Length; i++) {
            var value = IntGetters[i](playerData);
            if (value != _ints[i]) {
                var name = IntFields[i].Name;
                var delta = value - _ints[i];
                _ints[i] = value;
                NoteFirst(name, value.ToString());
                var kind = Counters.Contains(name) ? Kind.IntAdd : BitMasks.Contains(name) ? Kind.IntOr : Kind.Int;
                Send(new Change { Kind = kind, Index = (ushort) i, Value = kind == Kind.IntAdd ? delta : value });
            }
        }

        for (var i = 0; i < LongFields.Length && i < _longs.Length; i++) {
            var value = (ulong) LongFields[i].GetValue(playerData);
            if (value != _longs[i]) {
                _longs[i] = value;
                NoteFirst(LongFields[i].Name, "0x" + value.ToString("X"));
                Send(new Change {
                    Kind = Kind.LongOr, Index = (ushort) i, Value = unchecked((int) value), High = unchecked((int) (value >> 32))
                });
            }
        }

        for (var i = 0; i < FloatFields.Length && i < _floats.Length; i++) {
            var value = (float) FloatFields[i].GetValue(playerData);
            if (!value.Equals(_floats[i])) {
                _floats[i] = value;
                NoteFirst(FloatFields[i].Name, value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                Send(new Change { Kind = Kind.Float, Index = (ushort) i, Value = FloatBits(value) });
            }
        }

        for (var i = 0; i < TextFields.Length; i++) {
            var value = TextFields[i].GetValue(playerData) as string;
            if (!string.Equals(value, _texts[i], StringComparison.Ordinal)) {
                _texts[i] = value;
                NoteFirst(TextFields[i].Name, value ?? "nulo");
                Send(new Change { Kind = Kind.Text, Index = (ushort) i, Id = value ?? string.Empty });
            }
        }

        CheckMapSharing();
        // Las listas solo crecen: si la cuenta es la misma, no hay nada nuevo que mirar
        for (var i = 0; i < SetFields.Length; i++) {
            var value = SetFields[i].GetValue(playerData);
            if (CountOf(value) == _sets[i].Count) {
                continue;
            }

            // El mapa de cada uno no se envía: se apunta como ya visto
            var send = !IsMapSet(i) || _mapShared;
            foreach (var entry in Entries(value)) {
                if (entry != null && _sets[i].Add(entry) && send) {
                    Send(new Change { Kind = Kind.SetAdd, Index = (ushort) i, Id = entry });
                }
            }
        }
    }

    /// <summary>
    /// Si el anfitrión acaba de volver a compartir el mapa, cada PC envía todas sus salas del mapa (se olvida lo ya enviado):
    /// quien las recibe añade las que le faltan y todos acaban con la unión de lo que exploró cada uno por su cuenta.
    /// </summary>
    private void CheckMapSharing() {
        var shared = Features.HostSettings.SharedMap;
        if (shared && !_mapShared) {
            for (var i = 0; i < _sets.Length; i++) {
                if (IsMapSet(i)) {
                    _sets[i].Clear();
                }
            }

            Log.Info("El mapa vuelve a ser compartido: se envían las salas de este jugador para juntar los mapas");
        }

        _mapShared = shared;
    }

    /// <summary>Registra el primer cambio de cada campo (para ver qué se comparte y encontrar los que no deberían).</summary>
    private void NoteFirst(string field, string value) {
        if (_firstChangeLogged.Add(field)) {
            Log.Info($"Mundo: primer cambio de {field} en esta sesión ({value})");
        }
    }

    /// <summary>Todos los datos con clase de golpe (antes de guardar o salir).</summary>
    private void DiffJson(PlayerData playerData) {
        for (var i = 0; i < JsonFields.Length; i++) {
            DiffJsonField(playerData, i);
        }
    }

    /// <summary>Campo de datos con clase por el que va la ronda de comparación (-1: ninguna en curso).</summary>
    private int _jsonCursor = -1;

    private int _jsonWaits;

    /// <summary>Cuadros seguidos que un campo puede esperar a uno menos cargado.</summary>
    private const int MaxJsonWaits = 30;

    private double _jsonRoundMs;
    private double _jsonWorstMs;

    private void DiffJsonField(PlayerData playerData, int i) {
        var json = ToJson(JsonFields[i].GetValue(playerData));
        if (json == null || json == _jsons[i]) {
            return;
        }

        _jsons[i] = json;
        NoteFirst(JsonFields[i].Name, $"{json.Length} caracteres");
        SendJson(JsonFields[i].Name, json, null);
    }

    private static string ToJson(object value) {
        if (value == null) {
            return null;
        }

        try {
            var token = JToken.FromObject(value, CharacterData.Serializer);
            if (IndividualQuests.DataType != null && value.GetType() == IndividualQuests.DataType) {
                // Las misiones de cada jugador no se comparan ni se envían
                IndividualQuests.Strip(token);
            }

            return token.ToString(Formatting.None);
        } catch (Exception e) {
            Log.Warn($"Mundo: no se pudo convertir a JSON un {value.GetType().Name} ({e.GetType().Name})");
            return null;
        }
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    /// <summary>Un cambio local: al host (o, si somos el host, a todos).</summary>
    private void Send(in Change change) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var local = change;
        local.Origin = _session.LocalId;
        if (_session.IsHost) {
            Broadcast(local, null);
            return;
        }

        var writer = _session.Begin(WorldChange);
        Write(writer, local);
        _session.End();
    }

    /// <summary>El host envía un cambio a todos los jugadores remotos menos al que lo originó.</summary>
    private void Broadcast(in Change change, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, WorldChange);
            Write(writer, change);
            _session.EndTo();
        }
    }

    private static void Write(PacketWriter writer, in Change change) {
        writer.WriteUShort(change.Origin);
        writer.WriteByte((byte) change.Kind);
        switch (change.Kind) {
            case Kind.Bool:
            case Kind.Int:
            case Kind.IntAdd:
            case Kind.IntOr:
            case Kind.Float:
                writer.WriteUShort(change.Index);
                writer.WriteInt(change.Value);
                break;
            case Kind.LongOr:
                writer.WriteUShort(change.Index);
                writer.WriteInt(change.Value);
                writer.WriteInt(change.High);
                break;
            case Kind.Text:
            case Kind.SetAdd:
                writer.WriteUShort(change.Index);
                writer.WriteString(change.Id ?? string.Empty);
                break;
            default:
                writer.WriteString(change.Scene ?? string.Empty);
                writer.WriteString(change.Id ?? string.Empty);
                writer.WriteInt(change.Value);
                break;
        }
    }

    private static bool TryRead(PacketReader reader, out Change change) {
        var origin = reader.ReadUShort();
        change = new Change { Origin = origin, Kind = (Kind) reader.ReadByte() };
        switch (change.Kind) {
            case Kind.Bool:
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                return change.Index < BoolFields.Length;
            case Kind.Int:
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                return change.Index < IntFields.Length;
            case Kind.IntAdd:
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                return change.Index < IntFields.Length && Counters.Contains(IntFields[change.Index].Name);
            case Kind.IntOr:
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                return change.Index < IntFields.Length && BitMasks.Contains(IntFields[change.Index].Name);
            case Kind.LongOr:
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                change.High = reader.ReadInt();
                return change.Index < LongFields.Length;
            case Kind.Float: {
                change.Index = reader.ReadUShort();
                change.Value = reader.ReadInt();
                var value = FromBits(change.Value);
                return change.Index < FloatFields.Length && !float.IsNaN(value) && !float.IsInfinity(value) &&
                       Math.Abs(value) < 100000f;
            }
            case Kind.Text:
                change.Index = reader.ReadUShort();
                change.Id = reader.ReadString(256);
                return change.Index < TextFields.Length;
            case Kind.SetAdd:
                change.Index = reader.ReadUShort();
                change.Id = reader.ReadString(256);
                return change.Index < SetFields.Length && change.Id.Length > 0;
            case Kind.SceneBool:
            case Kind.SceneInt:
            case Kind.GeoRock:
                change.Scene = reader.ReadString(128);
                change.Id = reader.ReadString(256);
                change.Value = reader.ReadInt();
                return change.Scene.Length > 0 && change.Id.Length > 0;
            default:
                return false;
        }
    }

    private void OnChange(SessionPlayer from, PacketReader reader) {
        if (!TryRead(reader, out var change)) {
            Log.Warn($"Cambio del mundo no válido del jugador {from?.Id}");
            return;
        }

        if (_session.IsHost) {
            // Solo si el host está en su mundo; luego se reenvía a los demás. Quién lo cambió lo pone el host
            if (!CoopSaves.IsHostWorld || CoopSaves.ActiveWorld == null) {
                return;
            }

            change.Origin = from.Id;
            if (change.Kind == Kind.SetAdd && IsMapSet(change.Index) && !Features.HostSettings.SharedMap) {
                // Llegó justo al dejar de compartir el mapa: ni se reenvía ni se aplica
                return;
            }

            Broadcast(change, from);
        }

        if (_active && PlayerData.instance == _snapshotOwner) {
            Apply(change);
        } else if (_pending.Count < 20000) {
            _pending.Add(change);
        }
    }

    /// <summary>
    /// Un dato del mundo cambió con lo llegado de otro PC: su nombre, el valor de antes (un sí/no como 0 o 1), si es un
    /// sí/no y quién lo cambió. Lo usa <see cref="RoomRecheck"/> para que la sala actual lo vea sin volver a cargarla.
    /// </summary>
    public event Action<string, int, bool, ushort> RemoteChanged;

    /// <summary>La partida del mundo se cargó y ya tiene lo llegado mientras cargaba (una vez por partida cargada).</summary>
    public event Action Loaded;

    /// <summary>Un sí/no de una sala (escena, id) se activó con lo llegado de otro PC (palanca, pared, puerta...).</summary>
    public event Action<string, string> RemoteSceneChanged;

    /// <summary>Un entero de una sala (escena, id, valor) cambió con lo llegado de otro PC (máquinas, puertas por fases...).</summary>
    public event Action<string, string, int> RemoteSceneIntChanged;

    /// <summary>Aplica un cambio recibido y lo apunta como ya conocido (para no reenviarlo).</summary>
    private void Apply(in Change change) {
        var playerData = PlayerData.instance;
        string field = null;
        var before = 0;
        var isBool = false;
        _applying = true;
        try {
            switch (change.Kind) {
                case Kind.Bool:
                    field = BoolFields[change.Index].Name;
                    before = _bools[change.Index] ? 1 : 0;
                    isBool = true;
                    BoolSetters[change.Index](playerData, change.Value != 0);
                    _bools[change.Index] = change.Value != 0;
                    break;
                case Kind.Int:
                    field = IntFields[change.Index].Name;
                    before = _ints[change.Index];
                    IntSetters[change.Index](playerData, change.Value);
                    _ints[change.Index] = change.Value;
                    break;
                case Kind.IntAdd: {
                    // A lo que hay en este PC (con lo que haya subido aquí y aún no se envió) se le suma lo del otro
                    field = IntFields[change.Index].Name;
                    before = _ints[change.Index];
                    var current = IntGetters[change.Index](playerData);
                    IntSetters[change.Index](playerData, Math.Max(0, current + change.Value));
                    _ints[change.Index] = Math.Max(0, before + change.Value);
                    break;
                }
                case Kind.IntOr:
                    field = IntFields[change.Index].Name;
                    before = _ints[change.Index];
                    IntSetters[change.Index](playerData, IntGetters[change.Index](playerData) | change.Value);
                    _ints[change.Index] = before | change.Value;
                    break;
                case Kind.LongOr: {
                    field = LongFields[change.Index].Name;
                    var bits = (ulong) (uint) change.Value | (ulong) (uint) change.High << 32;
                    var current = (ulong) LongFields[change.Index].GetValue(playerData);
                    LongFields[change.Index].SetValue(playerData, current | bits);
                    if (change.Index < _longs.Length) {
                        _longs[change.Index] |= bits;
                    }

                    break;
                }
                case Kind.Float:
                    field = FloatFields[change.Index].Name;
                    FloatFields[change.Index].SetValue(playerData, FromBits(change.Value));
                    if (change.Index < _floats.Length) {
                        _floats[change.Index] = FromBits(change.Value);
                    }

                    break;
                case Kind.Text:
                    field = TextFields[change.Index].Name;
                    TextFields[change.Index].SetValue(playerData, change.Id);
                    _texts[change.Index] = change.Id;
                    break;
                case Kind.SetAdd:
                    if (IsMapSet(change.Index) && !Features.HostSettings.SharedMap) {
                        // Mapa de cada uno: lo que explora el otro no sale en el de este jugador
                        break;
                    }

                    field = SetFields[change.Index].Name;
                    AddEntry(SetFields[change.Index].GetValue(playerData), change.Id);
                    _sets[change.Index].Add(change.Id);
                    break;
                default:
                    ApplyScene(change);
                    break;
            }
        } finally {
            _applying = false;
        }

        try {
            if (field != null) {
                RemoteChanged?.Invoke(field, before, isBool, change.Origin);
            } else if (change.Kind == Kind.SceneBool) {
                RemoteSceneChanged?.Invoke(change.Scene, change.Id);
            } else if (change.Kind == Kind.SceneInt) {
                RemoteSceneIntChanged?.Invoke(change.Scene, change.Id, change.Value);
            }
        } catch (Exception e) {
            Log.Warn($"Mundo: al avisar del cambio recibido: {e.GetType().Name}: {e.Message}");
        }
    }

    private static int FloatBits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);

    private static float FromBits(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

    private static void AddEntry(object collection, string entry) {
        switch (collection) {
            case HashSet<string> set:
                set.Add(entry);
                break;
            case List<string> list when !list.Contains(entry):
                list.Add(entry);
                break;
        }
    }

    // =====================================================================================================
    // Datos con clase (canal de mensajes grandes)
    // =====================================================================================================

    private void SendJson(string field, string json, SessionPlayer except) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var data = GzipText.Compress(field + "\n" + json);
        if (!_session.IsHost) {
            _session.SendLargeToHost(LargeField, data);
            return;
        }

        foreach (var player in _session.Players) {
            if (!player.IsLocal && player != except) {
                _session.SendLargeTo(player, LargeField, data);
            }
        }
    }

    private void OnLarge(SessionPlayer from, byte kind, byte[] data) {
        if (kind != LargeField || _session == null) {
            return;
        }

        // En el invitado lo grande llega sin remitente: es del anfitrión. Antes se descartaba, y los datos con clase que
        // cambiaba el anfitrión (misiones, rumores...) solo llegaban al invitado al entrar
        if (from == null && (_session.IsHost || !_session.TryGetPlayer(GameSession.HostPlayerId, out from) || from == null)) {
            return;
        }

        string text;
        try {
            text = GzipText.Decompress(data, MaxJsonChars);
        } catch (Exception e) {
            Log.Warn($"Dato del mundo con clase no válido del jugador {from.Id} ({e.GetType().Name})");
            return;
        }

        var split = text?.IndexOf('\n') ?? -1;
        if (split <= 0) {
            return;
        }

        var field = text.Substring(0, split);
        var json = text.Substring(split + 1);
        if (Array.FindIndex(JsonFields, f => f.Name == field) < 0) {
            Log.Warn($"Dato del mundo con clase desconocido ({field}) del jugador {from.Id}");
            return;
        }

        if (_session.IsHost) {
            if (!CoopSaves.IsHostWorld || CoopSaves.ActiveWorld == null) {
                return;
            }

            SendJson(field, json, from);
        }

        if (_active && PlayerData.instance == _snapshotOwner) {
            ApplyJson(field, json);
            try {
                RemoteChanged?.Invoke(field, 0, false, from.Id);
            } catch (Exception e) {
                Log.Warn($"Mundo: al avisar del cambio recibido de {field}: {e.GetType().Name}: {e.Message}");
            }
        } else {
            _pendingJson.RemoveAll(p => p.Field == field);
            _pendingJson.Add((field, json));
        }
    }

    /// <summary>
    /// Pone un dato con clase recibido: se rellena el objeto que ya tiene el juego (otras partes pueden guardar una
    /// referencia a él), con las listas y diccionarios reemplazados, no sumados.
    /// </summary>
    private void ApplyJson(string fieldName, string json) {
        var index = Array.FindIndex(JsonFields, f => f.Name == fieldName);
        var playerData = PlayerData.instance;
        if (index < 0 || playerData == null) {
            return;
        }

        var field = JsonFields[index];
        try {
            var token = JToken.Parse(json);
            var current = field.GetValue(playerData);
            var knewMore = false;
            if (fieldName == IndividualQuests.Field) {
                var mine = current != null ? JToken.FromObject(current, CharacterData.Serializer) : null;
                if (mine != null) {
                    // Las del grupo se juntan misión a misión con las de este PC en lugar de reemplazarlas: si dos jugadores
                    // las cambiaban a la vez, el último borraba lo del otro (ver QuestJson.Merge)
                    var group = mine.DeepClone();
                    IndividualQuests.Strip(group);
                    knewMore = QuestJson.Merge(token, group);
                }

                // Las de cada jugador vienen quitadas: se conservan las de este PC
                IndividualQuests.Put(token, mine != null ? IndividualQuests.Extract(mine) : new JArray());
            }

            if (current != null && token is JObject) {
                using var reader = token.CreateReader();
                PopulateSerializer.Populate(reader, current);
            } else {
                field.SetValue(playerData, token.ToObject(field.FieldType, CharacterData.Serializer));
            }

            _jsons[index] = ToJson(field.GetValue(playerData));
            Log.Info($"Mundo: {fieldName} recibido ({json.Length} caracteres)");
            if (knewMore && _jsons[index] != null) {
                // Este PC tenía algo que la copia recibida no: se manda lo juntado para que el otro (y los demás) también
                // lo tengan. Sin esto se quedaba apuntado como ya conocido y el otro seguía con su copia sin ello (y el
                // anfitrión, al corregir una desincronía, le volvía a mandar lo suyo sin juntar)
                Log.Info($"Mundo: {fieldName} recibido sin cambios que tenía este PC; se juntan y se manda el resultado");
                SendJson(fieldName, _jsons[index], null);
            }
        } catch (Exception e) {
            Log.Warn($"Mundo: no se pudo poner {fieldName} recibido ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>
    /// Borra las misiones de cada jugador que este personaje tiene terminadas sin su habilidad (las entregó un compañero
    /// con una versión anterior, cuando eran del grupo): así su NPC se la vuelve a ofrecer. Devuelve cuántas.
    /// </summary>
    public static int DropQuestsWithoutAbility() {
        var playerData = PlayerData.instance;
        var quests = playerData?.QuestCompletionData;
        if (quests == null) {
            return 0;
        }

        var dropped = new List<string>();
        try {
            foreach (var pair in IndividualQuests.Abilities) {
                var ability = typeof(PlayerData).GetField(pair.Value, BindingFlags.Public | BindingFlags.Instance);
                if (ability == null || ability.GetValue(playerData) is not false || !quests.GetData(pair.Key).IsCompleted) {
                    continue;
                }

                // Vuelve a «aceptada»: se aceptó en el grupo, sale en el diario y su NPC espera la entrega de este jugador
                quests.SetData(pair.Key, QuestCompletionData.Accepted);
                dropped.Add(pair.Key);
            }
        } catch (Exception e) {
            Log.Warn($"Misiones de cada jugador: no se pudieron revisar ({e.GetType().Name}: {e.Message})");
        }

        if (dropped.Count > 0) {
            Log.Info($"Misiones de cada jugador terminadas por un compañero sin darte su habilidad: {string.Join(", ", dropped)}; " +
                     "vuelven a estar aceptadas aquí para que las entregues tú");
        }

        return dropped.Count;
    }

    private static readonly JsonSerializer PopulateSerializer = BuildPopulateSerializer();

    private static JsonSerializer BuildPopulateSerializer() {
        var serializer = JsonSerializer.Create(UnityConverterInitializer.defaultUnityConvertersSettings);
        serializer.ObjectCreationHandling = ObjectCreationHandling.Replace;
        serializer.MissingMemberHandling = MissingMemberHandling.Ignore;
        serializer.TypeNameHandling = TypeNameHandling.None;
        return serializer;
    }
}
