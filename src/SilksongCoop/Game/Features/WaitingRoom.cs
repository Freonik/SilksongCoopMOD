using System.Collections.Generic;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// La sala de espera: el anfitrión abre la partida desde el título sin cargar todavía el mundo, los amigos entran con el
/// código (o por Steam) y todos ven quién está y quién dijo que está listo. Al pulsar «Empezar» el anfitrión carga el mundo
/// y cada invitado recibe el suyo en cuanto está listo (<see cref="WorldSync"/>); con la partida ya en marcha, quien entra
/// tarde ve la sala con «ya empezó» y pasa directo (entrar después).
/// <para>
/// El anfitrión lleva la cuenta de quién está listo y la reparte entera a todos en cada cambio (<see cref="StateMessage"/>);
/// cada invitado solo le dice si lo está (<see cref="ReadyMessage"/>). El formato y su validación están en
/// <see cref="RoomFrame"/>.
/// </para>
/// </summary>
internal sealed class WaitingRoom {
    /// <summary>Estoy listo / ya no (invitado → anfitrión).</summary>
    public const MessageType ReadyMessage = (MessageType) 127;

    /// <summary>La sala: quién está, quién está listo y si ya empezó (anfitrión → todos, y a cada uno al entrar).</summary>
    public const MessageType StateMessage = (MessageType) 128;

    /// <summary>
    /// El mundo que el anfitrión va a jugar cuando pulse «Empezar» (null si no hay sala abierta). Lo usan los ajustes de la
    /// partida para guardar en él lo que se elige antes de cargarlo.
    /// </summary>
    public static CoopWorldInfo PendingWorld { get; private set; }

    private GameSession _session;
    private readonly Dictionary<ushort, bool> _ready = new();
    private readonly RoomFrame.State _view = new();
    private readonly RoomFrame.State _scratch = new();
    private bool _started;

    /// <summary>Si ya se avisó a todos de que el mundo cargó y empezó (ver <see cref="Update"/>).</summary>
    private bool _announcedStarted;

    static WaitingRoom() {
        MessageRoutes.Register(ReadyMessage, Route.Server, reliable: true);
        MessageRoutes.Register(StateMessage, Route.Everyone, reliable: true);
    }

    /// <summary>La sala como la ve este PC (la propia, en el anfitrión; la última recibida, en el invitado).</summary>
    public RoomFrame.State View {
        get {
            if (_session != null && _session.IsHost) {
                Build(_view);
            }

            return _view;
        }
    }

    /// <summary>Si hay una sala abierta (anfitrión) a la que se puede dar «Empezar».</summary>
    public bool CanStart => _session != null && _session.IsHost && PendingWorld != null && !_started;

    /// <summary>
    /// Si este PC está en una sala sin mundo cargado: con la partida conectada y antes de jugar. El menú Multijugador
    /// enseña entonces la sala.
    /// </summary>
    public bool InRoom => _session != null && _session.IsActive && !Coop.InWorld && (_session.IsHost ? PendingWorld != null : true);

    public void Attach(GameSession session) {
        _session = session;
        _ready.Clear();
        _view.Started = false;
        _view.World = string.Empty;
        _view.Entries.Clear();
        _started = false;
        PendingWorld = null;
        session.On(ReadyMessage, OnReady);
        session.On(StateMessage, OnState);
        session.PlayerJoined += OnPlayerJoined;
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(ReadyMessage, null);
            _session.On(StateMessage, null);
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
        }

        _session = null;
        _ready.Clear();
        _started = false;
        PendingWorld = null;
    }

    /// <summary>El anfitrión abre la sala para este mundo (la partida ya está abierta, el mundo sin cargar).</summary>
    public void Open(CoopWorldInfo world) {
        if (_session == null || !_session.IsHost) {
            return;
        }

        PendingWorld = world;
        _started = false;
        _ready.Clear();
        Log.Info("Sala de espera abierta");
        Broadcast();
    }

    /// <summary>
    /// El anfitrión pulsa «Empezar»: avisa a todos y carga el mundo. Devuelve el motivo si no se pudo (y la sala sigue abierta).
    /// </summary>
    public string Start() {
        var world = PendingWorld;
        if (!CanStart || world == null) {
            return Lang.T("No hay una sala abierta", "There is no open room");
        }

        if (!CoopSaves.CanStart) {
            return Lang.T("Espera un momento: el juego aún no está listo", "Wait a moment: the game isn't ready yet");
        }

        _started = true;
        _announcedStarted = false;
        if (!CoopSaves.Start(world)) {
            _started = false;
            return Lang.T("No se pudo cargar el mundo", "Couldn't load the world");
        }

        Log.Info($"Sala de espera: se empieza con {_session.Players.Count} jugador(es), {CountReady()} listo(s)");
        // Desde aquí el mundo activo lleva los ajustes
        PendingWorld = null;
        return null;
    }

    /// <summary>
    /// Cada frame: cuando el mundo que el anfitrión mandó cargar ya cargó, se avisa a todos de que empezó. Antes se avisaba al
    /// pulsar «Empezar», y si el mundo no llegaba a cargar los invitados habían leído «empezó» sin que pasara.
    /// </summary>
    public void Update() {
        if (_started && !_announcedStarted && _session != null && _session.IsHost && Coop.InWorld && CoopSaves.WorldEntered) {
            _announcedStarted = true;
            Log.Info("Sala de espera: el mundo cargó, se avisa de que empezó");
            Broadcast();
        }
    }

    /// <summary>Cuántos invitados dijeron que están listos.</summary>
    public int CountReady() {
        var count = 0;
        foreach (var pair in _ready) {
            if (pair.Value) {
                count++;
            }
        }

        return count;
    }

    /// <summary>El invitado dice si está listo. Falso si ahora no se puede (sin partida o ya empezó).</summary>
    public bool SetReady(bool ready) {
        if (_session == null || _session.IsHost || !_session.CanSend || _view.Started) {
            return false;
        }

        RoomFrame.WriteReady(_session.Begin(ReadyMessage), ready);
        _session.End();
        return true;
    }

    // =====================================================================================================
    // Anfitrión
    // =====================================================================================================

    private void OnReady(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null || from.IsLocal) {
            return;
        }

        if (!RoomFrame.TryReadReady(reader, out var ready)) {
            Log.Warn($"El jugador {from.Id} envió un «listo» no válido");
            return;
        }

        if (_started || PendingWorld == null) {
            return;
        }

        _ready[from.Id] = ready;
        Broadcast();
    }

    private void OnPlayerJoined(SessionPlayer player) {
        if (_session == null || !_session.IsHost || player.IsLocal) {
            return;
        }

        _ready[player.Id] = false;
        Broadcast();
        // Al que acaba de llegar también, directo: puede que aún no esté entre los destinatarios de lo anterior
        Build(_scratch);
        RoomFrame.WriteState(_session.BeginTo(player, StateMessage), _scratch);
        _session.EndTo();
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_session == null || !_session.IsHost) {
            return;
        }

        _ready.Remove(player.Id);
        Broadcast();
    }

    /// <summary>Arma la sala con los jugadores de ahora, sus «listo» y si ya empezó.</summary>
    private void Build(RoomFrame.State state) {
        // «Empezó» solo cuando el mundo cargó de verdad: pedir abrirlo no basta, puede fallar al cargar
        state.Started = Coop.InWorld && CoopSaves.WorldEntered;
        state.World = (PendingWorld ?? CoopSaves.ActiveWorld)?.Name ?? string.Empty;
        state.Entries.Clear();
        var ordered = new List<SessionPlayer>(_session.Players);
        ordered.Sort((a, b) => a.Id.CompareTo(b.Id));
        foreach (var player in ordered) {
            if (state.Entries.Count >= RoomFrame.MaxEntries) {
                break;
            }

            var ready = player.Id == GameSession.HostPlayerId || _ready.TryGetValue(player.Id, out var value) && value;
            state.Entries.Add(new RoomFrame.Entry(player.Id, ready));
        }
    }

    private void Broadcast() {
        if (_session == null || !_session.IsHost || !_session.CanSend) {
            return;
        }

        Build(_scratch);
        RoomFrame.WriteState(_session.Begin(StateMessage), _scratch);
        _session.End();
    }

    // =====================================================================================================
    // Invitado
    // =====================================================================================================

    private void OnState(SessionPlayer from, PacketReader reader) {
        // Solo vale la sala que cuenta el anfitrión
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        if (!RoomFrame.TryReadState(reader, _scratch)) {
            Log.Warn("La sala del anfitrión no es válida: se ignora");
            return;
        }

        var wasStarted = _view.Started;
        _view.CopyFrom(_scratch);
        if (_view.Started && !wasStarted) {
            Log.Info("Sala de espera: el anfitrión empezó");
        }
    }
}
