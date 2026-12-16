using System.Collections.Generic;
using SilksongCoop.Net;
using SilksongCoop.Session;
using UnityEngine;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Lado del que envía del espejo: cada tick recoge todo lo que se ve de Hornet (salvo su sprite principal, que va en el
/// estado del jugador) y de lo que ella creó (<see cref="HeroOwnership"/>), y lo manda. La lista de nodos visibles va
/// entera; el detalle de cada nodo, si cambió o le toca refrescarse.
/// </summary>
internal sealed class LocalVisuals {
    public const MessageType VisualsMessage = (MessageType) 42;
    public const MessageType NamesMessage = (MessageType) 43;

    /// <summary>
    /// Cada cuántos ticks se repite el detalle de un nodo aunque no cambie, por si se perdió (un tercio de segundo). Con
    /// 6 ticks, las repeticiones eran dos tercios del espejo al pelear; quien entra en la sala recibe todo el detalle de
    /// golpe (<see cref="ResetAnnouncements"/>), así que esperar a la repetición solo pasa si se pierde un paquete.
    /// </summary>
    private const int RefreshEvery = 20;

    /// <summary>
    /// Cada cuántos ticks va la lista completa de lo visible, si algo cambió desde la anterior. Entre medias, cada cuadro
    /// lleva solo lo que aparece, cambia o desaparece; si se pierde uno, la lista completa siguiente lo corrige.
    /// </summary>
    private const int FullListEvery = 6;

    /// <summary>Sin cambios desde la última lista completa, se repite cada tantos ticks (para quien llegue o la perdiera).</summary>
    private const int IdleFullListEvery = 30;

    /// <summary>Lo que solo tiene sentido en la pantalla del jugador local (la viñeta oscura alrededor de Hornet).</summary>
    private static readonly string[] ExcludedSegments = {
        "Vignette",
        // Lo que tapa la pantalla al morir («Hero Death» y sus variantes): la pantalla negra es solo de quien muere; el
        // compañero ve caer su cuerpo y sigue jugando
        "Black Wipe", "Death Flash", "Hero Death Mist Effect", "radial_uv", "blanker", "credits vignette", "Darkening waves"
    };

    /// <summary>Cada cuántos ticks se releen las palabras clave de un material (leerlas crea memoria).</summary>
    private const int KeywordRefreshTicks = 30;

    private sealed class NodeInfo {
        public Renderer Renderer;
        public Transform Transform;
        public Transform Root;
        public uint Path;
        public string PathText;
        public VisualKind Kind;
        public bool Skip;
        public tk2dBaseSprite Tk2d;
        public SpriteRenderer Sprite;
        public SpriteMask Mask;
        public ParticleSystem Particles;
        public bool Looping;
        public LineRenderer Line;
        public TrailRenderer Trail;
        public MeshFilter Filter;

        /// <summary>Material al verlo por primera vez (si cambia a otro, se manda cuál).</summary>
        public Material BaseMaterial;

        /// <summary>Antepasados bajo Hornet al verlo por primera vez (para saber qué se soltó si se suelta).</summary>
        public Transform[] Chain;

        public uint LastVisibleTick;

        public NodeRecord Last;
        public bool HasLast;
        public float LastParticleTime;
        public bool WasPlaying;
        public byte Restarts;
    }

    private readonly Dictionary<Renderer, NodeInfo> _infos = new();
    private readonly List<NodeInfo> _heroVisible = new();
    private readonly List<NodeInfo> _heroVisiblePrevious = new();
    private readonly List<Renderer> _renderers = new();
    private readonly VisualFrame _frame = new();
    private readonly HashSet<uint> _announced = new();
    private readonly List<(uint Hash, string Text)> _pendingNames = new();
    private readonly MaterialPropertyBlock _block = new();
    private readonly Vector3[] _points = new Vector3[VisualFrame.MaxPointsPerLine];
    private readonly Dictionary<Material, (uint Tick, string[] Keywords)> _keywords = new();

    private Transform _hero;
    private bool _changed;
    private uint _signature;
    private uint _lastSignature;
    private uint _lastSentTick;
    private bool _hasSent;

    /// <summary>Lo que el otro PC tiene visible según lo enviado (raíz y ruta), para saber qué desapareció.</summary>
    private HashSet<ulong> _sentVisible = new();

    private HashSet<ulong> _currentVisible = new();
    private uint _lastFullTick;
    private bool _changedSinceFull;
    private bool _forceFull;

    /// <summary>Si el cuadro que se arma lleva la lista completa (si no, solo lo que cambia).</summary>
    private bool _full;

    /// <summary>Nodos y bytes del último cuadro (diagnóstico).</summary>
    public int LastNodeCount { get; private set; }

    public int LastBytes { get; private set; }

    /// <summary>Totales desde que empezó la partida, para medir qué pesa: cuadros, nodos listados, con cambio, repetidos.</summary>
    public long StatFrames, StatBytes, StatNodes, StatChanged, StatRefreshed;

    public string DescribeStats() =>
        $"cuadros={StatFrames} bytes={StatBytes} nodos={StatNodes} cambios={StatChanged} repetidos={StatRefreshed}";

    public static void RegisterRoutes() {
        MessageRoutes.Register(VisualsMessage, Route.SameScene, reliable: false);
        MessageRoutes.Register(NamesMessage, Route.SameScene, reliable: true);
    }

    /// <summary>
    /// Alguien nuevo en la sala no conoce los nombres ya anunciados ni el detalle de cada nodo: se repiten los nombres y
    /// el siguiente cuadro lleva el detalle de todos los nodos.
    /// </summary>
    public void ResetAnnouncements() {
        _announced.Clear();
        _forceFull = true;
        foreach (var info in _infos.Values) {
            info.HasLast = false;
        }
    }

    private readonly List<Renderer> _deadRenderers = new();
    private readonly List<Material> _deadMaterials = new();

    /// <summary>
    /// Olvida las fichas de renderers y las palabras clave de materiales ya destruidos (lo creado por Hornet en salas
    /// anteriores, materiales instanciados): sin esto los dos diccionarios solo crecían durante toda la partida.
    /// Llamar al cambiar de sala.
    /// </summary>
    public void ForgetDestroyed() {
        foreach (var pair in _infos) {
            if (pair.Key == null) {
                _deadRenderers.Add(pair.Key);
            }
        }

        foreach (var renderer in _deadRenderers) {
            _infos.Remove(renderer);
        }

        foreach (var pair in _keywords) {
            if (pair.Key == null) {
                _deadMaterials.Add(pair.Key);
            }
        }

        foreach (var material in _deadMaterials) {
            _keywords.Remove(material);
        }

        _deadRenderers.Clear();
        _deadMaterials.Clear();
    }

    public void Reset() {
        _infos.Clear();
        _hasSent = false;
        _sentVisible.Clear();
        _changedSinceFull = false;
        _announced.Clear();
    }

    /// <summary>Si un renderer está en el espejo ahora mismo (para el diagnóstico).</summary>
    public bool Covers(Renderer renderer) {
        if (renderer == null || HeroOwnership.Hero == null) {
            return false;
        }

        var root = EffectiveRoot(renderer.transform);
        if (root == null) {
            return false;
        }

        if (renderer.transform == HeroOwnership.Hero) {
            return true;
        }

        var info = InfoOf(renderer, root);
        return !info.Skip;
    }

    /// <summary>Si un renderer de Hornet queda fuera del espejo a propósito (la viñeta, sub-emisoras).</summary>
    public bool Excluded(Renderer renderer) {
        if (renderer == null || HeroOwnership.Hero == null || renderer.transform == HeroOwnership.Hero) {
            return false;
        }

        var root = EffectiveRoot(renderer.transform);
        return root != null && InfoOf(renderer, root).Skip;
    }

    /// <summary>La raíz con la que viaja un nodo: Hornet si cuelga de ella (también dentro de una raíz dormida).</summary>
    private static Transform EffectiveRoot(Transform t) {
        var root = HeroOwnership.RootOf(t);
        return root != null && root != HeroOwnership.Hero && HeroOwnership.IsUnderHero(root) ? HeroOwnership.Hero : root;
    }

    /// <summary>Recoge y envía el cuadro del tick. Llamar después de enviar el estado del jugador.</summary>
    /// <summary>
    /// Tiempo por envío armando fichas de partes nuevas (<see cref="InfoOf"/>): la primera vez Hornet trae cientos a la vez
    /// (~14 ms). Las que no caben salen en el siguiente tick, que en el otro PC es un cuadro más tarde.
    /// </summary>
    private const double NewInfoBudgetMs = 2.0;

    private long _newInfoDeadline;

    public void Send(GameSession session, HeroController hero, uint tick, ushort sceneHash) {
        if (hero == null) {
            return;
        }

        _newInfoDeadline = System.Diagnostics.Stopwatch.GetTimestamp() +
                           (long) (NewInfoBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);

        var sendStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var infosBefore = _infos.Count;
        var heroTransform = hero.transform;
        if (heroTransform != _hero) {
            _hero = heroTransform;
            _infos.Clear();
        }

        _frame.Clear();
        _frame.Tick = tick;
        _frame.SceneHash = sceneHash;
        _changed = false;
        _signature = 2166136261u;
        _full = !_hasSent || _forceFull || tick - _lastFullTick >= (_changedSinceFull ? FullListEvery : IdleFullListEvery);
        _frame.FullList = _full;
        _currentVisible.Clear();

        // Hornet (su sprite principal es el nodo de ruta vacía: su color, tintes y destellos)
        _frame.BeginRoot(new RootRecord { Id = 0 });
        CollectRoot(heroTransform, tick);
        AddRemovals(0);

        // Lo que se soltó de Hornet desde el tick anterior: va aparte desde ahora
        foreach (var info in _heroVisiblePrevious) {
            DetectDetached(info);
        }

        _heroVisiblePrevious.Clear();
        _heroVisiblePrevious.AddRange(_heroVisible);
        _heroVisible.Clear();
        var heroDone = System.Diagnostics.Stopwatch.GetTimestamp();
        var ownedRoots = 0;

        // Lo que creó
        foreach (var owned in HeroOwnership.Owned) {
            if (owned.GameObject == null || !owned.GameObject.activeInHierarchy || HeroOwnership.IsDormant(owned)) {
                continue;
            }

            ownedRoots++;
            var t = owned.Transform;
            Decompose(t.localToWorldMatrix, out var position, out var angle, out var scaleX, out var scaleY);
            var root = new RootRecord {
                Id = owned.Id,
                Prefab = owned.PrefabHash,
                X = position.x,
                Y = position.y,
                Z = position.z,
                Angle = angle,
                ScaleX = scaleX,
                ScaleY = scaleY
            };
            var before = _frame.Nodes.Count;
            var visibleBefore = _currentVisible.Count;
            _frame.BeginRoot(root);
            CollectRoot(t, tick);
            if (_currentVisible.Count == visibleBefore) {
                // Nada visible: la raíz no viaja (y en el otro PC se quita entera)
                _frame.Roots.RemoveAt(_frame.Roots.Count - 1);
                _frame.Nodes.RemoveRange(before, _frame.Nodes.Count - before);
                continue;
            }

            AddRemovals(owned.Id);

            if (owned.PrefabHash != 0) {
                // Sin prefab (copia de algo de la sala) no hay nombre que mandar: con él, el otro PC volvería a buscarlo
                Announce(owned.PrefabHash, owned.PrefabName);
            }
            Mix(owned.Id);
            // Lo creado se mueve casi siempre: su sitio cuenta como cambio
            _changed = true;
        }

        LastNodeCount = _currentVisible.Count;
        var ownedDone = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_full && !_changed && _signature == _lastSignature) {
            NoteSlowSend(sendStart, heroDone, ownedDone, ownedRoots, infosBefore);
            return;
        }

        SendNames(session);
        var cursor = new VisualFrame.WriteCursor();
        var bytes = 0;
        while (!cursor.Done) {
            var writer = session.Begin(VisualsMessage);
            var start = writer.Position;
            _frame.WritePart(writer, ref cursor);
            bytes += writer.Position - start;
            session.End();
        }

        LastBytes = bytes;
        StatFrames++;
        StatBytes += bytes;
        _lastSignature = _signature;
        _lastSentTick = tick;
        _hasSent = true;
        // Tras este cuadro, el otro PC ve justo lo visible ahora (si no se pierde: la lista completa lo corrige)
        (_sentVisible, _currentVisible) = (_currentVisible, _sentVisible);
        if (_full) {
            _lastFullTick = tick;
            _changedSinceFull = false;
            _forceFull = false;
        } else {
            _changedSinceFull = true;
        }

        NoteSlowSend(sendStart, heroDone, ownedDone, ownedRoots, infosBefore);
    }

    private float _nextSlowSendLog;

    /// <summary>Un envío de 5 ms o más dice en qué se fue (cada 30 s como mucho), para saber qué partir.</summary>
    private void NoteSlowSend(long start, long heroDone, long ownedDone, int ownedRoots, int infosBefore) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var total = (now - start) * toMs;
        if (total < 5.0 || Time.unscaledTime < _nextSlowSendLog) {
            return;
        }

        _nextSlowSendLog = Time.unscaledTime + 30f;
        Util.Log.Info($"Visuales propios: {total:0.0} ms (Hornet {(heroDone - start) * toMs:0.0}, creados " +
                      $"{(ownedDone - heroDone) * toMs:0.0} en {ownedRoots} raíces, envío {(now - ownedDone) * toMs:0.0}; " +
                      $"{LastNodeCount} piezas visibles, {_infos.Count - infosBefore} fichas nuevas, lista completa {(_full ? "sí" : "no")})");
    }

    private void CollectRoot(Transform root, uint tick) {
        var inverse = root.worldToLocalMatrix;
        root.GetComponentsInChildren(false, _renderers);
        foreach (var renderer in _renderers) {
            if (renderer == null) {
                continue;
            }

            // Sin tiempo en este envío: una parte sin ficha espera al siguiente
            if ((!_infos.TryGetValue(renderer, out var known) || known.Root != root) &&
                System.Diagnostics.Stopwatch.GetTimestamp() > _newInfoDeadline) {
                continue;
            }

            var info = InfoOf(renderer, root);
            if (info.Skip || !IsVisible(info)) {
                if (info.Kind == VisualKind.Particles) {
                    info.WasPlaying = false;
                }

                continue;
            }

            var record = Build(info, inverse, tick);
            var due = !info.HasLast || (tick + info.Path) % RefreshEvery == 0;
            var changed = !info.HasLast || !SameDetail(record, info.Last);
            record.HasDetail = due || changed;
            StatNodes++;
            if (changed) {
                StatChanged++;
            } else if (due) {
                StatRefreshed++;
            }

            if (changed) {
                _changed = true;
                info.Last = record;
                info.HasLast = true;
            }

            var emitChanged = false;
            if (record.Kind is VisualKind.Particles or VisualKind.Trail && record.EmitState != info.Last.EmitState) {
                _changed = true;
                emitChanged = true;
                info.Last.EmitState = record.EmitState;
            }

            // Entre listas completas solo viaja lo que aparece o cambia (detalle o emisión)
            var key = KeyOf(_frame.Roots[_frame.Roots.Count - 1].Id, info.Path);
            _currentVisible.Add(key);
            record.Omit = !_full && !record.HasDetail && !emitChanged && _sentVisible.Contains(key);

            if (root == _hero) {
                info.LastVisibleTick = tick;
                _heroVisible.Add(info);
            }

            Mix(info.Path);
            Mix(record.EmitState);
            Announce(info.Path, info.PathText);
            _frame.AddNode(record);
        }
    }

    private static ulong KeyOf(ushort rootId, uint path) => ((ulong) rootId << 32) | path;

    /// <summary>Entre listas completas: lo que el otro PC tiene visible de esa raíz y ya no se ve se le dice quitar.</summary>
    private void AddRemovals(ushort rootId) {
        if (_full) {
            return;
        }

        foreach (var key in _sentVisible) {
            if ((ushort) (key >> 32) == rootId && !_currentVisible.Contains(key)) {
                _frame.AddNode(new NodeRecord { Path = (uint) key, Removed = true });
            }
        }
    }

    private NodeInfo InfoOf(Renderer renderer, Transform root) {
        if (_infos.TryGetValue(renderer, out var info) && info.Root == root) {
            return info;
        }

        info = new NodeInfo {
            Renderer = renderer,
            Transform = renderer.transform,
            Root = root,
            PathText = VisualAssets.PathOf(renderer.transform, root)
        };
        info.Path = VisualHash.Of(info.PathText);
        info.BaseMaterial = renderer.sharedMaterial;
        _infos[renderer] = info;
        if (root == _hero) {
            var chain = new List<Transform>();
            for (var x = info.Transform; x != null && x != root; x = x.parent) {
                chain.Add(x);
            }

            info.Chain = chain.ToArray();
        }

        info.Skip = SkipsPath(info.PathText);

        switch (renderer) {
            case ParticleSystemRenderer:
                info.Kind = VisualKind.Particles;
                info.Particles = renderer.GetComponent<ParticleSystem>();
                info.Looping = info.Particles != null && info.Particles.main.loop;
                info.Skip |= info.Particles == null || IsSubEmitter(info.Particles);
                break;
            case TrailRenderer trail:
                info.Kind = VisualKind.Trail;
                info.Trail = trail;
                break;
            case LineRenderer line:
                info.Kind = VisualKind.Line;
                info.Line = line;
                break;
            case SpriteMask mask:
                info.Kind = VisualKind.Mask;
                info.Mask = mask;
                break;
            case SpriteRenderer sprite:
                info.Kind = VisualKind.Sprite;
                info.Sprite = sprite;
                break;
            default:
                info.Tk2d = renderer.GetComponent<tk2dBaseSprite>();
                info.Kind = info.Tk2d != null ? VisualKind.Tk2d : VisualKind.Mesh;
                info.Filter = renderer.GetComponent<MeshFilter>();
                break;
        }

        return info;
    }

    /// <summary>
    /// Si un nodo visible de Hornet ya no cuelga de ella pero sigue activo, se soltó: su antepasado más alto de los que
    /// eran de Hornet pasa a ser una raíz aparte.
    /// </summary>
    private void DetectDetached(NodeInfo info) {
        var t = info.Transform;
        if (t == null || info.Chain == null || !t.gameObject.activeInHierarchy || HeroOwnership.IsUnderHero(t) ||
            HeroOwnership.RootOf(t) != null) {
            return;
        }

        Transform top = null;
        foreach (var ancestor in info.Chain) {
            if (ancestor != null && !HeroOwnership.IsUnderHero(ancestor) && t.IsChildOf(ancestor)) {
                top = ancestor;
            }
        }

        HeroOwnership.RegisterDetached(top ?? t);
    }

    /// <summary>Si una ruta queda fuera del espejo a propósito (<see cref="ExcludedSegments"/>).</summary>
    public static bool SkipsPath(string pathText) {
        foreach (var segment in pathText.Split('/')) {
            foreach (var excluded in ExcludedSegments) {
                if (segment.StartsWith(excluded, System.StringComparison.Ordinal)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Tipo de nodo de un renderer, como lo envía el espejo; null si no se envía (partículas sin sistema o sub-emisoras).
    /// </summary>
    public static VisualKind? KindOf(Renderer renderer) {
        switch (renderer) {
            case ParticleSystemRenderer:
                var system = renderer.GetComponent<ParticleSystem>();
                return system == null || IsSubEmitter(system) ? null : VisualKind.Particles;
            case TrailRenderer:
                return VisualKind.Trail;
            case LineRenderer:
                return VisualKind.Line;
            case SpriteMask:
                return VisualKind.Mask;
            case SpriteRenderer:
                return VisualKind.Sprite;
            default:
                return renderer.GetComponent<tk2dBaseSprite>() != null ? VisualKind.Tk2d : VisualKind.Mesh;
        }
    }

    /// <summary>Una sub-emisora la dispara su sistema padre (la copia del padre lleva la suya).</summary>
    private static bool IsSubEmitter(ParticleSystem system) {
        for (var x = system.transform.parent; x != null; x = x.parent) {
            var parent = x.GetComponent<ParticleSystem>();
            if (parent == null) {
                continue;
            }

            var subs = parent.subEmitters;
            for (var i = 0; i < subs.subEmittersCount; i++) {
                if (subs.GetSubEmitterSystem(i) == system) {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsVisible(NodeInfo info) {
        var renderer = info.Renderer;
        if (!renderer.enabled || renderer.forceRenderingOff) {
            return false;
        }

        switch (info.Kind) {
            case VisualKind.Particles:
                return info.Particles.isPlaying || info.Particles.particleCount > 0;
            case VisualKind.Trail:
                return info.Trail.emitting || info.Trail.positionCount > 0;
            case VisualKind.Line:
                return info.Line.positionCount > 0;
            case VisualKind.Tk2d:
                return info.Tk2d.Collection != null && info.Tk2d.color.a > 0f;
            case VisualKind.Sprite:
                return info.Sprite.sprite != null && info.Sprite.color.a > 0f;
            case VisualKind.Mask:
                return info.Mask.sprite != null;
            default:
                return info.Filter == null || info.Filter.sharedMesh != null;
        }
    }

    private NodeRecord Build(NodeInfo info, Matrix4x4 rootInverse, uint tick) {
        var record = new NodeRecord { Path = info.Path, Kind = info.Kind };
        Decompose(rootInverse * info.Transform.localToWorldMatrix, out var position, out var angle, out var scaleX,
            out var scaleY);
        record.X = position.x;
        record.Y = position.y;
        record.Z = position.z;
        record.Angle = angle;
        record.ScaleX = scaleX;
        record.ScaleY = scaleY;

        switch (info.Kind) {
            case VisualKind.Tk2d:
                record.Asset = VisualAssets.HashOf(info.Tk2d.Collection);
                record.SpriteId = (ushort) Mathf.Clamp(info.Tk2d.spriteId, 0, ushort.MaxValue);
                record.SpriteScaleX = info.Tk2d.scale.x;
                record.SpriteScaleY = info.Tk2d.scale.y;
                SetColor(ref record, info.Tk2d.color);
                break;
            case VisualKind.Sprite:
                record.Asset = VisualAssets.HashOf(info.Sprite.sprite);
                record.FlipX = info.Sprite.flipX;
                record.FlipY = info.Sprite.flipY;
                SetColor(ref record, info.Sprite.color);
                break;
            case VisualKind.Mask:
                record.Asset = VisualAssets.HashOf(info.Mask.sprite);
                break;
            case VisualKind.Particles:
                var system = info.Particles;
                var playing = system.isPlaying;
                if (playing && (!info.WasPlaying || !info.Looping && system.time < info.LastParticleTime - 0.0001f)) {
                    info.Restarts = (byte) ((info.Restarts + 1) & 0x7F);
                }

                info.WasPlaying = playing;
                info.LastParticleTime = system.time;
                record.EmitState = (byte) ((system.isEmitting ? 1 : 0) | (info.Restarts << 1));
                // El tinte de las partículas (veneno, por ejemplo) va en su color inicial
                var startColor = system.main.startColor;
                if (startColor.mode == ParticleSystemGradientMode.Color) {
                    SetColor(ref record, startColor.color);
                }

                break;
            case VisualKind.Trail:
                record.EmitState = (byte) (info.Trail.emitting ? 1 : 0);
                break;
            case VisualKind.Line:
                var line = info.Line;
                var count = line.GetPositions(_points);
                record.PointStart = _frame.Points.Count;
                record.PointCount = count;
                var toLocal = info.Transform.worldToLocalMatrix;
                for (var i = 0; i < count; i++) {
                    var p = line.useWorldSpace ? toLocal.MultiplyPoint3x4(_points[i]) : _points[i];
                    _frame.Points.Add((p.x, p.y));
                }

                break;
        }

        CaptureMaterial(info, ref record, tick);
        return record;
    }

    private static void SetColor(ref NodeRecord record, Color color) {
        var c = (Color32) color;
        if (c.r == 255 && c.g == 255 && c.b == 255 && c.a == 255) {
            return;
        }

        record.HasColor = true;
        record.Color = Pack(c);
    }

    /// <summary>
    /// Estado de material del nodo, sin lista de efectos: si el material es una instancia (alguien le cambió palabras
    /// clave o valores, como el tinte de veneno), otro distinto del de origen, o el renderer tiene bloque de propiedades
    /// (destellos), se mandan su nombre, sus palabras clave, los valores distintos de los del shader y los del bloque.
    /// </summary>
    private void CaptureMaterial(NodeInfo info, ref NodeRecord record, uint tick) {
        var renderer = info.Renderer;
        var material = renderer.sharedMaterial;
        if (material == null) {
            return;
        }

        var instance = material.GetInstanceID() < 0;
        var swapped = material != info.BaseMaterial &&
                      (info.BaseMaterial == null || BaseName(material.name) != BaseName(info.BaseMaterial.name));
        var hasBlock = renderer.HasPropertyBlock();
        if (!instance && !swapped && !hasBlock) {
            return;
        }

        var name = BaseName(material.name);
        record.MaterialName = VisualHash.Of(name);
        Announce(record.MaterialName, name);
        var shader = material.shader;
        var count = shader != null ? shader.GetPropertyCount() : 0;

        record.KeywordStart = _frame.Keywords.Count;
        record.PropStart = _frame.Props.Count;
        if (instance) {
            if (!_keywords.TryGetValue(material, out var cached) || tick - cached.Tick >= KeywordRefreshTicks) {
                cached = (tick, material.shaderKeywords);
                _keywords[material] = cached;
            }

            foreach (var keyword in cached.Keywords) {
                if (record.KeywordCount >= VisualFrame.MaxKeywords) {
                    break;
                }

                var hash = VisualHash.Of(keyword);
                Announce(hash, keyword);
                _frame.Keywords.Add(hash);
                record.KeywordCount++;
            }

            for (var i = 0; i < count && record.PropCount < VisualFrame.MaxProps; i++) {
                var id = shader.GetPropertyNameId(i);
                switch (shader.GetPropertyType(i)) {
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        var value = material.GetFloat(id);
                        if (Mathf.Abs(value - shader.GetPropertyDefaultFloatValue(i)) > 1e-4f) {
                            AddProp(shader.GetPropertyName(i), false, new Vector4(value, 0f, 0f, 0f));
                            record.PropCount++;
                        }

                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        var vector = material.GetVector(id);
                        if ((vector - shader.GetPropertyDefaultVectorValue(i)).sqrMagnitude > 1e-8f) {
                            AddProp(shader.GetPropertyName(i), true, vector);
                            record.PropCount++;
                        }

                        break;
                }
            }
        }

        record.BlockStart = _frame.Props.Count;
        if (hasBlock) {
            renderer.GetPropertyBlock(_block);
            for (var i = 0; i < count && record.BlockCount < VisualFrame.MaxProps; i++) {
                var id = shader.GetPropertyNameId(i);
                switch (shader.GetPropertyType(i)) {
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        if (_block.HasFloat(id)) {
                            AddProp(shader.GetPropertyName(i), false, new Vector4(_block.GetFloat(id), 0f, 0f, 0f));
                            record.BlockCount++;
                        }

                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        if (_block.HasColor(id)) {
                            AddProp(shader.GetPropertyName(i), true, _block.GetColor(id));
                            record.BlockCount++;
                        }

                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        if (_block.HasVector(id)) {
                            AddProp(shader.GetPropertyName(i), true, _block.GetVector(id));
                            record.BlockCount++;
                        }

                        break;
                }
            }
        }

        record.HasMaterial = instance || swapped || record.BlockCount > 0;
        record.MaterialSignature = record.HasMaterial ? _frame.SignatureOf(record) : 0;
    }

    private void AddProp(string name, bool isVector, Vector4 value) {
        var hash = VisualHash.Of(name);
        Announce(hash, name);
        _frame.Props.Add(new MaterialProp { Name = hash, IsVector = isVector, X = value.x, Y = value.y, Z = value.z, W = value.w });
    }

    /// <summary>Nombre del material sin lo que añaden Unity y tk2d a sus copias.</summary>
    public static string BaseName(string name) {
        if (string.IsNullOrEmpty(name)) {
            return string.Empty;
        }

        foreach (var suffix in new[] { " (Instance)", " (using keywords)" }) {
            while (name.EndsWith(suffix, System.StringComparison.Ordinal)) {
                name = name.Substring(0, name.Length - suffix.Length);
            }
        }

        return name;
    }

    private static uint Pack(Color32 c) => ((uint) c.r << 24) | ((uint) c.g << 16) | ((uint) c.b << 8) | c.a;

    private static bool SameDetail(in NodeRecord a, in NodeRecord b) {
        const float eps = 1f / 512f;
        return a.Kind == b.Kind && Mathf.Abs(a.X - b.X) < eps && Mathf.Abs(a.Y - b.Y) < eps && Mathf.Abs(a.Z - b.Z) < eps &&
               Mathf.Abs(Mathf.DeltaAngle(a.Angle, b.Angle)) < 0.01f && Mathf.Abs(a.ScaleX - b.ScaleX) < 0.001f &&
               Mathf.Abs(a.ScaleY - b.ScaleY) < 0.001f && a.Asset == b.Asset && a.SpriteId == b.SpriteId &&
               Mathf.Abs(a.SpriteScaleX - b.SpriteScaleX) < 0.001f && Mathf.Abs(a.SpriteScaleY - b.SpriteScaleY) < 0.001f &&
               a.FlipX == b.FlipX && a.FlipY == b.FlipY && a.HasColor == b.HasColor && a.Color == b.Color &&
               a.HasMaterial == b.HasMaterial && a.MaterialSignature == b.MaterialSignature && a.Kind != VisualKind.Line;
    }

    /// <summary>Matriz 2D → posición, giro y escala con signo (el reflejo va en Y).</summary>
    public static void Decompose(Matrix4x4 m, out Vector3 position, out float angle, out float scaleX, out float scaleY) {
        position = m.GetColumn(3);
        var a = m.m00;
        var b = m.m10;
        var c = m.m01;
        var d = m.m11;
        scaleX = Mathf.Sqrt(a * a + b * b);
        angle = scaleX > 1e-6f ? Mathf.Atan2(b, a) * Mathf.Rad2Deg : 0f;
        var det = a * d - b * c;
        scaleY = Mathf.Sqrt(c * c + d * d) * (det < 0f ? -1f : 1f);
    }

    private void Mix(uint value) => _signature = (_signature ^ value) * 16777619u;

    private void Announce(uint hash, string text) {
        if (!_announced.Add(hash)) {
            return;
        }

        text ??= string.Empty;
        // La huella es del texto entero: recortado, el otro PC lo guardaría con un texto que no es el suyo y no encontraría
        // la ruta ni el prefab. Lo que no cabe entero no se anuncia (no pasa con rutas normales)
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
        if (bytes > MaxNameBytes) {
            if (!_warnedLongName) {
                _warnedLongName = true;
                Util.Log.Warn($"Espejo: nombre demasiado largo para enviarlo ({bytes} bytes), no se anuncia: …{text.Substring(text.Length - 80)}");
            }

            return;
        }

        _pendingNames.Add((hash, text));
    }

    /// <summary>Bytes (UTF-8) como mucho de un nombre anunciado; el que lee (PlayerSync.OnVisualNames) usa el mismo límite.</summary>
    public const int MaxNameBytes = 600;

    private static bool _warnedLongName;

    private void SendNames(GameSession session) {
        var index = 0;
        while (index < _pendingNames.Count) {
            var writer = session.Begin(NamesMessage);
            var countPosition = writer.Position;
            writer.WriteByte(0);
            var count = 0;
            while (index < _pendingNames.Count && count < 255) {
                var (hash, text) = _pendingNames[index];
                var bytes = System.Text.Encoding.UTF8.GetByteCount(text);
                // La huella, la longitud (varint de hasta 2 bytes para MaxNameBytes) y el texto
                if (writer.Remaining < 4 + 2 + bytes) {
                    break;
                }

                writer.WriteUInt(hash);
                writer.WriteString(text);
                index++;
                count++;
            }

            var end = writer.Position;
            writer.Seek(countPosition);
            writer.WriteByte((byte) count);
            writer.Seek(end);
            session.End();
            if (count == 0) {
                // Ni uno cabe (no debería pasar): se descarta para no quedarse en bucle
                index++;
            }
        }

        _pendingNames.Clear();
    }
}
