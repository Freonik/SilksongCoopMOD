using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Las carreras contra el corredor (audit §11), vistas por todos: el corredor (<c>SplineRunner</c>) corre en el PC de quien
/// lo reta y mide su ventaja con la Hornet de ese PC (<c>HeroController.instance</c>), así que en los demás PC se quedaba
/// quieto mientras la Hornet del compañero corría sola. Ahora el PC que corre manda dónde está el corredor, hacia dónde
/// mira y qué animación lleva, y en los PC de la misma sala que no corren el corredor hace lo mismo. Cuando dejan de
/// llegar (acabó la carrera), vuelve a su sitio y a su animación de antes.
/// <para>Si dos retan a la vez, cada uno ve su propia carrera: lo de fuera solo se aplica a un corredor que no corre en
/// este PC. La carrera, la victoria y la recompensa son de quien corre.</para>
/// </summary>
internal sealed class RunnerMirror {
    /// <summary>El corredor de una carrera (quien corre → su sala): posición, giro, clip y fotograma.</summary>
    public const MessageType Message = (MessageType) 93;

    private const float SendSeconds = 1f / 15f;

    /// <summary>Sin datos durante este tiempo, la carrera del compañero acabó.</summary>
    private const float TimeoutSeconds = 0.75f;

    private const float SearchSeconds = 2f;

    private static readonly AccessTools.FieldRef<SplineRunner, bool> FollowingPath =
        AccessTools.FieldRefAccess<SplineRunner, bool>("isFollowingPath");

    private GameSession _session;
    private string _scene;
    private SplineRunner _runner;
    private tk2dSpriteAnimator _animator;
    private float _nextSearch;
    private float _nextSend;
    private bool _sending;

    // Lo que llega de quien corre
    private ushort _source;
    private float _lastReceived = float.NegativeInfinity;
    private Vector2 _position;
    private bool _facesPositive;
    private ushort _clip;
    private int _frame;

    // Cómo estaba el corredor antes de copiar al compañero
    private bool _mirroring;
    private Vector3 _savedPosition;
    private Vector3 _savedScale;
    private tk2dSpriteAnimationClip _savedClip;

    static RunnerMirror() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: false);
    }

    public void Attach(GameSession session) {
        _session = session;
        Reset();
        session.On(Message, OnRunner);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
        }

        Release();
        _session = null;
        Reset();
    }

    private void Reset() {
        _scene = null;
        _runner = null;
        _animator = null;
        _mirroring = false;
        _sending = false;
        _lastReceived = float.NegativeInfinity;
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            Release();
            _scene = scene;
            _runner = null;
            _animator = null;
            _nextSearch = 0f;
            _lastReceived = float.NegativeInfinity;
        }

        if (_runner == null) {
            if (string.IsNullOrEmpty(scene) || Time.unscaledTime < _nextSearch) {
                return;
            }

            _nextSearch = Time.unscaledTime + SearchSeconds;
            var live = LiveObjects.Live(LiveKind.Runner);
            _runner = live.Count > 0 ? live[0] as SplineRunner : null;
            if (_runner == null) {
                return;
            }

            _animator = _runner.GetComponent<tk2dSpriteAnimator>();
            Log.Info($"Corredor: encontrado en {scene}");
        }

        bool running;
        try {
            running = FollowingPath(_runner);
        } catch {
            return;
        }

        if (running) {
            // Corre en este PC: se manda y no se copia nada de fuera
            Release();
            Send();
            return;
        }

        if (_sending) {
            _sending = false;
            Log.Info("Corredor: acabó la carrera de este PC");
        }

        if (Time.unscaledTime - _lastReceived <= TimeoutSeconds) {
            Mirror();
        } else {
            Release();
        }
    }

    private void Send() {
        if (!_sending) {
            _sending = true;
            Log.Info("Corredor: empieza la carrera de este PC; los demás de la sala lo ven");
        }

        if (!_session.CanSend || Time.unscaledTime < _nextSend) {
            return;
        }

        _nextSend = Time.unscaledTime + SendSeconds;
        var transform = _runner.transform;
        var clip = ushort.MaxValue;
        var frame = 0;
        if (_animator != null && _animator.Library != null && _animator.CurrentClip != null) {
            var index = System.Array.IndexOf(_animator.Library.clips, _animator.CurrentClip);
            if (index >= 0 && index < ushort.MaxValue) {
                clip = (ushort) index;
                frame = _animator.CurrentFrame;
            }
        }

        var writer = _session.Begin(Message);
        writer.WriteFloat(transform.position.x);
        writer.WriteFloat(transform.position.y);
        writer.WriteBool(transform.localScale.x > 0f);
        writer.WriteUShort(clip);
        writer.WriteByte((byte) Mathf.Clamp(frame, 0, 255));
        _session.End();
    }

    private void OnRunner(SessionPlayer from, PacketReader reader) {
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        var facesPositive = reader.ReadBool();
        var clip = reader.ReadUShort();
        var frame = reader.ReadByte();
        if (from == null || from.IsLocal || float.IsNaN(x) || float.IsNaN(y) || Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f) {
            return;
        }

        // Una sola carrera a la vez en pantalla: la de quien empezó primero, hasta que acabe
        if (from.Id != _source && Time.unscaledTime - _lastReceived <= TimeoutSeconds) {
            return;
        }

        if (from.Id != _source) {
            Log.Info($"Corredor: se ve la carrera del jugador {from.Id}");
        }

        _source = from.Id;
        _lastReceived = Time.unscaledTime;
        _position = new Vector2(x, y);
        _facesPositive = facesPositive;
        _clip = clip;
        _frame = frame;
    }

    private void Mirror() {
        if (_runner == null) {
            return;
        }

        var transform = _runner.transform;
        if (!_mirroring) {
            _mirroring = true;
            _savedPosition = transform.position;
            _savedScale = transform.localScale;
            _savedClip = _animator != null ? _animator.CurrentClip : null;
        }

        transform.position = new Vector3(_position.x, _position.y, transform.position.z);
        var scale = transform.localScale;
        if (scale.x > 0f != _facesPositive) {
            scale.x = -scale.x;
            transform.localScale = scale;
        }

        if (_animator == null || _animator.Library == null || _clip == ushort.MaxValue) {
            return;
        }

        var clips = _animator.Library.clips;
        if (clips == null || _clip >= clips.Length || clips[_clip] == null || clips[_clip].frames == null ||
            clips[_clip].frames.Length == 0) {
            return;
        }

        var clip = clips[_clip];
        var frame = Mathf.Clamp(_frame, 0, clip.frames.Length - 1);
        if (_animator.CurrentClip != clip) {
            _animator.PlayFromFrame(clip, frame);
        } else if (Mathf.Abs(_animator.CurrentFrame - frame) > 1) {
            _animator.SetFrame(frame);
        }
    }

    /// <summary>El corredor vuelve a donde estaba, mirando hacia donde miraba y con su animación de antes.</summary>
    private void Release() {
        if (!_mirroring) {
            return;
        }

        _mirroring = false;
        if (_runner == null) {
            return;
        }

        _runner.transform.position = _savedPosition;
        _runner.transform.localScale = _savedScale;
        if (_animator != null && _savedClip != null) {
            _animator.Play(_savedClip);
        }

        Log.Info("Corredor: acabó la carrera del compañero; vuelve a su sitio");
    }
}
