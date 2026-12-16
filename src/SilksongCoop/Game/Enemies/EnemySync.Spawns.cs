using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que crean los enemigos (proyectiles, ondas, efectos). Solo lo crea su IA, que corre en el PC que lo mueve: allí se
/// apunta lo que sale de <c>ObjectPool.Spawn</c> o de <c>Instantiate</c> mientras corre una de sus FSM, y al final del
/// frame (cuando la acción ya le dio velocidad, tamaño y giro) se manda. Los demás PC crean lo mismo, del mismo prefab, y
/// desde ahí vuela solo con su propia lógica: un disparo que se ve también daña a la Hornet de ese PC.
/// <para>
/// Lo que es un enemigo (invocaciones con <see cref="HealthManager"/>) se crea igual en todos los PC, pero como un
/// enemigo más con identidad propia (<see cref="SummonFlag"/>): lo mueve el PC que lo creó y en los demás es su
/// marioneta, así nunca tiene IA en dos PC. No se copia lo que se cuelga de Hornet.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Lo que creó un enemigo que mueve este PC.</summary>
    public const MessageType Spawns = (MessageType) 69;

    /// <summary>Lo creado como mucho por mensaje (unos 110 bytes cada uno, dentro de los 1.000 de un mensaje).</summary>
    private const int MaxSpawnsPerMessage = 8;

    private const int MaxPendingSpawns = 64;

    /// <summary>Partes de un enemigo que pueden ser padre de algo creado (las primeras).</summary>
    private const int MaxParts = 250;

    private const byte NoParent = byte.MaxValue;

    /// <summary>Bit de lo creado que es un enemigo (una invocación): detrás va su identidad.</summary>
    private const byte SummonFlag = 4;

    /// <summary>Invocaciones creadas en este PC, para darles una identidad que no se repita.</summary>
    private uint _summonCount;

    private int _summonsSent;
    private int _summonsMade;

    private struct Created {
        public Enemy Creator;
        public GameObject Copy;
        public string Prefab;
        public bool Pooled;
    }

    private static readonly List<Created> PendingSpawns = new();

    /// <summary>Se está creando aquí lo que creó un enemigo en otro PC: no se vuelve a apuntar.</summary>
    private static bool _spawningRemote;

    private readonly Dictionary<string, GameObject> _prefabs = new();
    private readonly HashSet<string> _missingPrefabs = new();
    private readonly HashSet<string> _skippedPrefabs = new();
    private int _spawnsSent;
    private int _spawnsMade;

    private static void InstallSpawns(Harmony harmony) {
        var spawn = AccessTools.Method(typeof(ObjectPool), nameof(ObjectPool.Spawn),
            new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) });
        if (spawn != null) {
            harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(EnemySync), nameof(SpawnPostfix)));
        } else {
            Log.Error("No se encontró ObjectPool.Spawn: lo que lancen los enemigos no se verá en los otros PC");
        }

        foreach (var method in typeof(Object).GetMethods(BindingFlags.Public | BindingFlags.Static)) {
            if (method.Name != nameof(Object.Instantiate) || method.IsGenericMethodDefinition) {
                continue;
            }

            try {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(EnemySync), nameof(InstantiatePostfix)));
            } catch (Exception e) {
                Log.Warn($"No se pudo vigilar {method} para los enemigos: {e.Message}");
            }
        }
    }

    private static void SpawnPostfix(GameObject prefab, GameObject __result) {
        if (_spawningDirector != null && NoteDirectorSpawn(__result) && InDirectorOwnState()) {
            // Ya es del director: apuntarlo también al enemigo en cuyo contexto corre lo duplicaba en quien sigue
            return;
        }

        NoteCreated(prefab, __result, true);
    }

    private static void InstantiatePostfix(Object original, Object __result) {
        // Lo que instancia el estado propio de un director no es del jefe: quien lo sigue corre el mismo estado y crea su
        // copia (como en SpawnPostfix y los sonidos); mandarlo como del jefe lo duplicaba
        if (_context == null || _spawningRemote || InDirectorOwnState()) {
            return;
        }

        NoteCreated(original is Component c ? c.gameObject : original as GameObject,
            __result is Component r ? r.gameObject : __result as GameObject, false);
    }

    private static void NoteCreated(GameObject prefab, GameObject created, bool pooled) {
        var enemy = _context;
        if (enemy == null || _spawningRemote || prefab == null || created == null || enemy.Puppet ||
            PendingSpawns.Count >= MaxPendingSpawns) {
            return;
        }

        try {
            PendingSpawns.Add(new Created {
                Creator = enemy, Copy = created, Prefab = HeroOwnership.StripClone(prefab.name), Pooled = pooled
            });
        } catch (Exception e) {
            Log.Warn($"Lo que creó un enemigo: {e.Message}");
        }
    }

    /// <summary>Al final del frame: lo creado ya tiene su velocidad y su sitio.</summary>
    private void SendSpawns() {
        if (PendingSpawns.Count == 0) {
            return;
        }

        var sent = 0;
        PacketWriter writer = null;
        var inMessage = 0;
        foreach (var created in PendingSpawns) {
            var copy = created.Copy;
            var enemy = created.Creator;
            if (copy == null || enemy.Root == null || enemy.Puppet || enemy.Controller != _session.LocalId) {
                continue;
            }

            var summon = SummonOf(copy, created.Prefab, enemy);
            if (summon == null && !ShouldCopy(copy, created.Prefab)) {
                continue;
            }

            if (writer == null) {
                writer = _session.Begin(Spawns);
                writer.WriteUShort(_sceneHash);
                // El número se escribe al cerrar: se reserva su sitio
                inMessage = 0;
                _spawnCountAt = writer.Position;
                writer.WriteByte(0);
            }

            WriteSpawn(writer, enemy, created, copy, summon);
            inMessage++;
            sent++;
            if (inMessage == MaxSpawnsPerMessage) {
                CloseSpawns(writer, inMessage);
                writer = null;
            }
        }

        if (writer != null) {
            CloseSpawns(writer, inMessage);
        }

        _spawnsSent += sent;
        PendingSpawns.Clear();
    }

    private void CloseSpawns(PacketWriter writer, int count) {
        var end = writer.Position;
        writer.Seek(_spawnCountAt);
        writer.WriteByte((byte) count);
        writer.Seek(end);
        _session.End();
    }

    private int _spawnCountAt;

    /// <summary>
    /// Si lo creado es un enemigo (y no de Hornet), lo apunta aquí como invocación con una identidad nueva, movida por
    /// este PC; null si no lo es.
    /// </summary>
    private HealthManager SummonOf(GameObject copy, string prefab, Enemy creator) {
        var health = copy.GetComponentInChildren<HealthManager>(true);
        // (sin mirar la sala: lo que sale de un pool puede colgar de un objeto de fuera de ella)
        if (health == null || HeroOwnership.IsOwned(copy.transform)) {
            return null;
        }

        var id = EnemyFrame.Hash($"summon:{_session.LocalId}:{++_summonCount}");
        if (!Register(health, id, _session.LocalId)) {
            return null;
        }

        Follow(_byHealth[health], creator);
        _summonsSent++;
        if (_copiedPrefabs.Add(prefab)) {
            Log.Info($"Lo que crean los enemigos: «{prefab}» es un enemigo, se crea en los otros PC como marioneta");
        }

        return health;
    }

    /// <summary>Si es (o cuelga de) algo que acaba de crear un enemigo de este PC y aún no se mandó.</summary>
    private static bool IsPendingSummon(HealthManager health) {
        foreach (var created in PendingSpawns) {
            if (created.Copy != null && health.transform.IsChildOf(created.Copy.transform)) {
                return true;
            }
        }

        return false;
    }

    private bool ShouldCopy(GameObject copy, string prefab) {
        // Un enemigo creado tendría IA en cada PC; lo de Hornet ya lo copia su espejo
        if (copy.GetComponentInChildren<HealthManager>(true) != null || HeroOwnership.IsOwned(copy.transform)) {
            if (_skippedPrefabs.Add(prefab)) {
                Log.Info($"Lo que crean los enemigos: «{prefab}» no se copia (es un enemigo o es de Hornet)");
            }

            return false;
        }

        // Un objeto que solo suena (Audio Player Actor): el sonido ya viaja por su canal
        if (copy.GetComponentInChildren<Renderer>(true) == null && copy.GetComponentInChildren<Collider2D>(true) == null &&
            copy.GetComponentInChildren<AudioSource>(true) != null) {
            if (_skippedPrefabs.Add(prefab)) {
                Log.Info($"Lo que crean los enemigos: «{prefab}» no se copia (solo suena: va por el canal de sonidos)");
            }

            return false;
        }

        if (_copiedPrefabs.Add(prefab)) {
            Log.Info($"Lo que crean los enemigos: «{prefab}» se copia en los otros PC");
        }

        return true;
    }

    private readonly HashSet<string> _copiedPrefabs = new();

    private void WriteSpawn(PacketWriter writer, Enemy enemy, in Created created, GameObject copy, HealthManager summon) {
        var t = copy.transform;
        var parent = NoParent;
        if (t.parent != null) {
            var index = enemy.Parts.IndexOf(t.parent);
            if (index >= 0 && index < NoParent) {
                parent = (byte) index;
            }
        }

        var body = copy.GetComponent<Rigidbody2D>();
        var velocity = body != null ? body.linearVelocity : Vector2.zero;
        var position = parent != NoParent ? t.localPosition : t.position;
        var scale = t.localScale;
        writer.WriteUInt(enemy.Id);
        // Una invocación no es algo lanzado que haya que seguir: va como enemigo
        writer.WriteUShort(summon != null ? (ushort) 0 : TrackLaunchedLocal(copy));
        writer.WriteString(created.Prefab.Length > 60 ? created.Prefab.Substring(0, 60) : created.Prefab);
        writer.WriteByte((byte) ((created.Pooled ? 1 : 0) | (copy.activeSelf ? 2 : 0) | (summon != null ? SummonFlag : 0)));
        writer.WriteByte(parent);
        writer.WriteFloat(position.x);
        writer.WriteFloat(position.y);
        writer.WriteFloat(position.z);
        writer.WriteFloat(t.eulerAngles.z);
        writer.WriteFloat(scale.x);
        writer.WriteFloat(scale.y);
        writer.WriteFloat(velocity.x);
        writer.WriteFloat(velocity.y);
        // La gravedad también: el escupidor de musgo saca la bola del pool y en el mismo frame le pone gravedad y
        // velocidad (SetGravity2dScale a {Projectile}, como otras 37 FSM). Sin ella, la copia volaba recta hacia arriba
        writer.WriteFloat(body != null ? body.gravityScale : float.NaN);
        if (summon != null) {
            writer.WriteUInt(_byHealth[summon].Id);
        }
    }

    /// <summary>Pieza con FSM propia (púas) que recibió su primera copia en este frame, para no vaciarla dos veces.</summary>
    private readonly Dictionary<Transform, int> _localRefills = new();

    /// <summary>
    /// Llega una tanda nueva de púas del dueño: el flotador solo se recarga cuando ya disparó todas, así que las que aún
    /// cuelgan aquí sobran (las que la marioneta tenía de antes de serlo). Sin esto, al entrar en la sala se juntaban las
    /// suyas y las copias del dueño (6 en vez de 4).
    /// </summary>
    private void DropStaleLocalObjects(Transform parent) {
        var frame = Time.frameCount;
        if (_localRefills.TryGetValue(parent, out var last) && last == frame) {
            return;
        }

        if (_localRefills.Count > 64) {
            _localRefills.Clear();
        }

        _localRefills[parent] = frame;
        var stale = new List<GameObject>();
        for (var i = 0; i < parent.childCount; i++) {
            var child = parent.GetChild(i).gameObject;
            if (child.activeSelf && IsLocalObjectName(child.name)) {
                stale.Add(child);
            }
        }

        foreach (var child in stale) {
            child.Recycle();
        }

        if (stale.Count > 0) {
            Log.Info($"{parent.name}: {stale.Count} piezas propias de antes se reciclan; llegan las del dueño");
        }
    }

    /// <summary>Cuándo se vuelven a mandar las piezas propias que cuelgan de los enemigos que mueve este PC.</summary>
    private readonly List<float> _layoutResends = new();

    private int _layoutsSent;

    /// <summary>
    /// Alguien entró en la sala (o este PC acaba de mirarla con otros dentro). Las piezas con FSM propia que un enemigo crea
    /// al aparecer, como las púas del flotador, las elige cada PC por su cuenta (cruz, aspa o abanico, al azar), y la marioneta
    /// solo se igualaba al dueño en la primera recarga: hasta entonces se veían 6 púas en un PC y 4 en el otro. Un poco
    /// después, cuando la marioneta ya sabe quién mueve qué, y otra vez por si llegó tarde, se le mandan las del dueño.
    /// </summary>
    private void ScheduleLocalLayouts() {
        var now = Time.unscaledTime;
        _layoutResends.Add(now + 1.5f);
        _layoutResends.Add(now + 4f);
    }

    private void ResendLocalLayouts(float now) {
        if (_layoutResends.Count == 0) {
            return;
        }

        var due = false;
        for (var i = _layoutResends.Count - 1; i >= 0; i--) {
            if (now >= _layoutResends[i]) {
                _layoutResends.RemoveAt(i);
                due = true;
            }
        }

        if (!due) {
            return;
        }

        var others = false;
        foreach (var player in _session.Players) {
            others |= !player.IsLocal && player.Scene == _scene;
        }

        if (!others) {
            return;
        }

        var parts = 0;
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Root == null || !enemy.Root.activeInHierarchy ||
                enemy.Controller != _session.LocalId) {
                continue;
            }

            foreach (var part in enemy.Parts) {
                if (part != null && part.gameObject.activeInHierarchy && QueueLocalLayout(enemy, part)) {
                    parts++;
                }
            }
        }

        if (parts > 0) {
            _layoutsSent += parts;
            Log.Info($"{_scene}: se mandan las piezas propias de {parts} enemigos (púas) a quien entró");
        }
    }

    /// <summary>
    /// Pone en la cola de lo creado las piezas con FSM propia que cuelgan de <paramref name="part"/>, si todas están quietas
    /// (en mitad de una tanda no: ya las iguala la recarga). En la marioneta llegan como una recarga y reemplazan las suyas.
    /// </summary>
    private static bool QueueLocalLayout(Enemy enemy, Transform part) {
        var pieces = new List<GameObject>();
        for (var i = 0; i < part.childCount; i++) {
            var child = part.GetChild(i).gameObject;
            if (!child.activeSelf || !IsLocalObjectName(child.name)) {
                continue;
            }

            var fsm = child.GetComponent<PlayMakerFSM>();
            if (fsm == null || fsm.ActiveStateName != ReadySpineState) {
                return false;
            }

            pieces.Add(child);
        }

        if (pieces.Count == 0 || PendingSpawns.Count + pieces.Count > MaxPendingSpawns) {
            return false;
        }

        foreach (var piece in pieces) {
            PendingSpawns.Add(new Created {
                Creator = enemy, Copy = piece, Prefab = HeroOwnership.StripClone(piece.name), Pooled = true
            });
        }

        return true;
    }

    /// <summary>Gravedad más alta (en valor absoluto) que se acepta para lo creado; el juego usa entre 0 y unas pocas veces 1.</summary>
    private const float MaxSpawnGravity = 100f;

    private void OnSpawns(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var count = reader.ReadByte();
        if (count > MaxSpawnsPerMessage || !InMyScene(from, sceneHash)) {
            return;
        }

        for (var i = 0; i < count; i++) {
            var id = reader.ReadUInt();
            var seq = reader.ReadUShort();
            var prefab = reader.ReadString(EnemyFrame.MaxNameBytes);
            var flags = reader.ReadByte();
            var parent = reader.ReadByte();
            var position = new Vector3(reader.ReadFloat(), reader.ReadFloat(), reader.ReadFloat());
            var rotation = reader.ReadFloat();
            var scale = new Vector2(reader.ReadFloat(), reader.ReadFloat());
            var velocity = new Vector2(reader.ReadFloat(), reader.ReadFloat());
            var gravity = reader.ReadFloat();
            var summonId = (flags & SummonFlag) != 0 ? reader.ReadUInt() : 0u;
            if (!Sane(position.x) || !Sane(position.y) || !Sane(position.z) || !Sane(rotation) || !Sane(scale.x) ||
                !Sane(scale.y) || !Sane(velocity.x) || !Sane(velocity.y) || prefab.Length == 0 ||
                !float.IsNaN(gravity) && (float.IsInfinity(gravity) || Math.Abs(gravity) > MaxSpawnGravity)) {
                return;
            }

            if (!_enemies.TryGetValue(id, out var enemy) || !enemy.Puppet || enemy.Controller != from.Id || enemy.Root == null) {
                continue;
            }

            try {
                var copy = SpawnCopy(enemy, prefab, (flags & 1) != 0, (flags & 2) != 0, parent, position, rotation, scale,
                    velocity, gravity);
                if (summonId != 0) {
                    AdoptSummon(from, enemy, copy, prefab, summonId);
                } else {
                    TrackLaunched(LaunchedKey(from.Id, seq), copy);
                }
            } catch (Exception e) {
                Log.Warn($"Crear «{prefab}» de {enemy.Path}: {e.Message}");
            }
        }
    }

    /// <summary>La copia de una invocación de otro PC: un enemigo más con su identidad, marioneta de quien la creó.</summary>
    private void AdoptSummon(SessionPlayer from, Enemy creator, GameObject copy, string prefab, uint summonId) {
        var health = copy != null ? copy.GetComponentInChildren<HealthManager>(true) : null;
        if (health == null) {
            Log.Warn($"La invocación «{prefab}» de {creator.Root.name} no es un enemigo en este PC");
            return;
        }

        if (Register(health, summonId, from.Id)) {
            Follow(_byHealth[health], creator);
            _summonsMade++;
            Log.Info($"Invocación «{prefab}» de {creator.Root.name}, del PC de {from.Id}: creada aquí como marioneta");
        }
    }

    private static bool Sane(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= EnemyFrame.MaxCoordinate;

    private GameObject SpawnCopy(Enemy enemy, string name, bool pooled, bool active, byte parentIndex, Vector3 position,
        float rotation, Vector2 scale, Vector2 velocity, float gravity) {
        var prefab = PrefabNamed(name);
        if (prefab == null) {
            return null;
        }

        var parent = parentIndex < enemy.Parts.Count ? enemy.Parts[parentIndex] : null;
        var world = parent != null ? parent.TransformPoint(position) : position;
        var rot = Quaternion.Euler(0f, 0f, rotation);
        if (parent != null && IsLocalObjectName(name)) {
            DropStaleLocalObjects(parent);
        }

        GameObject copy;
        _spawningRemote = true;
        var since = FrameCost.Now;
        try {
            copy = pooled ? ObjectPool.Spawn(prefab, parent, world, rot) : Object.Instantiate(prefab, world, rot, parent);
        } finally {
            _spawningRemote = false;
        }

        FrameCost.Probe($"crear «{name}» de otro PC", since);

        if (copy == null) {
            return null;
        }

        var t = copy.transform;
        t.position = world;
        t.rotation = rot;
        t.localScale = new Vector3(scale.x, scale.y, t.localScale.z);
        var body = copy.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.linearVelocity = velocity;
            if (!float.IsNaN(gravity)) {
                body.gravityScale = gravity;
            }
        }

        if (copy.activeSelf != active) {
            copy.SetActive(active);
        }

        _spawnsMade++;
        return copy;
    }

    /// <summary>Lo que se tarda, como mínimo, en volver a recorrer todos los recursos buscando un nombre ausente.</summary>
    private const float PrefabRebuildInterval = 5f;

    /// <summary>Todos los objetos cargados por nombre, de una sola pasada (null si aún no se hizo en esta sala).</summary>
    private Dictionary<string, GameObject> _prefabIndex;
    private float _prefabIndexAt;

    /// <summary>El prefab con ese nombre cargado en este PC (la marioneta tiene en memoria lo mismo que el original).</summary>
    private GameObject PrefabNamed(string name) {
        if (_prefabs.TryGetValue(name, out var prefab) && prefab != null) {
            return prefab;
        }

        // Casi todo lo que crean los enemigos sale de las piscinas del juego: buscarlo entre sus prefabs es inmediato,
        // y recorrer todos los objetos cargados tarda ~20 ms (un tirón en medio de la pelea)
        prefab = PooledPrefabNamed(name);
        if (prefab != null) {
            _prefabs[name] = prefab;
            return prefab;
        }

        var now = Time.unscaledTime;
        if (_prefabIndex == null) {
            RebuildPrefabIndex(now);
        }

        if (!_prefabIndex.TryGetValue(name, out prefab) || prefab == null) {
            // Ausente: se reconstruye como mucho cada PrefabRebuildInterval, porque cargar una escena puede traerlo
            if (now - _prefabIndexAt >= PrefabRebuildInterval) {
                RebuildPrefabIndex(now);
            }

            _prefabIndex.TryGetValue(name, out prefab);
        }

        if (prefab != null) {
            _prefabs[name] = prefab;
        } else if (_missingPrefabs.Add(name)) {
            Log.Warn($"Lo que crean los enemigos: «{name}» no está cargado en este PC");
        }

        return prefab;
    }

    private static readonly AccessTools.FieldRef<ObjectPool, Dictionary<GameObject, List<GameObject>>> PooledObjects =
        AccessTools.FieldRefAccess<ObjectPool, Dictionary<GameObject, List<GameObject>>>("pooledObjects");

    /// <summary>El prefab de una piscina del juego con ese nombre (null si no hay).</summary>
    private static GameObject PooledPrefabNamed(string name) {
        try {
            var pool = ObjectPool.instance;
            if (pool == null) {
                return null;
            }

            foreach (var prefab in PooledObjects(pool).Keys) {
                if (prefab != null && prefab.name == name) {
                    return prefab;
                }
            }
        } catch (Exception e) {
            Log.Warn($"Al buscar «{name}» en las piscinas del juego: {e.Message}");
        }

        return null;
    }

    /// <summary>
    /// Recorre una vez todos los objetos cargados y los indexa por nombre. Entre varios con el mismo nombre gana el primer
    /// prefab (mejor que una copia ya creada en la sala) y, si no hay ninguno, la primera copia.
    /// </summary>
    private void RebuildPrefabIndex(float now) {
        var since = FrameCost.Now;
        var index = new Dictionary<string, GameObject>();
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (candidate == null) {
                continue;
            }

            var name = candidate.name;
            if (!index.TryGetValue(name, out var known) || (known.scene.IsValid() && !candidate.scene.IsValid())) {
                index[name] = candidate;
            }
        }

        _prefabIndex = index;
        _prefabIndexAt = now;
        FrameCost.Probe("Enemies.RebuildPrefabIndex", since);
    }
}
