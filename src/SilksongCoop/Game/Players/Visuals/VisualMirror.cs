using System.Collections.Generic;
using SilksongCoop.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Lado del que dibuja del espejo, uno por jugador remoto: guarda los cuadros que llegan y, al tick de dibujo de su
/// marioneta, enciende las copias de lo que se ve con su sitio, sprite, color y destello, y apaga las demás. Los cuadros
/// intermedios se recorren en orden para no perder un cambio de detalle.
/// </summary>
internal sealed class VisualMirror {
    private const int MaxFrames = 48;

    /// <summary>Si en tanto tiempo no se pudo crear un nodo, se vuelve a intentar (pudo llegar su nombre o cargarse).</summary>
    private const float RetryInterval = 2f;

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
        public bool Flashing;
        public uint Asset;
        public int SpriteId = -1;
    }

    private sealed class MirrorRoot {
        public ushort Id;
        public uint Prefab;
        public GameObject GameObject;
        public int Seen;
    }

    private readonly List<VisualFrame> _frames = new();
    private readonly Stack<VisualFrame> _pool = new();
    private readonly Dictionary<ulong, MirrorNode> _nodes = new();
    private readonly Dictionary<ushort, MirrorRoot> _roots = new();
    private readonly Dictionary<uint, string> _names;
    private readonly Dictionary<uint, Transform> _heroMap = new();
    private readonly List<ulong> _removeNodes = new();
    private readonly List<ushort> _removeRoots = new();
    private readonly MaterialPropertyBlock _block = new();
    private readonly Vector3[] _points = new Vector3[VisualFrame.MaxPointsPerLine];
    private readonly string _owner;

    private static readonly int FlashAmountId = Shader.PropertyToID("_FlashAmount");
    private static readonly int FlashColorId = Shader.PropertyToID("_FlashColor");

    private Transform _body;
    private Transform _localHero;
    private float _heroMapBuilt = -100f;
    private int _heroMapChildren = -1;
    private uint _appliedTick;
    private bool _hasApplied;
    private int _stamp;

    /// <summary>Color y destello del sprite principal en el último cuadro (null si no hay cuadros).</summary>
    public Color32? MainColor { get; private set; }

    public float MainFlash { get; private set; }
    public Color MainFlashColor { get; private set; }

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
        VisualFrame.ReadHeader(reader, out var tick, out var scene, out var part, out var last);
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
    public void Apply(double renderTick, Transform body, Transform localHero) {
        _body = body;
        _localHero = localHero;
        VisualFrame latest = null;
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

            ApplyDetails(frame);
            latest = frame;
        }

        if (latest != null) {
            ApplyVisibility(latest);
            _appliedTick = latest.Tick;
            _hasApplied = true;
        }

        for (var i = 0; i < consumed; i++) {
            Recycle(_frames[i]);
        }

        if (consumed > 0) {
            _frames.RemoveRange(0, consumed);
        }
    }

    private void ApplyDetails(VisualFrame frame) {
        foreach (var root in frame.Roots) {
            var parent = root.Id == 0 ? _body : PlaceRoot(root);
            if (root.Id == 0) {
                MainColor = root.HasMainColor ? Unpack(root.MainColor) : new Color32(255, 255, 255, 255);
                MainFlash = root.HasMainFlash ? root.MainFlashAmount / 255f : 0f;
                MainFlashColor = root.HasMainFlash ? UnpackRgb(root.MainFlashColor) : Color.white;
            }

            if (parent == null) {
                continue;
            }

            for (var i = 0; i < root.NodeCount; i++) {
                var record = frame.Nodes[root.NodeStart + i];
                var node = NodeFor(root.Id, record, parent);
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

    private Transform PlaceRoot(in RootRecord record) {
        if (!_roots.TryGetValue(record.Id, out var root) || root.GameObject == null || root.Prefab != record.Prefab) {
            if (root?.GameObject != null) {
                DestroyRoot(root);
            }

            root = new MirrorRoot {
                Id = record.Id,
                Prefab = record.Prefab,
                GameObject = new GameObject($"SilksongCoop espejo {_owner} #{record.Id}")
            };
            _roots[record.Id] = root;
        }

        var t = root.GameObject.transform;
        t.position = new Vector3(record.X, record.Y, record.Z);
        t.rotation = Quaternion.Euler(0f, 0f, record.Angle);
        t.localScale = new Vector3(record.ScaleX, record.ScaleY, 1f);
        return t;
    }

    private MirrorNode NodeFor(ushort rootId, in NodeRecord record, Transform parent) {
        var key = ((ulong) rootId << 32) | record.Path;
        if (_nodes.TryGetValue(key, out var node)) {
            if (node.Copy != null || node.Failed && Time.unscaledTime - node.FailedAt < RetryInterval) {
                return node;
            }
        } else {
            node = new MirrorNode { Key = key, RootId = rootId, Path = record.Path, Kind = record.Kind };
            _nodes[key] = node;
        }

        node.Kind = record.Kind;
        node.Copy = CreateCopy(rootId, record, parent);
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
        } else if (_roots.TryGetValue(rootId, out var root) && _names.TryGetValue(root.Prefab, out var prefabName) &&
                   path != null) {
            source = FindInPrefabs(prefabName, path);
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
        VisualAssets.MapDescendants(_localHero, _heroMap);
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
        var t = node.Copy.transform;
        t.localPosition = new Vector3(record.X, record.Y, record.Z);
        t.localRotation = Quaternion.Euler(0f, 0f, record.Angle);
        t.localScale = new Vector3(record.ScaleX, record.ScaleY, 1f);
        var color = record.HasColor ? (Color) Unpack(record.Color) : Color.white;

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
        }

        if (node.Renderer != null) {
            if (record.HasFlash) {
                node.Renderer.GetPropertyBlock(_block);
                _block.SetFloat(FlashAmountId, record.FlashAmount / 255f);
                _block.SetColor(FlashColorId, UnpackRgb(record.FlashColor));
                node.Renderer.SetPropertyBlock(_block);
                node.Flashing = true;
            } else if (node.Flashing) {
                node.Renderer.GetPropertyBlock(_block);
                _block.SetFloat(FlashAmountId, 0f);
                node.Renderer.SetPropertyBlock(_block);
                node.Flashing = false;
            }
        }
    }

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
        var visible = 0;
        foreach (var root in frame.Roots) {
            if (root.Id != 0 && _roots.TryGetValue(root.Id, out var mirrorRoot)) {
                mirrorRoot.Seen = _stamp;
            }

            for (var i = 0; i < root.NodeCount; i++) {
                var key = ((ulong) root.Id << 32) | frame.Nodes[root.NodeStart + i].Path;
                if (_nodes.TryGetValue(key, out var node)) {
                    node.Seen = _stamp;
                }
            }
        }

        foreach (var node in _nodes.Values) {
            var show = node.Seen == _stamp;
            if (show) {
                visible++;
            }

            if (node.Copy == null || show == node.Visible) {
                continue;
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

        VisibleNodes = visible;

        // Raíces creadas que ya no se ven: fuera, con sus nodos
        _removeRoots.Clear();
        foreach (var root in _roots.Values) {
            if (root.Seen != _stamp) {
                _removeRoots.Add(root.Id);
            }
        }

        foreach (var id in _removeRoots) {
            DestroyRoot(_roots[id]);
        }
    }

    private void DestroyRoot(MirrorRoot root) {
        _removeNodes.Clear();
        foreach (var pair in _nodes) {
            if (pair.Value.RootId == root.Id) {
                _removeNodes.Add(pair.Key);
            }
        }

        foreach (var key in _removeNodes) {
            _nodes.Remove(key);
        }

        if (root.GameObject != null) {
            Object.Destroy(root.GameObject);
        }

        _roots.Remove(root.Id);
    }

    /// <summary>Lo borra todo (cambio de sala, la marioneta se va).</summary>
    public void Clear() {
        foreach (var node in _nodes.Values) {
            if (node.Copy != null) {
                Object.Destroy(node.Copy);
            }
        }

        foreach (var root in _roots.Values) {
            if (root.GameObject != null) {
                Object.Destroy(root.GameObject);
            }
        }

        _nodes.Clear();
        _roots.Clear();
        foreach (var frame in _frames) {
            Recycle(frame);
        }

        _frames.Clear();
        _hasApplied = false;
        _appliedTick = 0;
        MainColor = null;
        MainFlash = 0f;
    }

    private static Color32 Unpack(uint rgba) =>
        new((byte) (rgba >> 24), (byte) (rgba >> 16), (byte) (rgba >> 8), (byte) rgba);

    private static Color UnpackRgb(uint rgb) =>
        new Color32((byte) (rgb >> 16), (byte) (rgb >> 8), (byte) rgb, 255);
}
