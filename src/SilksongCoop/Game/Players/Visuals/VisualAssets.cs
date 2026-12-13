using System;
using System.Collections.Generic;
using System.Text;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Lo que el espejo necesita encontrar por nombre en este PC: rutas de nodos (iguales en todos los PC), sprites,
/// colecciones de tk2d y prefabs cargados. Las tablas se rehacen al fallar una búsqueda, como mucho cada pocos segundos.
/// </summary>
internal static class VisualAssets {
    /// <summary>Mínimo entre dos recorridos de todos los recursos cargados (cuestan unos milisegundos).</summary>

    private static readonly Dictionary<Sprite, uint> SpriteHashes = new();
    private static readonly Dictionary<tk2dSpriteCollectionData, uint> CollectionHashes = new();

    private static readonly Dictionary<uint, Sprite> SpritesByHash = new();
    private static readonly Dictionary<uint, tk2dSpriteCollectionData> CollectionsByHash = new();
    private static readonly Dictionary<string, List<GameObject>> PrefabsByName = new();
    private static readonly Dictionary<uint, List<GameObject>> PrefabsByHash = new();
    private static readonly Dictionary<GameObject, Dictionary<uint, Transform>> PrefabMaps = new();
    private static readonly Dictionary<Shader, Dictionary<uint, string>> ShaderNames = new();

    private static float _spritesBuilt = -100f;
    private static float _collectionsBuilt = -100f;
    private static float _prefabsBuilt = -100f;
    private static float _materialsBuilt = -100f;
    private static readonly Dictionary<uint, Material> MaterialsByHash = new();

    /// <summary>
    /// Lo que no apareció ni recorriendo todo lo cargado: no se vuelve a buscar hasta que se cargue otra sala (con ella
    /// llegan recursos nuevos). Antes se recorría todo cada 3 s mientras faltara, y eso eran tirones de 10–100 ms.
    /// </summary>
    private static readonly HashSet<uint> MissedSprites = new();
    private static readonly HashSet<uint> MissedCollections = new();
    private static readonly HashSet<uint> MissedMaterials = new();
    private static readonly HashSet<uint> MissedPrefabHashes = new();
    private static readonly HashSet<string> MissedPrefabNames = new();

    static VisualAssets() {
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, _) => {
            ForgetMisses();
            // Las plantillas de copias de nodos que se fueron con la sala anterior (prefabs descargados)
            VisualCopy.ForgetTemplates(onlyGone: true);
        };
    }

    private static void ForgetMisses() {
        MissedSprites.Clear();
        MissedCollections.Clear();
        MissedMaterials.Clear();
        MissedPrefabHashes.Clear();
        MissedPrefabNames.Clear();
    }

    private static readonly StringBuilder PathBuilder = new();
    private static readonly List<string> PathParts = new();

    // =====================================================================================================
    // Huellas (lado del que envía, con caché por objeto)
    // =====================================================================================================

    public static uint HashOf(Sprite sprite) {
        if (sprite == null) {
            return 0;
        }

        if (!SpriteHashes.TryGetValue(sprite, out var hash)) {
            hash = VisualHash.Sprite(sprite.name, sprite.texture != null ? sprite.texture.name : null);
            SpriteHashes[sprite] = hash;
            SpritesByHash[hash] = sprite;
        }

        return hash;
    }

    public static uint HashOf(tk2dSpriteCollectionData collection) {
        if (collection == null) {
            return 0;
        }

        if (!CollectionHashes.TryGetValue(collection, out var hash)) {
            hash = VisualHash.Of(CollectionName(collection));
            CollectionHashes[collection] = hash;
            CollectionsByHash[hash] = collection;
        }

        return hash;
    }

    private static string CollectionName(tk2dSpriteCollectionData collection) =>
        string.IsNullOrEmpty(collection.spriteCollectionName) ? collection.name : collection.spriteCollectionName;

    // =====================================================================================================
    // Búsquedas (lado del que dibuja)
    // =====================================================================================================

    public static Sprite FindSprite(uint hash) {
        if (hash == 0) {
            return null;
        }

        if (SpritesByHash.TryGetValue(hash, out var sprite) && sprite != null) {
            return sprite;
        }

        if (MissedSprites.Contains(hash) || !CanScan(_spritesBuilt)) {
            return null;
        }

        ScanSprites($"el sprite {hash:X8}");
        if (SpritesByHash.TryGetValue(hash, out sprite)) {
            return sprite;
        }

        MissedSprites.Add(hash);
        return Missing<Sprite>("sprite", hash);
    }

    public static tk2dSpriteCollectionData FindCollection(uint hash) {
        if (hash == 0) {
            return null;
        }

        if (CollectionsByHash.TryGetValue(hash, out var collection) && collection != null) {
            return collection;
        }

        if (MissedCollections.Contains(hash) || !CanScan(_collectionsBuilt)) {
            return null;
        }

        ScanCollections($"la colección {hash:X8}");
        if (CollectionsByHash.TryGetValue(hash, out collection)) {
            return collection;
        }

        MissedCollections.Add(hash);
        return Missing<tk2dSpriteCollectionData>("colección", hash);
    }

    /// <summary>Material cargado (un recurso, no una copia) por la huella de su nombre.</summary>
    public static Material FindMaterial(uint hash) {
        if (hash == 0) {
            return null;
        }

        if (MaterialsByHash.TryGetValue(hash, out var material) && material != null) {
            return material;
        }

        if (MissedMaterials.Contains(hash) || !CanScan(_materialsBuilt)) {
            return null;
        }

        ScanMaterials($"el material {hash:X8}");
        if (MaterialsByHash.TryGetValue(hash, out material)) {
            return material;
        }

        MissedMaterials.Add(hash);
        return Missing<Material>("material", hash);
    }

    // =====================================================================================================
    // Recorrer todo lo cargado: solo con la pantalla a negro
    // =====================================================================================================

    /// <summary>
    /// Con la pantalla a negro (carga, cambio de sala), cada cuánto se vuelve a recorrer cada tipo de recurso: así la caché
    /// tiene lo que trajo la sala nueva, también lo que carga al final.
    /// </summary>
    private const float HiddenRescanInterval = 1f;

    private static int _hiddenFrame = -1;
    private static bool _hidden;
    private static int _scanStep;

    /// <summary>
    /// Si la pantalla está a negro en este cuadro. Recorrer lo cargado cuesta 5-10 ms solo en la llamada del juego (no se
    /// puede repartir): jugando, las búsquedas salen de la caché que se hizo durante la carga.
    /// </summary>
    private static bool ScreenHidden() {
        var frame = Time.frameCount;
        if (frame != _hiddenFrame) {
            _hiddenFrame = frame;
            var gm = GameManager.instance;
            _hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        }

        return _hidden;
    }

    /// <summary>
    /// Con la pantalla a negro, cada <see cref="HiddenRescanInterval"/>. Jugando, solo si ese tipo nunca se recorrió en esta
    /// sesión (empezó sin pasar por una carga): mejor un tirón una vez que no ver lo del compañero hasta la siguiente sala.
    /// </summary>
    private static bool CanScan(float built) =>
        built < 0f || ScreenHidden() && Time.unscaledTime - built >= HiddenRescanInterval;

    /// <summary>
    /// Cada cuadro con partida: con la pantalla a negro, un recorrido por cuadro (prefabs, colecciones, sprites, materiales)
    /// si el suyo es de hace más de <see cref="HiddenRescanInterval"/>.
    /// </summary>
    public static void Tick() {
        if (!ScreenHidden()) {
            return;
        }

        for (var tries = 0; tries < 4; tries++) {
            var step = _scanStep;
            _scanStep = (_scanStep + 1) % 4;
            switch (step) {
                case 0 when CanScan(_prefabsBuilt):
                    RebuildPrefabs("(durante la carga)");
                    return;
                case 1 when CanScan(_collectionsBuilt):
                    ScanCollections("(durante la carga)");
                    return;
                case 2 when CanScan(_spritesBuilt):
                    ScanSprites("(durante la carga)");
                    return;
                case 3 when CanScan(_materialsBuilt):
                    ScanMaterials("(durante la carga)");
                    return;
            }
        }
    }

    private static void ScanSprites(string wanted) {
        _spritesBuilt = Time.unscaledTime;
        var since = FrameCost.Now;
        foreach (var s in Resources.FindObjectsOfTypeAll<Sprite>()) {
            HashOf(s);
        }

        FrameCost.Probe("Assets.Sprites", since);
        NoteScan("sprites", wanted, since);
    }

    private static void ScanCollections(string wanted) {
        _collectionsBuilt = Time.unscaledTime;
        var since = FrameCost.Now;
        foreach (var c in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
            HashOf(c);
        }

        FrameCost.Probe("Assets.Collections", since);
        NoteScan("colecciones", wanted, since);
    }

    private static void ScanMaterials(string wanted) {
        _materialsBuilt = Time.unscaledTime;
        var since = FrameCost.Now;
        foreach (var m in Resources.FindObjectsOfTypeAll<Material>()) {
            if (m != null && m.GetInstanceID() > 0) {
                MaterialsByHash[VisualHash.Of(LocalVisuals.BaseName(m.name))] = m;
            }
        }

        FrameCost.Probe("Assets.Materials", since);
        NoteScan("materiales", wanted, since);
    }

    /// <summary>
    /// Aviso (una vez) de un recurso que no aparece ni recorriendo todo lo cargado: el otro PC dibuja algo que aquí no
    /// existe (otra versión del juego o del mod).
    /// </summary>
    private static T Missing<T>(string kind, uint hash) where T : class {
        WarnOnce(kind + hash, $"Espejo: {kind} {hash:X8} no está cargado en este PC");
        return null;
    }

    /// <summary>Prefabs cargados (no de una escena) con ese nombre.</summary>
    public static List<GameObject> FindPrefabs(string name) {
        if (string.IsNullOrEmpty(name)) {
            return null;
        }

        if (PrefabsByName.TryGetValue(name, out var list) && list.Count > 0 && list[0] != null) {
            return list;
        }

        if (MissedPrefabNames.Contains(name) || !RebuildPrefabs("«" + name + "»")) {
            return null;
        }

        if (PrefabsByName.TryGetValue(name, out list)) {
            return list;
        }

        MissedPrefabNames.Add(name);
        return null;
    }

    /// <summary>Prefabs cargados por la huella de su nombre (sin esperar a que llegue el nombre).</summary>
    public static List<GameObject> FindPrefabs(uint hash) {
        if (hash == 0) {
            return null;
        }

        if (PrefabsByHash.TryGetValue(hash, out var list) && list.Count > 0 && list[0] != null) {
            return list;
        }

        if (MissedPrefabHashes.Contains(hash) || !RebuildPrefabs(hash.ToString("X8"))) {
            return null;
        }

        if (PrefabsByHash.TryGetValue(hash, out list)) {
            return list;
        }

        MissedPrefabHashes.Add(hash);
        return null;
    }

    private static bool RebuildPrefabs(string wanted) {
        if (!CanScan(_prefabsBuilt)) {
            return false;
        }

        _prefabsBuilt = Time.unscaledTime;
        var since = FrameCost.Now;
        PrefabsByName.Clear();
        PrefabsByHash.Clear();
        PrefabMaps.Clear();
        foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (go == null || go.scene.IsValid() || go.transform.parent != null) {
                continue;
            }

            var key = HeroOwnership.StripClone(go.name);
            if (!PrefabsByName.TryGetValue(key, out var entries)) {
                entries = new List<GameObject>(1);
                PrefabsByName[key] = entries;
                PrefabsByHash[VisualHash.Of(key)] = entries;
            }

            entries.Add(go);
        }

        FrameCost.Probe("Assets.Prefabs", since);
        NoteScan("prefabs", wanted, since);
        return true;
    }

    private static int _scanNotes;

    /// <summary>
    /// Para el diagnóstico: los primeros recorridos de la sesión y cualquiera con la pantalla a la vista (no debería haber:
    /// si lo hay, es un tirón que se ve).
    /// </summary>
    private static void NoteScan(string what, string wanted, long since) {
        if (_scanNotes >= 12 && ScreenHidden()) {
            return;
        }

        if (_scanNotes >= 60) {
            return;
        }

        _scanNotes++;
        var ms = (FrameCost.Now - since) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Log.Info($"Espejo: recorrer {what} cargados {wanted} tardó {ms:0.0} ms{(ScreenHidden() ? " (a negro)" : string.Empty)}");
    }

    /// <summary>Nodo de un prefab por la huella de su ruta (la raíz misma si es la ruta vacía).</summary>
    public static Transform FindInPrefab(GameObject prefab, uint path) {
        if (prefab == null) {
            return null;
        }

        if (path == VisualFrame.MainPath) {
            return prefab.transform;
        }

        if (!PrefabMaps.TryGetValue(prefab, out var map)) {
            map = new Dictionary<uint, Transform>();
            MapDescendants(prefab.transform, map);
            PrefabMaps[prefab] = map;
        }

        return map.TryGetValue(path, out var found) ? found : null;
    }

    /// <summary>
    /// Nombre de una propiedad o palabra clave de un shader por su huella: se sacan del propio shader, así que no hace
    /// falta esperar a que llegue el nombre desde el otro PC.
    /// </summary>
    public static string ShaderName(Shader shader, uint hash) {
        if (shader == null) {
            return null;
        }

        if (!ShaderNames.TryGetValue(shader, out var names)) {
            names = new Dictionary<uint, string>();
            for (var i = 0; i < shader.GetPropertyCount(); i++) {
                var name = shader.GetPropertyName(i);
                names[VisualHash.Of(name)] = name;
            }

            foreach (var keyword in shader.keywordSpace.keywordNames) {
                names[VisualHash.Of(keyword)] = keyword;
            }

            ShaderNames[shader] = names;
        }

        return names.TryGetValue(hash, out var found) ? found : null;
    }

    // =====================================================================================================
    // Rutas
    // =====================================================================================================

    /// <summary>
    /// Ruta de <paramref name="node"/> desde <paramref name="root"/> (sin incluirla), con «#k» si tiene k hermanos
    /// anteriores con el mismo nombre. Vacía si es la raíz.
    /// </summary>
    public static string PathOf(Transform node, Transform root) {
        PathParts.Clear();
        for (var x = node; x != null && x != root; x = x.parent) {
            PathParts.Add(Segment(x));
        }

        PathBuilder.Clear();
        for (var i = PathParts.Count - 1; i >= 0; i--) {
            if (PathBuilder.Length > 0) {
                PathBuilder.Append('/');
            }

            PathBuilder.Append(PathParts[i]);
        }

        return PathBuilder.ToString();
    }

    private static string Segment(Transform t) {
        var parent = t.parent;
        if (parent == null) {
            return t.name;
        }

        var same = 0;
        var index = t.GetSiblingIndex();
        for (var i = 0; i < index; i++) {
            if (parent.GetChild(i).name == t.name) {
                same++;
            }
        }

        return same == 0 ? t.name : t.name + "#" + same;
    }

    /// <summary>Todos los descendientes de <paramref name="root"/> por la huella de su ruta.</summary>
    public static void MapDescendants(Transform root, Dictionary<uint, Transform> map) {
        map.Clear();
        Walk(root, string.Empty, map);
    }

    private static void Walk(Transform t, string path, Dictionary<uint, Transform> map) {
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < t.childCount; i++) {
            var child = t.GetChild(i);
            counts.TryGetValue(child.name, out var same);
            counts[child.name] = same + 1;
            var segment = same == 0 ? child.name : child.name + "#" + same;
            var childPath = path.Length == 0 ? segment : path + "/" + segment;
            map[VisualHash.Of(childPath)] = child;
            Walk(child, childPath, map);
        }
    }

    /// <summary>Busca un nodo por su ruta con «#k» (la de <see cref="PathOf"/>).</summary>
    public static Transform FindPath(Transform root, string path) {
        if (root == null || path == null) {
            return null;
        }

        var current = root;
        foreach (var segment in path.Split('/')) {
            var name = segment;
            var wanted = 0;
            var hash = segment.LastIndexOf('#');
            if (hash > 0 && int.TryParse(segment.Substring(hash + 1), out var k)) {
                name = segment.Substring(0, hash);
                wanted = k;
            }

            Transform found = null;
            var seen = 0;
            for (var i = 0; i < current.childCount; i++) {
                var child = current.GetChild(i);
                if (child.name != name) {
                    continue;
                }

                if (seen == wanted) {
                    found = child;
                    break;
                }

                seen++;
            }

            if (found == null) {
                return null;
            }

            current = found;
        }

        return current;
    }

    public static void ClearCaches() {
        SpriteHashes.Clear();
        CollectionHashes.Clear();
        SpritesByHash.Clear();
        CollectionsByHash.Clear();
        PrefabsByName.Clear();
        PrefabsByHash.Clear();
        PrefabMaps.Clear();
        ShaderNames.Clear();
        MaterialsByHash.Clear();
        _spritesBuilt = _collectionsBuilt = _prefabsBuilt = _materialsBuilt = -100f;
    }

    /// <summary>Registra una vez por clave (no llena el registro con el mismo aviso).</summary>
    private static readonly HashSet<string> Warned = new();

    public static void WarnOnce(string key, string message) {
        if (Warned.Count < 500 && Warned.Add(key)) {
            Log.Warn(message);
        }
    }
}
