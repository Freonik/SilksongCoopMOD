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
/// sala con sus animaciones: «Dice Hornet» al jugar a los dados, «Hornet Dummy» en la Viuda o la Primera Pecadora. La
/// marioneta copia que Hornet está escondida y desaparecía: el compañero no veía nada mientras el otro jugaba.
/// <list type="bullet">
/// <item>En el PC de quien juega: mientras su Hornet no se dibuja, se busca un doble activo cerca (un objeto de la sala con
/// animación y «Hornet» en el nombre, que no sea Hornet ni una marioneta) y se manda a la sala cada poco: su ruta, dónde
/// está, hacia dónde mira, su animación y su cuadro. Al acabar, un aviso de fin.</item>
/// <item>En los demás: se crea una copia solo visual del mismo objeto de su sala (su sprite y su animación, sin FSM, sin
/// colisiones ni sonido), ahí y con la misma animación, y se borra al acabar. Encender el de la sala no servía: su padre
/// suele estar apagado y encenderlo pondría en marcha la escena (el juego de dados) en ese PC. Si la Hornet de este PC
/// también está escondida (las dos en su propia escena, como el final de la Viuda), no se muestra.</item>
/// </list>
/// </summary>
internal sealed class StandInSync {
    /// <summary>El doble de Hornet de un jugador: dónde está y qué hace, o que ya no hay (jugador → su sala).</summary>
    public const MessageType Message = (MessageType) 113;

    private const byte KindPose = 0;
    private const byte KindEnd = 1;

    private const int MaxPathBytes = 400;
    private const int MaxClipBytes = 96;

    /// <summary>Cada cuánto se manda el doble (y cada cuánto se busca uno si Hornet está escondida).</summary>
    private const float SendInterval = 1f / 15f;

    /// <summary>Lo más lejos de Hornet que puede estar su doble.</summary>
    private const float MaxDistance = 12f;

    /// <summary>Sin noticias de un doble remoto en este tiempo, se deja como estaba.</summary>
    private const float RemoteTimeout = 2f;

    private sealed class Remote {
        /// <summary>La copia visual (raíz propia del mod).</summary>
        public tk2dSpriteAnimator Animator;

        public float LastAt;
        public string Path;
    }

    private GameSession _session;
    private tk2dSpriteAnimator _local;
    private string _localPath;
    private float _nextSend;
    private int _sent;
    private int _shown;
    private readonly Dictionary<ushort, Remote> _remotes = new();

    static StandInSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: false);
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
            Restore(remote);
        }

        _remotes.Clear();
        _session = null;
        _local = null;
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_remotes.TryGetValue(player.Id, out var remote)) {
            Restore(remote);
            _remotes.Remove(player.Id);
        }
    }

    /// <summary>Cada frame, con la sala de ahora.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        var now = Time.unscaledTime;
        // Los dobles remotos que dejaron de llegar (salió de la sala, se cortó la red) vuelven a como estaban
        List<ushort> stale = null;
        foreach (var pair in _remotes) {
            if (now - pair.Value.LastAt > RemoteTimeout || pair.Value.Animator == null) {
                (stale ??= new List<ushort>()).Add(pair.Key);
            }
        }

        if (stale != null) {
            foreach (var id in stale) {
                Restore(_remotes[id]);
                _remotes.Remove(id);
            }
        }

        if (now < _nextSend || !_session.CanSend) {
            return;
        }

        _nextSend = now + SendInterval;
        var hero = HeroController.instance;
        var hidden = HeroHidden(hero);
        if (!hidden) {
            EndLocal();
            return;
        }

        if (_local == null || !_local.gameObject.activeInHierarchy || !Drawn(_local)) {
            var found = FindStandIn(hero);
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

    private static bool Drawn(Component c) {
        var renderer = c.GetComponent<Renderer>();
        return renderer != null && renderer.enabled;
    }

    /// <summary>Un doble activo cerca de Hornet: objeto de la sala con animación, «Hornet» en el nombre y dibujado.</summary>
    private static tk2dSpriteAnimator FindStandIn(HeroController hero) {
        tk2dSpriteAnimator best = null;
        var bestDistance = MaxDistance;
        foreach (var animator in UnityEngine.Object.FindObjectsByType<tk2dSpriteAnimator>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)) {
            if (animator == null || animator.name.IndexOf("Hornet", StringComparison.OrdinalIgnoreCase) < 0 ||
                animator.transform.IsChildOf(hero.transform) || IsPuppet(animator.transform) || !Drawn(animator)) {
                continue;
            }

            var distance = Vector2.Distance(animator.transform.position, hero.transform.position);
            if (distance < bestDistance) {
                best = animator;
                bestDistance = distance;
            }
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

    private void SendPose(tk2dSpriteAnimator animator, string path) {
        var clip = animator.CurrentClip?.name ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(clip) > MaxClipBytes) {
            clip = string.Empty;
        }

        var t = animator.transform;
        var writer = _session.Begin(Message);
        writer.WriteByte(KindPose);
        writer.WriteString(LootSeeds.SceneName());
        writer.WriteString(path);
        writer.WriteFloat(t.position.x);
        writer.WriteFloat(t.position.y);
        // La escala en el mundo: la copia de los demás PC no tiene padre
        writer.WriteFloat(t.lossyScale.x);
        writer.WriteString(clip);
        writer.WriteUShort((ushort) Mathf.Clamp(animator.CurrentFrame, 0, ushort.MaxValue));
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
                Restore(ended);
                _remotes.Remove(from.Id);
            }

            return;
        }

        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        var scaleX = reader.ReadFloat();
        var clipName = reader.ReadString(MaxClipBytes);
        var frame = reader.ReadUShort();
        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(scaleX) || Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f ||
            Mathf.Abs(scaleX) > 100f) {
            return;
        }

        // Si la Hornet de este PC también está escondida, el doble es suyo: no se toca
        if (HeroHidden(HeroController.instance)) {
            return;
        }

        if (!_remotes.TryGetValue(from.Id, out var remote) || remote.Path != path || remote.Animator == null) {
            if (remote != null) {
                Restore(remote);
            }

            var source = Find(path);
            var copy = source != null ? VisualCopy(source, from.Id) : null;
            if (copy == null) {
                return;
            }

            remote = new Remote { Animator = copy, Path = path };
            _remotes[from.Id] = remote;
            _shown++;
            Log.Info($"Doble de Hornet del jugador {from.Id}: {path} se muestra aquí");
        }

        remote.LastAt = Time.unscaledTime;
        try {
            Apply(remote.Animator, x, y, scaleX, clipName, frame);
        } catch (Exception e) {
            Log.Warn($"Doble de Hornet del jugador {from.Id}: no se pudo poner ({e.GetType().Name}: {e.Message})");
        }
    }

    private static void Apply(tk2dSpriteAnimator animator, float x, float y, float scaleX, string clipName, ushort frame) {
        var go = animator.gameObject;
        if (!go.activeSelf) {
            go.SetActive(true);
        }

        var t = animator.transform;
        t.position = new Vector3(x, y, t.position.z);
        var scale = t.localScale;
        if (!Mathf.Approximately(scale.x, scaleX)) {
            t.localScale = new Vector3(scaleX, scale.y, scale.z);
        }

        var renderer = animator.GetComponent<Renderer>();
        if (renderer != null && !renderer.enabled) {
            renderer.enabled = true;
        }

        if (clipName.Length == 0 || animator.Library == null) {
            return;
        }

        var clip = animator.Library.GetClipByName(clipName);
        if (clip == null) {
            return;
        }

        var target = Mathf.Clamp(frame, 0, Math.Max(0, clip.frames.Length - 1));
        if (animator.CurrentClip != clip) {
            animator.PlayFromFrame(clip, target);
        } else if (Math.Abs(animator.CurrentFrame - target) > 1) {
            animator.PlayFromFrame(clip, target);
        }
    }

    private static void Restore(Remote remote) {
        if (remote?.Animator == null) {
            return;
        }

        try {
            UnityEngine.Object.Destroy(remote.Animator.gameObject);
        } catch (Exception e) {
            Log.Warn($"Doble de Hornet: no se pudo quitar la copia de {remote.Path} ({e.Message})");
        }
    }

    /// <summary>
    /// Copia del doble solo para verlo: se crea apagada y, antes de encenderla, se le quita todo lo que no es su sprite o su
    /// animación (FSM, colisiones, sonido, otros componentes), en ella y en sus hijos.
    /// </summary>
    private static tk2dSpriteAnimator VisualCopy(tk2dSpriteAnimator source, ushort owner) {
        var wasActive = source.gameObject.activeSelf;
        source.gameObject.SetActive(false);
        GameObject copy;
        try {
            copy = UnityEngine.Object.Instantiate(source.gameObject);
        } finally {
            source.gameObject.SetActive(wasActive);
        }

        copy.name = $"SilksongCoop doble de Hornet {owner}";
        foreach (var component in copy.GetComponentsInChildren<Component>(true)) {
            if (component == null || component is Transform || component is tk2dSprite || component is tk2dSpriteAnimator ||
                component is MeshRenderer || component is MeshFilter || component is tk2dBaseSprite) {
                continue;
            }

            try {
                UnityEngine.Object.DestroyImmediate(component);
            } catch (Exception) {
                // Lo que otro componente necesita se queda; sin FSM ni colisiones no hace nada
            }
        }

        copy.transform.SetParent(null, true);
        copy.SetActive(true);
        var renderer = copy.GetComponent<Renderer>();
        if (renderer != null) {
            renderer.enabled = true;
        }

        return copy.GetComponent<tk2dSpriteAnimator>();
    }

    private static tk2dSpriteAnimator Find(string path) {
        foreach (var animator in Resources.FindObjectsOfTypeAll<tk2dSpriteAnimator>()) {
            if (animator != null && animator.gameObject.scene.IsValid() && animator.gameObject.scene.isLoaded &&
                LootSeeds.RoomPath(animator.transform) == path) {
                return animator;
            }
        }

        return null;
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public string Describe() =>
        $"dobles: propio={(_localPath ?? "-")} enviados={_sent} mostrados={_shown} remotos={_remotes.Count}";
}
