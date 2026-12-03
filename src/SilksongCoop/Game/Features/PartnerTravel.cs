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

    private GameSession _session;
    private ushort _waitingFor;
    private float _askedAt;
    private bool _hasResult;
    private string _resultScene;
    private Vector2 _resultPosition;

    /// <summary>Último suelo que pisó Hornet local en la sala <see cref="_groundScene"/>.</summary>
    private Vector2 _ground;

    private string _groundScene;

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
        _waitingFor = 0;
        _hasResult = false;
        _resultScene = null;
    }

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

        var busy = LocalBusy();
        if (busy != null) {
            return busy;
        }

        _waitingFor = targetId;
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

        if (pd.atBench) {
            return Lang.T("Levántate del banco primero", "Get up from the bench first");
        }

        if (gm.GameState == GlobalEnums.GameState.CUTSCENE) {
            return Lang.T("Ahora no se puede: hay una escena", "Not now: there's a cutscene");
        }

        // Una memoria se deja por su final: salir viajando se saltaba la historia y dejaba su desenfoque en todas las salas
        if (leavesScene && gm.IsMemoryScene()) {
            return Lang.T("Ahora no se puede: estás en una memoria", "Not now: you're in a memory");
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
        if (_waitingFor != 0 && !_hasResult && Time.unscaledTime - _askedAt > AnswerTimeout) {
            _waitingFor = 0;
            Notice.Show(Lang.T("El compañero no respondió", "The partner didn't answer"));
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
            Notice.Show(busy);
            return;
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
        var name = _session.TryGetPlayer(targetId, out var target) ? target.Name : "?";
        if (refusal != Ok) {
            Notice.Show(Describe(refusal, name));
            Log.Info($"Ir con el jugador {targetId}: no (motivo {refusal})");
            return;
        }

        // Lo que llega se comprueba: un punto imposible o una sala sin nombre no se usa
        if (string.IsNullOrEmpty(scene) || float.IsNaN(x) || float.IsNaN(y) || Mathf.Abs(x) > 10000f ||
            Mathf.Abs(y) > 10000f) {
            Notice.Show(Lang.T("No se pudo ir con el compañero", "Couldn't go to the partner"));
            return;
        }

        _hasResult = true;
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
        byte refusal = Ok;
        if (!HostSettings.PartnerTravel) {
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

        if (hero.cState.dead) {
            return PartnerDead;
        }

        if (gm.IsMemoryScene()) {
            return PartnerMemory;
        }

        scene = current;
        position = _groundScene == current ? _ground : (Vector2) PlayerData.instance.hazardRespawnLocation;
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

    /// <summary>Las ayudas locales se hacen al volver a jugar.</summary>
    private void UpdateLocal() {
        if (_pendingLocal == LocalAction.None) {
            return;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.isPaused || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        var action = _pendingLocal;
        _pendingLocal = LocalAction.None;
        if (LocalBusy(action != LocalAction.Unstuck) is { } busy) {
            Notice.Show(busy);
            return;
        }

        if (action == LocalAction.Unstuck) {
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
