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
/// No se copia lo que es un enemigo (invocaciones con <see cref="HealthManager"/>: tendrían IA en cada PC) ni lo que se
/// cuelga de Hornet.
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

    private static void SpawnPostfix(GameObject prefab, GameObject __result) => NoteCreated(prefab, __result, true);

    private static void InstantiatePostfix(Object original, Object __result) {
        if (_context == null || _spawningRemote) {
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
            if (copy == null || enemy.Root == null || enemy.Puppet || enemy.Controller != _session.LocalId ||
                !ShouldCopy(copy, created.Prefab)) {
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

            WriteSpawn(writer, enemy, created, copy);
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

    private void WriteSpawn(PacketWriter writer, Enemy enemy, in Created created, GameObject copy) {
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
        writer.WriteUShort(TrackLaunchedLocal(copy));
        writer.WriteString(created.Prefab.Length > 60 ? created.Prefab.Substring(0, 60) : created.Prefab);
        writer.WriteByte((byte) ((created.Pooled ? 1 : 0) | (copy.activeSelf ? 2 : 0)));
        writer.WriteByte(parent);
        writer.WriteFloat(position.x);
        writer.WriteFloat(position.y);
        writer.WriteFloat(position.z);
        writer.WriteFloat(t.eulerAngles.z);
        writer.WriteFloat(scale.x);
        writer.WriteFloat(scale.y);
        writer.WriteFloat(velocity.x);
        writer.WriteFloat(velocity.y);
    }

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
            if (!Sane(position.x) || !Sane(position.y) || !Sane(position.z) || !Sane(rotation) || !Sane(scale.x) ||
                !Sane(scale.y) || !Sane(velocity.x) || !Sane(velocity.y) || prefab.Length == 0) {
                return;
            }

            if (!_enemies.TryGetValue(id, out var enemy) || !enemy.Puppet || enemy.Controller != from.Id || enemy.Root == null) {
                continue;
            }

            try {
                var copy = SpawnCopy(enemy, prefab, (flags & 1) != 0, (flags & 2) != 0, parent, position, rotation, scale,
                    velocity);
                TrackLaunched(LaunchedKey(from.Id, seq), copy);
            } catch (Exception e) {
                Log.Warn($"Crear «{prefab}» de {enemy.Path}: {e.Message}");
            }
        }
    }

    private static bool Sane(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= EnemyFrame.MaxCoordinate;

    private GameObject SpawnCopy(Enemy enemy, string name, bool pooled, bool active, byte parentIndex, Vector3 position,
        float rotation, Vector2 scale, Vector2 velocity) {
        var prefab = PrefabNamed(name);
        if (prefab == null) {
            return null;
        }

        var parent = parentIndex < enemy.Parts.Count ? enemy.Parts[parentIndex] : null;
        var world = parent != null ? parent.TransformPoint(position) : position;
        var rot = Quaternion.Euler(0f, 0f, rotation);
        GameObject copy;
        _spawningRemote = true;
        try {
            copy = pooled ? ObjectPool.Spawn(prefab, parent, world, rot) : Object.Instantiate(prefab, world, rot, parent);
        } finally {
            _spawningRemote = false;
        }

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
        }

        if (copy.activeSelf != active) {
            copy.SetActive(active);
        }

        _spawnsMade++;
        return copy;
    }

    /// <summary>El prefab con ese nombre cargado en este PC (la marioneta tiene en memoria lo mismo que el original).</summary>
    private GameObject PrefabNamed(string name) {
        if (_prefabs.TryGetValue(name, out var prefab) && prefab != null) {
            return prefab;
        }

        GameObject inScene = null;
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (candidate == null || candidate.name != name) {
                continue;
            }

            // Mejor el prefab que una copia ya creada en la sala
            if (!candidate.scene.IsValid()) {
                prefab = candidate;
                break;
            }

            inScene ??= candidate;
        }

        prefab ??= inScene;
        if (prefab != null) {
            _prefabs[name] = prefab;
        } else if (_missingPrefabs.Add(name)) {
            Log.Warn($"Lo que crean los enemigos: «{name}» no está cargado en este PC");
        }

        return prefab;
    }
}
