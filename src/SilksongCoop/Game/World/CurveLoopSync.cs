using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Las piezas que giran o se mueven en bucle con una curva (<c>VectorCurveAnimator</c>: las norias con aros de Hang_08, los
/// engranajes, plataformas que van y vienen) en el mismo punto en todas las pantallas. Cada PC empezaba el bucle en un punto
/// al azar (<c>startElapsed</c>) y solo lo avanzaba mientras la pieza se veía en su cámara: el compañero colgaba de un aro
/// de la noria que en esta pantalla estaba en otro sitio.
/// <list type="bullet">
/// <item>Solo las que importan para jugar: en bucle y con alguna colisión (un aro del arpón, una plataforma, una zona que
/// hace daño). Las de adorno siguen como estaban.</item>
/// <item>Esas avanzan aunque no se vean (<c>ShouldUpdate</c>), así el tiempo corre igual en todos los PC.</item>
/// <item>El dueño de la sala manda en qué punto va cada una cuando alguien entra y cada pocos segundos; los demás se ponen
/// así: de golpe si están lejos, poco a poco si es un desfase pequeño (las pausas de los golpes, distintas en cada PC).</item>
/// </list>
/// </summary>
internal sealed class CurveLoopSync {
    /// <summary>En qué punto va cada pieza en bucle de la sala (dueño → su sala).</summary>
    public const MessageType Message = (MessageType) 125;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const int MaxMessageBytes = 900;
    private const int MaxTracked = 96;
    private const float ResendSeconds = 3f;
    private const float ScanSeconds = 2f;

    /// <summary>Un desfase mayor se corrige de golpe; uno menor, poco a poco.</summary>
    private const float SnapSeconds = 0.75f;

    /// <summary>Lo que se recupera por segundo al corregir poco a poco (la pieza va a 1,5 o 0,5 de su velocidad).</summary>
    private const float CatchUpRate = 0.5f;

    private const float PendingSeconds = 10f;

    private static FieldInfo _elapsed;
    private static FieldInfo _delayLeft;
    private static FieldInfo _duration;
    private static FieldInfo _loop;
    private static FieldInfo _isAnimating;
    private static bool _ready;

    /// <summary>Las piezas que se siguen en esta sala (avanzan aunque no se vean).</summary>
    private static readonly HashSet<VectorCurveAnimator> Tracked = new();

    private sealed class Piece {
        public VectorCurveAnimator Animator;
        public string Path;
        public byte Index;
        public float Correction;
    }

    private sealed class PendingState {
        public float Elapsed;
        public float DelayLeft;
        public float ReceivedAt;
    }

    private readonly List<Piece> _pieces = new();
    private readonly Dictionary<string, PendingState> _pending = new();
    private GameSession _session;
    private string _scene = string.Empty;
    private float _nextScan;
    private float _nextSend;
    private int _sent;
    private int _applied;
    private int _snapped;

    static CurveLoopSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var type = typeof(VectorCurveAnimator);
        _elapsed = AccessTools.Field(type, "elapsed");
        _delayLeft = AccessTools.Field(type, "delayLeft");
        _duration = AccessTools.Field(type, "duration");
        _loop = AccessTools.Field(type, "loop");
        _isAnimating = AccessTools.Field(type, "isAnimating");
        var shouldUpdate = AccessTools.PropertyGetter(type, nameof(VectorCurveAnimator.ShouldUpdate));
        _ready = _elapsed != null && _delayLeft != null && _duration != null && _loop != null && _isAnimating != null && shouldUpdate != null;
        if (!_ready) {
            Log.Warn("Piezas en bucle: VectorCurveAnimator no es como se esperaba; cada PC las moverá a su ritmo");
            return;
        }

        harmony.Patch(shouldUpdate, postfix: new HarmonyMethod(typeof(CurveLoopSync), nameof(ShouldUpdatePostfix)));
        Log.Info("Piezas en bucle (norias, engranajes, plataformas) al mismo ritmo en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _pieces.Clear();
        _pending.Clear();
        Tracked.Clear();
        _scene = string.Empty;
        _sent = _applied = _snapped = 0;
        session.On(Message, OnMessage);
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        _session = null;
        _pieces.Clear();
        _pending.Clear();
        Tracked.Clear();
    }

    private static void ShouldUpdatePostfix(VectorCurveAnimator __instance, ref bool __result) {
        if (!__result && Tracked.Count > 0 && Tracked.Contains(__instance)) {
            __result = true;
        }
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public string Describe() => $"bucles: seguidos={_pieces.Count} enviados={_sent} puestos={_applied} de-golpe={_snapped}";

    /// <summary>Cada frame.</summary>
    public void Update(string scene) {
        if (!_ready || _session == null) {
            return;
        }

        var now = Time.unscaledTime;
        if (scene != _scene) {
            _scene = scene ?? string.Empty;
            _pieces.Clear();
            Tracked.Clear();
            _nextScan = 0f;
            DropOldPending(now, true);
        }

        if (_scene.Length == 0) {
            return;
        }

        if (now >= _nextScan) {
            _nextScan = now + ScanSeconds;
            Scan();
            ApplyPending(now);
        }

        CatchUp();

        if (now >= _nextSend && _session.CanSend && _session.IsLocalSceneOwner && PartnerInRoom()) {
            _nextSend = now + ResendSeconds;
            SendAll();
        }
    }

    /// <summary>Busca en la sala las piezas en bucle con colisión (las nuevas; las que ya no están se quitan).</summary>
    private void Scan() {
        _pieces.RemoveAll(piece => piece.Animator == null);
        Tracked.RemoveWhere(animator => animator == null);
        if (_pieces.Count >= MaxTracked) {
            return;
        }

        foreach (var animator in Object.FindObjectsByType<VectorCurveAnimator>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)) {
            if (animator == null || Tracked.Contains(animator) || _loop.GetValue(animator) is not true ||
                Coop.IsMirrorCopy(animator.transform) || animator.gameObject.scene.name == "DontDestroyOnLoad" ||
                animator.GetComponentInChildren<Collider2D>(true) == null) {
                continue;
            }

            var path = LootSeeds.RoomPath(animator.transform);
            if (path.Length == 0 || Encoding.UTF8.GetByteCount(path) > MaxPathBytes) {
                continue;
            }

            var siblings = animator.GetComponents<VectorCurveAnimator>();
            var index = Array.IndexOf(siblings, animator);
            if (index < 0 || index > byte.MaxValue) {
                continue;
            }

            Tracked.Add(animator);
            _pieces.Add(new Piece { Animator = animator, Path = path, Index = (byte) index });
            if (_pieces.Count >= MaxTracked) {
                Log.Warn($"Piezas en bucle: más de {MaxTracked} en {_scene}; el resto va a su ritmo en cada PC");
                break;
            }
        }
    }

    private bool PartnerInRoom() {
        var local = _session.LocalPlayer;
        if (local == null || string.IsNullOrEmpty(local.Scene)) {
            return false;
        }

        foreach (var player in _session.Players) {
            if (player != null && !player.IsLocal && player.Scene == local.Scene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Alguien entra en la sala de este PC: el dueño le dice en qué punto va cada pieza.</summary>
    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        if (!_ready || player == null || player.IsLocal || local == null || !_session.CanSend || !_session.IsLocalSceneOwner ||
            string.IsNullOrEmpty(local.Scene) || player.Scene != local.Scene) {
            return;
        }

        _nextSend = 0f;
    }

    private void SendAll() {
        var scene = LootSeeds.SceneName();
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return;
        }

        var batch = new List<Piece>();
        var bytes = 0;
        foreach (var piece in _pieces) {
            if (piece.Animator == null || _isAnimating.GetValue(piece.Animator) is not true) {
                continue;
            }

            var size = Encoding.UTF8.GetByteCount(piece.Path) + 4 + 1 + 8;
            if (bytes + size > MaxMessageBytes && batch.Count > 0) {
                SendBatch(scene, batch);
                batch.Clear();
                bytes = 0;
            }

            batch.Add(piece);
            bytes += size;
        }

        if (batch.Count > 0) {
            SendBatch(scene, batch);
        }
    }

    private void SendBatch(string scene, List<Piece> batch) {
        try {
            var writer = _session.Begin(Message);
            writer.WriteString(scene);
            writer.WriteByte((byte) batch.Count);
            foreach (var piece in batch) {
                writer.WriteString(piece.Path);
                writer.WriteByte(piece.Index);
                writer.WriteFloat((float) _elapsed.GetValue(piece.Animator));
                writer.WriteFloat((float) _delayLeft.GetValue(piece.Animator));
            }

            _session.End();
            _sent++;
        } catch (Exception e) {
            Log.Warn($"Piezas en bucle: no se pudo mandar su punto ({e.GetType().Name}: {e.Message})");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var count = reader.ReadByte();
        if (from == null || from.IsLocal || count > MaxTracked) {
            return;
        }

        var now = Time.unscaledTime;
        var here = scene == LootSeeds.SceneName();
        for (var i = 0; i < count; i++) {
            var path = reader.ReadString(MaxPathBytes);
            var index = reader.ReadByte();
            var elapsed = reader.ReadFloat();
            var delayLeft = reader.ReadFloat();
            if (!here || path.Length == 0 || !Finite(elapsed) || !Finite(delayLeft) || elapsed < 0f || elapsed > 100000f ||
                delayLeft > 100000f) {
                continue;
            }

            // Se pone cuando la sala tenga la pieza (quien acaba de entrar puede no haberla cargado aún)
            _pending[Key(path, index)] = new PendingState { Elapsed = elapsed, DelayLeft = delayLeft, ReceivedAt = now };
        }

        if (here) {
            ApplyPending(now);
        }
    }

    private void ApplyPending(float now) {
        if (_pending.Count == 0 || _pieces.Count == 0) {
            DropOldPending(now, false);
            return;
        }

        foreach (var piece in _pieces) {
            if (piece.Animator == null || !_pending.TryGetValue(Key(piece.Path, piece.Index), out var state)) {
                continue;
            }

            _pending.Remove(Key(piece.Path, piece.Index));
            try {
                Apply(piece, state, now);
            } catch (Exception e) {
                Log.Warn($"Pieza en bucle {piece.Path}: no se pudo poner ({e.GetType().Name}: {e.Message})");
            }
        }

        DropOldPending(now, false);
    }

    private void Apply(Piece piece, PendingState state, float now) {
        var animator = piece.Animator;
        var duration = (float) _duration.GetValue(animator);
        if (duration <= 0f || _isAnimating.GetValue(animator) is not true) {
            return;
        }

        // Lo que pasó desde que llegó (el tiempo de la red no se cuenta: unas centésimas)
        var passed = now - state.ReceivedAt;
        var delayLeft = state.DelayLeft - passed;
        var target = state.Elapsed + Mathf.Max(0f, -delayLeft);
        target %= duration;

        var current = (float) _elapsed.GetValue(animator);
        var diff = Mathf.Repeat(target - current + duration / 2f, duration) - duration / 2f;
        _applied++;
        if (Mathf.Abs(diff) > SnapSeconds || delayLeft > 0f || (float) _delayLeft.GetValue(animator) > 0f) {
            _elapsed.SetValue(animator, target);
            _delayLeft.SetValue(animator, Mathf.Max(0f, delayLeft));
            piece.Correction = 0f;
            _snapped++;
            if (_snapped <= 20) {
                Log.Info($"Pieza en bucle {piece.Path}: puesta como en el PC del dueño (desfase {diff:0.00} s)");
            }

            return;
        }

        piece.Correction = diff;
    }

    /// <summary>Los desfases pequeños se recuperan poco a poco, sin saltos.</summary>
    private void CatchUp() {
        var dt = Time.deltaTime;
        if (dt <= 0f) {
            return;
        }

        foreach (var piece in _pieces) {
            if (piece.Correction == 0f || piece.Animator == null) {
                continue;
            }

            var step = Mathf.Sign(piece.Correction) * Mathf.Min(Mathf.Abs(piece.Correction), CatchUpRate * dt);
            piece.Correction -= step;
            if (Mathf.Abs(piece.Correction) < 0.0005f) {
                piece.Correction = 0f;
            }

            var duration = (float) _duration.GetValue(piece.Animator);
            if (duration > 0f) {
                _elapsed.SetValue(piece.Animator, Mathf.Repeat((float) _elapsed.GetValue(piece.Animator) + step, duration));
            }
        }
    }

    private void DropOldPending(float now, bool all) {
        if (_pending.Count == 0) {
            return;
        }

        List<string> old = null;
        foreach (var pair in _pending) {
            if (all || now - pair.Value.ReceivedAt > PendingSeconds) {
                (old ??= new List<string>()).Add(pair.Key);
            }
        }

        if (old != null) {
            foreach (var key in old) {
                _pending.Remove(key);
            }
        }
    }

    private static string Key(string path, byte index) => path + "#" + index;

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
