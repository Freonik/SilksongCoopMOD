using System;
using System.Collections.Generic;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// «Ir con …» del panel «Multijugador»: al quitar la pausa, Hornet aparece junto a un compañero (para reunirse o
/// desatascarse). Se le pregunta al compañero, a través del anfitrión, dónde está: responde con su sala y el último suelo
/// que pisó en ella (si está saltando, no se aparece en el aire; si aún no pisó suelo, su punto de reaparición). En la
/// misma sala se coloca allí; en otra, se viaja a esa sala (<see cref="SceneTravel"/>). El anfitrión decide si se puede
/// (ajuste «Ir con un compañero»). No se va con un compañero muerto, en una escena, cambiando de sala o en una memoria, ni
/// estando uno mismo muerto, sentado en un banco o cambiando de sala.
/// <para>También «Desatascar» (volver al último suelo seguro, como tras pinchos) y «Recargar la sala».</para>
/// </summary>
internal sealed class PartnerTravel {
    /// <summary>Quiero ir con este compañero (jugador → anfitrión).</summary>
    public const MessageType GoToRequest = (MessageType) 48;

    /// <summary>¿Dónde estás? Para este jugador (anfitrión → compañero).</summary>
    public const MessageType GoToQuery = (MessageType) 49;

    /// <summary>Dónde estoy, o por qué no se puede venir (compañero → anfitrión).</summary>
    public const MessageType GoToAnswer = (MessageType) 50;

    /// <summary>Adónde ir, o por qué no se puede (anfitrión → quien lo pidió).</summary>
    public const MessageType GoToResult = (MessageType) 51;

    /// <summary>Si no llega respuesta en este tiempo, se abandona.</summary>
    private const float AnswerTimeout = 8f;

    private const byte Ok = 0;
    private const byte NotAllowed = 1;
    private const byte NoPartner = 2;
    private const byte PartnerBusy = 3;
    private const byte PartnerDead = 4;
    private const byte PartnerMemory = 5;
    private const byte NotInWorld = 6;
    private const byte PartnerMinigame = 7;

    /// <summary>
    /// Salas de un minijuego que se entra por su propia puerta y solo se sale al terminarlo (la pesca en la lancha):
    /// quien llegara con «Ir con» quedaría en el mar sin partida propia y sin salida. A la pesca se entra con la invitación
    /// de quien la empieza (<see cref="TravelInvite"/>), por la puerta del juego.
    /// </summary>
    private static readonly HashSet<string> MinigameScenes = new(StringComparer.Ordinal) { CatchingGameSync.Room };

    /// <summary>Si es la sala de un minijuego con su propia entrada (ver <see cref="MinigameScenes"/>).</summary>
    public static bool IsMinigameRoom(string scene) => scene != null && MinigameScenes.Contains(scene);

    private GameSession _session;
    private ushort _waitingFor;
    private float _askedAt;
    private bool _hasResult;
    private string _resultScene;
    private Vector2 _resultPosition;

    /// <summary>Último suelo que pisó Hornet local en la sala <see cref="_groundScene"/>.</summary>
    private Vector2 _ground;

    private string _groundScene;

    /// <summary>
    /// Lo que espera quien entra a un mundo ya en marcha para ir al sitio del anfitrión (hasta cuándo se intenta; 0 si no
    /// hay nada pendiente).
    /// </summary>
    private float _arrivalUntil;

    private float _arrivalNextTry;

    /// <summary>La petición en curso (y su resultado) es la de la llegada, no un «Ir con» del jugador.</summary>
    private bool _asksArrival;

    private bool _resultIsArrival;

    /// <summary>Lo más que se intenta la llegada (el anfitrión puede estar en una escena o una memoria).</summary>
    private const float ArrivalSeconds = 150f;

    /// <summary>Entre intento e intento de la llegada.</summary>
    private const float ArrivalRetrySeconds = 4f;

    static PartnerTravel() {
        MessageRoutes.Register(GoToRequest, Route.Server, reliable: true);
        MessageRoutes.Register(GoToQuery, Route.Server, reliable: true);
        MessageRoutes.Register(GoToAnswer, Route.Server, reliable: true);
        MessageRoutes.Register(GoToResult, Route.Server, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        Clear();
        session.On(GoToRequest, OnRequest);
        session.On(GoToQuery, OnQuery);
        session.On(GoToAnswer, OnAnswer);
        session.On(GoToResult, OnResult);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(GoToRequest, null);
            _session.On(GoToQuery, null);
            _session.On(GoToAnswer, null);
            _session.On(GoToResult, null);
        }

        _session = null;
        Clear();
    }

    private void Clear() {
        if (_arrivalUntil > 0f) {
            Log.Info("Llegada al mundo: se deja (la partida se reinició)");
        }

        _waitingFor = 0;
        _hasResult = false;
        _resultScene = null;
        _arrivalUntil = 0f;
        _asksArrival = false;
        _resultIsArrival = false;
    }

    /// <summary>
    /// Quien entra al mundo del anfitrión (la primera vez, tarde o tras una caída) va solo a su escena y a su punto en cuanto
    /// pueda jugar: así nadie tiene que pararse ni buscar al grupo. Lo llama el invitado al empezar a cargar el mundo.
    /// </summary>
    public void QueueArrival() {
        if (_session == null || _session.IsHost) {
            return;
        }

        _arrivalUntil = Time.unscaledTime + ArrivalSeconds;
        _arrivalNextTry = Time.unscaledTime + 2f;
        Log.Info("Llegada al mundo: se irá al punto del anfitrión en cuanto se pueda");
    }

    /// <summary>Pide ir con el anfitrión sin pasar por el ajuste «Ir con un compañero» (no es un viaje por gusto).</summary>
    private void RequestArrival() {
        _waitingFor = GameSession.HostPlayerId;
        _asksArrival = true;
        _askedAt = Time.unscaledTime;
        _hasResult = false;
        var writer = _session.Begin(GoToRequest);
        writer.WriteUShort(GameSession.HostPlayerId);
        writer.WriteByte(1);
        _session.End();
    }

    /// <summary>Cada frame: si toca, intenta la llegada pendiente.</summary>
    private void UpdateArrival() {
        if (_arrivalUntil <= 0f) {
            return;
        }

        var now = Time.unscaledTime;
        var cancel = now > _arrivalUntil ? "no se pudo ir al anfitrión a tiempo; se queda donde reapareció"
            : _session == null ? "sin partida"
            : _session.IsHost ? "este PC es el anfitrión"
            : !Coop.InWorld ? "sin mundo abierto"
            : Coop.IsWorldHost ? "el mundo es de este PC"
            : null;
        if (cancel != null) {
            Log.Info($"Llegada al mundo: se deja ({cancel})");
            _arrivalUntil = 0f;
            _arrivalWait = null;
            return;
        }

        if (now < _arrivalNextTry || _waitingFor != 0 || _hasResult || !_session.CanSend) {
            return;
        }

        var gm = GameManager.instance;
        // Primero el prólogo de un personaje nuevo y el banco donde reaparece: se espera a poder jugar
        var wait = gm == null ? "sin juego"
            : gm.isPaused ? "pausa"
            : gm.GameState != GlobalEnums.GameState.PLAYING ? $"estado {gm.GameState}"
            : GuestPrologue.Pending ? "prólogo del personaje nuevo"
            : CoopRunner.CurrentScene() == "Opening_Sequence" ? "secuencia de inicio"
            : LocalBusy();
        if (wait != null) {
            // Una línea por motivo nuevo: si se queda esperando, el registro dice qué la frena
            if (wait != _arrivalWait) {
                Log.Info($"Llegada al mundo: se espera ({wait})");
                _arrivalWait = wait;
            }

            return;
        }

        _arrivalWait = null;
        _arrivalNextTry = now + ArrivalRetrySeconds;
        Log.Info("Llegada al mundo: se pide ir al anfitrión");
        RequestArrival();
    }

    /// <summary>Lo último que frenó la llegada (para no repetirlo en el registro).</summary>
    private string _arrivalWait;

    // =====================================================================================================
    // Quien pide
    // =====================================================================================================

    /// <summary>Ir con ese compañero al quitar la pausa. Devuelve el error para el panel, o null si se pidió.</summary>
    public string Request(ushort targetId) {
        if (_session == null || !_session.CanSend) {
            return Lang.T("No hay partida", "No game");
        }

        if (!HostSettings.PartnerTravel) {
            return Lang.T("El host no permite ir con un compañero", "The host doesn't allow going to a partner");
        }

        if (_waitingFor != 0) {
            return Lang.T("Espera a que responda el compañero", "Wait for the partner to answer");
        }

        var busy = LocalBusy();
        if (busy != null) {
            return busy;
        }

        _waitingFor = targetId;
        _asksArrival = false;
        _askedAt = Time.unscaledTime;
        _hasResult = false;
        var writer = _session.Begin(GoToRequest);
        writer.WriteUShort(targetId);
        _session.End();
        return null;
    }

    /// <summary>
    /// Lo que impide moverse a Hornet local ahora (null si nada). <paramref name="leavesScene"/>: si el movimiento cambia
    /// de sala (viajar, recargar, la captura en grupo); «Desatascar» no, y sirve también dentro de una memoria.
    /// </summary>
    internal static string LocalBusy(bool leavesScene = true) {
        var hero = HeroController.instance;
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (hero == null || gm == null || pd == null || CoopRunner.CurrentScene().Length == 0 || SceneTravel.Active) {
            return Lang.T("Ahora no se puede: espera a estar jugando", "Not now: wait until you're playing");
        }

        if (Revive.LocalDowned) {
            return Lang.T("Ahora no se puede: has caído", "Not now: you're down");
        }

        if (hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning) {
            return Lang.T("Ahora no se puede: estás cayendo", "Not now: you're falling");
        }

        // Sentada de verdad es atBench y sin mando: el juego deja atBench puesto al aparecer de pie junto al banco (quien
        // entra a un mundo ya empezado) y entonces la llegada al anfitrión se quedaba esperando para siempre
        if (World.BenchSeat.LocalSitting()) {
            return Lang.T("Levántate del banco primero", "Get up from the bench first");
        }

        if (gm.GameState == GlobalEnums.GameState.CUTSCENE) {
            return Lang.T("Ahora no se puede: hay una escena", "Not now: there's a cutscene");
        }

        // Una memoria se deja por su final: salir viajando se saltaba la historia y dejaba su desenfoque en todas las salas
        if (leavesScene && gm.IsMemoryScene()) {
            return Lang.T("Ahora no se puede: estás en una memoria", "Not now: you're in a memory");
        }

        // Del mar de la pesca se sale en el bote: al acabar la ronda el juego ya tiene el muelle cargado para la vuelta, y un
        // viaje a otra sala se quedaba cargando para siempre (comprobado con «Ir con» tras el final de la ronda)
        if (leavesScene && IsMinigameRoom(CoopRunner.CurrentScene())) {
            return Lang.T("Ahora no se puede: el bote te lleva de vuelta al acabar la pesca",
                "Not now: the boat takes you back when the fishing ends");
        }

        // Colgada de algo y sin mando: una jaula (la de la Losa, la del banco trampa) o un agarre
        if (hero.controlReqlinquished && hero.transform.parent != null) {
            return Lang.T("Ahora no se puede: estás atrapada", "Not now: you're trapped");
        }

        return null;
    }

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        TrackGround();
        UpdateLocal();
        UpdateArrival();
        if (_waitingFor != 0 && !_hasResult && Time.unscaledTime - _askedAt > AnswerTimeout) {
            _waitingFor = 0;
            // La llegada se reintenta en silencio; solo un «Ir con» del jugador avisa
            if (!_asksArrival) {
                Notice.Show(Lang.T("El compañero no respondió", "The partner didn't answer"));
            }

            _asksArrival = false;
        }

        if (!_hasResult) {
            return;
        }

        // Se hace al volver a jugar (con la pausa quitada)
        var gm = GameManager.instance;
        if (gm == null || gm.isPaused || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        _hasResult = false;
        var busy = LocalBusy();
        if (busy != null) {
            // La llegada vuelve a intentarse sola cuando se pueda; un «Ir con» del jugador se avisa
            if (_resultIsArrival) {
                _arrivalNextTry = Time.unscaledTime + ArrivalRetrySeconds;
            } else {
                Notice.Show(busy);
            }

            return;
        }

        if (_resultIsArrival) {
            _arrivalUntil = 0f;
            _resultIsArrival = false;
        }

        var hero = HeroController.instance;
        if (_resultScene == CoopRunner.CurrentScene()) {
            var spot = Beside(_resultPosition, hero.transform.position.x > _resultPosition.x);
            SceneTravel.PlaceHere(hero, spot);
            Log.Info($"Junto al compañero en la misma sala ({spot.x:0.0}, {spot.y:0.0})");
        } else if (!SceneTravel.Begin(_resultScene, _resultPosition, target => Beside(target, true))) {
            Notice.Show(Lang.T("No se pudo ir con el compañero", "Couldn't go to the partner"));
        }
    }

    private void OnResult(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.Id != GameSession.HostPlayerId || _session.IsHost) {
            return;
        }

        var targetId = reader.ReadUShort();
        var refusal = reader.ReadByte();
        var scene = reader.ReadString(128);
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        HandleResult(targetId, refusal, scene, x, y);
    }

    private void HandleResult(ushort targetId, byte refusal, string scene, float x, float y) {
        if (targetId != _waitingFor) {
            return;
        }

        _waitingFor = 0;
        var arrival = _asksArrival;
        _asksArrival = false;
        var name = _session.TryGetPlayer(targetId, out var target) ? target.Name : "?";
        if (refusal != Ok) {
            if (arrival) {
                // El anfitrión no puede recibir ahora (escena, memoria, cayó): se reintenta; si es otro motivo, se deja
                Log.Info($"Llegada al mundo: el anfitrión no puede ahora (motivo {refusal})");
                if (refusal is NoPartner or NotAllowed) {
                    _arrivalUntil = 0f;
                }

                return;
            }

            Notice.Show(Describe(refusal, name));
            Log.Info($"Ir con el jugador {targetId}: no (motivo {refusal})");
            return;
        }

        // Lo que llega se comprueba: un punto imposible o una sala sin nombre no se usa
        if (string.IsNullOrEmpty(scene) || float.IsNaN(x) || float.IsNaN(y) || Mathf.Abs(x) > 10000f ||
            Mathf.Abs(y) > 10000f) {
            if (!arrival) {
                Notice.Show(Lang.T("No se pudo ir con el compañero", "Couldn't go to the partner"));
            }

            return;
        }

        _hasResult = true;
        _resultIsArrival = arrival;
        _resultScene = scene;
        _resultPosition = new Vector2(x, y);
        Log.Info($"Ir con el jugador {targetId}: a {scene}");
    }

    private static string Describe(byte refusal, string name) => refusal switch {
        NotAllowed => Lang.T("El host no permite ir con un compañero", "The host doesn't allow going to a partner"),
        PartnerBusy => Lang.F("{0} no está jugando ahora (escena o cambiando de sala)", "{0} isn't playing right now (cutscene or changing rooms)", name),
        PartnerDead => Lang.F("{0} está muerta ahora", "{0} is dead right now", name),
        PartnerMemory => Lang.F("{0} está en una memoria: no se puede ir allí", "{0} is in a memory: you can't go there", name),
        NotInWorld => Lang.T("No están en el mismo mundo", "You're not in the same world"),
        PartnerMinigame => Lang.F("{0} está en un minijuego: espera a que termine", "{0} is playing a minigame: wait until it ends", name),
        _ => Lang.T("Ese compañero ya no está", "That partner is gone")
    };

    // =====================================================================================================
    // Anfitrión
    // =====================================================================================================

    private void OnRequest(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var targetId = reader.ReadUShort();
        // La llegada de quien entra al mundo: solo hacia el anfitrión y sin pasar por el ajuste de «Ir con un compañero»
        var arrival = reader.Remaining > 0 && reader.ReadByte() == 1;
        byte refusal = Ok;
        if (arrival && targetId != GameSession.HostPlayerId) {
            refusal = NoPartner;
        } else if (!HostSettings.PartnerTravel && !arrival) {
            refusal = NotAllowed;
        } else if (targetId == from.Id || !_session.TryGetPlayer(targetId, out _)) {
            refusal = NoPartner;
        } else if (!CoopSaves.IsHostWorld) {
            refusal = NotInWorld;
        }

        if (refusal != Ok) {
            Deliver(from.Id, targetId, refusal, string.Empty, 0f, 0f);
            return;
        }

        if (targetId == _session.LocalId) {
            refusal = LocalAnswer(out var scene, out var position);
            Deliver(from.Id, targetId, refusal, scene, position.x, position.y);
            return;
        }

        _session.TryGetPlayer(targetId, out var target);
        var writer = _session.BeginTo(target, GoToQuery);
        writer.WriteUShort(from.Id);
        _session.EndTo();
    }

    private void OnAnswer(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var requesterId = reader.ReadUShort();
        var refusal = reader.ReadByte();
        var scene = reader.ReadString(128);
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        Deliver(requesterId, from.Id, refusal, scene, x, y);
    }

    /// <summary>Da la respuesta a quien la pidió (al propio anfitrión, si fue él).</summary>
    private void Deliver(ushort requesterId, ushort targetId, byte refusal, string scene, float x, float y) {
        if (requesterId == _session.LocalId) {
            HandleResult(targetId, refusal, scene, x, y);
            return;
        }

        if (!_session.TryGetPlayer(requesterId, out var requester)) {
            return;
        }

        var writer = _session.BeginTo(requester, GoToResult);
        writer.WriteUShort(targetId);
        writer.WriteByte(refusal);
        writer.WriteString(scene ?? string.Empty);
        writer.WriteFloat(x);
        writer.WriteFloat(y);
        _session.EndTo();
    }

    // =====================================================================================================
    // El compañero al que se va
    // =====================================================================================================

    private void OnQuery(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.Id != GameSession.HostPlayerId || _session.IsHost) {
            return;
        }

        var requesterId = reader.ReadUShort();
        var refusal = LocalAnswer(out var scene, out var position);
        var writer = _session.Begin(GoToAnswer);
        writer.WriteUShort(requesterId);
        writer.WriteByte(refusal);
        writer.WriteString(scene);
        writer.WriteFloat(position.x);
        writer.WriteFloat(position.y);
        _session.End();
    }

    /// <summary>Dónde está Hornet local para que un compañero venga, o por qué no puede.</summary>
    private byte LocalAnswer(out string scene, out Vector2 position) {
        scene = string.Empty;
        position = Vector2.zero;
        var hero = HeroController.instance;
        var gm = GameManager.instance;
        var current = CoopRunner.CurrentScene();
        if (!Coop.InWorld) {
            return NotInWorld;
        }

        if (hero == null || gm == null || current.Length == 0 || gm.GameState == GlobalEnums.GameState.CUTSCENE ||
            SceneTravel.Active) {
            return PartnerBusy;
        }

        if (hero.cState.dead || Revive.LocalDowned) {
            return PartnerDead;
        }

        if (gm.IsMemoryScene()) {
            return PartnerMemory;
        }

        if (MinigameScenes.Contains(current)) {
            return PartnerMinigame;
        }

        // Sin un suelo pisado en esta sala, o a mitad de una transición, no hay un sitio fiable (el punto de reaparición
        // de pinchos puede ser de otra sala): se contesta «ocupado» y quien pide lo intenta luego
        if (_groundScene != current || hero.cState.transitioning) {
            return PartnerBusy;
        }

        scene = current;
        position = _ground;
        return Ok;
    }

    /// <summary>Cuánto se aparta Hornet del compañero al llegar, a un lado (si cabe).</summary>
    private const float SideStep = 1.4f;

    /// <summary>
    /// Un sitio junto al compañero: a un lado si no hay pared en medio, hay suelo a la misma altura que el suyo y nada que
    /// haga daño; si no, el suyo mismo. Así las dos Hornet no quedan una encima de la otra.
    /// </summary>
    private static Vector2 Beside(Vector2 target, bool preferRight) {
        var terrain = LayerMask.GetMask("Terrain");
        if (terrain == 0) {
            return target;
        }

        var ground = Physics2D.Raycast(target + Vector2.up * 0.5f, Vector2.down, 3f, terrain);
        if (ground.collider == null) {
            return target;
        }

        foreach (var side in preferRight ? new[] { SideStep, -SideStep } : new[] { -SideStep, SideStep }) {
            var direction = new Vector2(Mathf.Sign(side), 0f);
            if (Physics2D.Raycast(target + Vector2.up * 0.5f, direction, Mathf.Abs(side) + 0.4f, terrain).collider != null) {
                continue;
            }

            var spot = new Vector2(target.x + side, target.y);
            var below = Physics2D.Raycast(spot + Vector2.up * 0.5f, Vector2.down, 3f, terrain);
            if (below.collider == null || Mathf.Abs(below.point.y - ground.point.y) > 0.25f || Harmful(spot)) {
                continue;
            }

            return spot;
        }

        return target;
    }

    /// <summary>Si en ese hueco (o justo debajo, donde estarían los pinchos) hay algo que hace daño.</summary>
    private static bool Harmful(Vector2 spot) {
        foreach (var collider in Physics2D.OverlapBoxAll(spot + Vector2.down * 0.3f, new Vector2(0.8f, 1.6f), 0f)) {
            if (collider != null && collider.GetComponentInParent<DamageHero>() != null) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Apunta el último suelo que pisa Hornet local (quieta en el suelo, sin caer ni volver de pinchos).</summary>
    private void TrackGround() {
        var hero = HeroController.instance;
        if (hero == null || !hero.cState.onGround || hero.cState.dead || hero.cState.hazardDeath ||
            hero.cState.hazardRespawning || hero.cState.transitioning) {
            return;
        }

        var scene = CoopRunner.CurrentScene();
        if (scene.Length == 0) {
            return;
        }

        _groundScene = scene;
        _ground = hero.transform.position;
    }

    // =====================================================================================================
    // Ayudas locales
    // =====================================================================================================

    /// <summary>Volver al último sitio seguro (como tras pinchos). Devuelve el error para el panel, o null.</summary>
    public string RequestUnstuck() {
        var busy = LocalBusy(false);
        if (busy != null) {
            return busy;
        }

        _pendingLocal = LocalAction.Unstuck;
        return null;
    }

    /// <summary>Volver a cargar la sala y aparecer en el último suelo pisado. Devuelve el error, o null.</summary>
    public string RequestReload() {
        var busy = LocalBusy();
        if (busy != null) {
            return busy;
        }

        _pendingLocal = LocalAction.Reload;
        return null;
    }

    private enum LocalAction {
        None,
        Unstuck,
        Reload
    }

    private LocalAction _pendingLocal;

    /// <summary>Desde cuándo se juega sin pausa (para las ayudas locales).</summary>
    private float _playingSince = -1f;

    /// <summary>Lo que se espera tras quitar la pausa antes de hacer una ayuda local.</summary>
    private const float ResumeSettle = 0.4f;

    /// <summary>Las ayudas locales se hacen al volver a jugar.</summary>
    private void UpdateLocal() {
        if (_pendingLocal == LocalAction.None) {
            return;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.isPaused || gm.GameState != GlobalEnums.GameState.PLAYING) {
            _playingSince = -1f;
            return;
        }

        // Al quitar la pausa el juego tarda unos frames en devolver el mando: sin esperar, «Desatascar» lo tomaba por
        // Hornet sin mando
        if (_playingSince < 0f) {
            _playingSince = Time.unscaledTime;
        }

        if (Time.unscaledTime - _playingSince < ResumeSettle) {
            return;
        }

        var action = _pendingLocal;
        _pendingLocal = LocalAction.None;
        if (LocalBusy(action != LocalAction.Unstuck) is { } busy) {
            Notice.Show(busy);
            return;
        }

        if (action == LocalAction.Unstuck) {
            // Primero lo que se quedó abierto (una charla, un sí/no, un título, Hornet sin mando): se cierra sin moverla. Si no
            // había nada, al último sitio seguro (si además estaba metida en el suelo, se pulsa otra vez)
            if (StuckRescue.Release("Desatascar")) {
                return;
            }

            Log.Info("Desatascar: al último sitio seguro");
            gm.HazardRespawn();
            return;
        }

        var scene = CoopRunner.CurrentScene();
        var position = _groundScene == scene ? _ground : (Vector2) PlayerData.instance.hazardRespawnLocation;
        Log.Info($"Recargar la sala {scene}");
        if (!SceneTravel.Begin(scene, position)) {
            Notice.Show(Lang.T("No se pudo recargar la sala", "Couldn't reload the room"));
        }
    }

    /// <summary>Resumen para el registro de pruebas.</summary>
    public string Describe() =>
        $"esperando={_waitingFor} resultado={(_hasResult ? _resultScene : "-")} viaje={SceneTravel.Active} suelo={_groundScene} {_ground}";
}
