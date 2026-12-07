using System;
using System.Collections.Generic;
using System.Text;
using SilksongCoop.Util;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SilksongCoop.Game.World;

/// <summary>
/// Siembra por suceso del azar del botín. Todo lo que cae al romper una vasija, matar a un enemigo, golpear una roca de
/// rosarios o abrir un cofre sale de <c>UnityEngine.Random</c> (cantidades, tipo de objeto, ángulo y velocidad del
/// lanzamiento), y cada PC sorteaba lo suyo: en cada pantalla caía algo distinto. Con la sesión abierta, antes de cada
/// sorteo se siembra el generador con una semilla que sale de la sala, el origen del suceso y cuántas veces ese origen soltó
/// algo en esta sala; al terminar se devuelve el estado anterior, así el resto del juego no cambia. Con la misma entrada
/// (mismo origen, mismo número de suceso) todos los PC sortean lo mismo.
/// <list type="bullet">
/// <item>La huella es FNV-1a de la cadena (nunca <c>string.GetHashCode</c>, que puede variar entre ejecuciones).</item>
/// <item>El contador se reinicia al cambiar de sala. Quien entra tarde lo tiene por debajo del de quien ya estaba: donde se
/// puede, el número viaja en el mensaje o sale del estado del objeto (golpes que le quedan a una roca, estado de un
/// depósito de rosarios).</item>
/// <item>Un punto que siembra dentro de otro que ya sembró no reinicia: suma un subíndice a la semilla de fuera y, al
/// terminar, restaura el estado que tenía, así el sorteo de fuera no depende de lo que gaste el de dentro.</item>
/// <item>Sin sesión (<see cref="Enabled"/> falso) nada cambia y el coste es una comparación.</item>
/// </list>
/// </summary>
internal static class LootSeeds {
    /// <summary>Con la sesión abierta (lo pone <see cref="LootSync"/>). Sin ella, el juego sortea como siempre.</summary>
    public static bool Enabled;

    private const int HistorySize = 24;

    private static int _depth;
    private static int _seed;
    private static int _sub;
    private static string _countScene = string.Empty;
    private static readonly Dictionary<string, int> Counts = new();
    private static readonly string[] History = new string[HistorySize];
    private static int _historyNext;
    private static bool _warned;

    /// <summary>Semillas sembradas desde que empezó la sesión.</summary>
    public static int Seeded { get; private set; }

    /// <summary>Semilla en vigor (la del punto más interno); 0 si no hay ninguna.</summary>
    public static int CurrentSeed => _seed;

    /// <summary>Si hay un punto de siembra abierto en este momento.</summary>
    public static bool InScope => _depth > 0;

    /// <summary>
    /// Un punto de siembra abierto. Se cierra con <see cref="Dispose"/> (en un <c>using</c> o en el finalizador del parche),
    /// que devuelve el estado del azar y la semilla de fuera. El valor por defecto no hace nada.
    /// </summary>
    public readonly struct Scope : IDisposable {
        private readonly bool _active;
        private readonly Random.State _saved;
        private readonly int _prevDepth;
        private readonly int _prevSeed;
        private readonly int _prevSub;

        /// <summary>Número de suceso con el que se sembró (o subíndice si iba dentro de otro punto).</summary>
        public readonly int Index;

        /// <summary>Semilla usada.</summary>
        public readonly int Seed;

        public Scope(Random.State saved, int prevDepth, int prevSeed, int prevSub, int index, int seed) {
            _active = true;
            _saved = saved;
            _prevDepth = prevDepth;
            _prevSeed = prevSeed;
            _prevSub = prevSub;
            Index = index;
            Seed = seed;
        }

        public bool Active => _active;

        public void Dispose() {
            if (!_active) {
                return;
            }

            try {
                Random.state = _saved;
            } finally {
                _depth = _prevDepth;
                _seed = _prevSeed;
                _sub = _prevSub;
            }
        }
    }

    /// <summary>Empieza de cero (nueva sesión o fin de ella).</summary>
    public static void Reset() {
        _depth = 0;
        _seed = 0;
        _sub = 0;
        _countScene = string.Empty;
        Counts.Clear();
        Array.Clear(History, 0, History.Length);
        _historyNext = 0;
        Seeded = 0;
    }

    /// <summary>
    /// Abre un punto de siembra para <paramref name="label"/> (el origen del suceso). Fuera de otro punto, la semilla sale de
    /// sala + origen + número de suceso (<paramref name="index"/> si el que llama lo conoce, si no el contador del origen);
    /// dentro de otro, de la semilla de fuera, el origen y un subíndice.
    /// </summary>
    public static Scope Begin(string label, int? index = null) {
        if (!Enabled || label == null) {
            return default;
        }

        try {
            var saved = Random.state;
            int idx;
            int seed;
            string scene = null;
            if (_depth == 0) {
                scene = SceneName();
                idx = index ?? NextCount(scene, label);
                seed = Fnv(scene + "|" + label + "|" + idx);
            } else {
                idx = ++_sub;
                seed = Fnv(label + "|" + _seed + "|" + idx);
            }

            var scope = new Scope(saved, _depth, _seed, _sub, idx, seed);
            _depth++;
            _seed = seed;
            _sub = 0;
            Random.InitState(seed);
            Note(scene != null ? $"{scene}|{label}#{idx}" : $"(dentro) {label}#{idx}", seed);
            return scope;
        } catch (Exception e) {
            Warn(e);
            return default;
        }
    }

    /// <summary>
    /// Vuelve a sembrar con una semilla ya usada más <paramref name="label"/> (el botín que se lanza más tarde, un frame
    /// después de otro). No cuenta como suceso nuevo: la semilla sale solo de la base y de la etiqueta.
    /// </summary>
    public static Scope Resume(int baseSeed, string label) {
        if (!Enabled) {
            return default;
        }

        try {
            var saved = Random.state;
            var seed = Fnv(label + "|" + baseSeed);
            var scope = new Scope(saved, _depth, _seed, _sub, 0, seed);
            _depth++;
            _seed = seed;
            _sub = 0;
            Random.InitState(seed);
            Note($"(sigue) {label}", seed);
            return scope;
        } catch (Exception e) {
            Warn(e);
            return default;
        }
    }

    /// <summary>
    /// Siembra con una semilla exacta que mandó otro PC (el botín de algo que allí ya cayó: se sortea aquí con los mismos
    /// números). No cuenta como suceso de ningún origen.
    /// </summary>
    public static Scope Exact(int seed) {
        if (!Enabled) {
            return default;
        }

        try {
            var saved = Random.state;
            var scope = new Scope(saved, _depth, _seed, _sub, 0, seed);
            _depth++;
            _seed = seed;
            _sub = 0;
            Random.InitState(seed);
            Note("(de otro PC)", seed);
            return scope;
        } catch (Exception e) {
            Warn(e);
            return default;
        }
    }

    private static void Note(string what, int seed) {
        Seeded++;
        History[_historyNext] = $"{what} → {seed}";
        _historyNext = (_historyNext + 1) % HistorySize;
    }

    private static void Warn(Exception e) {
        if (_warned) {
            return;
        }

        _warned = true;
        Log.Warn($"Botín: no se pudo sembrar el azar ({e.GetType().Name}: {e.Message}); sigue sorteando como siempre");
    }

    private static int NextCount(string scene, string label) {
        if (scene != _countScene) {
            _countScene = scene;
            Counts.Clear();
        }

        Counts.TryGetValue(label, out var count);
        Counts[label] = count + 1;
        return count;
    }

    /// <summary>La sala de juego actual (vacía mientras carga).</summary>
    public static string SceneName() => GameManager.instance != null ? GameManager.instance.sceneName ?? string.Empty : string.Empty;

    /// <summary>FNV-1a de la cadena: la misma en todos los PC y ejecuciones.</summary>
    public static int Fnv(string text) {
        var hash = 2166136261u;
        foreach (var c in text) {
            hash = (hash ^ c) * 16777619u;
        }

        return unchecked((int) hash);
    }

    // =====================================================================================================
    // Rutas estables
    // =====================================================================================================

    /// <summary>
    /// Ruta del objeto en la jerarquía de su sala (sin la sala), la misma en todos los PC: los nombres unidos con «/» y, si un
    /// hermano se llama igual, el puesto entre los que se llaman igual («Vasija[2]»). Lo que el juego crea al vuelo (nombres
    /// con «(Clone)») no lleva puesto, porque el orden de lo que sale de un pool no es el mismo en todos los PC.
    /// </summary>
    public static string RoomPath(Transform transform) {
        if (transform == null) {
            return string.Empty;
        }

        var parts = new List<string>(8);
        for (var node = transform; node != null; node = node.parent) {
            parts.Add(NameWithRank(node));
        }

        var path = new StringBuilder();
        for (var i = parts.Count - 1; i >= 0; i--) {
            if (path.Length > 0) {
                path.Append('/');
            }

            path.Append(parts[i]);
        }

        return path.ToString();
    }

    /// <summary>
    /// La misma ruta que <see cref="RoomPath(Transform)"/>, para recorrer muchos objetos de una vez: el nombre con puesto de
    /// cada nodo se guarda en <paramref name="parts"/> y los hijos de un padre se cuentan en una sola pasada. Sin esto, cada
    /// objeto comparaba su nombre con todos sus hermanos: en una sala con cientos de matas de hierba bajo un mismo padre eran
    /// cientos de miles de nombres en un frame (tirones de 150 ms al repetir lo que rompió el compañero).
    /// </summary>
    public static string RoomPath(Transform transform, Dictionary<Transform, string> parts) {
        if (transform == null) {
            return string.Empty;
        }

        var chain = new List<string>(8);
        for (var node = transform; node != null; node = node.parent) {
            if (!parts.TryGetValue(node, out var part)) {
                if (node.parent == null) {
                    part = node.name;
                    parts[node] = part;
                } else {
                    RankChildren(node.parent, parts);
                    part = parts[node];
                }
            }

            chain.Add(part);
        }

        var path = new StringBuilder();
        for (var i = chain.Count - 1; i >= 0; i--) {
            if (path.Length > 0) {
                path.Append('/');
            }

            path.Append(chain[i]);
        }

        return path.ToString();
    }

    /// <summary>Los nombres con puesto de todos los hijos de un padre (las mismas reglas que <see cref="NameWithRank"/>).</summary>
    private static void RankChildren(Transform parent, Dictionary<Transform, string> parts) {
        var count = parent.childCount;
        var names = new string[count];
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++) {
            var name = parent.GetChild(i).name;
            names[i] = name;
            totals[name] = totals.TryGetValue(name, out var total) ? total + 1 : 1;
        }

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++) {
            var name = names[i];
            if (name.IndexOf("(Clone)", StringComparison.Ordinal) >= 0 || totals[name] <= 1) {
                parts[parent.GetChild(i)] = name;
                continue;
            }

            var rank = seen.TryGetValue(name, out var before) ? before : 0;
            seen[name] = rank + 1;
            parts[parent.GetChild(i)] = $"{name}[{rank}]";
        }
    }

    private static string NameWithRank(Transform node) {
        var name = node.name;
        var parent = node.parent;
        if (parent == null || name.IndexOf("(Clone)", StringComparison.Ordinal) >= 0) {
            return name;
        }

        var rank = 0;
        var twins = 0;
        for (var i = 0; i < parent.childCount; i++) {
            var sibling = parent.GetChild(i);
            if (sibling == node) {
                rank = twins;
                twins++;
            } else if (sibling.name == name) {
                twins++;
            }
        }

        return twins > 1 ? $"{name}[{rank}]" : name;
    }

    /// <summary>Contadores y últimas semillas, para la orden de pruebas.</summary>
    public static string Describe(bool seeds) {
        var text = new StringBuilder();
        if (!seeds) {
            text.Append($"activo={Enabled} sala={_countScene} semillas={Seeded} orígenes={Counts.Count}");
            foreach (var pair in Counts) {
                text.Append($"\n  {pair.Key} = {pair.Value}");
            }

            return text.ToString();
        }

        text.Append($"últimas semillas ({Seeded} en total)");
        for (var i = 0; i < HistorySize; i++) {
            var line = History[(_historyNext + i) % HistorySize];
            if (line != null) {
                text.Append("\n  ").Append(line);
            }
        }

        return text.ToString();
    }
}
