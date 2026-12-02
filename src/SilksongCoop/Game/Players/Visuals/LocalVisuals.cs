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

    /// <summary>Cada cuántos ticks se repite el detalle de un nodo aunque no cambie (por si se perdió).</summary>
    private const int RefreshEvery = 6;

    /// <summary>Si nada cambió, se repite el cuadro cada tantos ticks (para que se sepa que sigue igual).</summary>
    private const int IdleResendTicks = 6;

    /// <summary>Lo que solo tiene sentido en la pantalla del jugador local (la viñeta oscura alrededor de Hornet).</summary>
    private static readonly string[] ExcludedSegments = { "Vignette" };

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

    /// <summary>Nodos y bytes del último cuadro (diagnóstico).</summary>
    public int LastNodeCount { get; private set; }

    public int LastBytes { get; private set; }

    public static void RegisterRoutes() {
        MessageRoutes.Register(VisualsMessage, Route.SameScene, reliable: false);
        MessageRoutes.Register(NamesMessage, Route.SameScene, reliable: true);
    }

    /// <summary>Alguien nuevo puede no conocer los nombres ya anunciados: se repiten.</summary>
    public void ResetAnnouncements() => _announced.Clear();

    public void Reset() {
        _infos.Clear();
        _hasSent = false;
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
    public void Send(GameSession session, HeroController hero, uint tick, ushort sceneHash) {
        if (hero == null) {
            return;
        }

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

        // Hornet (su sprite principal es el nodo de ruta vacía: su color, tintes y destellos)
        _frame.BeginRoot(new RootRecord { Id = 0 });
        CollectRoot(heroTransform, tick);

        // Lo que se soltó de Hornet desde el tick anterior: va aparte desde ahora
        foreach (var info in _heroVisiblePrevious) {
            DetectDetached(info);
        }

        _heroVisiblePrevious.Clear();
        _heroVisiblePrevious.AddRange(_heroVisible);
        _heroVisible.Clear();

        // Lo que creó
        foreach (var owned in HeroOwnership.Owned) {
            if (owned.GameObject == null || !owned.GameObject.activeInHierarchy || HeroOwnership.IsDormant(owned)) {
                continue;
            }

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
            _frame.BeginRoot(root);
            CollectRoot(t, tick);
            if (_frame.Nodes.Count == before) {
                // Nada visible: la raíz no viaja
                _frame.Roots.RemoveAt(_frame.Roots.Count - 1);
                continue;
            }

            Announce(owned.PrefabHash, owned.PrefabName);
            Mix(owned.Id);
            // Lo creado se mueve casi siempre: su sitio cuenta como cambio
            _changed = true;
        }

        LastNodeCount = _frame.Nodes.Count;
        if (_hasSent && !_changed && _signature == _lastSignature && tick - _lastSentTick < IdleResendTicks) {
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
        _lastSignature = _signature;
        _lastSentTick = tick;
        _hasSent = true;
    }

    private void CollectRoot(Transform root, uint tick) {
        var inverse = root.worldToLocalMatrix;
        root.GetComponentsInChildren(false, _renderers);
        foreach (var renderer in _renderers) {
            if (renderer == null) {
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
            if (changed) {
                _changed = true;
                info.Last = record;
                info.HasLast = true;
            }

            if (record.Kind is VisualKind.Particles or VisualKind.Trail && record.EmitState != info.Last.EmitState) {
                _changed = true;
                info.Last.EmitState = record.EmitState;
            }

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
        if (_announced.Add(hash)) {
            _pendingNames.Add((hash, text ?? string.Empty));
        }
    }

    private void SendNames(GameSession session) {
        var index = 0;
        while (index < _pendingNames.Count) {
            var writer = session.Begin(NamesMessage);
            var countPosition = writer.Position;
            writer.WriteByte(0);
            var count = 0;
            while (index < _pendingNames.Count && count < 255) {
                var (hash, text) = _pendingNames[index];
                if (text.Length > 200) {
                    text = text.Substring(text.Length - 200);
                }

                // Cota por lo alto: UTF-8 de hasta 3 bytes por carácter, más la longitud y la huella
                if (writer.Remaining < 4 + 2 + text.Length * 3) {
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
