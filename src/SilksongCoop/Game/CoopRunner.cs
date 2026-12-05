using System;
using System.Collections;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using HarmonyLib;
using SilksongCoop.Game.Features;
using SilksongCoop.Game.Players;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Net.Transport;
using SilksongCoop.Plugin;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game;

/// <summary>
/// Lleva la partida en marcha: abre y cierra la sesión, sigue la sala local y, cada frame, envía el estado de Hornet,
/// actualiza la red y dibuja a los compañeros. Vive en un objeto que no se destruye al cambiar de sala.
/// </summary>
internal sealed class CoopRunner : MonoBehaviour {
    /// <summary>Puerto por defecto para hostear (distinto del de HKMultiplayer, para poder tener los dos).</summary>
    public const int DefaultPort = 26960;

    /// <summary>Un frame más largo que esto queda en el registro (carga lenta, ventana congelada).</summary>
    private const float LongFrameSeconds = 1.5f;

    public static CoopRunner Instance { get; private set; }

    public GameSession Session { get; private set; }

    public PlayerSync Players { get; } = new();

    /// <summary>Mundos coop: envío del mundo y los personajes entre el host y los demás, y guardado automático.</summary>
    public WorldSync World { get; } = new();

    /// <summary>Cómo está cada jugador (vida, seda, rosarios, zona) para el panel y los regalos.</summary>
    public PartnerVitals Vitals { get; } = new();

    public PartnerMap Map { get; } = new();

    /// <summary>Mensajes rápidos y marcas para los compañeros.</summary>
    public QuickChat Chat { get; } = new();
    public CapeColor Cape { get; } = new();

    /// <summary>Skins de Hornet (hojas de Patchwork): la propia y las de los demás.</summary>
    public Skins Skins { get; } = new();
    public SharedProgress Progress { get; } = new();
    public RoomRecheck Rooms { get; } = new();
    public ChallengeNotices Challenges { get; } = new();
    public SharedUniqueItems UniqueItems { get; } = new();
    public FleaScoreboard Fleas { get; } = new();
    public RunnerMirror Runner { get; } = new();
    public LavaSync Lava { get; } = new();
    public DiceNotices Dice { get; } = new();
    public SessionSummary Summary { get; } = new();
    public PartyChat Talk { get; } = new();
    public SharedMapMarkers Markers { get; } = new();
    public FriendlyDuel Duel { get; } = new();

    public SharedScenes StoryScenes { get; } = new();

    public PartnerConversations Conversations { get; } = new();
    public DeliveryEscort Deliveries { get; } = new();
    public KeyDoors Keys { get; } = new();

    /// <summary>Botín igual en todas las pantallas: semillas del azar y sucesos en vivo (romper, golpear, abrir).</summary>
    public LootSync Loot { get; } = new();

    /// <summary>Hierba, postes y demás cosas del escenario que se rompen igual en todas las pantallas.</summary>
    public SceneryBreaks Scenery { get; } = new();

    /// <summary>Los temblores del mundo a la vez en todas las pantallas de la sala.</summary>
    public RumbleSync Rumble { get; } = new();
    public LiftSync Lifts { get; } = new();

    /// <summary>«Ponerme al nivel del host»: un invitado iguala su personaje al del anfitrión desde un banco, con Deshacer.</summary>
    public MatchHostLevel MatchHost { get; } = new();

    /// <summary>Detector de desincronía (solo diagnóstico).</summary>
    public DesyncCheck Desync { get; } = new();

    /// <summary>HUD de los compañeros (vida, seda, estado y flechas), con la interfaz uGUI del mod.</summary>
    public PartnerHud Hud { get; } = new();

    /// <summary>Barra de vida de los jefes, abajo en el centro (ajuste «Barra del jefe»).</summary>
    public BossBar Bosses { get; } = new();

    /// <summary>Barras de vida pequeñas sobre los enemigos heridos (ajuste «Barras de enemigos»).</summary>
    public EnemyBars EnemyHealthBars { get; } = new();

    /// <summary>Aviso de conexión arriba en el centro (ping alto, inestable, sin conexión, recuperada).</summary>
    public ConnectionHud Connection { get; } = new();

    /// <summary>Regalar rosarios (lo valida el anfitrión).</summary>
    public RosaryGifts Gifts { get; } = new();

    /// <summary>Ir con un compañero, desatascarse y recargar la sala.</summary>
    public PartnerTravel Travel { get; } = new();

    /// <summary>Viajar juntos en campana o en tubo, aceptándolo.</summary>
    public TravelInvite Invites { get; } = new();

    /// <summary>Avisar a todos cuando alguien llega a un final.</summary>
    public SharedEndings Endings { get; } = new();

    /// <summary>Caer en vez de morir y levantar a los compañeros caídos con bind.</summary>
    public Revive Revive { get; } = new();

    /// <summary>Capullos compartidos: cada uno ve el de los demás y romperlo se lo devuelve a su dueño.</summary>
    public CocoonSync Cocoons { get; } = new();

    /// <summary>Captura en grupo: cuando la Mosca de Losa atrapa a uno, los de su sala van también.</summary>
    public CaptureSync Captures { get; } = new();
    public SharedCurse Curse { get; } = new();

    /// <summary>Enemigos compartidos: cada uno lo mueve un PC y los demás ven su marioneta.</summary>
    public Enemies.EnemySync Enemies { get; } = new();

    /// <summary>Tiempo máximo que el host espera el personaje de cada invitado antes de cerrar.</summary>
    private const float CollectTimeout = 4f;

    /// <summary>Lo más que espera el anfitrión, tras su final, a que los demás acaben el suyo.</summary>
    private const float EndingWaitTimeout = 180f;

    /// <summary>Se acabó de recoger a los invitados: ya se puede cerrar el juego.</summary>
    private static bool _quitReady;

    /// <summary>Último estado legible de la conexión (para el menú y el registro). Sin partida, en el idioma de ahora.</summary>
    public string Status => _status ?? Lang.T("Sin partida", "No game");

    private string _status;

    /// <summary>Sesión que se cerró desde dentro de su propio Update: se libera al terminar el frame.</summary>
    private GameSession _closing;

    /// <summary>Si la sesión que se cierra era la del anfitrión (el invitado, en cambio, vuelve al título).</summary>
    private bool _closingWasHost;

    public static void Create(Harmony harmony) {
        if (Instance != null) {
            return;
        }

        var go = new GameObject("SilksongCoop");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<CoopRunner>();
        Instance.Install(harmony);
    }

    private void Install(Harmony harmony) {
        // Lo que crea Hornet fuera de su cuerpo, para el espejo
        try {
            global::SilksongCoop.Game.Players.Visuals.HeroOwnership.Install(harmony);
            global::SilksongCoop.Game.Players.Sounds.SoundCapture.Install(harmony);
        } catch (Exception e) {
            Log.Error("La vigilancia de lo que crea Hornet (el espejo no mostrará proyectiles ni efectos sueltos)", e);
        }

        // La pausa no para el juego en coop, y los viajes a un punto de otra sala
        try {
            PauseKeepsRunning.Install(harmony);
            SceneTravel.Install(harmony);
            UI.SessionMenu.Install(harmony);
        } catch (Exception e) {
            Log.Error("La pausa en coop o los viajes entre salas", e);
        }

        try {
            TravelInvite.Install(harmony);
        } catch (Exception e) {
            Log.Error("Viajar juntos en campana o en tubo (cada uno viajará por su cuenta)", e);
        }

        try {
            PartnerNeedolin.Install(harmony);
        } catch (Exception e) {
            Log.Error("Needolin a dúo (solo contará el Needolin propio)", e);
        }

        try {
            LavaSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Una sola lava (las caídas de los compañeros no pararán la lava)", e);
        }

        try {
            MazeSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Laberinto común (cada PC sorteará su propio laberinto)", e);
        }

        try {
            SharedMapMarkers.Install(harmony);
        } catch (Exception e) {
            Log.Error("Marcas del mapa compartidas (no se verán las de los compañeros)", e);
        }

        try {
            DeliveryEscort.Install(harmony);
        } catch (Exception e) {
            Log.Error("Escoltar entregas (un paquete roto podría avisarse como entregado)", e);
        }

        try {
            SharedEndings.Install(harmony);
        } catch (Exception e) {
            Log.Error("Saltar los finales por votación (cada uno saltará por su cuenta)", e);
        }

        // Enemigos compartidos: golpes a las marionetas y muertes
        try {
            global::SilksongCoop.Game.Enemies.EnemySync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Los ganchos de los enemigos (los golpes a enemigos de otro PC no llegarán)", e);
        }

        // El mundo compartido en vivo: objetos de las salas
        try {
            SharedProgress.Install(harmony);
            RoomRecheck.Install(harmony);
            CoopSaves.GuestSaving += _ => SharedProgress.FlushNow();
        } catch (Exception e) {
            Log.Error("Los objetos de sala compartidos (se compartirán al volver a entrar al mundo)", e);
        }

        // El botín sale igual en todas las pantallas: si falla, cada PC sortea el suyo como siempre
        try {
            LootHooks.Install(harmony);
        } catch (Exception e) {
            Log.Error("El botín igual en todas las pantallas (cada PC sorteará el suyo)", e);
        }

        // Lo que se rompe del escenario: si falla, cada PC ve el suyo como antes
        try {
            SceneryBreaks.Install(harmony);
        } catch (Exception e) {
            Log.Error("El escenario roto en todas las pantallas (cada PC verá el suyo)", e);
        }

        try {
            RumbleSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Los temblores del mundo compartidos (cada PC temblará por su cuenta)", e);
        }

        try {
            LiftSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Los ascensores compartidos (cada PC moverá el suyo)", e);
        }

        try {
            SceneryRandom.Install(harmony);
        } catch (Exception e) {
            Log.Error("El azar del escenario igual en todos los PC (cada PC sorteará el suyo)", e);
        }

        try {
            GuestPrologue.Install(harmony);
        } catch (Exception e) {
            Log.Error("El prólogo de los invitados (entrarán sin verlo)", e);
        }

        try {
            PartnerConversations.Install(harmony);
        } catch (Exception e) {
            Log.Error("Las charlas de los compañeros en subtítulo", e);
        }

        try {
            SharedScenes.Install(harmony);
        } catch (Exception e) {
            Log.Error("Escenas juntos (cada PC vivirá las escenas por su cuenta)", e);
        }

        // Caer en vez de morir y levantar con bind: si falla, el juego muere como siempre
        try {
            Features.Revive.Install(harmony);
            CaptureSync.Install(harmony);
            SharedCurse.Install(harmony);
        } catch (Exception e) {
            Log.Error("Caer y revivir (se muere como siempre)", e);
        }

        // Skins de Hornet: si falla, todos se ven con el dibujo normal
        try {
            Skins.Install(harmony);
        } catch (Exception e) {
            Log.Error("Las skins de Hornet (todos se verán con el dibujo normal)", e);
        }

        // El host vuelve al menú: antes recoge el personaje de cada invitado
        var returnToMenu = AccessTools.Method(typeof(GameManager), "ReturnToMainMenu");
        if (returnToMenu != null) {
            harmony.Patch(returnToMenu, postfix: new HarmonyMethod(typeof(CoopRunner), nameof(ReturnToMainMenuPostfix)));
        } else {
            Log.Error("No se encontró GameManager.ReturnToMainMenu: al salir, el host no recogerá el personaje de los invitados");
        }

        // Al volver al menú desde un mundo, la sesión termina (el invitado no sigue conectado ni el host abierto)
        CoopSaves.ExitedWorld += () => {
            if (Session != null) {
                Leave();
            }
        };
        World.WorldRejected += reason => {
            Log.Warn($"No se pudo entrar en el mundo del host: {reason}");
            SetStatus(reason);
            _closing = Session;
            _closingWasHost = true;
        };

        // Cerrar el juego siendo host con invitados: se recogen sus personajes, se guarda el mundo y entonces se cierra
        Application.wantsToQuit += () => {
            if (_quitReady || !World.HasGuestsToSave) {
                return true;
            }

            StartCoroutine(CollectGuestsAndQuit());
            return false;
        };
    }

    private static void ReturnToMainMenuPostfix(ref IEnumerator __result, bool isEndGame) {
        if (Instance != null) {
            __result = Instance.CollectGuestsThen(__result, isEndGame);
        }
    }

    private IEnumerator CollectGuestsThen(IEnumerator next, bool isEndGame) {
        World.MarkLeaving();
        // Tras el final del anfitrión, los que lo ven con él acaban sus créditos antes de cerrar la partida
        if (isEndGame && Endings.OthersWatching) {
            Log.Info("Final: esperando a que los demás acaben el final antes de cerrar");
            Notice.Show(Lang.T("Esperando a que los demás acaben el final...", "Waiting for the others to finish the ending..."),
                EndingWaitTimeout);
            var until = Time.unscaledTime + EndingWaitTimeout;
            while (Endings.OthersWatching && Time.unscaledTime < until) {
                yield return null;
            }
        }

        if (World.HasGuestsToSave) {
            yield return World.CollectGuests(CollectTimeout);
        }

        yield return next;
    }

    private IEnumerator CollectGuestsAndQuit() {
        yield return World.CollectGuests(CollectTimeout);
        if (CoopSaves.IsHostWorld && HeroController.instance != null) {
            GameManager.instance.SaveGame(null);
        }

        _quitReady = true;
        Application.Quit();
    }

    // =====================================================================================================
    // Abrir y cerrar
    // =====================================================================================================

    /// <summary>Hostea en <paramref name="port"/>. Con <paramref name="roomCode"/> nulo se genera uno al azar.</summary>
    public bool Host(string name, int port, string roomCode = null) {
        Leave();
        UdpTransport udp;
        try {
            udp = new UdpTransport(port, new BufferPool(NetConstants.MaxDatagramSize));
        } catch (SocketException e) {
            SetStatus($"No se pudo abrir el puerto {port}: {e.Message}", $"Couldn't open port {port}: {e.Message}");
            return false;
        }

        udp.Error += message => Log.Warn($"Red: {message}");
        var code = roomCode != null ? RoomCode.Normalize(roomCode) : null;
        if (code == null || !RoomCode.IsValid(code)) {
            // Un código mal escrito (o uno viejo guardado en el mundo) dejaba una partida a la que nadie podía unirse
            if (roomCode != null) {
                Log.Warn("El código pedido no es válido: se genera uno nuevo");
            }

            code = RoomCode.Generate();
        }
        Session = GameSession.Host(udp, code, GameSession.CleanName(name), CurrentScene(), CoopPlugin.SessionVersion, Log.Info,
            threaded: true);
        Wire(Session);
        // Sin el código: el registro lo adjunta el jugador a sus reportes
        SetStatus($"Partida abierta en el puerto {port}", $"Game open on port {port}");
        return true;
    }

    /// <summary>Se une a la partida de <paramref name="address"/>.</summary>
    public bool Join(string address, int port, string roomCode, string name) {
        Leave();
        var code = RoomCode.Normalize(roomCode ?? string.Empty);
        if (!RoomCode.IsValid(code)) {
            SetStatus("El código no es válido: son 8 letras o números, como ABCD-EFGH",
                "The code isn't valid: it's 8 letters or numbers, like ABCD-EFGH");
            return false;
        }

        IPAddress ip;
        try {
            ip = IPAddress.TryParse(address.Trim(), out var parsed)
                ? parsed
                : Dns.GetHostAddresses(address.Trim()).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        } catch (SocketException) {
            ip = null;
        }

        if (ip == null) {
            SetStatus("No se encontró esa dirección", "That address wasn't found");
            return false;
        }

        UdpTransport transport;
        try {
            transport = new UdpTransport(0);
        } catch (SocketException e) {
            SetStatus($"No se pudo abrir la red: {e.Message}", $"Couldn't open the network: {e.Message}");
            return false;
        }

        transport.Error += message => Log.Warn($"Red: {message}");
        Session = GameSession.Join(transport, new IPEndPoint(ip, port), code, GameSession.CleanName(name),
            CoopPlugin.SessionVersion, Log.Info, threaded: true);
        Wire(Session);
        // Sin la IP: el estado va al registro
        SetStatus("Conectando con el host...", "Connecting to the host...");
        return true;
    }

    /// <summary>
    /// El anfitrión cierra la partida y sigue jugando en su mundo: antes recoge el personaje de cada invitado (como al salir
    /// al menú), para que nadie pierda lo hecho desde su último guardado.
    /// </summary>
    public void CloseGame() {
        if (Session == null || !Session.IsHost) {
            return;
        }

        StartCoroutine(CloseGameRoutine(Session));
    }

    private IEnumerator CloseGameRoutine(GameSession session) {
        if (World.HasGuestsToSave) {
            yield return World.CollectGuests(CollectTimeout);
        }

        if (Session == session) {
            Log.Info("El host cerró la partida");
            Leave();
        }
    }

    /// <summary>Sale de la partida (si hay una).</summary>
    public void Leave() {
        var session = Session;
        if (session == null) {
            return;
        }

        Session = null;
        // Antes que los demás: estando caída, cerrar la partida es morir de verdad
        Revive.Detach();
        Players.Detach();
        World.Detach();
        Vitals.Detach();
        Map.Detach();
        Desync.Detach();
        Chat.Detach();
        Cape.Detach();
        Skins.Detach();
        Rooms.Detach();
        Challenges.Detach();
        UniqueItems.Detach();
        Fleas.Detach();
        Runner.Detach();
        Lava.Detach();
        Dice.Detach();
        Summary.Detach();
        Talk.Detach();
        Markers.Detach();
        Duel.Detach();
        StoryScenes.Detach();
        Conversations.Detach();
        Deliveries.Detach();
        Keys.Detach();
        Loot.Detach();
        Scenery.Detach();
        Rumble.Detach();
        Lifts.Detach();
        MatchHost.Detach();
        Progress.Detach();
        Hud.Detach();
        Bosses.Detach();
        EnemyHealthBars.Detach();
        Connection.Detach();
        Gifts.Detach();
        Travel.Detach();
        Invites.Detach();
        Endings.Detach();
        Cocoons.Detach();
        Captures.Detach();
        Curse.Detach();
        Enemies.Detach();
        HostSettings.Detach();
        Log.SessionClock = null;
        session.Dispose();
        _status = null;
        Log.Info("Sin partida");
    }

    private void Wire(GameSession session) {
        // Cada línea del registro lleva la hora común de la partida («s=»): los registros de todos se pueden juntar
        Log.SessionClock = () => session.SessionMs;
        Players.Attach(session);
        World.Attach(session);
        HostSettings.Attach(session);
        Vitals.Attach(session);
        Map.Attach(session);
        Desync.Attach(session);
        Hud.Attach(session, Vitals, Players);
        Connection.Attach(session);
        Gifts.Attach(session, Vitals);
        Travel.Attach(session);
        Invites.Attach(session);
        Endings.Attach(session);
        Revive.Attach(session, Vitals, Players);
        Cocoons.Attach(session);
        Captures.Attach(session);
        Curse.Attach(session, Progress);
        Enemies.Attach(session, Players, Vitals);
        Chat.Attach(session, Enemies);
        Cape.Attach(session, Players);
        Skins.Attach(session);
        Progress.Attach(session);
        Rooms.Attach(session, Progress);
        Challenges.Attach(session, Progress);
        UniqueItems.Attach(session, Progress);
        Fleas.Attach(session);
        Runner.Attach(session);
        Lava.Attach(session, Players, Revive);
        Dice.Attach(session);
        Summary.Attach(session);
        Talk.Attach(session);
        Markers.Attach(session);
        Duel.Attach(session, Players);
        StoryScenes.Attach(session);
        Conversations.Attach(session);
        Deliveries.Attach(session, Players);
        Keys.Attach(session, World);
        Loot.Attach(session);
        Scenery.Attach(session);
        Rumble.Attach(session);
        Lifts.Attach(session);
        MatchHost.Attach(session);
        session.Connected += () => SetStatus($"Conectado como jugador {session.LocalId}", $"Connected as player {session.LocalId}");
        session.Disconnected += reason => {
            if (Session != session) {
                return;
            }

            // Llega desde dentro de session.Update(): se cierra al terminar el frame de red
            _closing = session;
            _closingWasHost = session.IsHost;
            SetStatus(DescribeDisconnect(reason, true), DescribeDisconnect(reason, false));
        };
        session.PlayerJoined += player => {
            if (!player.IsLocal) {
                Log.Info($"Entró el jugador {player.Id}");
            }
        };
        session.PlayerLeft += player => Log.Info($"Salió el jugador {player.Id}");
        session.PlayerSceneChanged += player => {
            if (!player.IsLocal) {
                Log.Info($"Jugador {player.Id} en {(player.Scene.Length > 0 ? player.Scene : "(cargando)")}");
            }
        };
    }

    private static string DescribeDisconnect(DisconnectReason reason, bool spanish) => reason switch {
        DisconnectReason.Timeout => spanish ? "Se perdió la conexión con la partida" : "The connection to the game was lost",
        DisconnectReason.WrongCode => spanish ? "El código no es el de la partida" : "That isn't the game's code",
        DisconnectReason.VersionMismatch => spanish
            ? "El host usa otra versión del mod o del juego"
            : "The host uses another version of the mod or the game",
        DisconnectReason.Full => spanish ? "La partida está llena" : "The game is full",
        DisconnectReason.Kicked => spanish ? "El host te sacó de la partida" : "The host kicked you from the game",
        DisconnectReason.Rejected => spanish ? "El host rechazó la conexión" : "The host rejected the connection",
        _ => spanish ? "La partida se cerró" : "The game was closed"
    };

    /// <summary>
    /// Direcciones IPv4 de este PC en la red local (las que debe usar un compañero de la misma red para unirse). Solo se
    /// enseña en el panel de la pausa cuando el anfitrión lo pide; no va al registro ni a la red.
    /// </summary>
    public static string LocalAddresses() {
        try {
            var addresses = Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Select(a => a.ToString())
                .ToList();
            return addresses.Count > 0 ? string.Join(" / ", addresses) : "127.0.0.1";
        } catch (SocketException) {
            return "?";
        }
    }

    private void SetStatus(string status) {
        _status = status;
        Log.Info(status);
    }

    /// <summary>El estado en el idioma del juego para el menú; al registro va siempre en español.</summary>
    private void SetStatus(string spanish, string english) {
        _status = Lang.T(spanish, english);
        Log.Info(spanish);
    }

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    /// <summary>Sala en la que se está jugando, o vacía (menú, cinemática, cargando).</summary>
    public static string CurrentScene() {
        var gm = GameManager.instance;
        if (gm == null || HeroController.instance == null || !gm.IsGameplayScene() || gm.IsInSceneTransition) {
            return string.Empty;
        }

        return gm.sceneName ?? string.Empty;
    }

    private void Update() {
        // Una sola consulta de versiones por sesión (si el jugador no la apagó); sin red o con el repositorio privado, solo el registro
        try {
            UpdateCheck.Begin(this);
        } catch (Exception e) {
            Log.Error("La búsqueda de actualizaciones", e);
        }

        // El botón «Multijugador» del título: se añade en cuanto el menú principal existe (y se rehace si el juego lo recrea)
        try {
            UI.MultiplayerMenu.EnsureInstalled();
        } catch (Exception e) {
            Log.Error("El menú Multijugador", e);
        }

        try {
            CoopSaves.Update();
        } catch (Exception e) {
            Log.Error("Los mundos coop", e);
        }

        // Un viaje a otra sala termina aunque la partida se haya cerrado por el camino
        try {
            SceneTravel.Update();
        } catch (Exception e) {
            Log.Error("El viaje entre salas", e);
        }

        // «Multijugador» en la pausa, solo con partida coop
        try {
            // También en el mundo propio con la partida cerrada: desde ahí se vuelve a abrir
            UI.SessionMenu.UpdateInstalled(Session != null || Coop.IsWorldHost);
        } catch (Exception e) {
            Log.Error("El menú Multijugador de la pausa", e);
        }
    }

    private void LateUpdate() {
        var session = Session;
        if (session == null) {
            return;
        }

        LogTraffic(session);

        var scene = CurrentScene();
        if (Time.unscaledDeltaTime > LongFrameSeconds) {
            Log.Warn($"El juego estuvo parado {Time.unscaledDeltaTime:0.0} s (sala {(scene.Length > 0 ? scene : "cargando")})");
        }

        // En bloques: un fallo en una parte no salta las demás (sin red un frame, el otro extremo podría cortar)
        try {
            session.SetLocalScene(scene);
            Players.SetLocalScene(scene);
        } catch (Exception e) {
            Log.Error("La sala local", e);
        }

        try {
            Players.UpdateOwnership();
        } catch (Exception e) {
            Log.Error("Lo que crea Hornet", e);
        }

        try {
            Map.LateUpdate();
        } catch (Exception e) {
            Log.Error("Los compañeros en el mapa", e);
        }

        try {
            Desync.Update(scene);
        } catch (Exception e) {
            Log.Error("El detector de desincronía", e);
        }

        try {
            Chat.Update(scene);
        } catch (Exception e) {
            Log.Error("Los mensajes rápidos", e);
        }

        try {
            Fleas.Update(scene);
        } catch (Exception e) {
            Log.Error("El marcador de las pulgas", e);
        }

        try {
            Runner.Update(scene);
        } catch (Exception e) {
            Log.Error("El corredor de las carreras", e);
        }

        try {
            Lava.Update(scene);
        } catch (Exception e) {
            Log.Error("La lava compartida", e);
        }

        try {
            Dice.Update(scene);
        } catch (Exception e) {
            Log.Error("Los dados a la vista", e);
        }

        try {
            Summary.Update();
        } catch (Exception e) {
            Log.Error("El resumen de la partida", e);
        }

        try {
            Talk.Update();
        } catch (Exception e) {
            Log.Error("El chat", e);
        }

        try {
            Markers.Update();
        } catch (Exception e) {
            Log.Error("Las marcas del mapa", e);
        }

        try {
            Duel.Update();
        } catch (Exception e) {
            Log.Error("El duelo", e);
        }

        try {
            StoryScenes.Update(scene);
        } catch (Exception e) {
            Log.Error("Escenas juntos", e);
        }

        try {
            Conversations.Update(scene);
        } catch (Exception e) {
            Log.Error("Las charlas de los compañeros", e);
        }

        try {
            Deliveries.Update(scene);
        } catch (Exception e) {
            Log.Error("Las entregas", e);
        }

        try {
            Cape.LateUpdate();
        } catch (Exception e) {
            Log.Error("El color de la capa", e);
        }

        try {
            Skins.Update();
        } catch (Exception e) {
            Log.Error("Las skins", e);
        }

        try {
            Progress.Update();
        } catch (Exception e) {
            Log.Error("El mundo compartido", e);
        }

        // Antes que la sala: el rompible que llega por un aviso en vivo se rompe con su botín antes de que el cambio guardado lo rompa sin él
        try {
            Loot.Update(scene);
        } catch (Exception e) {
            Log.Error("El botín compartido", e);
        }

        try {
            Scenery.Update(scene);
        } catch (Exception e) {
            Log.Error("El escenario compartido", e);
        }

        try {
            Rooms.Update(scene);
        } catch (Exception e) {
            Log.Error("La sala ante los cambios del mundo", e);
        }

        try {
            Keys.Update(scene);
        } catch (Exception e) {
            Log.Error("Las cerraduras con llave", e);
        }

        try {
            Players.SendLocalState(Time.unscaledTimeAsDouble);
        } catch (Exception e) {
            Log.Error("El estado local", e);
        }

        try {
            session.Update();
        } catch (Exception e) {
            Log.Error("La red", e);
        }

        try {
            Players.UpdateAvatars();
        } catch (Exception e) {
            Log.Error("Los compañeros", e);
        }

        try {
            World.Update();
        } catch (Exception e) {
            Log.Error("El guardado del mundo", e);
        }

        try {
            HostSettings.Update();
            Vitals.Update();
            Map.Update();
            Travel.Update();
            Invites.Update();
            Endings.Update();
        } catch (Exception e) {
            Log.Error("El estado de los compañeros o los viajes", e);
        }

        try {
            Revive.Update();
        } catch (Exception e) {
            Log.Error("Caer y revivir", e);
        }

        try {
            Cocoons.Update(scene);
            Captures.Update();
            Curse.Update();
        } catch (Exception e) {
            Log.Error("Los capullos compartidos", e);
        }

        try {
            Enemies.Update(scene);
        } catch (Exception e) {
            Log.Error("Los enemigos compartidos", e);
        }

        // Después de dibujar a los remotos: el HUD de los compañeros usa la posición de sus marionetas
        try {
            Hud.Update(scene);
            Bosses.Update(scene);
            EnemyHealthBars.Update(scene);
            Connection.Update(scene);
        } catch (Exception e) {
            Log.Error("El HUD de los compañeros", e);
        }

        try {
            Revive.UpdateHud(scene);
        } catch (Exception e) {
            Log.Error("Los textos de caer y revivir", e);
        }

        if (_closing != null && _closing == Session) {
            _closing = null;
            // Se conserva el motivo (desconexión, mundo rechazado) para que el menú lo muestre
            var reason = Status;
            var guestInHostWorld = !_closingWasHost && CoopSaves.ActiveWorld != null && !CoopSaves.IsHostWorld;
            Leave();
            SetStatus(reason);
            if (guestInHostWorld) {
                StartCoroutine(GuestBackToMenu(reason));
            }
        }
    }

    /// <summary>
    /// El invitado se quedó sin partida (el host la cerró, lo sacó o se cortó la conexión): el mundo es del host y no se
    /// puede seguir jugando en él, así que se avisa y se vuelve al título. Se usa la salida de emergencia del juego, que
    /// funciona desde cualquier estado (con la pausa abierta, en un banco, cayendo) y guarda si puede.
    /// </summary>
    private IEnumerator GuestBackToMenu(string reason) {
        UI.Notice.Show(UI.Lang.F("{0}. Volviendo al menú…", "{0}. Returning to the menu…", reason), 5f);
        Log.Info("Sin partida en el mundo del host: vuelta al título");
        var until = Time.unscaledTime + 3f;
        while (Time.unscaledTime < until) {
            yield return null;
        }

        while (GameManager.instance != null && GameManager.instance.IsInSceneTransition) {
            yield return null;
        }

        var ui = UIManager.instance;
        if (Session != null || CoopSaves.ActiveWorld == null || CoopSaves.IsHostWorld || ui == null) {
            yield break;
        }

        yield return ui.StartCoroutine(ui.EmergencyReturnToMainMenu());
    }

    /// <summary>Cada cuánto se apunta en el registro lo que gasta la red.</summary>
    private const float TrafficLogSeconds = 60f;

    private GameSession _trafficSession;
    private float _trafficSince;
    private long _trafficSent;
    private long _trafficReceived;

    /// <summary>
    /// Una línea por minuto con lo que se envió y recibió (con compañeros conectados): así un reporte de tirones o cortes
    /// dice si la red iba justa con solo el registro.
    /// </summary>
    private void LogTraffic(GameSession session) {
        var now = Time.unscaledTime;
        if (_trafficSession != session) {
            _trafficSession = session;
            _trafficSince = now;
            _trafficSent = session.BytesSent;
            _trafficReceived = session.BytesReceived;
            return;
        }

        if (now - _trafficSince < TrafficLogSeconds) {
            return;
        }

        var sent = session.BytesSent;
        var received = session.BytesReceived;
        var seconds = now - _trafficSince;
        if (session.Players.Count > 1) {
            Log.Info($"Red, último minuto: enviados {(sent - _trafficSent) / 1024f / seconds:0.0} KB/s, recibidos " +
                     $"{(received - _trafficReceived) / 1024f / seconds:0.0} KB/s ({session.Players.Count} jugadores)");
        }

        _trafficSince = now;
        _trafficSent = sent;
        _trafficReceived = received;
    }

    private void OnApplicationQuit() => Leave();

    private void OnDestroy() {
        Leave();
        if (Instance == this) {
            Instance = null;
        }
    }
}
