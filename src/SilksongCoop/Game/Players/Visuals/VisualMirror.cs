using System;
using System.Collections.Generic;
using System.Diagnostics;
using SilksongCoop.Net;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Lado del que dibuja del espejo, uno por jugador remoto: guarda los cuadros que llegan y, al tick de dibujo de su
/// marioneta, enciende las copias de lo que se ve con su sitio, sprite, color y destello, y apaga las demás. Los cuadros
/// intermedios se recorren en orden para no perder un cambio de detalle.
/// <para>
/// Para que todo se vea bien desde la primera vez: las copias de todas las partes de Hornet se preparan al entrar la
/// marioneta, unas pocas por frame; las de lo que lanza se guardan en una reserva por prefab al desaparecer y se reutilizan
/// (como el <c>ObjectPool</c> del juego); y prefabs, propiedades y palabras clave se buscan por su huella en este PC, sin
/// esperar a que llegue su nombre.
/// </para>
/// </summary>
internal sealed class VisualMirror {
    private const int MaxFrames = 48;

    /// <summary>Si en tanto tiempo no se pudo crear un nodo, se vuelve a intentar (pudo llegar su nombre o cargarse).</summary>
    private const float RetryInterval = 2f;

    /// <summary>Tiempo máximo por frame preparando copias de antemano.</summary>
    private const double PrewarmBudgetMs = 1.0;

    /// <summary>
    /// Al aparecer el compañero, sus cuadros esperan a que se preparen las copias de las piezas de Hornet (a trozos), como
    /// mucho esto. Antes, el primer cuadro completo creaba de golpe todas las que faltaban: ~6–7 ms al entrar en la sala.
    /// </summary>
    private const float MaxPrewarmWait = 0.5f;

    private float _prewarmWaitSince = -1f;

    /// <summary>Raíces guardadas para reutilizar: en total y por prefab.</summary>
    private const int MaxPooledRoots = 64;

    private const int MaxPooledPerPrefab = 8;

    private sealed class MirrorNode {
        public ulong Key;
        public ushort RootId;
        public uint Path;
        public VisualKind Kind;
        public GameObject Copy;
        public Renderer Renderer;
        public tk2dBaseSprite Tk2d;
        public SpriteRenderer Sprite;
        public SpriteMask Mask;
        public ParticleSystem Particles;
        public LineRenderer Line;
        public TrailRenderer Trail;
        public bool Failed;
        public float FailedAt;
        public bool Visible;
        public int Seen;
        public byte EmitState;
        public bool HasEmitState;
        public uint Asset;

        /// <summary>El sprite principal de la marioneta (no es una copia: no se mueve, ni se oculta, ni se borra).</summary>
        public bool IsMain;

        // Estado de material aplicado
        public Material OriginalMaterial;
        public Material Instance;
        public bool HasMaterialState;
        public uint MaterialSignature;
        public bool HasBlock;
        public readonly List<string> EnabledKeywords = new();
        public readonly List<int> SetFloats = new();
        public Color? OriginalStartColor;
        public int SpriteId = -1;
    }

    private sealed class MirrorRoot {
        public ushort Id;
        public uint Prefab;
        public GameObject GameObject;
        public int Seen;

        /// <summary>Sus nodos por ruta (viajan con ella a la reserva).</summary>
        public readonly Dictionary<uint, MirrorNode> Nodes = new();
    }

    private readonly List<VisualFrame> _frames = new();
    private readonly Stack<VisualFrame> _pool = new();
    private readonly Dictionary<ulong, MirrorNode> _nodes = new();
    private readonly Dictionary<ushort, MirrorRoot> _roots = new();
    private readonly Dictionary<uint, string> _names;
    private readonly Dictionary<uint, Transform> _heroMap = new();
    private readonly List<ushort> _removeRoots = new();
    private readonly MaterialPropertyBlock _block = new();
    private readonly Vector3[] _points = new Vector3[VisualFrame.MaxPointsPerLine];
    private readonly string _owner;

    private readonly List<string> _keywordScratch = new();
    private readonly Dictionary<uint, Stack<MirrorRoot>> _rootPool = new();
    private int _pooledRoots;
    private readonly Queue<Renderer> _prewarm = new();
    private Transform _prewarmedFor;

    private Transform _body;
    private Transform _localHero;
    private float _heroMapBuilt = -100f;
    private int _heroMapChildren = -1;
    private uint _appliedTick;
    private bool _hasApplied;
    private int _stamp;

    private RemoteAvatar _avatar;

    /// <summary>Hay cuadros: el color del sprite principal lo manda el espejo.</summary>
    public bool Active => _hasApplied;

    public int VisibleNodes { get; private set; }

    public VisualMirror(string owner, Dictionary<uint, string> names) {
        _owner = owner;
        _names = names;
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    public void Receive(PacketReader reader, ushort localSceneHash) {
        VisualFrame.ReadHeader(reader, out var tick, out var scene, out var part, out var last, out var fullList);
        if (scene != localSceneHash || localSceneHash == 0 || _hasApplied && tick <= _appliedTick) {
            return;
        }

        VisualFrame frame = null;
        var insertAt = _frames.Count;
        for (var i = 0; i < _frames.Count; i++) {
            if (_frames[i].Tick == tick) {
                frame = _frames[i];
                break;
            }

            if (_frames[i].Tick > tick) {
                insertAt = i;
                break;
            }
        }

        if (frame == null) {
            if (_frames.Count >= MaxFrames) {
                // El más viejo sobra
                Recycle(_frames[0]);
                _frames.RemoveAt(0);
                insertAt = Mathf.Max(0, insertAt - 1);
            }

            frame = _pool.Count > 0 ? _pool.Pop() : new VisualFrame();
            frame.Clear();
            frame.Tick = tick;
            frame.SceneHash = scene;
            _frames.Insert(insertAt, frame);
        }

        frame.FullList = fullList;

        try {
            frame.ReadPart(reader, part, last);
        } catch (PacketException) {
            // Mal formado: el cuadro entero se descarta (no se dibuja medio)
            _frames.Remove(frame);
            Recycle(frame);
            throw;
        }
    }

    private void Recycle(VisualFrame frame) {
        frame.Clear();
        _pool.Push(frame);
    }

    // =====================================================================================================
    // Dibujo
    // =====================================================================================================

    /// <summary>
    /// Aplica los cuadros hasta <paramref name="renderTick"/> (el tick al que se dibuja la marioneta).
    /// <paramref name="body"/> es el transform volteado de la marioneta (equivale a la raíz de Hornet).
    /// </summary>
    public void Apply(double renderTick, RemoteAvatar avatar, Transform localHero) {
        _avatar = avatar;
        _body = avatar.Body;
        _localHero = localHero;
        var step = FrameCost.Now;
        Prewarm();
        step = FrameCost.Step("Mirror.Prewarm", step);
        if (_prewarm.Count > 0) {
            if (_prewarmWaitSince < 0f) {
                _prewarmWaitSince = Time.unscaledTime;
            }

            if (Time.unscaledTime - _prewarmWaitSince < MaxPrewarmWait) {
                return;
            }
        }

        var first = !_hasApplied;
        var consumed = 0;
        for (var i = 0; i < _frames.Count; i++) {
            var frame = _frames[i];
            if (frame.Tick > renderTick) {
                break;
            }

            consumed = i + 1;
            if (!frame.Complete) {
                continue;
            }

            // En orden: entre listas completas, cada cuadro dice solo qué apareció, cambió o desapareció
            ApplyDetails(frame);
            ApplyVisibility(frame);
            _appliedTick = frame.Tick;
            _hasApplied = true;
        }

        FrameCost.Probe(first ? "Mirror.FirstFrames" : "Mirror.Frames", step);
        for (var i = 0; i < consumed; i++) {
            Recycle(_frames[i]);
        }

        if (consumed > 0) {
            _frames.RemoveRange(0, consumed);
        }
    }

    private void ApplyDetails(VisualFrame frame) {
        foreach (var root in frame.Roots) {
            var mirrorRoot = root.Id == 0 ? null : PlaceRoot(root);
            var parent = root.Id == 0 ? _body : mirrorRoot?.GameObject.transform;
            if (parent == null) {
                continue;
            }

            for (var i = 0; i < root.NodeCount; i++) {
                var record = frame.Nodes[root.NodeStart + i];
                if (record.Removed) {
                    continue;
                }

                var node = NodeFor(root.Id, record, parent, mirrorRoot);
                if (node?.Copy == null) {
                    continue;
                }

                if (record.HasDetail) {
                    ApplyDetail(node, record, frame);
                }

                if (record.Kind is VisualKind.Particles or VisualKind.Trail) {
                    ApplyEmit(node, record.EmitState);
                }
            }
        }
    }

    private MirrorRoot PlaceRoot(in RootRecord record) {
        if (!_roots.TryGetValue(record.Id, out var root) || root.GameObject == null || root.Prefab != record.Prefab) {
            if (root != null) {
                ReleaseRoot(root);
            }

            root = TakePooledRoot(record.Id, record.Prefab) ?? new MirrorRoot {
                Id = record.Id,
                Prefab = record.Prefab,
                GameObject = new GameObject($"SilksongCoop espejo {_owner}")
            };
            _roots[record.Id] = root;
        }

        var t = root.GameObject.transform;
        t.position = new Vector3(record.X, record.Y, record.Z);
        t.rotation = Quaternion.Euler(0f, 0f, record.Angle);
        t.localScale = new Vector3(record.ScaleX, record.ScaleY, 1f);
        return root;
    }

    /// <summary>Una raíz guardada del mismo prefab, con sus copias ya hechas, para el nuevo id.</summary>
    private MirrorRoot TakePooledRoot(ushort id, uint prefab) {
        if (!_rootPool.TryGetValue(prefab, out var stack)) {
            return null;
        }

        while (stack.Count > 0) {
            var root = stack.Pop();
            _pooledRoots--;
            if (root.GameObject == null) {
                continue;
            }

            root.Id = id;
            foreach (var node in root.Nodes.Values) {
                node.RootId = id;
                node.Key = ((ulong) id << 32) | node.Path;
                _nodes[node.Key] = node;
            }

            root.GameObject.SetActive(true);
            return root;
        }

        return null;
    }

    /// <summary>La raíz desapareció en el otro PC: sus copias se ocultan y se guardan para la siguiente igual.</summary>
    private void ReleaseRoot(MirrorRoot root) {
        _roots.Remove(root.Id);
        foreach (var node in root.Nodes.Values) {
            if (_nodes.TryGetValue(node.Key, out var current) && current == node) {
                _nodes.Remove(node.Key);
            }

            Hide(node);
        }

        if (root.GameObject == null) {
            return;
        }

        if (!_rootPool.TryGetValue(root.Prefab, out var stack)) {
            stack = new Stack<MirrorRoot>();
            _rootPool[root.Prefab] = stack;
        }

        if (_pooledRoots >= MaxPooledRoots || stack.Count >= MaxPooledPerPrefab) {
            DestroyRoot(root);
            return;
        }

        root.GameObject.SetActive(false);
        stack.Push(root);
        _pooledRoots++;
    }

    private static void Hide(MirrorNode node) {
        node.Visible = false;
        node.HasEmitState = false;
        if (node.Copy == null) {
            return;
        }

        if (node.Renderer != null) {
            node.Renderer.enabled = false;
        }

        if (node.Particles != null) {
            node.Particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (node.Trail != null) {
            node.Trail.Clear();
        }
    }

    /// <summary>
    /// Prepara, unas pocas por frame, las copias de todas las partes de Hornet (cada blasón, herramienta y efecto que
    /// lleva encima), para que la primera vez que el compañero haga algo ya esté lista.
    /// </summary>
    private void Prewarm() {
        if (_localHero == null || _body == null || _avatar == null) {
            return;
        }

        if (_prewarmedFor != _localHero) {
            _prewarmedFor = _localHero;
            _prewarm.Clear();
            // Las piezas de la Hornet local se buscan una vez por Hornet (no en cada aparición del compañero), y en un
            // cuadro aparte de las copias
            if (_heroRenderersFor != _localHero) {
                _heroRenderersFor = _localHero;
                _heroRenderers = _localHero.GetComponentsInChildren<Renderer>(true);
                foreach (var renderer in _heroRenderers) {
                    if (renderer.transform != _localHero) {
                        _prewarm.Enqueue(renderer);
                    }
                }

                return;
            }

            foreach (var renderer in _heroRenderers) {
                if (renderer != null && renderer.transform != _localHero) {
                    _prewarm.Enqueue(renderer);
                }
            }
        }

        if (_prewarm.Count == 0) {
            return;
        }

        var watch = Stopwatch.StartNew();
        while (_prewarm.Count > 0 && watch.Elapsed.TotalMilliseconds < PrewarmBudgetMs) {
            var renderer = _prewarm.Dequeue();
            if (renderer == null) {
                continue;
            }

            var itemStart = watch.Elapsed.TotalMilliseconds;

            var text = VisualAssets.PathOf(renderer.transform, _localHero);
            var kind = LocalVisuals.KindOf(renderer);
            if (kind == null || LocalVisuals.SkipsPath(text)) {
                continue;
            }

            // La ruta ya está calculada: al mapa de la Hornet local, para que la copia no lo rehaga entero (~5 ms la primera)
            var hash = VisualHash.Of(text);
            _heroMap[hash] = renderer.transform;
            NodeFor(0, new NodeRecord { Path = hash, Kind = kind.Value }, _body, null);
            var itemMs = watch.Elapsed.TotalMilliseconds - itemStart;
            if (itemMs >= SlowCopyMs && SlowCopies.Add(text)) {
                Log.Info($"Espejo: copiar {text} ({kind.Value}) tardó {itemMs:0.0} ms");
            }
        }
    }

    /// <summary>Una copia que tarda esto o más se anota (una vez por pieza), para saber qué pesa al aparecer el compañero.</summary>
    private const double SlowCopyMs = 2.0;

    private static readonly HashSet<string> SlowCopies = new();
    // Las piezas de la Hornet local: las mismas para todos los espejos (y para preparar las plantillas)
    private static Transform _heroRenderersFor;
    private static Renderer[] _heroRenderers;

    /// <summary>Hornet para la que se preparan las plantillas de copias (ver <see cref="WarmTemplates"/>).</summary>
    private static Transform _templatesFor;

    private static int _templateIndex;
    private static readonly List<Transform> BigTemplates = new();
    private static int _templatesWarm;
    private static double _worstTemplateMs;
    private static bool _templatesAnnounced;

    /// <summary>Jugando, por cuadro, preparando plantillas (solo de piezas pequeñas).</summary>
    private const double TemplateBudgetMs = 0.7;

    /// <summary>Con la pantalla a negro, por cuadro (también las piezas grandes).</summary>
    private const double HiddenTemplateBudgetMs = 6.0;

    /// <summary>Una pieza con más objetos que esto (contándose ella) espera a la pantalla a negro para su plantilla.</summary>
    private const int SmallTemplateObjects = 3;

    /// <summary>
    /// Cada cuadro, con partida y Hornet: prepara las plantillas de las copias de sus piezas (ver
    /// <see cref="VisualCopy.Warm"/>) antes de que aparezca ningún compañero. Antes la primera copia de cada pieza se hacía al
    /// aparecer el compañero, y lo que no daba tiempo a preparar caía de golpe en su primer cuadro (hasta ~13 ms). Jugando,
    /// solo las piezas pequeñas y a trozos; las grandes, con la pantalla a negro (cambios de sala, cargas).
    /// </summary>
    public static void WarmTemplates(Transform hero) {
        if (hero == null) {
            return;
        }

        if (_templatesFor != hero) {
            _templatesFor = hero;
            _templateIndex = 0;
            BigTemplates.Clear();
            _templatesWarm = 0;
            _worstTemplateMs = 0;
            _templatesAnnounced = false;
        }

        var gm = GameManager.instance;
        var hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        if (_templatesAnnounced && BigTemplates.Count == 0) {
            return;
        }
        if (_heroRenderersFor != hero) {
            // Buscar las piezas es un recorrido de toda Hornet (una vez): en su propio cuadro
            _heroRenderersFor = hero;
            _heroRenderers = hero.GetComponentsInChildren<Renderer>(true);
            return;
        }

        var watch = Stopwatch.StartNew();
        var budget = hidden ? HiddenTemplateBudgetMs : TemplateBudgetMs;
        if (hidden) {
            while (BigTemplates.Count > 0 && watch.Elapsed.TotalMilliseconds < budget) {
                var source = BigTemplates[BigTemplates.Count - 1];
                BigTemplates.RemoveAt(BigTemplates.Count - 1);
                WarmOne(source, watch);
            }
        }

        while (_templateIndex < _heroRenderers.Length && watch.Elapsed.TotalMilliseconds < budget) {
            var renderer = _heroRenderers[_templateIndex++];
            if (renderer == null || renderer.transform == hero || LocalVisuals.KindOf(renderer) == null ||
                LocalVisuals.SkipsPath(VisualAssets.PathOf(renderer.transform, hero))) {
                continue;
            }

            if (!hidden && CountUpTo(renderer.transform, SmallTemplateObjects + 1) > SmallTemplateObjects) {
                BigTemplates.Add(renderer.transform);
                continue;
            }

            WarmOne(renderer.transform, watch);
        }

        if (!_templatesAnnounced && _templateIndex >= _heroRenderers.Length && BigTemplates.Count == 0) {
            _templatesAnnounced = true;
            Log.Info($"Espejo: plantillas de {_templatesWarm} piezas de Hornet preparadas (la más lenta, {_worstTemplateMs:0.0} ms)");
        }
    }

    private static int _toolPrefabIndex;
    private static readonly List<Transform> ToolTemplates = new();
    private static int _toolTemplatesWarm;
    private static bool _toolTemplatesDone;
    private static double _worstToolTemplateMs;

    /// <summary>En el menú principal, por cuadro, para las plantillas de las herramientas.</summary>
    private const double MenuTemplateBudgetMs = 3.0;

    /// <summary>
    /// Cada cuadro, con o sin partida: las plantillas de lo que lanza cada herramienta (balas, bombas, sierras), en el menú
    /// principal (en cuanto el juego las carga) o con la pantalla a negro; nunca jugando a la vista. Antes, la primera vez
    /// que aparecía en la pantalla del compañero, preparar la plantilla de la pieza grande costaba ~8 ms en ese cuadro. Las
    /// plantillas cuelgan de un objeto que no se destruye al cambiar de escena.
    /// </summary>
    public static void WarmToolTemplatesTick() {
        if (_toolTemplatesDone || HeroOwnership.ToolPrefabs.Count == 0) {
            return;
        }

        var gm = GameManager.instance;
        var hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        if (!hidden && HeroController.instance != null) {
            return;
        }

        WarmToolTemplates(Stopwatch.StartNew(), hidden ? HiddenTemplateBudgetMs : MenuTemplateBudgetMs);
    }

    /// <summary>Un prefab se recorre en su propio cuadro; sus piezas, dentro del presupuesto.</summary>
    private static void WarmToolTemplates(Stopwatch watch, double budget) {
        var prefabs = HeroOwnership.ToolPrefabs;
        while (watch.Elapsed.TotalMilliseconds < budget) {
            if (ToolTemplates.Count > 0) {
                var source = ToolTemplates[ToolTemplates.Count - 1];
                ToolTemplates.RemoveAt(ToolTemplates.Count - 1);
                var start = watch.Elapsed.TotalMilliseconds;
                if (source != null && VisualCopy.Warm(source)) {
                    _toolTemplatesWarm++;
                    _worstToolTemplateMs = Math.Max(_worstToolTemplateMs, watch.Elapsed.TotalMilliseconds - start);
                }

                continue;
            }

            if (_toolPrefabIndex >= prefabs.Count) {
                if (prefabs.Count > 0) {
                    _toolTemplatesDone = true;
                    Log.Info($"Espejo: plantillas de {_toolTemplatesWarm} piezas de {prefabs.Count} herramientas preparadas " +
                             $"(la más lenta, {_worstToolTemplateMs:0.0} ms)");
                }

                return;
            }

            var prefab = prefabs[_toolPrefabIndex++];
            if (prefab == null) {
                continue;
            }

            foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true)) {
                if (LocalVisuals.KindOf(renderer) != null) {
                    ToolTemplates.Add(renderer.transform);
                }
            }

            return;
        }
    }

    /// <summary>Cuántos objetos hay en <paramref name="t"/> y lo que cuelga de él, sin pasar de <paramref name="limit"/>.</summary>
    private static int CountUpTo(Transform t, int limit) {
        var count = 1;
        for (var i = 0; i < t.childCount && count < limit; i++) {
            count += CountUpTo(t.GetChild(i), limit - count);
        }

        return count;
    }

    private static void WarmOne(Transform source, Stopwatch watch) {
        if (source == null) {
            return;
        }

        var start = watch.Elapsed.TotalMilliseconds;
        if (VisualCopy.Warm(source)) {
            _templatesWarm++;
            _worstTemplateMs = System.Math.Max(_worstTemplateMs, watch.Elapsed.TotalMilliseconds - start);
        }
    }

    private MirrorNode NodeFor(ushort rootId, in NodeRecord record, Transform parent, MirrorRoot root) {
        var key = ((ulong) rootId << 32) | record.Path;
        if (_nodes.TryGetValue(key, out var node)) {
            if (node.Copy != null || node.Failed && Time.unscaledTime - node.FailedAt < RetryInterval) {
                return node;
            }
        } else {
            node = new MirrorNode { Key = key, RootId = rootId, Path = record.Path, Kind = record.Kind };
            _nodes[key] = node;
            if (root != null) {
                root.Nodes[record.Path] = node;
            }
        }

        node.Kind = record.Kind;
        if (rootId == 0 && record.Path == VisualFrame.MainPath) {
            // El sprite principal lo dibuja la marioneta: el espejo solo le pone color, material y bloque
            node.IsMain = true;
            node.Copy = _avatar.MainSprite.gameObject;
            node.Renderer = _avatar.MainRenderer;
            node.Tk2d = _avatar.MainSprite;
            node.OriginalMaterial = node.Renderer.sharedMaterial;
            _avatar.ExternalLook = true;
            return node;
        }

        var since = FrameCost.Now;
        node.Copy = CreateCopy(rootId, record, parent);
        FrameCost.Probe("Mirror.Copy", since);
        NoteSlowCopy(rootId, record.Path, since);
        if (node.Copy == null) {
            node.Failed = true;
            node.FailedAt = Time.unscaledTime;
            return node;
        }

        node.Failed = false;
        node.Renderer = node.Copy.GetComponent<Renderer>();
        node.Tk2d = node.Copy.GetComponent<tk2dBaseSprite>();
        node.Sprite = node.Copy.GetComponent<SpriteRenderer>();
        node.Mask = node.Copy.GetComponent<SpriteMask>();
        node.Particles = node.Copy.GetComponent<ParticleSystem>();
        node.Line = node.Copy.GetComponent<LineRenderer>();
        node.Trail = node.Copy.GetComponent<TrailRenderer>();
        // El original puede tener el renderer apagado (un tajo en reposo): nace oculta y la enciende la visibilidad
        node.Visible = false;
        if (node.Renderer != null) {
            node.Renderer.enabled = false;
        }

        node.HasEmitState = false;
        node.OriginalMaterial = node.Renderer != null ? node.Renderer.sharedMaterial : null;
        node.OriginalStartColor = node.Particles != null && node.Particles.main.startColor.mode == ParticleSystemGradientMode.Color
            ? node.Particles.main.startColor.color
            : null;
        node.Asset = 0;
        node.SpriteId = -1;
        if (node.Line != null) {
            node.Line.useWorldSpace = false;
        }

        if (node.Particles != null) {
            // Empieza parada: la emisión la decide el estado que llega
            node.Particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        return node;
    }

    private GameObject CreateCopy(ushort rootId, in NodeRecord record, Transform parent) {
        _names.TryGetValue(record.Path, out var path);
        Transform source = null;
        if (rootId == 0) {
            source = FindInLocalHero(record.Path);
            if (source == null && path != null) {
                // Hijo creado en tiempo de juego que esta Hornet no tiene (otro blasón, otro equipo): su prefab
                var slash = path.IndexOf('/');
                var first = slash < 0 ? path : path.Substring(0, slash);
                var name = HeroOwnership.StripClone(StripIndex(first));
                if (name != first) {
                    source = FindInPrefabs(name, slash < 0 ? null : path.Substring(slash + 1));
                }
            }
        } else if (_roots.TryGetValue(rootId, out var root)) {
            // Por huella, sin esperar nombres; si el prefab no está cargado con ese nombre, por el nombre que llegó
            var prefabs = VisualAssets.FindPrefabs(root.Prefab);
            if (prefabs != null) {
                foreach (var prefab in prefabs) {
                    source = VisualAssets.FindInPrefab(prefab, record.Path);
                    if (source != null) {
                        break;
                    }
                }
            }

            if (source == null && path != null && _names.TryGetValue(root.Prefab, out var prefabName)) {
                source = FindInPrefabs(prefabName, path);
            }
        }

        if (source == null && path != null) {
            // Creado en tiempo de juego dentro de otra pieza (el impacto de una bala, «…/x(Clone)/…»): de su propio prefab
            source = FindInSpawnedChild(path);
        }

        if (source != null) {
            return VisualCopy.FromSource(source, parent);
        }

        var copy = VisualCopy.FromScratch(record.Kind, parent, _localHero != null ? _localHero.GetComponent<Renderer>() : null);
        if (copy == null) {
            VisualAssets.WarnOnce($"copy:{rootId}:{record.Path}",
                $"Espejo: no se pudo copiar «{path ?? record.Path.ToString("x8")}» ({record.Kind}) de {_owner}" +
                (path == null ? " (aún sin nombre)" : string.Empty));
        }

        return copy;
    }

    /// <summary>
    /// Para una ruta con un tramo «nombre(Clone)» (algo que el juego creó dentro de otra pieza): el nodo dentro del prefab
    /// de ese tramo, empezando por el más profundo. Solo cuando no se encontró de otra forma (y se reintenta poco).
    /// </summary>
    private static Transform FindInSpawnedChild(string path) {
        var end = path.Length;
        while (end > 0) {
            var clone = path.LastIndexOf("(Clone)", end - 1, end, System.StringComparison.Ordinal);
            if (clone < 0) {
                return null;
            }

            var segmentEnd = path.IndexOf('/', clone);
            var segmentStart = path.LastIndexOf('/', clone) + 1;
            var segment = path.Substring(segmentStart, (segmentEnd < 0 ? path.Length : segmentEnd) - segmentStart);
            var name = HeroOwnership.StripClone(StripIndex(segment));
            var rest = segmentEnd < 0 ? null : path.Substring(segmentEnd + 1);
            if (name.Length > 0 && name != segment) {
                var found = FindInPrefabs(name, rest);
                if (found != null) {
                    return found;
                }
            }

            end = segmentStart > 0 ? segmentStart - 1 : 0;
        }

        return null;
    }

    private static int _slowCopyNotes;

    /// <summary>Para el diagnóstico: qué pieza tardó en copiarse con la pantalla a la vista (las primeras de la sesión).</summary>
    private void NoteSlowCopy(ushort rootId, uint path, long since) {
        var ms = (FrameCost.Now - since) * 1000.0 / Stopwatch.Frequency;
        if (ms < 3.0 || _slowCopyNotes >= 20) {
            return;
        }

        _slowCopyNotes++;
        _names.TryGetValue(path, out var name);
        string prefab = null;
        if (rootId != 0 && _roots.TryGetValue(rootId, out var root) && !_names.TryGetValue(root.Prefab, out prefab)) {
            prefab = root.Prefab.ToString("X8");
        }

        Log.Info($"Espejo: copiar «{name ?? path.ToString("x8")}» de {(rootId == 0 ? "Hornet" : "«" + prefab + "»")} de {_owner} " +
                 $"tardó {ms:0.0} ms");
    }

    private static string StripIndex(string segment) {
        var hash = segment.LastIndexOf('#');
        return hash > 0 ? segment.Substring(0, hash) : segment;
    }

    private Transform FindInLocalHero(uint path) {
        if (_localHero == null) {
            return null;
        }

        if (_heroMap.TryGetValue(path, out var found) && found != null) {
            return found;
        }

        // Rehacer el mapa si Hornet cambió (hijos nuevos) o hace rato
        var children = _localHero.GetComponentsInChildren<Transform>(true).Length;
        if (children == _heroMapChildren && Time.unscaledTime - _heroMapBuilt < RetryInterval) {
            return null;
        }

        _heroMapChildren = children;
        _heroMapBuilt = Time.unscaledTime;
        var since = FrameCost.Now;
        VisualAssets.MapDescendants(_localHero, _heroMap);
        FrameCost.Probe("Mirror.HeroMap", since);
        return _heroMap.TryGetValue(path, out found) ? found : null;
    }

    private static Transform FindInPrefabs(string prefabName, string path) {
        var prefabs = VisualAssets.FindPrefabs(prefabName);
        if (prefabs == null) {
            return null;
        }

        foreach (var prefab in prefabs) {
            if (prefab == null) {
                continue;
            }

            var found = string.IsNullOrEmpty(path) ? prefab.transform : VisualAssets.FindPath(prefab.transform, path);
            if (found != null) {
                return found;
            }
        }

        return null;
    }

    private void ApplyDetail(MirrorNode node, in NodeRecord record, VisualFrame frame) {
        var color = record.HasColor ? (Color) Unpack(record.Color) : Color.white;
        if (node.IsMain) {
            if (node.Tk2d != null) {
                node.Tk2d.color = color;
            }

            ApplyMaterial(node, record, frame);
            return;
        }

        var t = node.Copy.transform;
        t.localPosition = new Vector3(record.X, record.Y, record.Z);
        t.localRotation = Quaternion.Euler(0f, 0f, record.Angle);
        t.localScale = new Vector3(record.ScaleX, record.ScaleY, 1f);

        switch (record.Kind) {
            case VisualKind.Tk2d when node.Tk2d != null:
                if (record.Asset != node.Asset || record.SpriteId != node.SpriteId) {
                    var collection = VisualAssets.FindCollection(record.Asset);
                    if (collection != null && record.SpriteId < collection.spriteDefinitions.Length) {
                        node.Tk2d.SetSprite(collection, record.SpriteId);
                        node.Asset = record.Asset;
                        node.SpriteId = record.SpriteId;
                    } else {
                        VisualAssets.WarnOnce($"coll:{record.Asset:x8}", $"Espejo: colección tk2d {record.Asset:x8} no cargada en este PC");
                    }
                }

                node.Tk2d.scale = new Vector3(record.SpriteScaleX, record.SpriteScaleY, node.Tk2d.scale.z);
                node.Tk2d.color = color;
                break;
            case VisualKind.Sprite when node.Sprite != null:
                if (record.Asset != node.Asset) {
                    var sprite = VisualAssets.FindSprite(record.Asset);
                    if (sprite != null) {
                        node.Sprite.sprite = sprite;
                        node.Asset = record.Asset;
                    } else {
                        VisualAssets.WarnOnce($"sprite:{record.Asset:x8}", $"Espejo: sprite {record.Asset:x8} no cargado en este PC");
                    }
                }

                node.Sprite.flipX = record.FlipX;
                node.Sprite.flipY = record.FlipY;
                node.Sprite.color = color;
                break;
            case VisualKind.Mask when node.Mask != null:
                if (record.Asset != node.Asset) {
                    var sprite = VisualAssets.FindSprite(record.Asset);
                    if (sprite != null) {
                        node.Mask.sprite = sprite;
                        node.Asset = record.Asset;
                    }
                }

                break;
            case VisualKind.Line when node.Line != null:
                var count = Mathf.Min(record.PointCount, _points.Length);
                for (var i = 0; i < count; i++) {
                    var (x, y) = frame.Points[record.PointStart + i];
                    _points[i] = new Vector3(x, y, 0f);
                }

                node.Line.positionCount = count;
                node.Line.SetPositions(_points);
                break;
            case VisualKind.Particles when node.Particles != null:
                if (record.HasColor || node.OriginalStartColor.HasValue) {
                    var main = node.Particles.main;
                    main.startColor = record.HasColor ? color : node.OriginalStartColor ?? Color.white;
                }

                break;
        }

        ApplyMaterial(node, record, frame);
    }

    /// <summary>
    /// Estado de material: palabras clave y valores (en una instancia propia del material, o con la API de tk2d en sus
    /// sprites, que rehacen el material al cambiar de sprite) y bloque de propiedades. Sin estado, vuelve al original.
    /// </summary>
    private void ApplyMaterial(MirrorNode node, in NodeRecord record, VisualFrame frame) {
        var renderer = node.Renderer;
        if (renderer == null) {
            return;
        }

        if (!record.HasMaterial) {
            if (node.HasMaterialState || node.HasBlock) {
                ResetMaterial(node);
            }

            return;
        }

        var signature = frame.SignatureOf(record);
        if (node.HasMaterialState && signature == node.MaterialSignature) {
            return;
        }

        var complete = true;
        var tk2d = node.Tk2d as tk2dSprite;
        var shader = renderer.sharedMaterial != null ? renderer.sharedMaterial.shader : null;
        if (tk2d != null) {
            // Palabras clave: se apagan las que sobran y se encienden las nuevas
            _keywordScratch.Clear();
            for (var i = 0; i < record.KeywordCount; i++) {
                if (TryName(frame.Keywords[record.KeywordStart + i], shader, out var keyword)) {
                    _keywordScratch.Add(keyword);
                } else {
                    complete = false;
                }
            }

            foreach (var keyword in node.EnabledKeywords) {
                if (!_keywordScratch.Contains(keyword)) {
                    tk2d.DisableKeyword(keyword);
                }
            }

            foreach (var keyword in _keywordScratch) {
                if (!node.EnabledKeywords.Contains(keyword)) {
                    tk2d.EnableKeyword(keyword);
                }
            }

            node.EnabledKeywords.Clear();
            node.EnabledKeywords.AddRange(_keywordScratch);
            for (var i = 0; i < record.PropCount; i++) {
                var prop = frame.Props[record.PropStart + i];
                if (!TryName(prop.Name, shader, out var name)) {
                    complete = false;
                    continue;
                }

                var id = Shader.PropertyToID(name);
                if (!prop.IsVector) {
                    tk2d.SetFloat(id, prop.X);
                    if (!node.SetFloats.Contains(id)) {
                        node.SetFloats.Add(id);
                    }
                }

                // Los colores y vectores de un sprite tk2d no se tocan: su material puede ser el mismo objeto que el de
                // la Hornet local (la copia se instanció de ella) y se cambiaría también en ella
            }
        } else if (record.KeywordCount > 0 || record.PropCount > 0 || record.MaterialName != NameHash(node.OriginalMaterial)) {
            var source = node.OriginalMaterial;
            if (record.MaterialName != NameHash(node.OriginalMaterial)) {
                source = VisualAssets.FindMaterial(record.MaterialName) ?? source;
            }

            if (source != null) {
                if (node.Instance == null || node.Instance.shader != source.shader) {
                    if (node.Instance != null) {
                        Object.Destroy(node.Instance);
                    }

                    node.Instance = new Material(source);
                }

                _keywordScratch.Clear();
                for (var i = 0; i < record.KeywordCount; i++) {
                    if (TryName(frame.Keywords[record.KeywordStart + i], source.shader, out var keyword)) {
                        _keywordScratch.Add(keyword);
                    } else {
                        complete = false;
                    }
                }

                node.Instance.shaderKeywords = _keywordScratch.ToArray();
                for (var i = 0; i < record.PropCount; i++) {
                    var prop = frame.Props[record.PropStart + i];
                    if (!TryName(prop.Name, source.shader, out var name)) {
                        complete = false;
                        continue;
                    }

                    if (prop.IsVector) {
                        node.Instance.SetVector(name, new Vector4(prop.X, prop.Y, prop.Z, prop.W));
                    } else {
                        node.Instance.SetFloat(name, prop.X);
                    }
                }

                renderer.sharedMaterial = node.Instance;
            }
        }

        // Bloque de propiedades (destellos)
        _block.Clear();
        for (var i = 0; i < record.BlockCount; i++) {
            var prop = frame.Props[record.BlockStart + i];
            if (!TryName(prop.Name, renderer.sharedMaterial != null ? renderer.sharedMaterial.shader : null, out var name)) {
                complete = false;
                continue;
            }

            if (prop.IsVector) {
                _block.SetVector(name, new Vector4(prop.X, prop.Y, prop.Z, prop.W));
            } else {
                _block.SetFloat(name, prop.X);
            }
        }

        if (record.BlockCount > 0 || node.HasBlock) {
            renderer.SetPropertyBlock(record.BlockCount > 0 ? _block : null);
            node.HasBlock = record.BlockCount > 0;
        }

        // Si faltaba algún nombre, se vuelve a aplicar cuando llegue el siguiente detalle
        node.HasMaterialState = complete;
        node.MaterialSignature = signature;
    }

    private static void ResetMaterial(MirrorNode node) {
        var renderer = node.Renderer;
        if (node.Tk2d is tk2dSprite tk2d) {
            foreach (var keyword in node.EnabledKeywords) {
                tk2d.DisableKeyword(keyword);
            }

            // Los valores puestos vuelven a los del material original
            foreach (var id in node.SetFloats) {
                if (node.OriginalMaterial != null && node.OriginalMaterial.HasProperty(id)) {
                    tk2d.SetFloat(id, node.OriginalMaterial.GetFloat(id));
                }
            }

            node.EnabledKeywords.Clear();
            node.SetFloats.Clear();
        } else if (node.Instance != null) {
            renderer.sharedMaterial = node.OriginalMaterial;
            Object.Destroy(node.Instance);
            node.Instance = null;
        }

        if (node.HasBlock) {
            renderer.SetPropertyBlock(null);
            node.HasBlock = false;
        }

        node.HasMaterialState = false;
        node.MaterialSignature = 0;
    }

    /// <summary>Nombre por su huella: el que llegó del otro PC o, si aún no llegó, el del shader de este PC.</summary>
    private bool TryName(uint hash, Shader shader, out string name) {
        if (_names.TryGetValue(hash, out name)) {
            return true;
        }

        name = VisualAssets.ShaderName(shader, hash);
        return name != null;
    }

    private static uint NameHash(Material material) =>
        material == null ? 0 : VisualHash.Of(LocalVisuals.BaseName(material.name));

    private static void ApplyEmit(MirrorNode node, byte state) {
        var emitting = (state & 1) != 0;
        if (node.Trail != null) {
            node.Trail.emitting = emitting;
            return;
        }

        var system = node.Particles;
        if (system == null) {
            return;
        }

        var restarted = node.HasEmitState && (state >> 1) != (node.EmitState >> 1);
        if (!node.HasEmitState && emitting || restarted) {
            system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            system.Play(true);
        } else if (emitting && !system.isEmitting) {
            system.Play(true);
        } else if (!emitting && system.isEmitting) {
            system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        node.EmitState = state;
        node.HasEmitState = true;
    }

    private void ApplyVisibility(VisualFrame frame) {
        _stamp++;
        foreach (var root in frame.Roots) {
            if (root.Id != 0 && _roots.TryGetValue(root.Id, out var mirrorRoot)) {
                mirrorRoot.Seen = _stamp;
            }

            for (var i = 0; i < root.NodeCount; i++) {
                var record = frame.Nodes[root.NodeStart + i];
                var key = ((ulong) root.Id << 32) | record.Path;
                if (!_nodes.TryGetValue(key, out var node)) {
                    continue;
                }

                if (frame.FullList) {
                    node.Seen = _stamp;
                } else {
                    // Sin lista completa: lo que viene se ve, lo quitado se oculta y lo demás sigue como estaba
                    SetShown(node, !record.Removed);
                }
            }
        }

        var visible = 0;
        foreach (var node in _nodes.Values) {
            if (frame.FullList) {
                SetShown(node, node.Seen == _stamp);
            }

            if (node.Visible) {
                visible++;
            }
        }

        VisibleNodes = visible;

        // Raíces creadas que ya no se ven: fuera, con sus nodos
        _removeRoots.Clear();
        foreach (var root in _roots.Values) {
            if (root.Seen != _stamp) {
                _removeRoots.Add(root.Id);
            }
        }

        foreach (var id in _removeRoots) {
            ReleaseRoot(_roots[id]);
        }
    }

    private static void SetShown(MirrorNode node, bool show) {
        if (node.IsMain || node.Copy == null || show == node.Visible) {
            return;
        }

        node.Visible = show;
        if (node.Renderer != null) {
            node.Renderer.enabled = show;
        }

        if (!show && node.Particles != null) {
            node.Particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            node.HasEmitState = false;
        }

        if (!show && node.Trail != null) {
            node.Trail.Clear();
        }
    }

    /// <summary>Destruye una raíz (ya fuera de la lista de raíces) con sus copias y materiales propios.</summary>
    private static void DestroyRoot(MirrorRoot root) {
        foreach (var node in root.Nodes.Values) {
            if (node.Instance != null) {
                Object.Destroy(node.Instance);
            }
        }

        root.Nodes.Clear();
        if (root.GameObject != null) {
            Object.Destroy(root.GameObject);
        }
    }

    /// <summary>Lo borra todo (cambio de sala, la marioneta se va).</summary>
    public void Clear() {
        foreach (var node in _nodes.Values) {
            if (node.IsMain) {
                // Es la marioneta: vuelve a su aspecto propio
                if (node.Copy != null) {
                    ResetMaterial(node);
                }

                continue;
            }

            if (node.Copy != null) {
                Object.Destroy(node.Copy);
            }

            if (node.Instance != null) {
                Object.Destroy(node.Instance);
            }
        }

        if (_avatar != null) {
            _avatar.ExternalLook = false;
        }

        foreach (var root in _roots.Values) {
            if (root.GameObject != null) {
                Object.Destroy(root.GameObject);
            }
        }

        foreach (var stack in _rootPool.Values) {
            foreach (var root in stack) {
                DestroyRoot(root);
            }
        }

        _rootPool.Clear();
        _pooledRoots = 0;
        _prewarm.Clear();
        _prewarmedFor = null;
        _prewarmWaitSince = -1f;
        _nodes.Clear();
        _roots.Clear();
        foreach (var frame in _frames) {
            Recycle(frame);
        }

        _frames.Clear();
        _hasApplied = false;
        _appliedTick = 0;
    }

    private static Color32 Unpack(uint rgba) =>
        new((byte) (rgba >> 24), (byte) (rgba >> 16), (byte) (rgba >> 8), (byte) rgba);
}
