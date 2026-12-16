using System;
using System.Collections.Generic;
using System.Text;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Los dobles de Hornet de las escenas. En algunas escenas el juego esconde a Hornet y dibuja en su sitio un objeto de la
/// sala con sus animaciones: «Dice Hornet» al jugar a los dados (sprite animado de tk2d), «Hornet Ritual End» al
/// despertar del ritual (un <c>Animator</c> de Unity con el sprite en un hijo), «Hornet Dummy» en la Viuda o la Primera
/// Pecadora. La marioneta copia que Hornet está escondida y desaparecía: el compañero no veía nada mientras el otro jugaba.
/// <list type="bullet">
/// <item>En el PC de quien juega: mientras su Hornet no se dibuja, se busca un doble activo cerca (un objeto de la sala con
/// animación y «Hornet» en el nombre, que se dibuje él o algún hijo, y que no sea Hornet ni una marioneta) y se manda a la
/// sala cada poco: su ruta, dónde está, hacia dónde mira y su animación (clip y cuadro de tk2d, o estado y tiempo del
/// <c>Animator</c>). Al acabar, un aviso de fin.</item>
/// <item>En los demás: se crea una copia solo visual del mismo objeto de su sala (sprites y animación, sin FSM, sin
/// colisiones, partículas ni sonido), ahí y con la misma animación, y se borra al acabar. Encender el de la sala no servía:
/// su padre suele estar apagado y encenderlo pondría en marcha la escena (el juego de dados) en ese PC. Si la Hornet de este
/// PC también está escondida (las dos en su propia escena, como el final de la Viuda), no se muestra.</item>
/// </list>
/// </summary>
internal sealed class StandInSync {
    /// <summary>El doble de Hornet de un jugador: dónde está y qué hace, o que ya no hay (jugador → su sala).</summary>
    public const MessageType Message = (MessageType) 113;

    private const byte KindPose = 0;
    private const byte KindEnd = 1;

    /// <summary>Cómo se anima el doble: sprite de tk2d (clip y cuadro) o <c>Animator</c> (estado y tiempo).</summary>
    private const byte AnimTk2d = 0;

    private const byte AnimUnity = 1;

    private const int MaxPathBytes = 400;
    private const int MaxClipBytes = 96;

    /// <summary>Cada cuánto se manda el doble (y cada cuánto se busca uno si Hornet está escondida).</summary>
    private const float SendInterval = 1f / 15f;

    /// <summary>Lo más lejos de Hornet que puede estar su doble.</summary>
    private const float MaxDistance = 12f;

    /// <summary>Sin noticias de un doble remoto en este tiempo, se quita.</summary>
    private const float RemoteTimeout = 2f;

    private sealed class Remote {
        /// <summary>La copia visual (raíz propia del mod).</summary>
        public GameObject Copy;

        public tk2dSpriteAnimator Tk2d;
        public Animator Animator;
        public float LastAt;
        public string Path;
    }

    private GameSession _session;
    private GameObject _local;
    private string _localPath;
    private float _nextSend;

    /// <summary>
    /// Cuándo se puede volver a buscar el doble propio o el de un compañero que no apareció. Buscarlo recorre la sala entera
    /// y se hacía con cada envío (15 por segundo) mientras Hornet seguía escondida sin doble (caída en lava o en un peligro).
    /// </summary>
    private float _nextLocalFind;

    private readonly Dictionary<string, float> _missedPaths = new();

    private const float RetryFind = 1f;
    private int _sent;
    private int _shown;
    private readonly Dictionary<ushort, Remote> _remotes = new();

    static StandInSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: false);
        RoomIndex.Track<tk2dSpriteAnimator>();
        RoomIndex.Track<Animator>();
    }

    public void Attach(GameSession session) {
        _session = session;
        _local = null;
        _localPath = null;
        _remotes.Clear();
        session.On(Message, OnMessage);
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerLeft -= OnPlayerLeft;
        }

        foreach (var remote in _remotes.Values) {
            Remove(remote);
        }

        _remotes.Clear();
        _session = null;
        _local = null;
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_remotes.TryGetValue(player.Id, out var remote)) {
            Remove(remote);
            _remotes.Remove(player.Id);
        }
    }

    /// <summary>Cada frame, con la sala de ahora.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        var now = Time.unscaledTime;
        // Los dobles remotos que dejaron de llegar (salió de la sala, se cortó la red) se quitan
        List<ushort> stale = null;
        foreach (var pair in _remotes) {
            if (now - pair.Value.LastAt > RemoteTimeout || pair.Value.Copy == null) {
                (stale ??= new List<ushort>()).Add(pair.Key);
            }
        }

        if (stale != null) {
            foreach (var id in stale) {
                Remove(_remotes[id]);
                _remotes.Remove(id);
            }
        }

        if (now < _nextSend || !_session.CanSend) {
            return;
        }

        _nextSend = now + SendInterval;
        var hero = HeroController.instance;
        if (!HeroHidden(hero)) {
            EndLocal();
            return;
        }

        if ((_local == null || !_local.activeInHierarchy || !Drawn(_local)) && now >= _nextLocalFind) {
            var found = FindStandIn(hero);
            if (found == null) {
                _nextLocalFind = now + RetryFind;
            }

            if (found != _local) {
                EndLocal();
                _local = found;
                _localPath = found != null ? LootSeeds.RoomPath(found.transform) : null;
                if (found != null) {
                    Log.Info($"Doble de Hornet: {_localPath} la sustituye en {scene}; se muestra a la sala");
                }
            }
        }

        if (_local != null && _localPath != null && Fits(_localPath)) {
            SendPose(_local, _localPath);
        }
    }

    private static bool HeroHidden(HeroController hero) {
        if (hero == null) {
            return false;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.IsInSceneTransition || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return false;
        }

        var renderer = hero.GetComponent<MeshRenderer>();
        return renderer != null && !renderer.enabled;
    }

    /// <summary>Si el objeto o alguno de sus hijos activos se dibuja.</summary>
    private static bool Drawn(GameObject go) {
        foreach (var renderer in go.GetComponentsInChildren<Renderer>(false)) {
            if (renderer != null && renderer.enabled && !(renderer is ParticleSystemRenderer)) {
                return true;
            }
        }

        return false;
    }

    private static readonly List<tk2dSpriteAnimator> AnimatorFound = new();
    private static readonly List<Animator> UnityAnimatorFound = new();

    /// <summary>
    /// Un doble activo cerca de Hornet: objeto de la sala con animación (tk2d o <c>Animator</c>), «Hornet» en el nombre y
    /// que se dibuja.
    /// </summary>
    private static GameObject FindStandIn(HeroController hero) {
        GameObject best = null;
        var bestDistance = MaxDistance;
        void Consider(Component c) {
            if (c == null || c.name.IndexOf("Hornet", StringComparison.OrdinalIgnoreCase) < 0 ||
                c.transform.IsChildOf(hero.transform) || IsPuppet(c.transform) || !Drawn(c.gameObject)) {
                return;
            }

            var distance = Vector2.Distance(c.transform.position, hero.transform.position);
            if (distance < bestDistance) {
                best = c.gameObject;
                bestDistance = distance;
            }
        }

        foreach (var animator in RoomIndex.Active(AnimatorFound)) {
            Consider(animator);
        }

        foreach (var animator in RoomIndex.Active(UnityAnimatorFound)) {
            Consider(animator);
        }

        return best;
    }

    private static bool IsPuppet(Transform t) {
        for (var p = t; p != null; p = p.parent) {
            if (p.name.StartsWith("SilksongCoop", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    private static bool Fits(string path) => path.Length > 0 && Encoding.UTF8.GetByteCount(path) <= MaxPathBytes;

    private void SendPose(GameObject standIn, string path) {
        var t = standIn.transform;
        var writer = _session.Begin(Message);
        writer.WriteByte(KindPose);
        writer.WriteString(LootSeeds.SceneName());
        writer.WriteString(path);
        writer.WriteFloat(t.position.x);
        writer.WriteFloat(t.position.y);
        // La escala en el mundo: la copia de los demás PC no tiene padre
        writer.WriteFloat(t.lossyScale.x);
        var tk2d = standIn.GetComponent<tk2dSpriteAnimator>();
        if (tk2d != null) {
            var clip = tk2d.CurrentClip?.name ?? string.Empty;
            writer.WriteByte(AnimTk2d);
            writer.WriteString(Encoding.UTF8.GetByteCount(clip) <= MaxClipBytes ? clip : string.Empty);
            writer.WriteUShort((ushort) Mathf.Clamp(tk2d.CurrentFrame, 0, ushort.MaxValue));
        } else {
            var animator = standIn.GetComponent<Animator>();
            var info = animator != null && animator.isActiveAndEnabled ? animator.GetCurrentAnimatorStateInfo(0) : default;
            var sprite = standIn.GetComponentInChildren<SpriteRenderer>(false);
            var spriteName = sprite != null && sprite.sprite != null ? sprite.sprite.name : string.Empty;
            writer.WriteByte(AnimUnity);
            writer.WriteInt(info.fullPathHash);
            writer.WriteFloat(info.normalizedTime);
            // La escena lo pausa a veces (Hornet tumbada antes de despertar): la copia también
            writer.WriteFloat(animator != null ? animator.speed : 1f);
            // La escena también lo apaga (Hornet tumbada, quieta en el primer cuadro): entonces vale el sprite que se ve
            writer.WriteBool(animator != null && animator.isActiveAndEnabled);
            writer.WriteString(Encoding.UTF8.GetByteCount(spriteName) <= MaxClipBytes ? spriteName : string.Empty);
        }

        _session.End();
        _sent++;
    }

    private void EndLocal() {
        if (_local == null && _localPath == null) {
            return;
        }

        if (_localPath != null && _session != null && _session.CanSend) {
            var writer = _session.Begin(Message);
            writer.WriteByte(KindEnd);
            writer.WriteString(LootSeeds.SceneName());
            writer.WriteString(_localPath);
            _session.End();
            Log.Info($"Doble de Hornet: {_localPath} ya no la sustituye");
        }

        _local = null;
        _localPath = null;
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var scene = reader.ReadString(96);
        var path = reader.ReadString(MaxPathBytes);
        if (from == null || from.IsLocal || kind > KindEnd || scene != LootSeeds.SceneName() || path.Length == 0) {
            return;
        }

        if (kind == KindEnd) {
            if (_remotes.TryGetValue(from.Id, out var ended)) {
                Remove(ended);
                _remotes.Remove(from.Id);
            }

            return;
        }

        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        var scaleX = reader.ReadFloat();
        var anim = reader.ReadByte();
        string clipName = null;
        ushort frame = 0;
        var stateHash = 0;
        var stateTime = 0f;
        var speed = 1f;
        var running = true;
        string spriteName = null;
        if (anim == AnimTk2d) {
            clipName = reader.ReadString(MaxClipBytes);
            frame = reader.ReadUShort();
        } else if (anim == AnimUnity) {
            stateHash = reader.ReadInt();
            stateTime = reader.ReadFloat();
            speed = reader.ReadFloat();
            running = reader.ReadBool();
            spriteName = reader.ReadString(MaxClipBytes);
        } else {
            return;
        }

        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(scaleX) || float.IsNaN(stateTime) || float.IsInfinity(stateTime) ||
            float.IsNaN(speed) || Mathf.Abs(speed) > 100f ||
            Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f || Mathf.Abs(scaleX) > 100f) {
            return;
        }

        // Si la Hornet de este PC también está escondida, el doble es suyo: no se muestra
        if (HeroHidden(HeroController.instance)) {
            return;
        }

        if (!_remotes.TryGetValue(from.Id, out var remote) || remote.Path != path || remote.Copy == null) {
            if (remote != null) {
                Remove(remote);
            }

            var now = Time.unscaledTime;
            if (_missedPaths.TryGetValue(path, out var retryAt) && now < retryAt) {
                return;
            }

            if (_missedPaths.Count > 64) {
                _missedPaths.Clear();
            }

            var source = Find(path);
            if (source == null) {
                _missedPaths[path] = now + RetryFind;
            }

            var copy = source != null ? VisualCopy(source, from.Id) : null;
            if (copy == null) {
                return;
            }

            remote = new Remote {
                Copy = copy, Tk2d = copy.GetComponent<tk2dSpriteAnimator>(), Animator = copy.GetComponent<Animator>(), Path = path
            };
            _remotes[from.Id] = remote;
            _shown++;
            Log.Info($"Doble de Hornet del jugador {from.Id}: {path} se muestra aquí");
        }

        remote.LastAt = Time.unscaledTime;
        try {
            Pose(remote, x, y, scaleX);
            if (anim == AnimTk2d) {
                ApplyTk2d(remote.Tk2d, clipName, frame);
            } else {
                if (running) {
                    if (remote.Animator != null && !remote.Animator.enabled) {
                        remote.Animator.enabled = true;
                    }

                    ApplyAnimator(remote.Animator, stateHash, stateTime, speed);
                } else {
                    if (remote.Animator != null && remote.Animator.enabled) {
                        remote.Animator.enabled = false;
                    }

                    ApplySprite(remote.Copy, spriteName);
                }
            }
        } catch (Exception e) {
            Log.Warn($"Doble de Hornet del jugador {from.Id}: no se pudo poner ({e.GetType().Name}: {e.Message})");
        }
    }

    private static void Pose(Remote remote, float x, float y, float scaleX) {
        var t = remote.Copy.transform;
        t.position = new Vector3(x, y, t.position.z);
        var scale = t.localScale;
        if (!Mathf.Approximately(scale.x, scaleX)) {
            t.localScale = new Vector3(scaleX, scale.y, scale.z);
        }
    }

    private static void ApplyTk2d(tk2dSpriteAnimator animator, string clipName, ushort frame) {
        if (animator == null || string.IsNullOrEmpty(clipName) || animator.Library == null) {
            return;
        }

        var clip = animator.Library.GetClipByName(clipName);
        if (clip == null) {
            return;
        }

        var target = Mathf.Clamp(frame, 0, Math.Max(0, clip.frames.Length - 1));
        if (animator.CurrentClip != clip || Math.Abs(animator.CurrentFrame - target) > 1) {
            animator.PlayFromFrame(clip, target);
        }
    }

    private static void ApplyAnimator(Animator animator, int stateHash, float stateTime, float speed) {
        if (animator == null || stateHash == 0 || !animator.isActiveAndEnabled) {
            return;
        }

        if (!Mathf.Approximately(animator.speed, speed)) {
            animator.speed = speed;
        }

        var info = animator.GetCurrentAnimatorStateInfo(0);
        // Mismo estado y casi el mismo tiempo: se deja correr; si no, se pone donde va el otro PC
        if (info.fullPathHash != stateHash || Mathf.Abs(info.normalizedTime - stateTime) > 0.1f) {
            animator.Play(stateHash, 0, stateTime);
        }
    }

    /// <summary>Sprites por nombre, para poner el que se ve en el otro PC cuando su animación está apagada.</summary>
    private static readonly Dictionary<string, Sprite> SpritesByName = new();

    private static void ApplySprite(GameObject copy, string spriteName) {
        var renderer = copy != null ? copy.GetComponentInChildren<SpriteRenderer>(false) : null;
        if (renderer == null || string.IsNullOrEmpty(spriteName) ||
            (renderer.sprite != null && renderer.sprite.name == spriteName)) {
            return;
        }

        if (!SpritesByName.TryGetValue(spriteName, out var sprite)) {
            sprite = null;
            foreach (var candidate in Resources.FindObjectsOfTypeAll<Sprite>()) {
                if (candidate != null && candidate.name == spriteName) {
                    sprite = candidate;
                    break;
                }
            }

            if (SpritesByName.Count > 256) {
                SpritesByName.Clear();
            }

            SpritesByName[spriteName] = sprite;
        }

        if (sprite != null) {
            renderer.sprite = sprite;
        }
    }

    private static void Remove(Remote remote) {
        if (remote?.Copy == null) {
            return;
        }

        try {
            UnityEngine.Object.Destroy(remote.Copy);
        } catch (Exception e) {
            Log.Warn($"Doble de Hornet: no se pudo quitar la copia de {remote.Path} ({e.Message})");
        }
    }

    /// <summary>
    /// Copia del doble solo para verla: se crea apagada y, antes de encenderla, se le quita todo lo que no es su dibujo o su
    /// animación (FSM, colisiones, partículas, sonido, otros componentes), en ella y en sus hijos.
    /// </summary>
    private static GameObject VisualCopy(GameObject source, ushort owner) {
        // Se copia bajo un padre apagado (como Visuals.VisualCopy) en vez de apagar y encender el original: eso le disparaba
        // OnDisable/OnEnable al objeto de la sala de este PC (FSM que se reinician, efectos que se cortan). El padre es
        // nuevo, en la escena activa y sin mover, y la copia guarda su sitio en el mundo: acaba donde la dejaba
        // Instantiate(source)
        var holder = new GameObject("SilksongCoop doble de Hornet (inactivo)");
        holder.SetActive(false);
        try {
            return VisualCopyUnder(source, owner, holder.transform);
        } finally {
            UnityEngine.Object.Destroy(holder);
        }
    }

    private static GameObject VisualCopyUnder(GameObject source, ushort owner, Transform holder) {
        var copy = UnityEngine.Object.Instantiate(source, holder, true);
        copy.name = $"SilksongCoop doble de Hornet {owner}";
        foreach (var component in copy.GetComponentsInChildren<Component>(true)) {
            if (component == null || component is Transform || component is tk2dBaseSprite || component is tk2dSpriteAnimator ||
                component is MeshRenderer || component is MeshFilter || component is SpriteRenderer || component is Animator) {
                continue;
            }

            try {
                UnityEngine.Object.DestroyImmediate(component);
            } catch (Exception) {
                // Lo que otro componente necesita se queda; sin FSM ni colisiones no hace nada
            }
        }

        // Los hijos apagados en el original (efectos que la escena enciende después) se quedan apagados; el resto, como en
        // el original, que es lo que dibuja el doble ahora mismo
        copy.transform.SetParent(null, true);
        copy.SetActive(true);
        return copy;
    }

    /// <summary>
    /// El objeto de la sala con esa ruta (<see cref="LootSeeds.RoomPath(Transform)"/>), bajando por la jerarquía de las
    /// escenas cargadas. Antes se recorrían todos los Transform del juego (<c>FindObjectsOfTypeAll</c>, recursos incluidos):
    /// 59 ms en un frame al mostrar el doble del compañero en el final del Fantasma.
    /// </summary>
    private static GameObject Find(string path) {
        if (string.IsNullOrEmpty(path)) {
            return null;
        }

        var segments = path.Split('/');
        for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
            if (!scene.IsValid() || !scene.isLoaded) {
                continue;
            }

            scene.GetRootGameObjects(SceneRoots);
            foreach (var root in SceneRoots) {
                if (root != null && root.name == segments[0] && Descend(root.transform, segments, 1) is { } found) {
                    SceneRoots.Clear();
                    return found.gameObject;
                }
            }
        }

        SceneRoots.Clear();
        return null;
    }

    private static readonly List<GameObject> SceneRoots = new();

    /// <summary>Baja un tramo de la ruta: «nombre» o «nombre[puesto]» entre los hermanos con el mismo nombre.</summary>
    private static Transform Descend(Transform node, string[] segments, int index) {
        if (index == segments.Length) {
            return (node.GetComponent<tk2dSpriteAnimator>() != null || node.GetComponent<Animator>() != null) &&
                   LootSeeds.RoomPath(node) == string.Join("/", segments)
                ? node
                : null;
        }

        var segment = segments[index];
        var name = segment;
        var rank = -1;
        var open = segment.LastIndexOf('[');
        if (open > 0 && segment[segment.Length - 1] == ']' &&
            int.TryParse(segment.Substring(open + 1, segment.Length - open - 2), out var parsed)) {
            name = segment.Substring(0, open);
            rank = parsed;
        }

        var seen = 0;
        for (var i = 0; i < node.childCount; i++) {
            var child = node.GetChild(i);
            if (child.name == segment && Descend(child, segments, index + 1) is { } exact) {
                // Un nombre que ya trae corchetes, o único entre sus hermanos
                return exact;
            }

            if (rank >= 0 && child.name == name) {
                if (seen == rank) {
                    return Descend(child, segments, index + 1);
                }

                seen++;
            }
        }

        return null;
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public string Describe() =>
        $"dobles: propio={(_localPath ?? "-")} enviados={_sent} mostrados={_shown} remotos={_remotes.Count}";
}
