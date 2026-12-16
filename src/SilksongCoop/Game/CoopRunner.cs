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
using SilksongCoop.Steam;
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
    public CatchingGameSync Catching { get; } = new();
    public DiceNotices Dice { get; } = new();
    public SessionSummary Summary { get; } = new();
    public PartyChat Talk { get; } = new();
    public SharedMapMarkers Markers { get; } = new();
    public FriendlyDuel Duel { get; } = new();

    public SharedScenes StoryScenes { get; } = new();

    /// <summary>Dónde se juega y con cuántos, en la presencia de Steam.</summary>
    public SteamPresence Presence { get; } = new();

    /// <summary>Sala de espera: quién está y quién está listo antes de empezar, y la entrada después.</summary>
    public WaitingRoom Room { get; } = new();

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
    public ManualLiftSync ManualLifts { get; } = new();
    public MinesLiftSync MinesLifts { get; } = new();
    public CrankPlatSync Cranks { get; } = new();
    public NonLethalRespawnSync NonLethal { get; } = new();
    public Enemies.PartnerBindAwareness BindAwareness { get; } = new();

    public Players.StandInSync StandIns { get; } = new();

    public RingChainSync Rings { get; } = new();
    public RingSlideSync RingSlides { get; } = new();
    public RingRideSync RingRides { get; } = new();
    public CurveLoopSync CurveLoops { get; } = new();
    public LoopPhaseSync Loops { get; } = new();
    public AmbientParticlesSync AmbientParticles { get; } = new();
    public RandomTimerSync RandomTimers { get; } = new();
    public TalkOutroSync TalkOutros { get; } = new();
    public SharedRoomStates RoomStates { get; } = new();
    public SemiPersistentSync SemiPersistent { get; } = new();
    public QuestRewardSync QuestRewards { get; } = new();
    public FarLootSync FarLoot { get; } = new();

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
    private static bool _quitting;

    /// <summary>Último estado legible de la conexión (para el menú y el registro). Sin partida, en el idioma de ahora.</summary>
    public string Status => _status ?? Lang.T("Sin partida", "No game");

    private string _status;

    /// <summary>Sesión que se cerró desde dentro de su propio Update: se libera al terminar el frame.</summary>
    private GameSession _closing;

    /// <summary>Si la sesión que se cierra era la del anfitrión (el invitado, en cambio, vuelve al título).</summary>
    private bool _closingWasHost;

    /// <summary>Por qué se cerró la sesión de <see cref="_closing"/>.</summary>
    private DisconnectReason _closingReason;

    /// <summary>Si el invitado de <see cref="_closing"/> llegó a entrar en la partida (llegó a conectarse).</summary>
    private bool _closingWasInside;

    /// <summary>La última sesión que llegó a conectarse (para saber si un corte fue de alguien que ya estaba dentro).</summary>
    private GameSession _connectedSession;

    public static void Create(Harmony harmony) {
        if (Instance != null) {
            return;
        }

        var go = new GameObject("SilksongCoop");
        DontDestroyOnLoad(go);
        RoomIndex.SetPersistent(go);
        // Los mensajes lentos entran en la medición del mod, con su tipo
        SilksongCoop.Session.GameSession.SlowHandler = (type, ms) => FrameCost.CountSlow("mensaje " + type, ms);
        SilksongCoop.Session.GameSession.SlowFrame = FrameCost.NoteNetwork;
        SilksongCoop.Session.GameSession.SlowCall = FrameCost.CountSlow;
        Instance = go.AddComponent<CoopRunner>();
        Instance.Install(harmony);
    }

    /// <summary>
    /// Quita el objeto del mod (arranque fallido): sin él, nada del coop corre cada frame. <see cref="Instance"/> queda en
    /// null ya, no al final del frame cuando Unity lo destruye.
    /// </summary>
    public static void Shutdown() {
        var runner = Instance;
        if (runner == null) {
            return;
        }

        Instance = null;
        Destroy(runner.gameObject);
    }

    private void Install(Harmony harmony) {
        // Tipos del índice de sala que piden sistemas estáticos (sin constructor que corra al arrancar)
        RoomIndex.Track<RestBenchHelper>();
        RoomIndex.Track<NpcDialogueTitle>();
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

        // Los objetos que se buscan en cada sala, apuntados por el juego al activarse (sin recorrer la escena)
        try {
            LiveObjects.Install(harmony);
        } catch (Exception e) {
            Log.Error("Los objetos vivos (las piezas en bucle, los péndulos y el corredor se buscarán en la sala)", e);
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
            CatchingGameSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("La pesca en coop (cada uno pescará solo)", e);
        }

        try {
            SharedRoomStates.Install(harmony);
        } catch (Exception e) {
            Log.Error("Estado de sala compartido (cada PC verá la sala según su personaje)", e);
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
            CoopSaves.GuestSaving += _ => SharedProgress.FlushNow(spread: CoopSaves.Autosaving);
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
            SilksongCoop.Game.World.ShopSold.Install(harmony);
        } catch (Exception e) {
            Log.Error("Las tiendas con lo ya comprado (con la tienda abierta se podría pagar otra vez lo del mundo)", e);
        }

        try {
            PartnerVibration.Install(harmony);
        } catch (Exception e) {
            Log.Error("La vibración de cada jugador (los golpes de los compañeros pueden hacer vibrar el mando)", e);
        }

        try {
            LiftSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("Los ascensores compartidos (cada PC moverá el suyo)", e);
        }

        try {
            ManualLiftSync.Install(harmony);
            MinesLiftSync.Install(harmony);
            RingChainSync.Install(harmony);
            RingSlideSync.Install(harmony);
            RingRideSync.Install(harmony);
            CurveLoopSync.Install(harmony);
            AirshipSync.Install(harmony);
            RandomTimerSync.Install(harmony);
            LoopPhaseSync.Install(harmony);
            SemiPersistentSync.Install(harmony);
            QuestRewardSync.Install(harmony);
            FarLootSync.Install(harmony);
            CrankPlatSync.Install(harmony);
            NonLethalRespawnSync.Install(harmony);
        } catch (Exception e) {
            Log.Error("El ascensor manual compartido (cada PC moverá el suyo)", e);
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

        // En el título, «volver» abre la pregunta de salir del juego: mientras se reconecta, ese botón solo cancela la reconexión
        var quitPrompt = AccessTools.Method(typeof(UIManager), nameof(UIManager.UIShowQuitGamePrompt));
        if (quitPrompt != null) {
            harmony.Patch(quitPrompt, prefix: new HarmonyMethod(typeof(CoopRunner), nameof(QuitPromptPrefix)));
        } else {
            Log.Warn("No se encontró UIManager.UIShowQuitGamePrompt: cancelar la reconexión con «volver» abrirá también la pregunta de salir");
        }

        // El host vuelve al menú: antes recoge el personaje de cada invitado
        var returnToMenu = AccessTools.Method(typeof(GameManager), "ReturnToMainMenu");
        if (returnToMenu != null) {
            harmony.Patch(returnToMenu, postfix: new HarmonyMethod(typeof(CoopRunner), nameof(ReturnToMainMenuPostfix)));
        } else {
            Log.Error("No se encontró GameManager.ReturnToMainMenu: al salir, el host no recogerá el personaje de los invitados");
        }

        // Un archivo que no se pudo escribir en el disco (sin espacio, sin permisos, bloqueado): aviso en pantalla
        SafeFile.WriteFailed += file => MainThread.Post(() => Notice.Show(UI.Lang.F(
            "No se pudo guardar el mundo en el disco ({0}). Revisa el espacio libre y los permisos de la carpeta de partidas",
            "The world could not be saved to disk ({0}). Check the free space and the permissions of the saves folder", file), 8f));

        // Al volver al menú desde un mundo, la sesión termina (el invitado no sigue conectado ni el host abierto)
        CoopSaves.ExitedWorld += () => {
            if (Session != null) {
                Leave();
            }
        };
        // Quien entra al mundo del anfitrión va solo a su escena y a su punto cuando pueda jugar
        World.GuestEntering += () => Travel.QueueArrival();
        World.WorldRejected += reason => {
            Log.Warn($"No se pudo entrar en el mundo del host: {reason}");
            SetStatus(reason);
            _closing = Session;
            _closingWasHost = true;
        };

        // Cerrar el juego siendo host (con invitados o solo): se recogen sus personajes, se guarda el mundo y entonces se cierra
        Application.wantsToQuit += () => {
            if (_quitReady || !(World.HasGuestsToSave || HostWorldOpen)) {
                return true;
            }

            // Un segundo clic en cerrar mientras se recoge y guarda no repite la recogida ni el guardado
            if (_quitting) {
                return false;
            }

            _quitting = true;
            StartCoroutine(CollectGuestsAndQuit());
            return false;
        };
    }

    /// <summary>
    /// Con una reconexión en marcha (o recién cancelada en este mismo pulsar), «volver» en el título la cancela y no abre la
    /// pregunta de salir del juego: el orden entre el menú del juego y nuestro Update no está garantizado.
    /// </summary>
    private static bool QuitPromptPrefix() {
        try {
            var runner = Instance;
            if (runner == null) {
                return true;
            }

            if (runner._reconnect != null) {
                runner.StopReconnecting();
            } else if (Time.unscaledTime - runner._reconnectStoppedAt > 0.5f) {
                return true;
            }

            // El juego quita la selección antes de abrir la pregunta: sin devolverla, el mando no podría moverse por el título
            runner.StartCoroutine(HighlightTitleNextFrame());
            return false;
        } catch (Exception e) {
            Log.Error("Cancelar la reconexión desde la pregunta de salir", e);
            return true;
        }
    }

    /// <summary>Vuelve a seleccionar el botón por defecto del título, un cuadro después (cuando el juego ya soltó el suyo).</summary>
    private static IEnumerator HighlightTitleNextFrame() {
        yield return null;
        try {
            // Como hace el juego al mostrar el título
            var buttons = UIManager.instance != null ? UIManager.instance.mainMenuButtons : null;
            if (buttons != null) {
                buttons.HighlightDefault();
            } else {
                Log.Warn("Cancelar la reconexión: no se encontraron los botones del título para volver a seleccionar uno");
            }
        } catch (Exception e) {
            Log.Error("Volver a seleccionar un botón del título tras cancelar la reconexión", e);
        }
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

    /// <summary>Si se está jugando un mundo propio: al cerrar el juego hay que guardarlo aunque no haya invitados.</summary>
    private static bool HostWorldOpen =>
        CoopSaves.ActiveWorld != null && CoopSaves.IsHostWorld && HeroController.instance != null;

    private IEnumerator CollectGuestsAndQuit() {
        // Cualquier fallo aquí se registra y el cierre sigue: si la corrutina muriera a medias, _quitting se quedaría en
        // true sin _quitReady y wantsToQuit diría que no para siempre (el juego ya no se podría cerrar). Un iterador no
        // puede hacer yield dentro de un try con catch, así que la recogida se avanza a mano, con cada paso protegido.
        var quietBefore = false;
        IEnumerator collect = null;
        try {
            // Se mira antes de recoger: al terminar la recogida la sesión ya se cerró y, sin ella, no se sabe si hay pelea
            quietBefore = WorldSync.CanSaveOnQuit();
            collect = World.CollectGuests(CollectTimeout);
        } catch (Exception e) {
            Log.Error("Preparando la recogida de personajes al cerrar el juego", e);
        }

        while (collect != null) {
            bool more;
            try {
                more = collect.MoveNext();
            } catch (Exception e) {
                Log.Error("Recogiendo los personajes al cerrar el juego", e);
                more = false;
            }

            if (!more) {
                break;
            }

            yield return collect.Current;
        }

        try {
            var gm = GameManager.instance;
            if (HostWorldOpen && gm != null && quietBefore && WorldSync.CanSaveOnQuit()) {
                gm.SaveGame(null);
            } else if (HostWorldOpen) {
                // En una pelea, un fundido o una memoria el estado vivo está a medias (en la memoria lleva el de ella y no el
                // del personaje): no se recoge y se conserva el último guardado bueno, que ya está en el disco
                Log.Warn(gm != null && gm.IsMemoryScene()
                    ? "Cierre del juego dentro de una memoria: no se recoge el estado vivo, se conserva el último guardado bueno"
                    : "Cierre del juego en un momento no tranquilo (pelea, fundido o escena): no se recoge el estado vivo, se conserva el último guardado bueno");
            }
        } catch (Exception e) {
            // Sin guardar se conserva el último guardado bueno del disco; lo importante es que el juego se cierre
            Log.Error("Guardando el mundo al cerrar el juego", e);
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
        // Por dirección y, con Steam, también por Steam: cada invitado entra por la que pueda. Los dos comparten los búferes
        var pool = new BufferPool(NetConstants.MaxDatagramSize);
        // Con «Nadie» en «Partidas por Steam» no se escucha por Steam ni se abre sala
        var access = Settings.Current.SteamAccess;
        var steam = access == Settings.SteamAccessNobody ? null : SteamLink.Platform;
        UdpTransport udp = null;
        try {
            udp = new UdpTransport(port, pool);
            udp.Error += message => Log.Warn($"Red: {message}");
        } catch (SocketException e) {
            if (steam == null) {
                SetStatusF("No se pudo abrir el puerto {0}: {1}", "Couldn't open port {0}: {1}", port, e.Message);
                return false;
            }

            // Por Steam se puede hostear igual: solo que nadie entrará por dirección
            Log.Warn($"No se pudo abrir el puerto {port} ({e.Message}): la partida se abre solo por Steam");
        }

        ITransport transport = udp;
        if (steam != null) {
            var peers = new PeerTransport(steam, pool);
            transport = udp != null ? new CompositeTransport(udp, peers) : peers;
        }

        var code = roomCode != null ? RoomCode.Normalize(roomCode) : null;
        if (code == null || !RoomCode.IsValid(code)) {
            // Un código mal escrito (o uno viejo guardado en el mundo) dejaba una partida a la que nadie podía unirse
            if (roomCode != null) {
                Log.Warn("El código pedido no es válido: se genera uno nuevo");
            }

            code = RoomCode.Generate();
        }
        Session = GameSession.Host(transport, code, GameSession.CleanName(name), CurrentScene(), CoopPlugin.SessionVersion, Log.Info,
            threaded: true);
        Wire(Session);
        if (steam != null) {
            OpenSteamLobby(steam, code, name, access == Settings.SteamAccessFriends);
        }

        // Sin el código: el registro lo adjunta el jugador a sus reportes
        if (udp != null) {
            SetStatusF("Partida abierta en el puerto {0}", "Game open on port {0}", port);
        } else {
            SetStatus("Partida abierta solo por Steam", "Game open on Steam only");
        }
        return true;
    }

    // Datos de la sala de Steam del host: con ellos el que entra sabe a quién conectarse y con qué código
    private const string LobbyKeyMod = "sscoop";
    private const string LobbyKeyVersion = "version";
    private const string LobbyKeyCode = "code";
    private const string LobbyKeyHost = "host";
    private const string LobbyKeyName = "name";

    /// <summary>
    /// Sala de Steam solo para amigos con los datos para entrar: los amigos ven «Unirse» en Steam y la partida en el menú
    /// Multijugador, y el host puede invitarlos desde la pausa. Con «Solo invitados» la sala es privada.
    /// </summary>
    private void OpenSteamLobby(ISteamPlatform steam, string code, string name, bool friendsCanJoin) {
        var session = Session;
        steam.CreateLobby(friendsCanJoin, lobby => {
            if (lobby == 0) {
                return;
            }

            // La partida se cerró antes de que Steam creara la sala
            if (Session != session) {
                steam.LeaveLobby();
                return;
            }

            steam.SetLobbyData(LobbyKeyMod, "1");
            steam.SetLobbyData(LobbyKeyVersion, CoopPlugin.SessionVersion);
            steam.SetLobbyData(LobbyKeyCode, code);
            steam.SetLobbyData(LobbyKeyHost, steam.LocalId.ToString());
            steam.SetLobbyData(LobbyKeyName, GameSession.CleanName(name));
            Log.Info(friendsCanJoin
                ? "Sala de Steam abierta: los amigos pueden unirse desde Steam o desde el menú Multijugador"
                : "Sala de Steam privada abierta: solo entra quien reciba una invitación");
        });
    }

    /// <summary>Se une a la partida de <paramref name="address"/>.</summary>
    public bool Join(string address, int port, string roomCode, string name) {
        // Unirse a otra partida (o a la misma a mano) deja la reconexión automática
        CancelReconnect();
        Leave();
        return StartJoin(address, port, roomCode, name);
    }

    /// <summary>Abre la conexión con la partida de <paramref name="address"/> (sin salir antes de la anterior).</summary>
    private bool StartJoin(string address, int port, string roomCode, string name) {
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
            SetStatusF("No se pudo abrir la red: {0}", "Couldn't open the network: {0}", e.Message);
            return false;
        }

        transport.Error += message => Log.Warn($"Red: {message}");
        _lastJoin = new JoinTarget { Address = address.Trim(), Port = port, RoomCode = code, Name = name };
        Session = GameSession.Join(transport, new IPEndPoint(ip, port), code, GameSession.CleanName(name),
            CoopPlugin.SessionVersion, Log.Info, threaded: true);
        Wire(Session);
        // Sin la IP: el estado va al registro
        SetStatus("Conectando con el host...", "Connecting to the host...");
        return true;
    }

    /// <summary>A qué partida se está uniendo este jugador (para apuntarla en las recientes cuando entre).</summary>
    private sealed class JoinTarget {
        public string Address;
        public int Port;
        public string RoomCode;

        /// <summary>Por Steam: la cuenta del host (0: por dirección).</summary>
        public ulong SteamHost;

        /// <summary>El nombre con el que se unió (para volver a entrar con el mismo si se reconecta).</summary>
        public string Name;
    }

    private JoinTarget _lastJoin;

    /// <summary>
    /// Apunta la partida por dirección en la que acaba de entrar este invitado en «Partidas recientes» (la primera de la
    /// lista; la misma dirección y puerto se sustituye). Por Steam no hace falta: los amigos salen solos. Solo va al archivo
    /// de ajustes: ni la dirección ni el código llegan al registro.
    /// </summary>
    private void RememberRecentGame(GameSession session) {
        var target = _lastJoin;
        if (session.IsHost || target == null || target.SteamHost != 0 || string.IsNullOrEmpty(target.Address)) {
            return;
        }

        try {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var host = session.Players.FirstOrDefault(p => p.Id == GameSession.HostPlayerId);
            var list = Settings.Current.RecentGames ??= new System.Collections.Generic.List<RecentGame>();
            list.RemoveAll(g => g == null || g.Address == target.Address && g.Port == target.Port);
            list.Insert(0, new RecentGame {
                Address = target.Address, Port = target.Port, RoomCode = RoomCode.Normalize(target.RoomCode),
                HostName = host?.Name ?? string.Empty, LastPlayed = DateTime.UtcNow
            });
            while (list.Count > Settings.MaxRecentGames) {
                list.RemoveAt(list.Count - 1);
            }

            Settings.Save();
            Log.Info($"Partida apuntada en las recientes ({watch.Elapsed.TotalMilliseconds:0.0} ms)");
        } catch (Exception e) {
            Log.Warn($"No se pudo apuntar la partida en las recientes: {e.Message}");
        }
    }

    /// <summary>Sala de Steam a la que pidió unirse estando en otra partida o en el juego: se entra al volver al menú.</summary>
    private ulong _pendingLobby;

    private ISteamPlatform _steamWatched;
    private bool _commandLineChecked;

    /// <summary>Se une a la partida de esa sala de Steam (la de un amigo, desde el menú, una invitación o «Unirse»).</summary>
    public void JoinSteamLobby(ulong lobby, string name) {
        var steam = SteamLink.Platform;
        if (steam == null) {
            SetStatus("Steam no está disponible", "Steam isn't available");
            return;
        }

        CancelReconnect();
        Leave();
        SetStatus("Entrando en la partida de Steam...", "Joining the Steam game...");
        steam.JoinLobby(lobby, result => {
            if (Session != null) {
                return;
            }

            if (result != LobbyJoinResult.Ok) {
                SetStatus(result switch {
                    LobbyJoinResult.NotAllowed => "Esa partida es solo con invitación: pide al host que te invite desde el juego (Pausa > Multijugador)",
                    LobbyJoinResult.Full => "La partida de Steam está llena",
                    LobbyJoinResult.Gone => "Esa partida de Steam ya no está abierta",
                    _ => "No se pudo entrar en la partida de Steam"
                }, result switch {
                    LobbyJoinResult.NotAllowed => "That game is invite-only: ask the host to invite you from the game (Pause > Multiplayer)",
                    LobbyJoinResult.Full => "The Steam game is full",
                    LobbyJoinResult.Gone => "That Steam game isn't open anymore",
                    _ => "Couldn't join the Steam game"
                });
                Notice.Show(Status, 8f);
                return;
            }

            var version = steam.GetLobbyData(LobbyKeyVersion);
            if (steam.GetLobbyData(LobbyKeyMod) != "1" || !ulong.TryParse(steam.GetLobbyData(LobbyKeyHost), out var host)) {
                steam.LeaveLobby();
                SetStatus("Esa partida de Steam no es de SilksongCoop", "That Steam game isn't a SilksongCoop game");
                return;
            }

            if (version != CoopPlugin.SessionVersion) {
                steam.LeaveLobby();
                SetStatusF("El host tiene la versión {0} y tú la {1}: todos necesitan la misma",
                    "The host has version {0} and you have {1}: everyone needs the same one", version, CoopPlugin.SessionVersion);
                return;
            }

            StartJoinSteam(host, steam.GetLobbyData(LobbyKeyCode), name);
        });
    }

    /// <summary>Se conecta por Steam a la cuenta del host. Los mensajes son los del mod, cifrados con el código igual que por UDP.</summary>
    private bool StartJoinSteam(ulong host, string roomCode, string name) {
        var steam = SteamLink.Platform;
        if (steam == null) {
            SetStatus("Steam no está disponible", "Steam isn't available");
            return false;
        }

        var code = RoomCode.Normalize(roomCode ?? string.Empty);
        if (!RoomCode.IsValid(code)) {
            steam.LeaveLobby();
            SetStatus("La partida de Steam no tiene un código válido", "The Steam game doesn't have a valid code");
            return false;
        }

        steam.Expect(host);
        var transport = new PeerTransport(steam);
        _lastJoin = new JoinTarget { RoomCode = code, SteamHost = host, Name = name };
        Session = GameSession.Join(transport, transport.EndPointOf(host), code, GameSession.CleanName(name),
            CoopPlugin.SessionVersion, Log.Info, threaded: true);
        Wire(Session);
        SetStatus("Conectando por Steam...", "Connecting through Steam...");
        return true;
    }

    /// <summary>
    /// Steam una vez por frame: sus avisos, la petición de unirse (invitación o «Unirse» de la lista de amigos) y la sala
    /// con la que se abrió el juego desde Steam (+connect_lobby).
    /// </summary>
    private void UpdateSteam() {
        var steam = SteamLink.Platform;
        if (steam == null) {
            return;
        }

        if (_steamWatched != steam) {
            _steamWatched = steam;
            steam.JoinRequested += OnSteamJoinRequested;
        }

        steam.Update();
        if (!CoopSaves.CanStart) {
            return;
        }

        if (!_commandLineChecked) {
            _commandLineChecked = true;
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, "+connect_lobby");
            if (at >= 0 && at + 1 < args.Length && ulong.TryParse(args[at + 1], out var lobby)) {
                Log.Info("El juego se abrió desde Steam para unirse a la partida de un amigo");
                _pendingLobby = lobby;
            }
        }

        if (_pendingLobby != 0 && Session == null) {
            var lobby = _pendingLobby;
            _pendingLobby = 0;
            JoinSteamLobby(lobby, Settings.Current.PlayerName);
        }
    }

    private void OnSteamJoinRequested(ulong lobby) {
        if (Session != null && SteamLink.Platform?.Lobby == lobby) {
            return;
        }

        _pendingLobby = lobby;
        if (Session != null || !CoopSaves.CanStart) {
            Notice.Show(Lang.T("Para unirte a la partida de tu amigo, sal al menú principal: entrarás solo",
                "To join your friend's game, go back to the main menu: you'll join automatically"), 8f);
        }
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
        CancelReconnect();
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
        Catching.Detach();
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
        ManualLifts.Detach();
        MinesLifts.Detach();
        Cranks.Detach();
        NonLethal.Detach();
        BindAwareness.Detach();
        StandIns.Detach();
        Rings.Detach();
        RingSlides.Detach();
        RingRides.Detach();
        CurveLoops.Detach();
        Loops.Detach();
        AmbientParticles.Detach();
        RandomTimers.Detach();
        TalkOutros.Detach();
        RoomStates.Detach();
        SemiPersistent.Detach();
        QuestRewards.Detach();
        FarLoot.Detach();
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
        Presence.Detach();
        Room.Detach();
        Log.SessionClock = null;
        session.Dispose();
        // Fuera también de la sala de Steam del host (si la hay)
        try {
            SteamLink.Current?.LeaveLobby();
        } catch (Exception e) {
            Log.Warn($"No se pudo salir de la sala de Steam: {e.Message}");
        }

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
        Catching.Attach(session);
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
        ManualLifts.Attach(session);
        MinesLifts.Attach(session);
        Cranks.Attach(session);
        NonLethal.Attach(session);
        BindAwareness.Attach(session);
        StandIns.Attach(session);
        Rings.Attach(session);
        RingSlides.Attach(session);
        RingRides.Attach(session);
        CurveLoops.Attach(session);
        Loops.Attach(session);
        AmbientParticles.Attach(session);
        RandomTimers.Attach(session);
        TalkOutros.Attach(session);
        RoomStates.Attach(session);
        SemiPersistent.Attach(session);
        QuestRewards.Attach(session);
        FarLoot.Attach(session, World);
        MatchHost.Attach(session);
        Presence.Attach(session);
        Room.Attach(session);
        session.Connected += () => {
            SetStatusF("Conectado como jugador {0}", "Connected as player {0}", session.LocalId);
            RememberRecentGame(session);
            _connectedSession = session;
            OnReconnected(session);
        };
        session.Disconnected += reason => {
            if (Session != session) {
                return;
            }

            // Llega desde dentro de session.Update(): se cierra al terminar el frame de red
            _closing = session;
            _closingWasHost = session.IsHost;
            _closingReason = reason;
            _closingWasInside = _connectedSession == session;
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

    // =====================================================================================================
    // Reconexión automática del invitado
    // =====================================================================================================

    /// <summary>La reconexión en marcha: a qué partida, cuántos intentos van y cuándo toca el siguiente.</summary>
    private sealed class ReconnectState {
        public JoinTarget Target;
        public int Attempts;
        public float StartedAt;
        public float NextAt;
    }

    private ReconnectState _reconnect;

    /// <summary>Si el invitado está volviendo a conectarse solo con el host (para el menú y las pruebas).</summary>
    public bool IsReconnecting => _reconnect != null;

    /// <summary>Cuándo canceló el jugador la última reconexión (para no abrir además la pregunta de salir).</summary>
    private float _reconnectStoppedAt = -10f;

    /// <summary>
    /// Un invitado que ya estaba dentro perdió la conexión por tiempo: se vuelve al título como siempre y, desde ahí, se
    /// intenta entrar otra vez con los datos de la última conexión (por dirección o por Steam). El personaje vuelve solo: el
    /// host lo reconoce por su clave y, si el invitado tenía algo sin confirmar, <see cref="GuestPending"/> lo recupera.
    /// </summary>
    private void BeginReconnect() {
        var target = _lastJoin;
        if (target == null || target.SteamHost == 0 && string.IsNullOrEmpty(target.Address) ||
            target.SteamHost != 0 && SteamLink.Platform == null) {
            Log.Info("Reconexión: no hay datos de la última conexión, no se reintenta");
            return;
        }

        _reconnect = new ReconnectState { Target = target, StartedAt = Time.unscaledTime, NextAt = Time.unscaledTime };
        Log.Info($"Reconexión: se perdió la conexión con el host, se intentará volver a entrar ({ReconnectPolicy.MaxAttempts} intentos)");
    }

    private static string ReconnectText(int attempt) => Lang.F(
        "Reconectando con el host (intento {0} de {1})... Esc para cancelar",
        "Reconnecting to the host (attempt {0} of {1})... Esc to cancel", attempt, ReconnectPolicy.MaxAttempts);

    /// <summary>Una vez por frame: espera a estar en el título, lanza cada intento y atiende «cancelar».</summary>
    private void UpdateReconnect() {
        var state = _reconnect;
        if (state == null) {
            return;
        }

        var gm = GameManager.instance;
        var atTitle = gm != null && gm.GameState == GlobalEnums.GameState.MAIN_MENU && CoopSaves.ActiveWorld == null;
        var device = InControl.InputManager.ActiveDevice;
        // «Volver» del menú del propio juego (respeta las teclas y botones que el jugador cambió); solo en el título,
        // donde la reconexión está activa, para no quitarle a nadie una acción en plena partida
        var menuCancel = InputHandler.Instance != null ? InputHandler.Instance.inputActions?.MenuCancel : null;
        if (Input.GetKeyDown(KeyCode.Escape) || atTitle && (menuCancel != null && menuCancel.WasPressed ||
                                                            device != null && device.Action2.WasPressed)) {
            StopReconnecting();
            return;
        }

        var now = Time.unscaledTime;
        if (Session != null) {
            // Un intento en curso: o conecta, o falla y el cierre de la sesión decide si hay otro
            Notice.Keep(ReconnectText(Math.Max(1, state.Attempts)));
            return;
        }

        if (!atTitle) {
            // El invitado aún vuelve al título (el mundo del host solo se recibe desde ahí)
            if (now - state.StartedAt > ReconnectPolicy.MenuWaitSeconds) {
                GiveUpReconnect(state, "no se llegó al título");
            }

            return;
        }

        Notice.Keep(ReconnectText(Math.Max(1, state.Attempts)));
        if (now < state.NextAt) {
            return;
        }

        state.Attempts++;
        state.NextAt = now + ReconnectPolicy.IntervalSeconds;
        Log.Info($"Reconexión: intento {state.Attempts} de {ReconnectPolicy.MaxAttempts}");
        Notice.Keep(ReconnectText(state.Attempts));
        var target = state.Target;
        var started = target.SteamHost != 0
            ? StartJoinSteam(target.SteamHost, target.RoomCode, target.Name)
            : StartJoin(target.Address, target.Port, target.RoomCode, target.Name);
        if (!started) {
            AfterFailedAttempt(state, DisconnectReason.Timeout);
        }
    }

    /// <summary>Un intento terminó sin conectar: otro más si el motivo lo permite, y si no se abandona.</summary>
    private void AfterFailedAttempt(ReconnectState state, DisconnectReason reason) {
        if (ReconnectPolicy.ShouldContinue(reason, state.Attempts)) {
            Log.Info($"Reconexión: el intento {state.Attempts} falló ({reason}); se reintenta");
            _reconnect = state;
            return;
        }

        GiveUpReconnect(state, state.Attempts >= ReconnectPolicy.MaxAttempts ? "se agotaron los intentos" : $"motivo sin arreglo ({reason})");
    }

    private void GiveUpReconnect(ReconnectState state, string why) {
        _reconnect = null;
        Log.Warn($"Reconexión abandonada tras {state.Attempts} intentos: {why}");
        Notice.Show(Lang.T("No se pudo volver a conectar con el host", "Couldn't reconnect to the host"), 8f);
    }

    /// <summary>Esta sesión es la de un intento de reconexión que acaba de conectar: se terminó.</summary>
    private void OnReconnected(GameSession session) {
        var state = _reconnect;
        if (state == null || Session != session) {
            return;
        }

        _reconnect = null;
        Log.Info($"Reconexión lograda en el intento {state.Attempts} de {ReconnectPolicy.MaxAttempts}");
        Notice.Show(Lang.T("Reconectado con el host", "Reconnected to the host"), 4f);
    }

    /// <summary>Deja de reintentar sin tocar nada más (otra conexión, salir de la partida).</summary>
    private void CancelReconnect() {
        if (_reconnect == null) {
            return;
        }

        _reconnect = null;
        Log.Info("Reconexión cancelada");
    }

    /// <summary>
    /// El jugador cancela la reconexión (Esc, el botón del mando o abrir el menú Multijugador): se avisa y se cierra el
    /// intento que estuviera abierto.
    /// </summary>
    internal void StopReconnecting() {
        if (_reconnect == null) {
            return;
        }

        CancelReconnect();
        _reconnectStoppedAt = Time.unscaledTime;
        Notice.Show(Lang.T("Reconexión cancelada", "Reconnection cancelled"), 4f);
        Leave();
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
        DisconnectReason.DuplicateKey => spanish
            ? $"Tu clave de personaje es la del host o la de otro jugador conectado (¿copiaste los ajustes del mod?). Borra \"PlayerKey\" de {Settings.FileName} para tener una nueva"
            : $"Your character key is the host's or another connected player's (did you copy the mod settings?). Delete \"PlayerKey\" from {Settings.FileName} to get a new one",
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

    /// <summary>
    /// Como <see cref="SetStatus(string, string)"/>, para un texto con datos (<c>{0}</c>, <c>{1}</c>...): con la cadena
    /// interpolada la clave inglesa cambiaba con cada dato y nunca se encontraba su traducción.
    /// </summary>
    private void SetStatusF(string spanish, string english, params object[] values) {
        _status = Lang.F(spanish, english, values);
        string logged;
        try {
            logged = string.Format(spanish, values);
        } catch (FormatException) {
            logged = spanish;
        }

        Log.Info(logged);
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

    /// <summary>Rechazos por versión ya avisados en pantalla (ver <see cref="Net.NetServer.VersionRejections"/>).</summary>
    private int _versionRejectionsShown;

    private void NoticeVersionRejections() {
        var count = Net.NetServer.VersionRejections;
        if (count == _versionRejectionsShown) {
            return;
        }

        _versionRejectionsShown = count;
        UI.Notice.Show(UI.Lang.T("Alguien intentó unirse con otra versión del mod: los dos necesitan la misma",
            "Someone tried to join with another version of the mod: both need the same one"), 6f);
    }

    private void Update() {
        // También cuenta en el desglose del cuadro (solo con partida: sin ella el LateUpdate no cierra el cuadro)
        var measured = Session != null;
        if (measured) {
            FrameCost.Start();
        }

        UpdateParts();
        if (measured) {
            FrameCost.Lap(FrameCost.Part.Update);
        }
    }

    private void UpdateParts() {
        // Lo que terminó en segundo plano (mundo para quien entra, personaje del invitado) vuelve aquí
        MainThread.Drain();
        // Antes que los sistemas: lo publicado cambia aquí, nunca mientras alguno recorre sus listas
        var probeIndex = FrameCost.Now;
        RoomIndex.Update();
        FrameCost.Probe("RoomIndex.Update", probeIndex);
        NoticeVersionRejections();
        try {
            UpdateReconnect();
        } catch (Exception e) {
            Log.Error("La reconexión", e);
        }

        // Una sola consulta de versiones por sesión (si el jugador no la apagó); sin red o con el repositorio privado, solo el registro
        try {
            UpdateCheck.Begin(this);
            UpdateCheck.Update();
        } catch (Exception e) {
            Log.Error("La búsqueda de actualizaciones", e);
        }

        // El botón «Multijugador» del título: se añade en cuanto el menú principal existe (y se rehace si el juego lo recrea)
        try {
            UI.MultiplayerMenu.EnsureInstalled();
        } catch (Exception e) {
            Log.Error("El menú Multijugador", e);
        }

        // Quien entra por una invitación de Steam estando en el título ve la sala (con la pantalla del mod cerrada, su
        // Update no corre)
        try {
            UI.MultiplayerMenu.TickClosed();
        } catch (Exception e) {
            Log.Error("La sala de espera desde el título", e);
        }

        // Plantillas del espejo para lo que lanza cada herramienta: en el menú o con la pantalla a negro
        try {
            SilksongCoop.Game.Players.Visuals.VisualMirror.WarmToolTemplatesTick();
        } catch (Exception e) {
            Log.Error("Las plantillas de las herramientas", e);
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

        // Steam: avisos, invitaciones y «Unirse» de los amigos. Sin Steam no hace nada
        try {
            UpdateSteam();
        } catch (Exception e) {
            Log.Error("Steam", e);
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

        TickRealFrame();
        LogTraffic(session);

        var scene = CurrentScene();
        if (_realFrame > LongFrameSeconds) {
            Log.Warn($"El juego estuvo parado {_realFrame:0.0} s (sala {(scene.Length > 0 ? scene : "cargando")})");
        }

        // Cuánto tarda cada parte del mod en este cuadro (el registro lo dice si un cuadro del mod se alarga)
        FrameCost.Start();

        // En bloques: un fallo en una parte no salta las demás (sin red un frame, el otro extremo podría cortar)
        try {
            var probe1 = FrameCost.Now;
            session.SetLocalScene(scene);
            FrameCost.Probe("session.SetLocalScene", probe1);
            var probe2 = FrameCost.Now;
            Players.SetLocalScene(scene);
            FrameCost.Probe("Players.SetLocalScene", probe2);
        } catch (Exception e) {
            Log.Error("La sala local", e);
        }

        try {
            var probe3 = FrameCost.Now;
            Players.UpdateOwnership();
            FrameCost.Probe("Players.UpdateOwnership", probe3);
        } catch (Exception e) {
            Log.Error("Lo que crea Hornet", e);
        }
        FrameCost.Lap(FrameCost.Part.LocalState);

        try {
            var probe4 = FrameCost.Now;
            Map.LateUpdate();
            FrameCost.Probe("Map.LateUpdate", probe4);
        } catch (Exception e) {
            Log.Error("Los compañeros en el mapa", e);
        }

        try {
            var probe5 = FrameCost.Now;
            MinesLifts.Update(scene);
            FrameCost.Probe("MinesLifts.Update", probe5);
        } catch (Exception e) {
            Log.Error("Los ascensores de plataforma", e);
        }

        try {
            var probe6 = FrameCost.Now;
            Desync.Update(scene);
            FrameCost.Probe("Desync.Update", probe6);
        } catch (Exception e) {
            Log.Error("El detector de desincronía", e);
        }

        try {
            var probe7 = FrameCost.Now;
            Chat.Update(scene);
            FrameCost.Probe("Chat.Update", probe7);
        } catch (Exception e) {
            Log.Error("Los mensajes rápidos", e);
        }

        try {
            var probe8 = FrameCost.Now;
            Fleas.Update(scene);
            FrameCost.Probe("Fleas.Update", probe8);
        } catch (Exception e) {
            Log.Error("El marcador de las pulgas", e);
        }

        try {
            var probe9 = FrameCost.Now;
            Runner.Update(scene);
            FrameCost.Probe("Runner.Update", probe9);
        } catch (Exception e) {
            Log.Error("El corredor de las carreras", e);
        }

        try {
            var probe10 = FrameCost.Now;
            Lava.Update(scene);
            FrameCost.Probe("Lava.Update", probe10);
        } catch (Exception e) {
            Log.Error("La lava compartida", e);
        }

        try {
            var probeCatching = FrameCost.Now;
            Catching.Update(scene);
            FrameCost.Probe("Catching.Update", probeCatching);
        } catch (Exception e) {
            Log.Error("La pesca en coop", e);
        }

        try {
            var probe11 = FrameCost.Now;
            Dice.Update(scene);
            FrameCost.Probe("Dice.Update", probe11);
        } catch (Exception e) {
            Log.Error("Los dados a la vista", e);
        }

        try {
            var probe12 = FrameCost.Now;
            Summary.Update();
            FrameCost.Probe("Summary.Update", probe12);
        } catch (Exception e) {
            Log.Error("El resumen de la partida", e);
        }

        try {
            Room.Update();
        } catch (Exception e) {
            Log.Error("La sala de espera", e);
        }

        try {
            var probe13 = FrameCost.Now;
            Talk.Update();
            FrameCost.Probe("Talk.Update", probe13);
        } catch (Exception e) {
            Log.Error("El chat", e);
        }

        try {
            var probe14 = FrameCost.Now;
            Markers.Update();
            FrameCost.Probe("Markers.Update", probe14);
        } catch (Exception e) {
            Log.Error("Las marcas del mapa", e);
        }

        try {
            var probe15 = FrameCost.Now;
            Duel.Update();
            FrameCost.Probe("Duel.Update", probe15);
        } catch (Exception e) {
            Log.Error("El duelo", e);
        }

        try {
            var probe16 = FrameCost.Now;
            StoryScenes.Update(scene);
            FrameCost.Probe("StoryScenes.Update", probe16);
        } catch (Exception e) {
            Log.Error("Escenas juntos", e);
        }

        try {
            var probe17 = FrameCost.Now;
            Conversations.Update(scene);
            FrameCost.Probe("Conversations.Update", probe17);
        } catch (Exception e) {
            Log.Error("Las charlas de los compañeros", e);
        }

        try {
            var probe18 = FrameCost.Now;
            StandIns.Update(scene);
            FrameCost.Probe("StandIns.Update", probe18);
        } catch (Exception e) {
            Log.Error("Los dobles de Hornet", e);
        }

        try {
            var probe19 = FrameCost.Now;
            SilksongCoop.Game.World.HudGuard.Update(scene);
            FrameCost.Probe("SilksongCoop.Game.World.HudGuard.Update", probe19);
        } catch (Exception e) {
            Log.Error("El HUD", e);
        }
        FrameCost.Lap(FrameCost.Part.Features);

        try {
            var probe20 = FrameCost.Now;
            SilksongCoop.Game.Players.HeroHitWatch.Update(scene);
            FrameCost.Probe("SilksongCoop.Game.Players.HeroHitWatch.Update", probe20);
        } catch (Exception e) {
            Log.Error("La vigilancia de los golpes a Hornet", e);
        }

        try {
            var probe21 = FrameCost.Now;
            Rings.Update();
            FrameCost.Probe("Rings.Update", probe21);
            var probe22 = FrameCost.Now;
            Loops.Update(scene);
            FrameCost.Probe("Loops.Update", probe22);
            var probe23 = FrameCost.Now;
            QuestRewards.Update();
            FrameCost.Probe("QuestRewards.Update", probe23);
            var probe24 = FrameCost.Now;
            FarLoot.Update(scene);
            FrameCost.Probe("FarLoot.Update", probe24);
            var probe25 = FrameCost.Now;
            Cranks.Update();
            FrameCost.Probe("Cranks.Update", probe25);
            var probe26 = FrameCost.Now;
            CurveLoops.Update(scene);
            FrameCost.Probe("CurveLoops.Update", probe26);
            var probeAmbient = FrameCost.Now;
            AmbientParticles.Update(scene);
            FrameCost.Probe("AmbientParticles.Update", probeAmbient);
            var probeRandomTimers = FrameCost.Now;
            RandomTimers.Update(scene);
            FrameCost.Probe("RandomTimers.Update", probeRandomTimers);
            var probeTalkOutros = FrameCost.Now;
            TalkOutros.Update(scene);
            FrameCost.Probe("TalkOutros.Update", probeTalkOutros);
            var probeRoomStates = FrameCost.Now;
            RoomStates.Update(scene);
            FrameCost.Probe("RoomStates.Update", probeRoomStates);
        } catch (Exception e) {
            Log.Error("Los aros con cadena", e);
        }

        try {
            var probe27 = FrameCost.Now;
            Deliveries.Update(scene);
            FrameCost.Probe("Deliveries.Update", probe27);
        } catch (Exception e) {
            Log.Error("Las entregas", e);
        }

        try {
            var probe28 = FrameCost.Now;
            Cape.LateUpdate();
            FrameCost.Probe("Cape.LateUpdate", probe28);
        } catch (Exception e) {
            Log.Error("El color de la capa", e);
        }

        try {
            var probe29 = FrameCost.Now;
            Skins.Update();
            FrameCost.Probe("Skins.Update", probe29);
        } catch (Exception e) {
            Log.Error("Las skins", e);
        }

        try {
            var probe30 = FrameCost.Now;
            Progress.Update();
            FrameCost.Probe("Progress.Update", probe30);
        } catch (Exception e) {
            Log.Error("El mundo compartido", e);
        }

        // Antes que la sala: el rompible que llega por un aviso en vivo se rompe con su botín antes de que el cambio guardado lo rompa sin él
        try {
            var probe31 = FrameCost.Now;
            Loot.Update(scene);
            FrameCost.Probe("Loot.Update", probe31);
        } catch (Exception e) {
            Log.Error("El botín compartido", e);
        }

        try {
            var probe32 = FrameCost.Now;
            Scenery.Update(scene);
            FrameCost.Probe("Scenery.Update", probe32);
        } catch (Exception e) {
            Log.Error("El escenario compartido", e);
        }

        try {
            var probe33 = FrameCost.Now;
            Rooms.Update(scene);
            FrameCost.Probe("Rooms.Update", probe33);
        } catch (Exception e) {
            Log.Error("La sala ante los cambios del mundo", e);
        }
        FrameCost.Lap(FrameCost.Part.Room);

        try {
            var probe34 = FrameCost.Now;
            Keys.Update(scene);
            FrameCost.Probe("Keys.Update", probe34);
        } catch (Exception e) {
            Log.Error("Las cerraduras con llave", e);
        }

        try {
            var probe35 = FrameCost.Now;
            Players.SendLocalState(Time.unscaledTimeAsDouble);
            FrameCost.Probe("Players.SendLocalState", probe35);
        } catch (Exception e) {
            Log.Error("El estado local", e);
        }
        FrameCost.Lap(FrameCost.Part.LocalState);

        try {
            var probe36 = FrameCost.Now;
            session.Update();
            FrameCost.Probe("session.Update", probe36);
        } catch (Exception e) {
            Log.Error("La red", e);
        }
        FrameCost.Lap(FrameCost.Part.Network);

        try {
            var probe37 = FrameCost.Now;
            Players.UpdateAvatars();
            FrameCost.Probe("Players.UpdateAvatars", probe37);
        } catch (Exception e) {
            Log.Error("Los compañeros", e);
        }

        try {
            var probe38 = FrameCost.Now;
            World.Update();
            FrameCost.Probe("World.Update", probe38);
        } catch (Exception e) {
            Log.Error("El guardado del mundo", e);
        }
        FrameCost.Lap(FrameCost.Part.Update);

        try {
            var probe39 = FrameCost.Now;
            HostSettings.Update();
            FrameCost.Probe("HostSettings.Update", probe39);
            var probe40 = FrameCost.Now;
            Vitals.Update();
            FrameCost.Probe("Vitals.Update", probe40);
            var probe41 = FrameCost.Now;
            Map.Update();
            FrameCost.Probe("Map.Update", probe41);
            var probe42 = FrameCost.Now;
            Travel.Update();
            StuckRescue.Update();
            FrameCost.Probe("Travel.Update", probe42);
            var probe43 = FrameCost.Now;
            Invites.Update();
            FrameCost.Probe("Invites.Update", probe43);
            var probe44 = FrameCost.Now;
            Endings.Update();
            FrameCost.Probe("Endings.Update", probe44);
        } catch (Exception e) {
            Log.Error("El estado de los compañeros o los viajes", e);
        }

        try {
            var probe45 = FrameCost.Now;
            Revive.Update();
            FrameCost.Probe("Revive.Update", probe45);
        } catch (Exception e) {
            Log.Error("Caer y revivir", e);
        }

        try {
            var probe46 = FrameCost.Now;
            Cocoons.Update(scene);
            FrameCost.Probe("Cocoons.Update", probe46);
            var probe47 = FrameCost.Now;
            Captures.Update();
            FrameCost.Probe("Captures.Update", probe47);
            var probe48 = FrameCost.Now;
            Curse.Update();
            FrameCost.Probe("Curse.Update", probe48);
        } catch (Exception e) {
            Log.Error("Los capullos compartidos", e);
        }

        try {
            var probe49 = FrameCost.Now;
            Enemies.Update(scene);
            FrameCost.Probe("Enemies.Update", probe49);
        } catch (Exception e) {
            Log.Error("Los enemigos compartidos", e);
        }
        FrameCost.Lap(FrameCost.Part.PlayersEnemies);

        // Después de dibujar a los remotos: el HUD de los compañeros usa la posición de sus marionetas
        try {
            var probe50 = FrameCost.Now;
            Hud.Update(scene);
            FrameCost.Probe("Hud.Update", probe50);
            var probe51 = FrameCost.Now;
            Bosses.Update(scene);
            FrameCost.Probe("Bosses.Update", probe51);
            var probe52 = FrameCost.Now;
            EnemyHealthBars.Update(scene);
            FrameCost.Probe("EnemyHealthBars.Update", probe52);
            var probe53 = FrameCost.Now;
            Connection.Update(scene);
            FrameCost.Probe("Connection.Update", probe53);
        } catch (Exception e) {
            Log.Error("El HUD de los compañeros", e);
        }

        try {
            var probe54 = FrameCost.Now;
            Revive.UpdateHud(scene);
            FrameCost.Probe("Revive.UpdateHud", probe54);
        } catch (Exception e) {
            Log.Error("Los textos de caer y revivir", e);
        }

        try {
            var probe55 = FrameCost.Now;
            Presence.Update();
            FrameCost.Probe("Presence.Update", probe55);
        } catch (Exception e) {
            Log.Error("La presencia de Steam", e);
        }
        FrameCost.Lap(FrameCost.Part.Hud);
        FrameCost.EndFrame();

        if (_closing != null && _closing == Session) {
            _closing = null;
            // Se conserva el motivo (desconexión, mundo rechazado) para que el menú lo muestre
            var reason = Status;
            var guestInHostWorld = !_closingWasHost && CoopSaves.ActiveWorld != null && !CoopSaves.IsHostWorld;
            // Un intento de reconexión que falló: Leave() lo cancelaría, se retoma después con su estado
            var attempt = _reconnect;
            _reconnect = null;
            Leave();
            SetStatus(reason);
            if (!_closingWasHost) {
                if (attempt != null) {
                    AfterFailedAttempt(attempt, _closingReason);
                } else if (ReconnectPolicy.ShouldStart(_closingReason, _closingWasInside)) {
                    BeginReconnect();
                }
            }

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

    // Duración real del último cuadro. Time.unscaledDeltaTime no sirve para esto: con la GPU o la CPU muy cargadas (dos
    // copias en un PC, una skin que se prepara) Unity deja su reloj quieto unos segundos y luego lo pone al día de golpe
    // en un cuadro de pocos ms, y el registro decía «parado 12 s» sin que nadie se hubiera parado (medido el 06/12)
    private readonly System.Diagnostics.Stopwatch _realFrameClock = System.Diagnostics.Stopwatch.StartNew();
    private int _realFrameCount = -1;
    private float _realFrame;

    /// <summary>Mide el cuadro que acaba de pasar con un reloj propio; 0 si el anterior no se midió (sin sesión).</summary>
    private void TickRealFrame() {
        var elapsed = (float) _realFrameClock.Elapsed.TotalSeconds;
        _realFrameClock.Restart();
        _realFrame = Time.frameCount == _realFrameCount + 1 ? elapsed : 0f;
        _realFrameCount = Time.frameCount;
    }

    /// <summary>Cada cuánto se apunta en el registro lo que gasta la red.</summary>
    private const float TrafficLogSeconds = 60f;

    private GameSession _trafficSession;
    private float _trafficSince;
    private long _trafficSent;
    private long _trafficReceived;
    private int _trafficFrames;
    private int _trafficHitches;
    private float _trafficWorstFrame;
    private string _trafficWorstFrameScene;
    private int _trafficWorstPing;
    private double _trafficWorstSilence;
    private long _trafficResends;
    private long _trafficPacketsAccepted;
    private long _trafficPacketsExpected;
    private int _trafficLoadFrames;
    private string _trafficLastScene;

    /// <summary>Un cuadro más largo que esto cuenta como tirón en la línea de la red.</summary>
    private const float HitchSeconds = 0.1f;

    /// <summary>
    /// Un tirón pequeño: con cientos de fps, un cuadro de 40 ms ya se nota. Se cuentan aparte y cada uno deja una línea con
    /// su hora (como mucho <see cref="MaxHitchLinesPerMinute"/> por minuto).
    /// </summary>
    private const float SmallHitchSeconds = 0.04f;

    private const int MaxHitchLinesPerMinute = 20;

    /// <summary>Recolecciones de memoria vistas (-1 al empezar) y las del minuto.</summary>
    private int _lastCollections = -1;

    private int _trafficCollections;
    private int _trafficSmallHitches;
    private int _trafficHitchLines;

    /// <summary>
    /// Una línea por minuto con lo que se envió y recibió (con compañeros conectados): así un reporte de tirones o cortes
    /// dice si la red iba justa con solo el registro. Lleva también el ping de cada compañero (el último y el peor del
    /// minuto) y los cuadros por segundo de este PC con sus tirones, para distinguir el lag de la red del de la máquina.
    /// </summary>
    private void LogTraffic(GameSession session) {
        var now = Time.realtimeSinceStartup; // hora real: el reloj de Unity se puede quedar quieto (ver _realFrame)
        _trafficFrames++;
        var frame = _realFrame;
        // ¿Hubo limpieza de memoria (recolector) desde el cuadro anterior? Congela el juego como un guardado: así cada
        // tirón dice cuál de los dos fue, sin adivinar
        var collections = GC.CollectionCount(0);
        var collected = _lastCollections >= 0 && collections != _lastCollections;
        if (collected) {
            _trafficCollections += collections - _lastCollections;
        }

        _lastCollections = collections;
        var gm = GameManager.instance;
        var frameScene = gm?.sceneName;
        var sceneChanged = frameScene != _trafficLastScene;
        _trafficLastScene = frameScene;
        if (gm == null || gm.IsInSceneTransition || sceneChanged ||
            gm.GameState is not (GlobalEnums.GameState.PLAYING or GlobalEnums.GameState.PAUSED or GlobalEnums.GameState.CUTSCENE)) {
            // Las cargas de sala son lentas en cualquier PC (también la primera al unirse, que el juego no marca como
            // cambio de sala): no cuentan como tirones, solo se apuntan aparte
            _trafficLoadFrames++;
        } else {
            if (frame > HitchSeconds) {
                _trafficHitches++;
            }

            if (frame > SmallHitchSeconds) {
                _trafficSmallHitches++;
                // Con su hora: así se cruza con lo que pasó justo antes (un guardado, una ráfaga de avisos)
                if (_trafficHitchLines < MaxHitchLinesPerMinute) {
                    _trafficHitchLines++;
                    var saved = Time.frameCount - SilksongCoop.Game.World.CoopSaves.LastSaveFrame <= 1;
                    Log.Info($"Tirón de {frame * 1000:0} ms en {frameScene ?? "-"} (el mod: {FrameCost.LastFrameMs:0.0} ms" +
                             (FrameCost.LastFrameMs >= 1.0 ? $", sobre todo {FrameCost.LastWorstPart}" : string.Empty) + ")" +
                             (collected ? ", con limpieza de memoria" : string.Empty) +
                             (saved ? ", con un guardado" : string.Empty));
                }
            }

            if (frame > _trafficWorstFrame) {
                _trafficWorstFrame = frame;
                _trafficWorstFrameScene = frameScene;
            }
        }

        // El silencio más largo del minuto (lo que más tardó en llegar algo del compañero): un ping medio bueno con
        // silencios de medio segundo se ve en el juego como lag aunque el ping no lo diga
        if (session.TryGetWorstLink(out _, out var silent, out var linkPing)) {
            _trafficWorstSilence = Math.Max(_trafficWorstSilence, silent);
            // El mismo ping que el aviso de conexión: así el «peor» del minuto cuadra con lo que vio el jugador
            _trafficWorstPing = Math.Max(_trafficWorstPing, linkPing);
        }

        foreach (var player in session.Players) {
            if (!player.IsLocal) {
                _trafficWorstPing = Math.Max(_trafficWorstPing, PingOf(session, player));
            }
        }

        if (_trafficSession != session) {
            _trafficSession = session;
            _trafficSince = now;
            _trafficSent = session.BytesSent;
            _trafficReceived = session.BytesReceived;
            session.GetLinkTotals(out _trafficResends, out _trafficPacketsAccepted, out _trafficPacketsExpected);
            return;
        }

        if (now - _trafficSince < TrafficLogSeconds) {
            return;
        }

        var sent = session.BytesSent;
        var received = session.BytesReceived;
        var seconds = now - _trafficSince;
        session.GetLinkTotals(out var resends, out var accepted, out var expected);
        // Un compañero que se fue o volvió cambia los totales: si bajan, el minuto empieza de cero sin cifra negativa
        var minuteResends = Math.Max(0, resends - _trafficResends);
        var minuteExpected = expected - _trafficPacketsExpected;
        var minuteLost = Math.Max(0, minuteExpected - (accepted - _trafficPacketsAccepted));
        var lossPercent = minuteExpected > 0 ? 100.0 * minuteLost / minuteExpected : 0;
        if (session.Players.Count > 1) {
            Log.Info($"Red, último minuto: enviados {(sent - _trafficSent) / 1024f / seconds:0.0} KB/s, recibidos " +
                     $"{(received - _trafficReceived) / 1024f / seconds:0.0} KB/s ({session.Players.Count} jugadores); ping " +
                     string.Join(", ", session.Players.Where(p => !p.IsLocal).Select(p => $"J{p.Id} {PingOf(session, p)} ms")) +
                     $" (peor {_trafficWorstPing} ms), silencio más largo {_trafficWorstSilence * 1000:0} ms, " +
                     $"pérdida al recibir {lossPercent:0.0} %, {minuteResends} {(minuteResends == 1 ? "reenvío" : "reenvíos")}; " +
                     $"{_trafficFrames / seconds:0} fps, {_trafficSmallHitches} tirones de más de {SmallHitchSeconds * 1000:0} ms y " +
                     $"{_trafficHitches} de más de {HitchSeconds * 1000:0} ms " +
                     $"(peor {_trafficWorstFrame * 1000:0} ms en {_trafficWorstFrameScene ?? "-"}), {_trafficLoadFrames} " +
                     $"cuadros de carga, {_trafficCollections} limpiezas de memoria; ahora en {GameManager.instance?.sceneName ?? "-"}");
        }

        _trafficFrames = 0;
        _trafficHitches = 0;
        _trafficSmallHitches = 0;
        _trafficHitchLines = 0;
        _trafficCollections = 0;
        _trafficWorstFrame = 0f;
        _trafficWorstFrameScene = null;
        _trafficWorstPing = 0;
        _trafficWorstSilence = 0;
        _trafficLoadFrames = 0;

        _trafficSince = now;
        _trafficSent = sent;
        _trafficReceived = received;
        _trafficResends = resends;
        _trafficPacketsAccepted = accepted;
        _trafficPacketsExpected = expected;
    }

    /// <summary>
    /// El ping con un compañero. En un invitado solo hay conexión con el anfitrión y su <c>Ping</c> de la lista no se
    /// actualiza: se usa el de la conexión.
    /// </summary>
    private static int PingOf(GameSession session, SessionPlayer player) =>
        session.IsHost || player.Ping > 0 ? player.Ping : (int) (session.Rtt * 1000);

    private void OnApplicationQuit() {
        Leave();
        // Los guardados van al disco en segundo plano: el juego no se cierra hasta escribir lo pendiente
        if (!SafeFile.Flush(SafeFile.WaitMilliseconds)) {
            Log.Warn("Al cerrar quedó un guardado sin escribir del todo (se conserva el anterior)");
        }
    }

    private void OnDestroy() {
        Leave();
        if (Instance == this) {
            Instance = null;
        }
    }
}
