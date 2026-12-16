using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SilksongCoop.Game.Enemies;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo que muere lejos se cobra al llegar (decidido el 01/11, como en NieR). El botín de un enemigo lo crea cada PC que
/// corre su muerte, así que quien estaba en otra sala se quedaba sin nada. Ahora el PC que lo mueve (el único que corre la
/// muerte de verdad) avisa al anfitrión de lo que soltó y dónde: rosarios por tamaño, fragmentos y objetos. El anfitrión se
/// lo apunta a cada jugador conectado que estaba en otra sala, lo guarda con el mundo (<c>far-loot.json</c>) y, cuando ese
/// jugador entra en la sala, se lo manda. En su PC el botín cae donde murió el enemigo, como si se hubiera quedado allí; los
/// objetos (materiales, piezas de misión) se le dan directamente si aún puede tener más. Al aplicarlo avisa al anfitrión,
/// que lo borra; si sale de la sala antes de recibirlo, se le vuelve a mandar al volver.
/// <list type="bullet">
/// <item>Solo cuenta la tirada base del enemigo: los extras de las herramientas de quien mató (los que parpadean) son
/// suyos.</item>
/// <item>Quien estaba en la sala ya tiene su botín por la muerte normal (el mismo reparto por sala que el aviso de muerte
/// del enemigo).</item>
/// </list>
/// </summary>
internal sealed class FarLootSync {
    /// <summary>Un enemigo murió aquí y soltó botín (jugador → anfitrión).</summary>
    public const MessageType Report = (MessageType) 118;

    /// <summary>Botín pendiente de una sala para quien acaba de entrar (anfitrión → jugador).</summary>
    public const MessageType Collect = (MessageType) 119;

    /// <summary>Botín aplicado: el anfitrión lo borra (jugador → anfitrión).</summary>
    public const MessageType Collected = (MessageType) 120;

    private const string StoreName = "far-loot";
    private const string HostKey = "@host";
    private const int MaxSceneBytes = 96;
    private const int MaxItemBytes = 64;
    private const int MaxItems = 4;
    private const int MaxCount = 120;
    private const int MaxPerPlayer = 300;
    private const int MaxPerCollect = 40;
    private const float SaveDelay = 10f;
    private const float ArrivalDelay = 0.8f;
    private const float IncomingSeconds = 15f;

    private sealed class Drop {
        public uint Id;
        public float Received;
        public string Scene = string.Empty;
        public float X;
        public float Y;
        public float SpeedMin = 15f;
        public float SpeedMax = 30f;
        public float AngleMin = 80f;
        public float AngleMax = 100f;
        public readonly int[] Geo = new int[5];
        public readonly List<KeyValuePair<string, int>> Items = new();

        public bool Empty => Geo.All(count => count <= 0) && Items.Count == 0;
    }

    private static FarLootSync _active;
    private static FieldInfo _effectOrigin;

    private GameSession _session;
    private WorldSync _world;

    // En el PC que mata: lo que va soltando cada enemigo en este frame (se manda en el siguiente Update)
    private readonly Dictionary<HealthManager, Drop> _outgoing = new();

    // En el anfitrión: lo pendiente de cada personaje, lo ya mandado y la sala que tenía cada jugador
    private readonly Dictionary<string, List<Drop>> _pending = new();
    private readonly HashSet<uint> _inFlight = new();
    private readonly Dictionary<ushort, string> _lastScene = new();
    private string _storeWorld;
    private uint _nextId = 1;
    private float _saveAt = -1f;

    // En quien recibe: lo que espera a que su Hornet esté en esa sala
    private readonly List<Drop> _incoming = new();
    private string _arrivedScene = string.Empty;
    private float _arrivedAt;

    private int _reported;
    private int _applied;

    static FarLootSync() {
        MessageRoutes.Register(Report, Route.Server, reliable: true);
        MessageRoutes.Register(Collect, Route.Server, reliable: true);
        MessageRoutes.Register(Collected, Route.Server, reliable: true);
    }

    public static void Install(Harmony harmony) {
        _effectOrigin = AccessTools.Field(typeof(HealthManager), "effectOrigin");
        var currency = AccessTools.Method(typeof(HealthManager), "SpawnCurrency");
        var item = AccessTools.Method(typeof(HealthManager), "SpawnItemDrop");
        if (currency == null) {
            Log.Warn("Botín lejano: no se encontró HealthManager.SpawnCurrency; quien está en otra sala no cobra el botín");
            return;
        }

        harmony.Patch(currency, prefix: new HarmonyMethod(typeof(FarLootSync), nameof(CurrencyPrefix)));
        if (item != null) {
            harmony.Patch(item, prefix: new HarmonyMethod(typeof(FarLootSync), nameof(ItemPrefix)));
        } else {
            Log.Warn("Botín lejano: no se encontró HealthManager.SpawnItemDrop; solo se cobran rosarios y fragmentos");
        }
    }

    public void Attach(GameSession session, WorldSync world) {
        _session = session;
        _world = world;
        _active = this;
        ClearAll();
        session.On(Report, OnReport);
        session.On(Collect, OnCollect);
        session.On(Collected, OnCollected);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Report, null);
            _session.On(Collect, null);
            _session.On(Collected, null);
        }

        SaveNow();
        if (_active == this) {
            _active = null;
        }

        _session = null;
        _world = null;
        ClearAll();
    }

    private void ClearAll() {
        _outgoing.Clear();
        _pending.Clear();
        _inFlight.Clear();
        _lastScene.Clear();
        _incoming.Clear();
        _storeWorld = null;
        _saveAt = -1f;
    }

    // ==============================================================================================
    // PC que mata
    // ==============================================================================================

    private static Drop OutgoingFor(HealthManager health, Transform spawnPoint) {
        var sync = _active;
        if (sync?._session == null || !sync._session.CanSend || health == null || !EnemySync.OwnedHere(health)) {
            return null;
        }

        if (!sync._outgoing.TryGetValue(health, out var drop)) {
            var origin = spawnPoint != null ? spawnPoint : health.transform;
            var offset = _effectOrigin?.GetValue(health) is Vector3 local ? local : Vector3.zero;
            var position = origin.TransformPoint(offset);
            // La sala de juego, no la escena de Unity del enemigo: puede estar en una subescena aditiva y el anfitrión la
            // compara con la sala de cada jugador
            var room = LootSeeds.SceneName();
            drop = new Drop { Scene = room.Length > 0 ? room : health.gameObject.scene.name ?? string.Empty, X = position.x, Y = position.y };
            sync._outgoing[health] = drop;
        }

        return drop;
    }

    /// <summary>Solo la tirada base (sin parpadeo): los extras que parpadean salen de las herramientas de quien mató.</summary>
    private static void CurrencyPrefix(HealthManager __instance, Transform spawnPoint, float dropFlingSpeedMin, float dropFlingSpeedMax,
        float dropFlingAngleMin, float dropFlingAngleMax, int smallGeoCount, int mediumGeoCount, int largeGeoCount,
        int largeSmoothGeoCount, bool shouldGeoFlash, int shellShardCount, bool shouldShardsFlash) {
        try {
            if (shouldGeoFlash || shouldShardsFlash) {
                return;
            }

            var drop = OutgoingFor(__instance, spawnPoint);
            if (drop == null) {
                return;
            }

            drop.SpeedMin = dropFlingSpeedMin;
            drop.SpeedMax = dropFlingSpeedMax;
            drop.AngleMin = dropFlingAngleMin;
            drop.AngleMax = dropFlingAngleMax;
            drop.Geo[0] += Math.Max(0, smallGeoCount);
            drop.Geo[1] += Math.Max(0, mediumGeoCount);
            drop.Geo[2] += Math.Max(0, largeGeoCount);
            drop.Geo[3] += Math.Max(0, largeSmoothGeoCount);
            drop.Geo[4] += Math.Max(0, shellShardCount);
        } catch (Exception e) {
            Log.Warn($"Botín lejano: al anotar los rosarios: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void ItemPrefix(HealthManager __instance, SavedItem dropItem, int count, Transform spawnPoint) {
        try {
            if (dropItem == null || count <= 0) {
                return;
            }

            var drop = OutgoingFor(__instance, spawnPoint);
            if (drop == null || drop.Items.Count >= MaxItems || string.IsNullOrEmpty(dropItem.name) ||
                System.Text.Encoding.UTF8.GetByteCount(dropItem.name) > MaxItemBytes) {
                return;
            }

            drop.Items.Add(new KeyValuePair<string, int>(dropItem.name, Math.Min(count, MaxCount)));
        } catch (Exception e) {
            Log.Warn($"Botín lejano: al anotar un objeto: {e.GetType().Name}: {e.Message}");
        }
    }

    private void SendOutgoing() {
        if (_outgoing.Count == 0) {
            return;
        }

        foreach (var drop in _outgoing.Values) {
            if (drop.Empty || string.IsNullOrEmpty(drop.Scene) || System.Text.Encoding.UTF8.GetByteCount(drop.Scene) > MaxSceneBytes ||
                _session == null || !_session.CanSend) {
                continue;
            }

            try {
                var writer = _session.Begin(Report);
                WriteDrop(writer, drop);
                _session.End();
                _reported++;
            } catch (Exception e) {
                Log.Warn($"Botín lejano: al avisar al anfitrión: {e.GetType().Name}: {e.Message}");
            }
        }

        _outgoing.Clear();
    }

    private static void WriteDrop(PacketWriter writer, Drop drop) {
        writer.WriteString(drop.Scene);
        writer.WriteFloat(drop.X);
        writer.WriteFloat(drop.Y);
        writer.WriteFloat(drop.SpeedMin);
        writer.WriteFloat(drop.SpeedMax);
        writer.WriteFloat(drop.AngleMin);
        writer.WriteFloat(drop.AngleMax);
        foreach (var count in drop.Geo) {
            writer.WriteByte((byte) Math.Min(count, MaxCount));
        }

        writer.WriteByte((byte) drop.Items.Count);
        foreach (var pair in drop.Items) {
            writer.WriteString(pair.Key);
            writer.WriteByte((byte) pair.Value);
        }
    }

    /// <summary>Lee y valida un botín que llega por la red; null si algo no es válido.</summary>
    private static Drop ReadDrop(PacketReader reader) {
        var drop = new Drop {
            Scene = reader.ReadString(MaxSceneBytes),
            X = reader.ReadFloat(),
            Y = reader.ReadFloat(),
            SpeedMin = reader.ReadFloat(),
            SpeedMax = reader.ReadFloat(),
            AngleMin = reader.ReadFloat(),
            AngleMax = reader.ReadFloat()
        };
        for (var i = 0; i < drop.Geo.Length; i++) {
            drop.Geo[i] = Math.Min(reader.ReadByte(), (byte) MaxCount);
        }

        var items = reader.ReadByte();
        if (items > MaxItems) {
            return null;
        }

        for (var i = 0; i < items; i++) {
            var name = reader.ReadString(MaxItemBytes);
            var count = Math.Min(reader.ReadByte(), (byte) MaxCount);
            if (string.IsNullOrEmpty(name) || count == 0) {
                return null;
            }

            drop.Items.Add(new KeyValuePair<string, int>(name, count));
        }

        return Valid(drop) ? drop : null;
    }

    private static bool Valid(Drop drop) =>
        !string.IsNullOrEmpty(drop.Scene) && Finite(drop.X, 10000f) && Finite(drop.Y, 10000f) && Finite(drop.SpeedMin, 200f) &&
        Finite(drop.SpeedMax, 200f) && Finite(drop.AngleMin, 360f) && Finite(drop.AngleMax, 360f) && !drop.Empty;

    private static bool Finite(float value, float limit) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) <= limit;

    // ==============================================================================================
    // Anfitrión
    // ==============================================================================================

    private string KeyOf(SessionPlayer player) {
        if (player == null) {
            return null;
        }

        if (player.IsLocal && _session.IsHost) {
            return HostKey;
        }

        return _world != null && _world.TryGetKey(player.Id, out var key) ? key : null;
    }

    private void OnReport(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var drop = ReadDrop(reader);
        if (drop == null) {
            Log.Warn($"Botín lejano: el jugador {from.Id} mandó un botín no válido");
            return;
        }

        EnsureStore();
        var added = 0;
        foreach (var player in _session.Players) {
            if (player.Id == from.Id || player.Scene == drop.Scene) {
                continue;
            }

            var key = KeyOf(player);
            if (key == null) {
                continue;
            }

            if (!_pending.TryGetValue(key, out var list)) {
                list = new List<Drop>();
                _pending[key] = list;
            }

            var copy = Copy(drop);
            copy.Id = _nextId++;
            list.Add(copy);
            if (list.Count > MaxPerPlayer) {
                list.RemoveAt(0);
            }

            added++;
        }

        if (added > 0) {
            Log.Info($"Botín lejano en {drop.Scene} (rosarios {drop.Geo[0]}/{drop.Geo[1]}/{drop.Geo[2]}/{drop.Geo[3]}, fragmentos " +
                     $"{drop.Geo[4]}, objetos {drop.Items.Count}): queda para {added} jugador(es) que estaban en otra sala");
            MarkDirty();
        }
    }

    private static Drop Copy(Drop source) {
        var copy = new Drop {
            Id = source.Id, Scene = source.Scene, X = source.X, Y = source.Y, SpeedMin = source.SpeedMin, SpeedMax = source.SpeedMax,
            AngleMin = source.AngleMin, AngleMax = source.AngleMax
        };
        Array.Copy(source.Geo, copy.Geo, copy.Geo.Length);
        copy.Items.AddRange(source.Items);
        return copy;
    }

    private void OnCollected(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var count = reader.ReadByte();
        var ids = new HashSet<uint>();
        for (var i = 0; i < count && i < MaxPerCollect; i++) {
            ids.Add(reader.ReadUInt());
        }

        RemoveCollected(KeyOf(from), ids);
    }

    private void RemoveCollected(string key, HashSet<uint> ids) {
        if (key == null || !_pending.TryGetValue(key, out var list)) {
            return;
        }

        var removed = list.RemoveAll(drop => ids.Contains(drop.Id));
        foreach (var id in ids) {
            _inFlight.Remove(id);
        }

        if (removed > 0) {
            MarkDirty();
        }
    }

    /// <summary>Anfitrión: a quien acaba de entrar en una sala se le manda lo que tiene pendiente allí.</summary>
    private void HostUpdate() {
        EnsureStore();
        foreach (var player in _session.Players) {
            var scene = player.Scene ?? string.Empty;
            if (_lastScene.TryGetValue(player.Id, out var last) && last == scene) {
                continue;
            }

            _lastScene[player.Id] = scene;
            var key = KeyOf(player);
            if (key == null || string.IsNullOrEmpty(scene) || !_pending.TryGetValue(key, out var list)) {
                continue;
            }

            // Lo mandado antes y no cobrado (salió de la sala antes de tiempo) se vuelve a poder mandar
            foreach (var drop in list) {
                _inFlight.Remove(drop.Id);
            }

            var here = list.Where(drop => drop.Scene == scene).Take(MaxPerCollect).ToList();
            if (here.Count == 0) {
                continue;
            }

            foreach (var drop in here) {
                _inFlight.Add(drop.Id);
            }

            if (player.IsLocal) {
                foreach (var drop in here.Where(drop => !_incoming.Exists(waiting => waiting.Id == drop.Id))) {
                    var copy = Copy(drop);
                    copy.Received = Time.unscaledTime;
                    _incoming.Add(copy);
                }

                continue;
            }

            try {
                var writer = _session.BeginTo(player, Collect);
                writer.WriteByte((byte) here.Count);
                foreach (var drop in here) {
                    writer.WriteUInt(drop.Id);
                    WriteDrop(writer, drop);
                }

                _session.EndTo();
                Log.Info($"Botín lejano: {here.Count} enemigo(s) de {scene} para el jugador {player.Id}, que acaba de entrar");
            } catch (Exception e) {
                Log.Warn($"Botín lejano: al mandarlo al jugador {player.Id}: {e.GetType().Name}: {e.Message}");
            }
        }

        if (_lastScene.Count > _session.Players.Count) {
            foreach (var id in _lastScene.Keys.Where(id => !_session.TryGetPlayer(id, out _)).ToList()) {
                _lastScene.Remove(id);
            }
        }

        if (_saveAt >= 0f && Time.unscaledTime >= _saveAt) {
            SaveNow();
        }
    }

    private void MarkDirty() {
        if (_saveAt < 0f) {
            _saveAt = Time.unscaledTime + SaveDelay;
        }
    }

    private void EnsureStore() {
        var world = CoopSaves.ActiveWorld;
        if (!CoopSaves.IsHostWorld || world == null || _storeWorld == world.Id) {
            return;
        }

        _storeWorld = world.Id;
        _pending.Clear();
        _inFlight.Clear();
        _nextId = 1;
        var data = WorldStore.LoadExtra(world.Id, StoreName);
        if (data?["players"] is not JObject players) {
            return;
        }

        var total = 0;
        foreach (var property in players.Properties()) {
            if (property.Value is not JArray array || property.Name.Length > 64) {
                continue;
            }

            var list = new List<Drop>();
            foreach (var token in array.OfType<JObject>().Take(MaxPerPlayer)) {
                var drop = FromJson(token);
                if (drop != null) {
                    drop.Id = _nextId++;
                    list.Add(drop);
                }
            }

            if (list.Count > 0) {
                _pending[property.Name] = list;
                total += list.Count;
            }
        }

        if (total > 0) {
            Log.Info($"Botín lejano: {total} pendiente(s) guardado(s) con el mundo");
        }
    }

    private void SaveNow() {
        _saveAt = -1f;
        if (_storeWorld == null || !CoopSaves.IsHostWorld || CoopSaves.ActiveWorld?.Id != _storeWorld) {
            return;
        }

        try {
            var players = new JObject();
            foreach (var pair in _pending) {
                if (pair.Value.Count > 0) {
                    players[pair.Key] = new JArray(pair.Value.Select(ToJson).Cast<object>().ToArray());
                }
            }

            WorldStore.SaveExtra(_storeWorld, StoreName, new JObject { ["players"] = players });
        } catch (Exception e) {
            Log.Warn($"Botín lejano: no se pudo guardar: {e.GetType().Name}: {e.Message}");
        }
    }

    private static JObject ToJson(Drop drop) => new() {
        ["s"] = drop.Scene, ["x"] = drop.X, ["y"] = drop.Y, ["v"] = new JArray(drop.SpeedMin, drop.SpeedMax, drop.AngleMin, drop.AngleMax),
        ["g"] = new JArray(drop.Geo.Cast<object>().ToArray()),
        ["i"] = new JArray(drop.Items.Select(pair => (object) new JArray(pair.Key, pair.Value)).ToArray())
    };

    private static Drop FromJson(JObject json) {
        try {
            var drop = new Drop { Scene = (string) json["s"] ?? string.Empty, X = (float) json["x"], Y = (float) json["y"] };
            if (System.Text.Encoding.UTF8.GetByteCount(drop.Scene) > MaxSceneBytes) {
                return null;
            }

            if (json["v"] is JArray fling && fling.Count == 4) {
                drop.SpeedMin = (float) fling[0];
                drop.SpeedMax = (float) fling[1];
                drop.AngleMin = (float) fling[2];
                drop.AngleMax = (float) fling[3];
            }

            if (json["g"] is JArray geo) {
                for (var i = 0; i < drop.Geo.Length && i < geo.Count; i++) {
                    drop.Geo[i] = Mathf.Clamp((int) geo[i], 0, MaxCount);
                }
            }

            if (json["i"] is JArray items) {
                foreach (var item in items.OfType<JArray>().Take(MaxItems)) {
                    var name = (string) item[0];
                    var count = Mathf.Clamp((int) item[1], 0, MaxCount);
                    if (!string.IsNullOrEmpty(name) && System.Text.Encoding.UTF8.GetByteCount(name) <= MaxItemBytes && count > 0) {
                        drop.Items.Add(new KeyValuePair<string, int>(name, count));
                    }
                }
            }

            return Valid(drop) ? drop : null;
        } catch (Exception) {
            return null;
        }
    }

    // ==============================================================================================
    // Quien recibe
    // ==============================================================================================

    private void OnCollect(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.IsLocal) {
            return;
        }

        var count = reader.ReadByte();
        for (var i = 0; i < count && i < MaxPerCollect; i++) {
            var id = reader.ReadUInt();
            var drop = ReadDrop(reader);
            if (drop == null) {
                Log.Warn("Botín lejano: llegó un botín no válido del anfitrión");
                return;
            }

            drop.Id = id;
            drop.Received = Time.unscaledTime;
            if (_incoming.Count < MaxPerCollect * 2 && !_incoming.Exists(waiting => waiting.Id == id)) {
                _incoming.Add(drop);
            }
        }
    }

    /// <summary>Cada frame, con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        SendOutgoing();
        if (_session.IsHost) {
            HostUpdate();
        }

        if (scene != _arrivedScene) {
            _arrivedScene = scene ?? string.Empty;
            _arrivedAt = Time.unscaledTime;
        }

        // Lo de otra sala espera un poco (el aviso puede llegar antes de que aquí cambie la sala); pasado ese tiempo queda
        // pendiente en el anfitrión, que lo vuelve a mandar al volver allí
        _incoming.RemoveAll(drop => drop.Scene != _arrivedScene && Time.unscaledTime - drop.Received > IncomingSeconds);

        if (_incoming.Count == 0) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || gm.IsInSceneTransition || !hero.acceptingInput ||
            Time.unscaledTime - _arrivedAt < ArrivalDelay) {
            return;
        }

        var done = new HashSet<uint>();
        foreach (var drop in _incoming) {
            if (drop.Scene == _arrivedScene) {
                Spawn(drop);
                done.Add(drop.Id);
            }
        }

        _incoming.RemoveAll(drop => done.Contains(drop.Id));
        if (done.Count == 0) {
            return;
        }

        if (_session.IsHost) {
            RemoveCollected(HostKey, done);
            return;
        }

        try {
            var writer = _session.Begin(Collected);
            writer.WriteByte((byte) done.Count);
            foreach (var id in done) {
                writer.WriteUInt(id);
            }

            _session.End();
        } catch (Exception e) {
            Log.Warn($"Botín lejano: al confirmar el cobro: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Spawn(Drop drop) {
        var anchor = new GameObject("SilksongCoop Far Loot");
        try {
            anchor.transform.position = new Vector3(drop.X, drop.Y, 0f);
            var prefabs = new[] { GlobalSettings.Gameplay.SmallGeoPrefab, GlobalSettings.Gameplay.MediumGeoPrefab, GlobalSettings.Gameplay.LargeGeoPrefab, GlobalSettings.Gameplay.LargeSmoothGeoPrefab };
            for (var i = 0; i < prefabs.Length; i++) {
                if (drop.Geo[i] > 0 && prefabs[i] != null) {
                    FlingUtils.SpawnAndFling(Config(drop, prefabs[i], drop.Geo[i]), anchor.transform, Vector3.zero);
                }
            }

            if (drop.Geo[4] > 0 && GlobalSettings.Gameplay.ShellShardPrefab is { } shard) {
                FlingUtils.SpawnAndFlingShellShards(Config(drop, shard, drop.Geo[4]), anchor.transform, Vector3.zero);
            }

            var given = GiveItems(drop);
            _applied++;
            Log.Info($"Botín lejano cobrado en {drop.Scene} ({drop.X:0.#}, {drop.Y:0.#}): rosarios {drop.Geo[0]}/{drop.Geo[1]}/" +
                     $"{drop.Geo[2]}/{drop.Geo[3]}, fragmentos {drop.Geo[4]}{given}");
        } catch (Exception e) {
            Log.Warn($"Botín lejano: al soltarlo en {drop.Scene}: {e.GetType().Name}: {e.Message}");
        } finally {
            Object.Destroy(anchor);
        }
    }

    private static FlingUtils.Config Config(Drop drop, GameObject prefab, int count) => new() {
        Prefab = prefab, AmountMin = count, AmountMax = count, SpeedMin = drop.SpeedMin, SpeedMax = drop.SpeedMax,
        AngleMin = drop.AngleMin, AngleMax = drop.AngleMax
    };

    /// <summary>Los objetos se dan directamente (si aún puede tener más), con su aviso del juego.</summary>
    private static string GiveItems(Drop drop) {
        if (drop.Items.Count == 0) {
            return string.Empty;
        }

        var given = new List<string>();
        foreach (var pair in drop.Items) {
            var item = Resources.FindObjectsOfTypeAll<SavedItem>().FirstOrDefault(found => found != null && found.name == pair.Key);
            if (item == null || !item.CanGetMore()) {
                continue;
            }

            try {
                item.Get(pair.Value, true);
                given.Add($"{item.name}×{pair.Value}");
            } catch (Exception e) {
                Log.Warn($"Botín lejano: al dar {pair.Key}: {e.GetType().Name}: {e.Message}");
            }
        }

        return given.Count > 0 ? ", objetos " + string.Join(", ", given) : ", objetos ya completos";
    }

    public string Describe() {
        var pending = _pending.Values.Sum(list => list.Count);
        return $"botínLejano[avisados={_reported} cobrados={_applied} esperando={_incoming.Count} pendientesHost={pending}]";
    }
}
