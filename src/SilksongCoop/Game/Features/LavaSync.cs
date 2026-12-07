using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// El desafío de lava (<c>Bone_East_LavaChallenge</c>, audit §11) con una sola lava para todos. Al acabar la arena, la lava
/// (<c>Battle Scene/Rising Lava</c>, FSM «Rise Control») sube persiguiendo a Hornet: si queda más de 14,5 u por debajo
/// salta a esa distancia, a menos de 6 u frena, y si Hornet cae en ella se para, baja a 6 u por debajo de donde reaparece
/// y sigue tras 1-1,5 s. En cada PC subía la suya, persiguiendo a su Hornet.
/// <list type="bullet">
/// <item>La lava que cuenta es la del dueño de la sala: su PC manda su altura y su velocidad 20 veces por segundo y en los
/// demás la lava va igual.</item>
/// <item>En la FSM de la lava de cada PC, «Hero» apunta a un objeto propio que el mod coloca cada frame: en el dueño, en
/// el jugador en pie más bajo de la sala (así presiona al más lento y no se traga a nadie con el salto de 14,5 u); en
/// los demás, en su Hornet, como siempre (por si pasan a ser dueños).</item>
/// <item>Si cae cualquiera: en su PC le pasa lo de siempre (vida y reaparecer en su último punto). Si no es el dueño,
/// avisa al dueño, que para la lava, la baja a 6 u por debajo de donde cayó y la vuelve a subir: los mismos
/// eventos que manda el juego cuando cae su Hornet.</item>
/// <item>Si alguien queda caído sin vida y la lava va a cubrir su cuerpo, este sube junto al compañero en pie más bajo,
/// donde lo pueden levantar.</item>
/// </list>
/// La subida de lava del Abismo (<c>Abyss_09</c>, <c>Lava Rise Control/Rising Lava</c>) es la misma FSM con más estados:
/// frena en las paredes que explotan hasta que «Hero» pasa de cierta altura y persigue el supersalto. Empieza cuando cae
/// la roca de arriba (sus paredes ya se rompen en todos los PC). En cada PC subía la suya, a otra altura: ahora va igual,
/// y como «Hero» es el jugador en pie más bajo, la lava espera en cada pared a que pasen todos.
/// </summary>
internal sealed class LavaSync {
    /// <summary>La lava del dueño de la sala (dueño → su sala): altura y velocidad vertical.</summary>
    public const MessageType StateMessage = (MessageType) 94;

    /// <summary>Un jugador cayó en la lava (jugador → su sala; lo usa el dueño): dónde cayó.</summary>
    public const MessageType FellMessage = (MessageType) 95;

    /// <summary>Las salas con lava que sube (desafío de Bone_East y subida del Abismo).</summary>
    private static readonly string[] Scenes = { "Bone_East_LavaChallenge", "Abyss_09" };
    private const string LavaObject = "Rising Lava";
    private const string FsmName = "Rise Control";
    private const string HeroVariable = "Hero";
    private const float SendSeconds = 0.05f;
    private const float StateTimeout = 0.5f;
    private const float SearchSeconds = 2f;

    /// <summary>Tras una caída, la lava mira a quien cayó durante este tiempo (parada, bajada y pausa).</summary>
    private const float FallLockSeconds = 4f;

    /// <summary>Entre «reaparece» y «ya puede moverse»: lo que tarda el fundido de reaparecer.</summary>
    private const float RespawnedDelay = 0.6f;

    /// <summary>A esta distancia de la lava, el cuerpo de un caído sube con un compañero.</summary>
    private const float BodyMargin = 3f;

    private static readonly string[] RisingStates = {
        "Rise Slow", "Rise Normal", "Rise Near", "Catchup",
        // Abyss_09: paredes que explotan y supersalto
        "Near Mid Explode Wall", "Near Top Explode Wall", "Escaped Mid", "Escaped Top", "Near Super Jump Plate",
        "Superjump Chase Start", "Super Jump Chase", "Superjump Resume", "Super Jump End"
    };

    private static LavaSync _active;

    private GameSession _session;
    private PlayerSync _players;
    private Revive _revive;
    private string _scene;
    private PlayMakerFSM _fsm;
    private Rigidbody2D _body;
    private GameObject _target;
    private Rigidbody2D _targetBody;
    private Vector3? _lastTargetPosition;
    private float _nextSearch;
    private float _nextSend;

    private float _lastState = float.NegativeInfinity;
    private float _remoteY;
    private float _remoteVelocity;

    /// <summary>A quién mira la lava tras una caída (y hasta cuándo); null = el de siempre.</summary>
    private Vector2? _lockPosition;
    private bool _lockLocal;
    private float _lockUntil;
    private float _lastLocalFall = float.NegativeInfinity;
    private float _nextBodyRaise;

    /// <summary>Eventos para la FSM de la lava que esperan su momento (los de una caída de otro).</summary>
    private readonly List<(float At, string Event)> _queued = new();

    static LavaSync() {
        MessageRoutes.Register(StateMessage, Route.SameScene, reliable: false);
        MessageRoutes.Register(FellMessage, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var reset = AccessTools.Method(typeof(HeroController), nameof(HeroController.HazardRespawnReset));
        if (reset == null) {
            Log.Warn("Lava: no se encontró HeroController.HazardRespawnReset; las caídas de los compañeros no pararán la lava");
            return;
        }

        harmony.Patch(reset, postfix: new HarmonyMethod(typeof(LavaSync), nameof(HazardRespawnResetPostfix)));
    }

    public void Attach(GameSession session, PlayerSync players, Revive revive) {
        _session = session;
        _players = players;
        _revive = revive;
        Clear();
        session.On(StateMessage, OnState);
        session.On(FellMessage, OnFell);
        _active = this;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(StateMessage, null);
            _session.On(FellMessage, null);
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
        _players = null;
        _revive = null;
        Clear();
    }

    private void Clear() {
        _scene = null;
        _fsm = null;
        _body = null;
        if (_target != null) {
            Object.Destroy(_target);
        }

        _target = null;
        _lastState = float.NegativeInfinity;
        _lockPosition = null;
        _lockLocal = false;
        _lastLocalFall = float.NegativeInfinity;
        _queued.Clear();
    }

    private bool IsOwner => _session != null && _session.OwnerOf(_scene) == _session.LocalId;

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            Clear();
            _scene = scene;
        }

        if (Array.IndexOf(Scenes, scene) < 0 || !Find()) {
            return;
        }

        var now = Time.unscaledTime;
        PlaceTarget(now);
        RaiseDownedBody(now);
        if (IsOwner) {
            RunQueued(now);
            Send(now);
        } else if (now - _lastState <= StateTimeout) {
            Follow();
        }
    }

    // =====================================================================================================
    // La lava y su «Hero»
    // =====================================================================================================

    private bool Find() {
        if (_fsm != null) {
            return true;
        }

        if (Time.unscaledTime < _nextSearch) {
            return false;
        }

        _nextSearch = Time.unscaledTime + SearchSeconds;
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (fsm != null && fsm.FsmName == FsmName && fsm.gameObject.name == LavaObject && fsm.gameObject.scene.name == _scene) {
                _fsm = fsm;
                break;
            }
        }

        if (_fsm == null) {
            return false;
        }

        _body = _fsm.GetComponent<Rigidbody2D>();
        _target = new GameObject("SilksongCoopLavaTarget");
        Object.DontDestroyOnLoad(_target);
        // La FSM lee la velocidad de «Hero» (fin del supersalto en Abyss_09): un cuerpo sin física con la de quien persigue
        _targetBody = _target.AddComponent<Rigidbody2D>();
        _targetBody.bodyType = RigidbodyType2D.Kinematic;
        _targetBody.simulated = false;
        _lastTargetPosition = null;
        var hero = HeroController.instance;
        if (hero != null) {
            _target.transform.position = hero.transform.position;
        }

        var rebound = Rebind(_fsm, new FsmGameObject(HeroVariable) { Value = _target });
        Log.Info($"Lava: encontrada en {_scene} (estado {_fsm.ActiveStateName}); {rebound} referencias a «Hero» apuntan al objetivo del mod");
        return true;
    }

    /// <summary>Cambia en las acciones de la FSM la variable «Hero» (global, la Hornet local) por una propia.</summary>
    private static int Rebind(PlayMakerFSM fsm, FsmGameObject target) {
        var count = 0;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action == null) {
                    continue;
                }

                foreach (var field in action.GetType().GetFields(flags)) {
                    if (field.FieldType == typeof(FsmGameObject)) {
                        if (field.GetValue(action) is FsmGameObject { UseVariable: true, Name: HeroVariable }) {
                            field.SetValue(action, target);
                            count++;
                        }
                    } else if (field.FieldType == typeof(FsmOwnerDefault)) {
                        if (field.GetValue(action) is FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner &&
                            owner.GameObject is { UseVariable: true, Name: HeroVariable }) {
                            owner.GameObject = target;
                            count++;
                        }
                    }
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Dónde está lo que persigue la lava: tras una caída, quien cayó; si no, en el dueño el jugador en pie más bajo de la
    /// sala y en los demás la Hornet local.
    /// </summary>
    private void PlaceTarget(float now) {
        var hero = HeroController.instance;
        if (_target == null || hero == null) {
            return;
        }

        if (_lockUntil > now) {
            if (_lockLocal) {
                _target.transform.position = hero.transform.position;
            } else if (_lockPosition is { } locked) {
                _target.transform.position = new Vector3(locked.x, locked.y, hero.transform.position.z);
            }

            return;
        }

        _lockPosition = null;
        _lockLocal = false;
        var best = Revive.LocalDowned ? (Vector3?) null : hero.transform.position;
        if (IsOwner && _players != null) {
            foreach (var player in _session.Players) {
                if (player.IsLocal || player.Scene != _scene || (_revive != null && _revive.IsDowned(player.Id)) ||
                    !_players.TryGetAvatarPosition(player.Id, out var position)) {
                    continue;
                }

                if (best == null || position.y < best.Value.y) {
                    best = position;
                }
            }
        }

        _target.transform.position = best ?? hero.transform.position;
        UpdateTargetVelocity();
    }

    /// <summary>La velocidad del objetivo, por lo que se movió desde el frame anterior (suavizada).</summary>
    private void UpdateTargetVelocity() {
        if (_targetBody == null || _target == null) {
            return;
        }

        var position = _target.transform.position;
        var dt = Time.deltaTime;
        if (_lastTargetPosition is { } last && dt > 0.0001f) {
            var velocity = (Vector2) (position - last) / dt;
            // Un salto de objetivo (otro jugador, caída) no es velocidad
            if (velocity.magnitude < 80f) {
                _targetBody.linearVelocity = Vector2.Lerp(_targetBody.linearVelocity, velocity, 0.5f);
            }
        }

        _lastTargetPosition = position;
    }

    /// <summary>
    /// Quien queda caído sin vida no puede apartarse: si la lava va a cubrir su cuerpo, sube junto al compañero en pie más
    /// bajo, que está por encima de la lava y puede levantarlo allí. La lava ya no lo persigue (no cuenta como en pie).
    /// </summary>
    private void RaiseDownedBody(float now) {
        var hero = HeroController.instance;
        if (!Revive.LocalDowned || hero == null || _players == null || now < _nextBodyRaise) {
            return;
        }

        var lavaY = _fsm.transform.position.y;
        if (lavaY < hero.transform.position.y - BodyMargin) {
            return;
        }

        Vector3? best = null;
        foreach (var player in _session.Players) {
            if (player.IsLocal || player.Scene != _scene || (_revive != null && _revive.IsDowned(player.Id)) ||
                !_players.TryGetAvatarPosition(player.Id, out var position) || position.y < lavaY + BodyMargin) {
                continue;
            }

            if (best == null || position.y < best.Value.y) {
                best = position;
            }
        }

        _nextBodyRaise = now + 2f;
        if (best is not { } target) {
            return;
        }

        SceneTravel.PlaceHere(hero, target);
        Log.Info($"Lava: el cuerpo de la Hornet local, caída, sube junto a un compañero en pie ({target.x:0.0}, {target.y:0.0})");
    }

    // =====================================================================================================
    // Dueño: manda la lava y atiende las caídas de los demás
    // =====================================================================================================

    private void Send(float now) {
        if (!_session.CanSend || now < _nextSend) {
            return;
        }

        _nextSend = now + SendSeconds;
        var writer = _session.Begin(StateMessage);
        writer.WriteFloat(_fsm.transform.position.y);
        writer.WriteFloat(_body != null ? _body.linearVelocity.y : 0f);
        _session.End();
    }

    private void OnFell(SessionPlayer from, PacketReader reader) {
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        if (from == null || from.IsLocal || _fsm == null || !IsOwner || from.Scene != _scene ||
            float.IsNaN(x) || float.IsNaN(y) || Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f) {
            return;
        }

        if (Array.IndexOf(RisingStates, _fsm.ActiveStateName) < 0) {
            Log.Info($"Lava: {from.Id} cayó, pero la lava no está subiendo ({_fsm.ActiveStateName}): no se para");
            return;
        }

        // Lo mismo que cuando cae la Hornet local: parar, bajar a 6 u por debajo de donde cayó y seguir
        Log.Info($"Lava: {from.Id} cayó en ({x:0.0}, {y:0.0}); la lava se para y baja");
        var now = Time.unscaledTime;
        _lockPosition = new Vector2(x, y);
        _lockLocal = false;
        _lockUntil = now + FallLockSeconds;
        _target.transform.position = new Vector3(x, y, _target.transform.position.z);
        _queued.Clear();
        _fsm.SendEvent("LAVA DEATH");
        _queued.Add((now, "HAZARD RESPAWN RESET"));
        _queued.Add((now + RespawnedDelay, "HAZARD RESPAWNED"));
    }

    private void RunQueued(float now) {
        for (var i = 0; i < _queued.Count; i++) {
            if (_queued[i].At > now) {
                continue;
            }

            var name = _queued[i].Event;
            _queued.RemoveAt(i--);
            _fsm.SendEvent(name);
        }
    }

    /// <summary>La Hornet local cae en un peligro: en la sala de la lava, la lava la mira a ella.</summary>
    private static void HazardRespawnResetPostfix(HeroController __instance) {
        try {
            _active?.OnLocalHazardReset(__instance);
        } catch (Exception e) {
            Log.Warn($"Lava: al avisar de la caída: {e.GetType().Name}: {e.Message}");
        }
    }

    private void OnLocalHazardReset(HeroController hero) {
        if (_session == null || _fsm == null || Array.IndexOf(Scenes, _scene) < 0 || hero == null) {
            return;
        }

        // El juego lo llama dos veces por caída (al caer y al reaparecer): cuenta la primera, como hace la FSM
        var now = Time.unscaledTime;
        if (now < _lastLocalFall + FallLockSeconds) {
            return;
        }

        _lastLocalFall = now;
        var position = hero.transform.position;
        _lockLocal = true;
        _lockUntil = now + FallLockSeconds;
        if (_target != null) {
            _target.transform.position = position;
        }

        if (IsOwner || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(FellMessage);
        writer.WriteFloat(position.x);
        writer.WriteFloat(position.y);
        _session.End();
        Log.Info($"Lava: la Hornet local cayó en ({position.x:0.0}, {position.y:0.0}); se avisa al dueño de la sala");
    }

    // =====================================================================================================
    // Los demás: la lava va como la del dueño
    // =====================================================================================================

    private void OnState(SessionPlayer from, PacketReader reader) {
        var y = reader.ReadFloat();
        var velocity = reader.ReadFloat();
        if (from == null || from.IsLocal || float.IsNaN(y) || float.IsNaN(velocity) || Mathf.Abs(y) > 100000f ||
            Mathf.Abs(velocity) > 1000f) {
            return;
        }

        if (_lastState < 0f || Time.unscaledTime - _lastState > StateTimeout) {
            Log.Info($"Lava: se sigue la del jugador {from.Id} (y={y:0.0})");
        }

        _lastState = Time.unscaledTime;
        _remoteY = y;
        _remoteVelocity = velocity;
    }

    /// <summary>Cuánto de la diferencia con la lava del dueño se corrige por segundo (con la velocidad, sin saltos).</summary>
    private const float FollowGain = 3f;

    /// <summary>Velocidad de corrección más alta sobre la del dueño.</summary>
    private const float MaxFollowCorrection = 4f;

    /// <summary>A partir de esta diferencia se pone en su sitio de golpe (llegó tarde a la sala, un corte de red).</summary>
    private const float SnapDistance = 2f;

    private void Follow() {
        var transform = _fsm.transform;
        var position = transform.position;
        // Entre mensaje y mensaje sigue con la velocidad del dueño
        var expected = _remoteY + _remoteVelocity * (Time.unscaledTime - _lastState);
        var error = expected - position.y;
        if (Mathf.Abs(error) > SnapDistance || _body == null) {
            if (Mathf.Abs(error) > 0.01f) {
                // Sin cuerpo, suave y sin depender de los fps; con él, solo de golpe si está muy lejos
                var step = Mathf.Abs(error) > SnapDistance ? 1f : 1f - Mathf.Exp(-FollowGain * Time.unscaledDeltaTime);
                transform.position = new Vector3(position.x, position.y + error * step, position.z);
            }

            if (_body != null) {
                _body.linearVelocity = new Vector2(0f, _remoteVelocity);
            }

            return;
        }

        // La diferencia se corrige con la velocidad: antes se movía la lava a saltos cada cuadro hacia la del dueño, y cada
        // paquete que llegaba antes o después hacía temblar la lava (con 240 fps, medio camino por cuadro)
        var correction = Mathf.Clamp(error * FollowGain, -MaxFollowCorrection, MaxFollowCorrection);
        _body.linearVelocity = new Vector2(0f, _remoteVelocity + correction);
    }

    public string Describe() => _fsm == null
        ? "lava[-]"
        : $"lava[{_fsm.ActiveStateName} y={_fsm.transform.position.y:0.0} dueño={IsOwner} objetivo={_target?.transform.position.y:0.0}]";
}
