using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using GlobalEnums;
using SilksongCoop.Game;
using SilksongCoop.Game.Features;
using SilksongCoop.Game.World;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Session;
using SilksongCoop.Steam;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Menú "Multijugador" del menú principal: botón bajo "Iniciar partida" (copia del botón del juego) y pantalla con páginas:
/// inicio (nombre, estado y salir de la partida), hostear (elegir el mundo coop y el puerto), crear un mundo nuevo o desde
/// una partida, borrar un mundo y unirse (dirección, puerto y código, o con un amigo de Steam o una partida reciente).
/// <para>
/// Al hostear se elige un mundo y se abre la sala de espera: el anfitrión ve el código, ajusta las opciones y quién está
/// listo, y pulsa «Empezar»; al unirse se entra en esa sala y, con la partida en marcha, el mundo del host llega solo y se
/// entra en él sin pasar por «Iniciar partida». Las partidas normales del juego nunca se tocan.
/// </para>
/// </summary>
internal sealed partial class MultiplayerMenu : GameStyledMenu {
    public static MultiplayerMenu Instance { get; private set; }

    private const int StartPage = 0;
    private const int HostPage = 1;
    private const int JoinPage = 2;
    private const int NewWorldPage = 3;
    private const int FromSavePage = 4;
    private const int ConfirmPage = 5;
    private const int ReportPage = 6;
    private const int FriendsPage = 7;
    private const int RecentPage = 8;
    private const int LobbyPage = 9;
    private const int LobbyOptionsPage = 10;

    /// <summary>Primera página de los grupos de opciones de la sala (una por grupo de <see cref="HostSettings.Groups"/>).</summary>
    private const int LobbyGroupPageBase = 20;

    /// <summary>Cuántos amigos de Steam con partida caben en su página.</summary>
    private const int MaxFriendRows = 4;

    private static MenuButton _mainMenuButton;

    /// <summary>Idioma del juego con el que se armaron el botón y la pantalla.</summary>
    private static TeamCherry.Localization.LanguageCode _builtLanguage;

    private InputField _name;
    private InputField _hostPort;
    private InputField _joinAddress;
    private InputField _joinPort;
    private InputField _joinCode;
    private Text _startStatus;

    /// <summary>Aviso que tapa un momento el estado de la conexión en la página de inicio.</summary>
    private string _startNotice;

    private float _startNoticeUntil;
    private const float StartNoticeSeconds = 6f;
    private Text _hostStatus;
    private Text _joinStatus;
    private GameObject _worldList;
    private InputField _newName;
    private MenuButton _modeButton;
    private Text _newStatus;
    private bool _steelSoul;
    private InputField _slotName;
    private GameObject _slotList;
    private Text _slotStatus;
    private int _slotRead;
    private Text _confirmText;
    private CoopWorldInfo _deleteTarget;
    private bool _joinTried;
    private MenuButton _steamAccessButton;
    private GameObject _joinShortcuts;
    private MenuButton _friendsButton;
    private MenuButton _recentButton;
    private GameObject _friendList;
    private Text _friendsStatus;
    private GameObject _recentList;
    private bool _hiddenForWorld;
    private Text _codeText;
    private GameObject _codeRow;
    private MenuButton _showCodeButton;
    private MenuButton _leaveButton;
    private bool _codeVisible;
    private Text _updateText;
    private MenuButton _updateButton;
    private MenuButton _checkUpdatesButton;
    private string _updateUrl;

    // Sala de espera
    private Text _lobbyTitle;
    private Text _lobbyInfo;
    private Text _lobbyPlayers;
    private Text _lobbyStatus;
    private Text _lobbyCodeText;
    private GameObject _lobbyCodeRow;
    private MenuButton _lobbyShowCodeButton;
    private MenuButton _lobbyStartButton;
    private MenuButton _lobbyOptionsButton;
    private MenuButton _lobbyReadyButton;
    private readonly System.Collections.Generic.Dictionary<HostOption, MenuButton> _lobbyOptionButtons = new();

    /// <summary>Cuántos invitados faltaban por estar listos cuando el anfitrión pulsó «Empezar» la primera vez.</summary>
    private int _startWarnedFor = -1;

    /// <summary>Añade el botón y la pantalla si el menú principal aún no los tiene. Barato: llamar cada frame.</summary>
    public static void EnsureInstalled() {
        // Falló al armarse: sin reintentar cada frame (el menú del juego sigue como estaba)
        if (_buildFailed) {
            return;
        }

        var ui = UIManager.instance;
        if (_mainMenuButton != null) {
            // Se cambió el idioma en las opciones: se vuelven a armar en el nuevo (no mientras el menú está abierto)
            if (Instance != null && ui != null && ui.mainMenuButtons != null && _mainMenuButton != ui.mainMenuButtons.startButton &&
                Lang.Current != _builtLanguage && !Instance.gameObject.activeInHierarchy) {
                Teardown(ui);
                return;
            }

            // Si el juego rehace la navegación del menú principal (sin saber de este botón), se vuelve a poner
            if (ui != null && ui.mainMenuButtons != null &&
                ui.mainMenuButtons.startButton.navigation.selectOnDown != _mainMenuButton) {
                ConnectNavigation(ui, _mainMenuButton);
            }

            return;
        }

        if (ui == null || ui.mainMenuScreen == null || ui.extrasMenuScreen == null || ui.mainMenuButtons == null ||
            ui.mainMenuButtons.startButton == null || ui.mainMenuButtons.optionsButton == null) {
            return;
        }

        try {
            Build(ui);
        } catch (Exception e) {
            Log.Error("No se pudo crear el menú Multijugador", e);
            // Sin reintentar cada frame: el menú del juego sigue como estaba (Build ya quitó lo que llegó a crear). Antes se
            // marcaba con _mainMenuButton = «Iniciar partida» y la comprobación de la navegación corría cada frame y dejaba
            // la flecha abajo de «Iniciar partida» apuntando a sí mismo
            _buildFailed = true;
        }
    }

    /// <summary>El menú no se pudo armar: no se vuelve a intentar ni se toca la navegación del título.</summary>
    private static bool _buildFailed;

    private static void Build(UIManager ui) {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var startButton = ui.mainMenuButtons.startButton;
        var optionsButton = ui.mainMenuButtons.optionsButton;
        // Lo de antes, para dejarlo como estaba si algo falla a mitad
        var startNavBefore = startButton.navigation;
        var optionsNavBefore = optionsButton.navigation;
        var listRect = (RectTransform) startButton.transform.parent;
        var listSizeBefore = listRect.sizeDelta;
        GameObject buttonObject = null;
        try {
            buttonObject = Instantiate(startButton.gameObject, startButton.transform.parent);
            buttonObject.name = "MultiplayerButton";
            buttonObject.transform.SetSiblingIndex(startButton.transform.GetSiblingIndex() + 1);
            var button = buttonObject.GetComponent<MenuButton>();
            MakeCustom(button, Lang.T("Multijugador", "Multiplayer"), () => Instance?.Open());
            ConnectNavigation(ui, button);

            // El grupo vertical de los botones del juego da el alto justo: se amplía para uno más
            listRect.sizeDelta += new Vector2(0f, ((RectTransform) startButton.transform).sizeDelta.y);

            Instance = CreateScreen<MultiplayerMenu>(ui, "MultiplayerMenuScreen", Lang.T("Multijugador", "Multiplayer"));
            Instance.BuildPages();
            _mainMenuButton = button;
        } catch {
            // Se quita lo que llegó a crearse: ni un botón a medias en el título ni una pantalla sin páginas
            try {
                if (Instance != null) {
                    UpdateCheck.Changed -= Instance.RefreshUpdate;
                    Updater.Changed -= Instance.RefreshUpdate;
                    Destroy(Instance.gameObject);
                }

                if (buttonObject != null) {
                    buttonObject.SetActive(false);
                    Destroy(buttonObject);
                }

                startButton.navigation = startNavBefore;
                optionsButton.navigation = optionsNavBefore;
                listRect.sizeDelta = listSizeBefore;
            } catch (Exception cleanup) {
                Log.Warn($"Al quitar el menú Multijugador a medias: {cleanup.Message}");
            }

            Instance = null;
            _mainMenuButton = null;
            throw;
        }

        _builtLanguage = Lang.Current;
        var built = watch.Elapsed.TotalMilliseconds;
        var letters = WarmNameLetters();
        Game.Players.Visuals.HeroOwnership.PrepareAhead();
        Log.Info($"Menú Multijugador añadido al menú principal ({built:0.0} ms; letras de los nombres {letters:0.0} ms)");
    }

    /// <summary>
    /// Las letras de siempre de los nombres de los jugadores, en el mismo cuadro en que se arma el menú (que ya es largo,
    /// mientras el juego monta el menú principal): rehacer la textura de la letra es una sola llamada de ~60–70 ms que no se
    /// puede partir, y antes caía en el primer cuadro de la partida, al hospedar o unirse. Solo la primera vez.
    /// </summary>
    private static double WarmNameLetters() {
        if (_lettersWarmed) {
            return 0;
        }

        _lettersWarmed = true;
        try {
            var font = CoopHudCanvas.TitleFont;
            return font != null ? Game.Players.RemoteAvatar.WarmLabel(Game.Players.PlayerSync.CommonNameLetters, font) : 0;
        } catch (Exception e) {
            Log.Warn($"Al preparar las letras de los nombres en el menú: {e.Message}");
            return 0;
        }
    }

    private static bool _lettersWarmed;

    /// <summary>Quita el botón y la pantalla para que el siguiente frame se armen otra vez (en el idioma nuevo).</summary>
    private static void Teardown(UIManager ui) {
        try {
            var startButton = ui.mainMenuButtons.startButton;
            var listRect = (RectTransform) _mainMenuButton.transform.parent;
            listRect.sizeDelta -= new Vector2(0f, ((RectTransform) startButton.transform).sizeDelta.y);
            Destroy(_mainMenuButton.gameObject);
            Destroy(Instance.gameObject);
            Log.Info($"Idioma del juego cambiado a {Lang.Current}: el menú Multijugador se arma otra vez");
        } catch (Exception e) {
            Log.Error("No se pudo rehacer el menú Multijugador en el idioma nuevo", e);
        }

        Instance = null;
        _mainMenuButton = null;
    }

    /// <summary>El botón nuevo entre "Iniciar partida" y "Opciones" para el mando y las flechas.</summary>
    private static void ConnectNavigation(UIManager ui, MenuButton button) {
        var start = ui.mainMenuButtons.startButton;
        var options = ui.mainMenuButtons.optionsButton;
        var startNav = start.navigation;
        startNav.selectOnDown = button;
        start.navigation = startNav;
        var optionsNav = options.navigation;
        optionsNav.selectOnUp = button;
        options.navigation = optionsNav;
        button.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = start, selectOnDown = options };
    }

    private void BuildPages() {
        var settings = Settings.Current;

        var start = NewPage(StartPage);
        AddText(start, Lang.T("Juega con amigos por internet o en tu red.", "Play with friends over the internet or on your network."), 40);
        AddSpace(start, 16);
        _name = AddInput(start, Lang.T("Tu nombre", "Your name"), settings.PlayerName, 24, InputField.ContentType.Standard);
        AddSpace(start, 20);
        AddButton(start, Lang.T("Hostear una partida", "Host a game"), () => ShowPage(HostPage));
        AddButton(start, Lang.T("Unirse a una partida", "Join a game"), () => ShowPage(JoinPage));
        _leaveButton = AddButton(start, Lang.T("Salir de la partida", "Leave the game"), LeaveGame);
        // Los pasos para reportarlo en Discord con el registro ya limpio (ver BugReport), y la invitación al servidor
        AddButton(start, Lang.T("Reportar un problema", "Report a problem"), () => ShowReportPage(ReportPage), 32);
        AddSpace(start, 8);
        AddDiscordBanner(start, Lang.T("Únete al Discord", "Join the Discord"),
            Lang.T("Ayuda, gente con quien jugar y un aviso con cada versión nueva",
                "Help, people to play with and a ping for every new version"), () => {
            if (!Game.Features.BugReport.OpenDiscord()) {
                // El estado de la conexión se repinta en cada frame: el aviso se queda unos segundos por encima
                _startNotice = Lang.T("No se pudo abrir Discord. La invitación está en el README.",
                    "Couldn't open Discord. The invite link is in the README.");
                _startNoticeUntil = Time.unscaledTime + StartNoticeSeconds;
                RefreshStatusSoon();
            }
        });
        AddSpace(start, 10);
        // Si hay una versión nueva en GitHub: el aviso, «Actualizar» (si trae los archivos firmados para este sistema) o su
        // página. Con el repositorio privado o sin red la consulta falla en silencio y aquí solo sale la versión instalada
        _updateText = AddText(start, string.Empty, InfoSize);
        _updateButton = AddButton(start, string.Empty, PressUpdate, 34);
        _checkUpdatesButton = AddButton(start, CheckUpdatesLabel(), ToggleCheckUpdates, 30, 900);
        UpdateCheck.Changed += RefreshUpdate;
        Updater.Changed += RefreshUpdate;
        RefreshUpdate();
        _startStatus = AddText(start, string.Empty, 36);
        // El código del host: oculto por defecto, con su botón para mostrarlo y otro para copiarlo
        _codeRow = new GameObject("CodeRow", typeof(RectTransform), typeof(VerticalLayoutGroup));
        _codeRow.transform.SetParent(start.transform, false);
        var codeLayout = _codeRow.GetComponent<VerticalLayoutGroup>();
        codeLayout.childControlHeight = true;
        codeLayout.childControlWidth = true;
        codeLayout.childForceExpandHeight = false;
        _codeText = AddText(_codeRow, string.Empty, 42, title: true);
        var codeButtons = AddRow(_codeRow, "CodeButtons", 84, 40);
        _showCodeButton = AddButton(codeButtons, Lang.T("Mostrar código", "Show code"), ToggleCode, 34, 420);
        AddButton(codeButtons, Lang.T("Copiar código", "Copy code"), CopyCode, 34, 420);

        var host = NewPage(HostPage);
        AddParagraph(host, 34).text = Lang.T("Elige el mundo que vas a abrir. Se abre una sala: tus amigos entran con tu dirección y el código, y empiezas cuando estén todos.",
            "Choose the world to open. A room opens: your friends join with your address and the code, and you start when everyone is in.");
        AddSpace(host, 10);
        _hostPort = AddInput(host, Lang.T("Puerto", "Port"), settings.Port.ToString(), 5, InputField.ContentType.IntegerNumber);
        AddSpace(host, 10);
        _worldList = NewBox(host, "Worlds");
        AddSpace(host, 10);
        AddButton(host, Lang.T("Abrir carpeta de los mundos", "Open worlds folder"), OpenWorldsFolder, 34);
        var hostButtons = AddRow(host, "WorldButtons", 84, 30);
        AddButton(hostButtons, Lang.T("Nuevo mundo", "New world"), () => ShowPage(NewWorldPage), 34, 480);
        AddButton(hostButtons, Lang.T("Desde una partida", "From a save"), () => ShowPage(FromSavePage), 34, 560);
        // Quién entra por Steam en las partidas que hosteas. Sin Steam el botón no sale (ver OnPageShowing). Va en esta fila y
        // no en otra: una fila más no cabe en la página
        _steamAccessButton = AddButton(hostButtons, SteamAccessLabel(), CycleSteamAccess, 34, 520);
        _hostStatus = AddText(host, string.Empty, 32);

        var newWorld = NewPage(NewWorldPage);
        AddText(newWorld, Lang.T("Un mundo nuevo empieza una partida desde el principio, aparte de las tuyas.",
            "A new world starts a game from the beginning, separate from your saves."), 36);
        AddSpace(newWorld, 20);
        _newName = AddInput(newWorld, Lang.T("Nombre del mundo", "World name"), string.Empty, 40, InputField.ContentType.Standard);
        _modeButton = AddButton(newWorld, ModeLabel(), ToggleMode, 34, 900);
        AddSpace(newWorld, 20);
        AddButton(newWorld, Lang.T("Crear", "Create"), CreateWorld);
        _newStatus = AddText(newWorld, string.Empty, 32);

        var fromSave = NewPage(FromSavePage);
        AddText(fromSave, Lang.T("Crea un mundo como copia de una de tus partidas. La partida original no se toca.",
            "Create a world as a copy of one of your saves. The original save is not touched."), 36);
        AddSpace(fromSave, 10);
        _slotName = AddInput(fromSave, Lang.T("Nombre del mundo", "World name"), string.Empty, 40, InputField.ContentType.Standard);
        AddSpace(fromSave, 10);
        _slotList = NewBox(fromSave, "Slots");
        _slotStatus = AddText(fromSave, string.Empty, 32);

        var confirm = NewPage(ConfirmPage);
        _confirmText = AddText(confirm, string.Empty, 38);
        AddSpace(confirm, 20);
        var confirmButtons = AddRow(confirm, "ConfirmButtons", 84, 30);
        AddButton(confirmButtons, Lang.T("Sí, borrar", "Yes, delete"), DeleteConfirmed, 34, 420);
        // Con mando o teclado se empieza en «Cancelar»: borrar el mundo y sus copias no se puede deshacer, y con el primero
        // seleccionado bastaba confirmar dos veces seguidas (como ya hacen las confirmaciones de restaurar y salir)
        SetFirst(ConfirmPage, AddButton(confirmButtons, Lang.T("Cancelar", "Cancel"), () => ShowPage(HostPage), 34, 420));

        var join = NewPage(JoinPage);
        AddText(join, Lang.T("Pide al host su dirección y el código de la partida.", "Ask the host for their address and the game code."), 38);
        AddSpace(join, 20);
        _joinAddress = AddInput(join, Lang.T("Dirección del host", "Host address"), settings.LastAddress, 64, InputField.ContentType.Standard);
        _joinPort = AddInput(join, Lang.T("Puerto", "Port"), settings.Port.ToString(), 5, InputField.ContentType.IntegerNumber);
        _joinCode = AddInput(join, Lang.T("Código", "Code"), string.Empty, 9, InputField.ContentType.Custom);
        _joinCode.onValidateInput = (_, _, c) => c == '-' || char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '\0';
        AddButton(join, Lang.T("Pegar dirección y código", "Paste address and code"), PasteInvite, 34);
        AddSpace(join, 10);
        AddButton(join, Lang.T("Unirse", "Join"), JoinGame);
        // Atajos en una fila (cada lista tiene su página: juntas con los campos no caben): los amigos de Steam con partida
        // abierta y las últimas partidas por dirección. Cada botón solo sale si tiene algo (ver OnPageShowing)
        _joinShortcuts = AddRow(join, "JoinShortcuts", 84, 30);
        _friendsButton = AddButton(_joinShortcuts, Lang.T("Amigos de Steam", "Steam friends"), () => ShowPage(FriendsPage), 34, 520);
        _recentButton = AddButton(_joinShortcuts, Lang.T("Partidas recientes", "Recent games"), () => ShowPage(RecentPage), 34, 520);
        _joinStatus = AddText(join, string.Empty, 34);

        var friends = NewPage(FriendsPage);
        AddText(friends, Lang.T("Amigos de Steam con una partida abierta. También pueden invitarte desde Steam.",
            "Steam friends with an open game. They can also invite you from Steam."), 36);
        AddSpace(friends, 10);
        _friendList = NewBox(friends, "SteamFriends");
        AddSpace(friends, 10);
        AddButton(friends, Lang.T("Actualizar", "Refresh"), RefreshSteamFriends, 34);
        _friendsStatus = AddText(friends, string.Empty, 34);

        var recent = NewPage(RecentPage);
        AddText(recent, Lang.T("Las últimas partidas por dirección en las que entraste: se vuelve con un clic.",
            "The last games you joined by address: rejoin with one click."), 36);
        AddSpace(recent, 10);
        _recentList = NewBox(recent, "RecentGames");

        BuildReportPage(ReportPage);
        BuildLobbyPages();
        BuildBackupPages();
        ShowPage(StartPage, instant: true);
    }

    // =====================================================================================================
    // Sala de espera
    // =====================================================================================================

    /// <summary>
    /// La sala: el mundo, el código (solo el anfitrión), quién está y quién está listo, y los botones de cada papel. Los
    /// jugadores van en una lista a la izquierda dentro de una columna centrada, como el resto de listas del menú.
    /// </summary>
    private void BuildLobbyPages() {
        var lobby = NewPage(LobbyPage, menu: true);
        _lobbyTitle = AddText(lobby, string.Empty, HeadingSize, title: true);
        _lobbyInfo = AddParagraph(lobby, InfoSize);
        _lobbyCodeRow = AddMenuRow(lobby, "LobbyCode", spacing: LeftRowSpacing);
        _lobbyCodeText = AddText(_lobbyCodeRow, string.Empty, InfoSize);
        _lobbyShowCodeButton = AddButton(_lobbyCodeRow, Lang.T("Mostrar código", "Show code"), ToggleCode);
        AddButton(_lobbyCodeRow, Lang.T("Copiar código", "Copy code"), CopyCode);
        var players = AddList(lobby, "LobbyPlayers");
        _lobbyPlayers = AddParagraph(players, InfoSize, natural: true);
        var buttons = AddMenuRow(lobby, "LobbyButtons", spacing: LeftRowSpacing);
        _lobbyStartButton = AddButton(buttons, Lang.T("Empezar", "Start"), StartGame);
        _lobbyOptionsButton = AddButton(buttons, Lang.T("Opciones de la partida", "Game options"), () => ShowPage(LobbyOptionsPage));
        _lobbyReadyButton = AddButton(buttons, Lang.T("Estoy listo", "I'm ready"), ToggleReady);
        _lobbyStatus = AddParagraph(lobby, InfoSize);

        var options = NewPage(LobbyOptionsPage, menu: true);
        AddParagraph(options, InfoSize).text = Lang.T("Se guardan en este mundo y los ven todos los que entran.",
            "They are saved in this world and everyone who joins sees them.");
        AddSection(options);
        var groups = AddList(options, "Groups");
        for (var i = 0; i < HostSettings.Groups.Length; i++) {
            var group = HostSettings.Groups[i];
            var page = LobbyGroupPageBase + i;
            AddButton(groups, Lang.T(group.Title, group.TitleEn), () => ShowPage(page));

            var groupPage = NewPage(page, menu: true);
            AddSection(groupPage);
            var list = AddList(groupPage, "Options");
            foreach (var option in group.Options) {
                var chosen = option;
                _lobbyOptionButtons[option] = AddButton(list, string.Empty, () => {
                    HostSettings.Set(chosen, (HostSettings.Get(chosen) + 1) % chosen.Choices);
                    RefreshLobbyOptions();
                });
            }
        }
    }

    private void RefreshLobbyOptions() {
        foreach (var pair in _lobbyOptionButtons) {
            SetButtonText(pair.Value, $"{pair.Key.Label}: {pair.Key.ValueLabel(HostSettings.Get(pair.Key))}");
        }
    }

    /// <summary>El anfitrión pulsa «Empezar». Si hay invitados sin marcar «listo», avisa y empieza a la segunda pulsación.</summary>
    private void StartGame() {
        var runner = CoopRunner.Instance;
        var session = runner?.Session;
        if (Busy || session == null || !session.IsHost || !runner.Room.CanStart) {
            return;
        }

        var waiting = session.Players.Count - 1 - runner.Room.CountReady();
        if (waiting > 0 && _startWarnedFor != waiting) {
            _startWarnedFor = waiting;
            _lobbyStatus.text = Lang.F("A {0} jugador(es) les falta marcar que están listos. Pulsa «Empezar» otra vez para empezar igual.",
                "{0} player(s) haven't said they're ready. Press Start again to start anyway.", waiting);
            return;
        }

        var error = Coop.StartRoom();
        _lobbyStatus.text = error ?? Lang.T("Cargando la partida...", "Loading the game...");
    }

    private void ToggleReady() {
        var room = CoopRunner.Instance?.Room;
        var session = CoopRunner.Instance?.Session;
        if (room == null || session == null || session.IsHost) {
            return;
        }

        room.SetReady(!room.View.IsReady(session.LocalId));
        RefreshStatusSoon();
    }

    /// <summary>Sale de la sala: el anfitrión la cierra para todos y el invitado se va; los dos vuelven a su página.</summary>
    private void LeaveRoom() {
        var host = CoopRunner.Instance?.Session?.IsHost ?? false;
        Coop.Leave();
        _codeVisible = false;
        ShowPage(host ? HostPage : JoinPage);
    }

    /// <summary>Si quien ve la sala es el anfitrión (se recuerda: al cerrarse la partida ya no hay sesión que lo diga).</summary>
    private bool _lobbyAsHost;

    /// <summary>Pone al día la sala cada frame mientras se ve (jugadores, listos, botones y estado).</summary>
    private void RefreshLobby() {
        var runner = CoopRunner.Instance;
        var session = runner?.Session;
        if (session == null) {
            // Se cerró la partida (el anfitrión la cerró, se cortó la conexión o el mundo no pudo cargarse): se vuelve con el
            // motivo a la página de cada uno (el anfitrión a la de sus mundos, el invitado a la de unirse)
            var reason = runner != null ? runner.Status : string.Empty;
            if (_lobbyAsHost) {
                ShowPage(HostPage);
                _hostStatus.text = reason;
            } else {
                ShowPage(JoinPage);
                _joinStatus.text = reason;
            }

            return;
        }

        var room = runner.Room;
        var view = room.View;
        var host = session.IsHost;
        _lobbyAsHost = host;
        SetText(_lobbyTitle, string.IsNullOrEmpty(view.World) || view.World == "?"
            ? Lang.T("Sala de espera", "Waiting room")
            : Lang.F("Sala de espera: {0}", "Waiting room: {0}", view.World));
        // Ya empezada, el invitado ve cómo va su entrada (recibiendo el mundo, o esperando a que el host salga de una
        // memoria): con el texto fijo parecía colgado
        var joining = host ? string.Empty : runner.World?.JoinStatus;
        SetText(_lobbyInfo, view.Started
            ? string.IsNullOrEmpty(joining) ? Lang.T("La partida está en marcha: entrando...", "The game is under way: joining...") : joining
            : host
                ? Lang.T("Tus amigos entran con tu código. Cuando estén todos, pulsa «Empezar». «Volver» cierra la sala.",
                    "Your friends join with your code. When everyone is in, press Start. Back closes the room.")
                : Lang.T("Marca que estás listo. El anfitrión empieza la partida cuando estén todos. «Volver» te saca de la sala.",
                    "Say you're ready. The host starts the game when everyone is in. Back takes you out of the room."));

        _lobbyCodeRow.SetActive(host);
        if (host) {
            // Oculto por defecto: lo que se ve en una pantalla compartida o en un directo no debe dar acceso a la partida
            var code = _codeVisible ? session.RoomCode : "****-****";
            SetText(_lobbyCodeText, Lang.F("Código: {0}", "Code: {0}", code));
            SetButtonText(_lobbyShowCodeButton, _codeVisible ? Lang.T("Ocultar código", "Hide code") : Lang.T("Mostrar código", "Show code"));
        }

        var text = new System.Text.StringBuilder();
        foreach (var entry in view.Entries) {
            if (text.Length > 0) {
                text.Append('\n');
            }

            var name = session.TryGetPlayer(entry.Id, out var player) ? player.Name : "?";
            text.Append(name);
            if (player != null && player.IsLocal) {
                text.Append(Lang.T(" (tú)", " (you)"));
            }

            text.Append("  ·  ");
            text.Append(entry.Id == GameSession.HostPlayerId ? Lang.T("anfitrión", "host")
                : entry.Ready ? Lang.T("listo", "ready") : Lang.T("esperando", "waiting"));
            // El ping de cada invitado con el anfitrión (el anfitrión no tiene): así se ve antes de empezar si alguien
            // va a ir con retraso
            if (player != null && entry.Id != GameSession.HostPlayerId) {
                text.Append("  ·  ");
                text.Append(Lang.F("{0} ms", "{0} ms", player.Ping));
            }
        }

        SetText(_lobbyPlayers, text.ToString());
        _lobbyStartButton.gameObject.SetActive(host);
        _lobbyOptionsButton.gameObject.SetActive(host);
        // Con la partida ya empezada, «listo» no cambia nada (se entra al llegar el mundo): no se ofrece
        _lobbyReadyButton.gameObject.SetActive(!host && !view.Started);
        if (host) {
            SetEnabled(_lobbyStartButton, room.CanStart);
        } else {
            SetButtonText(_lobbyReadyButton, view.IsReady(session.LocalId)
                ? Lang.T("Ya no estoy listo", "I'm not ready")
                : Lang.T("Estoy listo", "I'm ready"));
            SetEnabled(_lobbyReadyButton, !view.Started);
        }

        // El aviso de «Empezar» solo vale mientras no cambie quién falta
        if (host && _startWarnedFor >= 0 && _startWarnedFor != session.Players.Count - 1 - room.CountReady()) {
            _startWarnedFor = -1;
            _lobbyStatus.text = string.Empty;
        }
    }

    private static void SetEnabled(MenuButton button, bool enabled) {
        if (button.interactable != enabled) {
            button.interactable = enabled;
        }
    }

    /// <summary>
    /// Con la partida conectada y sin mundo cargado, quien se une ve la sala: si la pantalla del mod está abierta cambia a ella
    /// y si no (entró desde una invitación de Steam estando en el título) la abre.
    /// </summary>
    private void ShowRoomToGuest(CoopRunner runner) {
        var session = runner.Session;
        if (session == null || session.IsHost || !runner.Room.InRoom || Busy) {
            return;
        }

        if (Screen.gameObject.activeInHierarchy) {
            if (CurrentPage is JoinPage or FriendsPage or RecentPage or StartPage) {
                ShowPage(LobbyPage);
            }

            return;
        }

        // Con la pantalla cerrada, CurrentPage es la de la última vez (puede seguir siendo la sala si se cerró al entrar al
        // mundo): no cuenta

        var ui = UIManager.instance;
        if (ui != null && ui.menuState == MainMenuState.MAIN_MENU && GameManager.instance != null &&
            GameManager.instance.GameState == GameState.MAIN_MENU) {
            Open(LobbyPage);
        }
    }

    /// <summary>
    /// Desde <see cref="CoopRunner"/> cada frame. El <c>Update</c> de este menú solo corre con su pantalla abierta (el
    /// componente va en ella), así que quien entraba desde una invitación de Steam estando en el título nunca veía la sala:
    /// aquí se mira con la pantalla cerrada. Con ella abierta lo hace su propio <c>Update</c>.
    /// </summary>
    public static void TickClosed() {
        var menu = Instance;
        var runner = CoopRunner.Instance;
        if (_buildFailed || menu == null || runner == null || menu.Screen == null || menu.Screen.gameObject.activeInHierarchy) {
            return;
        }

        // Un intento de reconexión aún sin terminar: abrir el menú lo cancelaría (Open corta la reconexión automática)
        if (runner.IsReconnecting) {
            return;
        }

        menu.ShowRoomToGuest(runner);
    }

    // =====================================================================================================
    // Navegación
    // =====================================================================================================

    private void Open(int page = StartPage) {
        if (Busy) {
            return;
        }

        // Quien abre el menú decide a dónde ir: se deja la reconexión automática
        Coop.CancelReconnect();
        // El menú ya dice si hay versión nueva o si se acaba de actualizar (con su botón): el aviso de abajo sobra
        UpdateCheck.HideAnnouncement();

        ShowPage(page, instant: true);
        UIManager.instance.StartCoroutine(OpenRoutine());
    }

    /// <summary>Igual que el juego al ir a "Extras": se apaga el título y el menú principal y entra esta pantalla.</summary>
    private IEnumerator OpenRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        var input = GameManager.instance.inputHandler;
        input.StopUIInput();
        ui.StartCoroutine(FadeSprite(ui.gameTitle, 0f));
        ui.subtitleFSM.SendEvent("FADE OUT");
        yield return ui.StartCoroutine(ui.FadeOutCanvasGroup(ui.mainMenuScreen));
        // Un estado sin pantalla propia en el juego: Escape no activa el "Volver" de ninguna pantalla suya
        ui.menuState = MainMenuState.LOGO;
        yield return ui.StartCoroutine(ui.ShowMenu(Screen));
        input.StartUIInput();
        Busy = false;
        SelectFirst();
    }

    protected override void OnBack() {
        if (Busy) {
            return;
        }

        if (CurrentPage == StartPage) {
            SaveFields();
            UIManager.instance.StartCoroutine(LeaveRoutine());
        } else if (CurrentPage == LobbyPage) {
            LeaveRoom();
        } else if (CurrentPage == LobbyOptionsPage) {
            ShowPage(LobbyPage);
        } else if (CurrentPage >= LobbyGroupPageBase) {
            ShowPage(LobbyOptionsPage);
        } else if (CurrentPage is NewWorldPage or FromSavePage or ConfirmPage) {
            ShowPage(HostPage);
        } else if (CurrentPage is FriendsPage or RecentPage) {
            ShowPage(JoinPage);
        } else if (BackupsBack()) {
            // Las páginas de copias vuelven a la anterior de las suyas
        } else {
            ShowPage(StartPage);
        }
    }

    private IEnumerator LeaveRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(Screen));
        ui.UIGoToMainMenu();
        Busy = false;
    }

    protected override void OnPageShowing(int page) {
        RefreshStatusSoon();
        if (page == HostPage) {
            _hostStatus.text = string.Empty;
            // Sin Steam, la opción no sale
            _steamAccessButton.gameObject.SetActive(SteamLink.Available);
            SetButtonText(_steamAccessButton, SteamAccessLabel());
            RebuildWorldList();
        } else if (page == JoinPage) {
            _joinStatus.text = string.Empty;
            _joinTried = false;
            _friendsButton.gameObject.SetActive(SteamLink.Available);
            _recentButton.gameObject.SetActive(RecentGames().Count > 0);
            _joinShortcuts.SetActive(_friendsButton.gameObject.activeSelf || _recentButton.gameObject.activeSelf);
        } else if (page == FriendsPage) {
            RefreshSteamFriends();
        } else if (page == RecentPage) {
            RefreshRecentGames();
        } else if (page == NewWorldPage) {
            _newStatus.text = string.Empty;
        } else if (page == FromSavePage) {
            _slotStatus.text = string.Empty;
            ReadSlots();
        } else if (page == LobbyPage) {
            _lobbyStatus.text = string.Empty;
            _startWarnedFor = -1;
            _lobbyAsHost = CoopRunner.Instance?.Session?.IsHost ?? false;
        } else if (page >= LobbyGroupPageBase) {
            RefreshLobbyOptions();
        }
    }

    // =====================================================================================================
    // Acciones
    // =====================================================================================================

    private static bool TryPort(InputField field, out int port) =>
        int.TryParse(field.text, out port) && port is > 0 and < 65536;

    /// <summary>Abre la sala de ese mundo: sesión en el puerto elegido (con el código del mundo), sin cargar el mundo aún.</summary>
    private void HostWorld(CoopWorldInfo world) {
        if (Busy) {
            return;
        }

        if (world.Lost) {
            _hostStatus.text = Lang.T("Ese mundo se perdió en el modo Acero: solo se puede borrar",
                "That world was lost in Steel mode: it can only be deleted");
            return;
        }

        if (world.NewerVersion) {
            _hostStatus.text = NewerVersionText();
            return;
        }

        if (!TryPort(_hostPort, out var port)) {
            _hostStatus.text = Lang.T("El puerto no es válido", "The port is not valid");
            return;
        }

        SaveFields(port);
        _codeVisible = false;
        var code = Coop.OpenRoom(world.Id, port);
        if (code == null) {
            // El runner dejó el motivo en su estado (puerto ocupado...)
            var reason = CoopRunner.Instance != null ? CoopRunner.Instance.Status : string.Empty;
            _hostStatus.text = !string.IsNullOrEmpty(reason) ? reason : Lang.T("No se pudo abrir el mundo", "Could not open the world");
            return;
        }

        _hostStatus.text = string.Empty;
        ShowPage(LobbyPage);
    }

    /// <summary>Vuelve a dibujar la lista de mundos (al mostrar la página, y tras crear o borrar uno).</summary>
    private void RebuildWorldList() {
        Clear(_worldList);
        var worlds = WorldStore.List();
        if (worlds.Count == 0) {
            AddText(_worldList, Lang.T("Aún no hay mundos: crea uno.", "No worlds yet: create one."), 34);
            return;
        }

        foreach (var world in worlds) {
            var captured = world;
            // El juego devolvía la letra de estos botones a 45 al mostrarlos y el nombre del mundo, más ancho que su botón,
            // se montaba sobre «Copias»: letra fija y anchos que no se encogen
            var row = AddRow(_worldList, "World-" + world.Id, 84, 60);
            FixRowButton(AddButton(row, DescribeWorld(world), () => HostWorld(captured), WorldRowFontSize, 860), 860);
            FixRowButton(AddButton(row, Lang.T("Copias", "Backups"), () => OpenBackups(captured), WorldRowFontSize, 190), 190);
            FixRowButton(AddButton(row, Lang.T("Borrar", "Delete"), () => AskDelete(captured), WorldRowFontSize, 170), 170);
        }
    }

    /// <summary>Botón de una fila de mundos: con su letra y un ancho que el diseño no reduce.</summary>
    private static void FixRowButton(MenuButton button, float width) {
        if (button == null) {
            return;
        }

        // Es el que devuelve el botón al tamaño de letra del juego cada vez que se muestra
        foreach (var scaler in button.GetComponentsInChildren<ChangeTextFontScaleOnHandHeld>(true)) {
            DestroyImmediate(scaler);
        }

        var label = button.GetComponentInChildren<Text>(true);
        if (label != null) {
            label.fontSize = WorldRowFontSize;
            ShrinkToFit(label, width);
        }

        var element = button.GetComponent<LayoutElement>();
        if (element != null) {
            element.minWidth = width;
            element.preferredWidth = width;
        }
    }

    private const int WorldRowFontSize = 34;

    private static string DescribeWorld(CoopWorldInfo world) {
        var text = world.Name;
        if (world.Mode == CoopWorldMode.SteelSoul) {
            text += Lang.T(" (Acero)", " (Steel)");
        }

        if (world.Lost) {
            return text + Lang.T("  -  perdido", "  -  lost");
        }

        if (world.NewerVersion) {
            return text + "  -  " + NewerVersionLabel();
        }

        if (world.IsNew) {
            return text + Lang.T("  -  nuevo", "  -  new");
        }

        return $"{text}  -  {PrettyZone(world.Area)}  -  {world.PlayTime / 3600f:0.0} h  -  " +
               world.LastSaved.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>La zona con el nombre que le da el juego en su idioma.</summary>
    private static string PrettyZone(string zone) => Zones.Name(zone);

    /// <summary>Quita lo que hay dentro de un contenedor (y lo apaga ya, para que el diseño no lo cuente).</summary>
    private static void Clear(GameObject box) {
        foreach (Transform child in box.transform) {
            child.gameObject.SetActive(false);
            Destroy(child.gameObject);
        }
    }

    private static GameObject NewBox(GameObject parent, string name) {
        var box = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup));
        box.transform.SetParent(parent.transform, false);
        var layout = box.GetComponent<VerticalLayoutGroup>();
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.childAlignment = TextAnchor.UpperCenter;
        return box;
    }

    private string ModeLabel() => _steelSoul
        ? Lang.T("Modo: Acero (si caes, el mundo se pierde)", "Mode: Steel (if you fall, the world is lost)")
        : Lang.T("Modo: Clásico", "Mode: Classic");

    // =====================================================================================================
    // Versiones
    // =====================================================================================================

    private static string CheckUpdatesLabel() => Settings.Current.CheckForUpdates
        ? Lang.T("Buscar actualizaciones: Sí", "Check for updates: Yes")
        : Lang.T("Buscar actualizaciones: No", "Check for updates: No");

    /// <summary>Opción del jugador (Sí por defecto): se guarda en los ajustes y, al activarla, consulta otra vez.</summary>
    private void ToggleCheckUpdates() {
        Settings.Current.CheckForUpdates = !Settings.Current.CheckForUpdates;
        Settings.Save();
        SetButtonText(_checkUpdatesButton, CheckUpdatesLabel());
        if (Settings.Current.CheckForUpdates) {
            UpdateCheck.CheckAgain(UIManager.instance);
        }

        RefreshUpdate();
    }

    /// <summary>
    /// Lo que se sabe de las versiones: una nueva para descargar a mano (todos tienen que llevar la misma para jugar
    /// juntos), que se tiene la más nueva, o solo la versión instalada.
    /// </summary>
    private void RefreshUpdate() {
        if (_updateText == null) {
            return;
        }

        var current = Plugin.CoopPlugin.ModVersion;
        string button = null;
        _updateUrl = null;
        _updateAction = UpdateAction.OpenPage;
        var target = Updater.TargetVersion ?? UpdateCheck.Latest;
        if (Updater.Current == Updater.Stage.Downloading) {
            _updateText.text = Lang.F("Actualizando a la {0}... {1} %", "Updating to {0}... {1}%", target,
                Mathf.RoundToInt(Updater.Progress * 100f));
        } else if (Updater.Current == Updater.Stage.Ready) {
            _updateText.text = Lang.F("La {0} quedó instalada: cierra el juego y ábrelo otra vez para usarla.",
                "Version {0} is installed: close the game and open it again to use it.", target);
            button = Lang.T("Cerrar el juego", "Close the game");
            _updateAction = UpdateAction.Quit;
        } else if (Updater.Current == Updater.Stage.NeedsInstaller) {
            _updateText.text = Lang.F("La {0} es para otra versión del juego: instálala con el instalador de su paquete.",
                "Version {0} is for another version of the game: install it with its package's installer.", target);
            button = Lang.F("Ver la {0} en GitHub", "See {0} on GitHub", target);
            _updateUrl = UpdateCheck.LatestUrl;
        } else if (Updater.Current == Updater.Stage.Failed) {
            _updateText.text = Lang.F("No se pudo actualizar ({0}). Puedes descargarla a mano.",
                "Couldn't update ({0}). You can download it manually.", Updater.Error);
            button = Lang.F("Ver la {0} en GitHub", "See {0} on GitHub", target);
            _updateUrl = UpdateCheck.LatestUrl;
        } else if (UpdateCheck.NewerAvailable && Updater.Available) {
            _updateText.text = Lang.F("Hay una versión nueva: la {0} (tienes la {1}). Para jugar juntos, todos necesitan la misma.",
                "A new version is out: {0} (you have {1}). To play together, everyone needs the same one.", UpdateCheck.Latest, current);
            button = Lang.F("Actualizar a la {0}", "Update to {0}", UpdateCheck.Latest);
            _updateAction = UpdateAction.Install;
        } else if (UpdateCheck.NewerAvailable) {
            _updateText.text = Lang.F("Hay una versión nueva: la {0} (tienes la {1}). Para jugar juntos, todos necesitan la misma.",
                "A new version is out: {0} (you have {1}). To play together, everyone needs the same one.", UpdateCheck.Latest, current);
            button = Lang.F("Ver la {0} en GitHub", "See {0} on GitHub", UpdateCheck.Latest);
            _updateUrl = UpdateCheck.LatestUrl;
        } else if (UpdateCheck.JustUpdated) {
            _updateText.text = Lang.F("Actualizado a la {0}.", "Updated to {0}.", current);
            button = Lang.F("Novedades de la {0}", "What's new in {0}", current);
            _updateUrl = UpdateCheck.CurrentNotesUrl;
        } else if (UpdateCheck.Latest != null) {
            _updateText.text = Lang.F("Tienes la versión más nueva ({0}).", "You have the newest version ({0}).", current);
        } else {
            _updateText.text = Lang.F("Versión {0}", "Version {0}", current);
        }

        if (button != null) {
            SetButtonText(_updateButton, button);
        }

        if (_updateButton.gameObject.activeSelf != (button != null)) {
            _updateButton.gameObject.SetActive(button != null);
        }
    }

    /// <summary>Qué hace el botón de la versión: instalarla desde el juego, cerrar el juego cuando ya quedó instalada o abrir
    /// una página.</summary>
    private UpdateAction _updateAction;

    private enum UpdateAction {
        OpenPage,
        Install,
        Quit
    }

    private void PressUpdate() {
        if (_updateAction == UpdateAction.Install) {
            Updater.Begin(UIManager.instance);
            return;
        }

        if (_updateAction == UpdateAction.Quit) {
            // Desde el menú principal no hay partida abierta: nada que guardar ni jugadores que avisar
            Log.Info("Actualizar: se cierra el juego para usar la versión nueva");
            Application.Quit();
            return;
        }

        if (!string.IsNullOrEmpty(_updateUrl)) {
            Log.Info($"Abriendo {_updateUrl}");
            Application.OpenURL(_updateUrl);
        }
    }

    private void ToggleMode() {
        _steelSoul = !_steelSoul;
        SetButtonText(_modeButton, ModeLabel());
    }

    /// <summary>
    /// Un mundo creándose (desde una partida se lee en segundo plano): otra pulsación no crea otro. Caduca por si la lectura
    /// nunca avisa, para no dejar el botón muerto para siempre.
    /// </summary>
    private bool CreatingWorld => _creatingWorld && Time.unscaledTime - _creatingSince < CreatingTimeoutSeconds;

    private bool _creatingWorld;
    private float _creatingSince;
    private const float CreatingTimeoutSeconds = 30f;

    private static string WorldsFullText() => Lang.F("Ya hay {0} mundos: borra uno para crear otro",
        "There are already {0} worlds: delete one to create another", WorldStore.MaxWorlds);

    private static string CreateFailedText() => Lang.T("No se pudo crear el mundo (mira el registro del mod).",
        "Could not create the world (see the mod's log).");

    private static bool WorldsFull() {
        try {
            return WorldStore.List().Count >= WorldStore.MaxWorlds;
        } catch (Exception) {
            return false;
        }
    }

    private void CreateWorld() {
        // Durante el cambio de página una segunda pulsación creaba otro mundo igual
        if (Busy || CreatingWorld) {
            return;
        }

        if (WorldsFull()) {
            _newStatus.text = WorldsFullText();
            return;
        }

        CoopWorldInfo world;
        try {
            world = Coop.CreateWorld(_newName.text, _steelSoul);
        } catch (Exception e) {
            // Sin permiso o sin espacio en la carpeta de los mundos: antes la excepción salía sin decir nada en el menú
            Log.Error("No se pudo crear el mundo", e);
            _newStatus.text = CreateFailedText();
            return;
        }

        if (world == null) {
            _newStatus.text = WorldsFull() ? WorldsFullText() : CreateFailedText();
            return;
        }

        _newName.text = string.Empty;
        ShowPage(HostPage);
    }

    /// <summary>Lee las 4 partidas del juego (sin tocarlas) y muestra las que se pueden copiar a un mundo.</summary>
    private void ReadSlots() {
        Clear(_slotList);
        AddText(_slotList, Lang.T("Leyendo tus partidas...", "Reading your saves..."), 32);
        var token = ++_slotRead;
        var results = new SaveGameData[5];
        var pending = 4;
        for (var slot = 1; slot <= 4; slot++) {
            var captured = slot;
            WorldStore.ReadSlot(slot, data => {
                results[captured] = data;
                if (--pending == 0 && token == _slotRead) {
                    FillSlots(results);
                }
            });
        }
    }

    private void FillSlots(SaveGameData[] results) {
        Clear(_slotList);
        for (var slot = 1; slot <= 4; slot++) {
            var captured = slot;
            var data = results[slot];
            if (data == null) {
                AddText(_slotList, Lang.F("Partida {0}: vacía", "Save {0}: empty", slot), 32);
            } else if (data.playerData.permadeathMode == PermadeathModes.Dead) {
                AddText(_slotList, Lang.F("Partida {0}: modo Acero perdido", "Save {0}: lost Steel mode", slot), 32);
            } else {
                var steel = data.playerData.permadeathMode == PermadeathModes.On ? Lang.T(" (Acero)", " (Steel)") : string.Empty;
                var hours = (data.playerData.playTime / 3600f).ToString("0.0", CultureInfo.InvariantCulture);
                var label = Lang.F("Partida {0}{1}  -  {2}  -  {3} h", "Save {0}{1}  -  {2}  -  {3} h", slot, steel,
                    PrettyZone(data.playerData.mapZone.ToString()), hours);
                AddButton(_slotList, label, () => CreateFromSlot(captured), 32, 1100);
            }
        }

        if (CurrentPage == FromSavePage) {
            SelectFirst();
        }
    }

    private void CreateFromSlot(int slot) {
        // Mientras se lee la partida no hay nada más en marcha: una segunda pulsación creaba otro mundo igual
        if (Busy || CreatingWorld) {
            return;
        }

        if (WorldsFull()) {
            _slotStatus.text = WorldsFullText();
            return;
        }

        var name = _slotName.text.Trim();
        if (name.Length == 0) {
            name = Lang.F("Partida {0}", "Save {0}", slot);
        }

        _slotStatus.text = Lang.T("Creando el mundo...", "Creating the world...");
        _creatingWorld = true;
        _creatingSince = Time.unscaledTime;
        try {
            Coop.CreateWorldFromSlot(name, slot, world => {
                _creatingWorld = false;
                // Puede llegar con la pantalla ya en otra página (o cerrada): solo se cambia de página si se sigue en esta
                var here = this != null && Screen != null && Screen.gameObject.activeInHierarchy && !Busy;
                if (!here) {
                    return;
                }

                if (CurrentPage == HostPage) {
                    // Se volvió a la lista antes de terminar: que salga el mundo nuevo
                    RebuildWorldList();
                    return;
                }

                if (CurrentPage != FromSavePage) {
                    return;
                }

                if (world == null) {
                    _slotStatus.text = WorldsFull()
                        ? WorldsFullText()
                        : Lang.T("No se pudo crear el mundo desde esa partida (mira el registro del mod).",
                            "Could not create the world from that save (see the mod's log).");
                    return;
                }

                _slotName.text = string.Empty;
                ShowPage(HostPage);
            });
        } catch (Exception e) {
            _creatingWorld = false;
            Log.Error("No se pudo crear el mundo desde una partida", e);
            _slotStatus.text = CreateFailedText();
        }
    }

    private void AskDelete(CoopWorldInfo world) {
        _deleteTarget = world;
        _confirmText.text = Lang.F("¿Borrar el mundo «{0}»? No se puede deshacer. Tus partidas normales no se tocan.",
            "Delete the world \"{0}\"? This cannot be undone. Your normal saves are not touched.", world.Name);
        ShowPage(ConfirmPage);
    }

    private void DeleteConfirmed() {
        if (Busy) {
            return;
        }

        string failure = null;
        if (_deleteTarget != null) {
            var target = _deleteTarget;
            _deleteTarget = null;
            bool deleted;
            try {
                deleted = Coop.DeleteWorld(target.Id);
            } catch (Exception e) {
                // Un archivo abierto por otro programa o sin permiso: la carpeta puede quedar a medias
                Log.Error($"No se pudo borrar el mundo {target.Id}", e);
                deleted = false;
            }

            if (!deleted) {
                failure = CoopSaves.ActiveWorld != null && CoopSaves.ActiveWorld.Id == target.Id
                    ? Lang.F("No se borró «{0}»: el mundo está abierto. Cierra la partida y vuelve a intentarlo.",
                        "\"{0}\" was not deleted: the world is open. Close the game and try again.", target.Name)
                    : Lang.F("No se pudo borrar «{0}» (mira el registro del mod).",
                        "Could not delete \"{0}\" (see the mod's log).", target.Name);
            }
        }

        // La página de mundos limpia su estado al mostrarse: el motivo se pone después
        ShowPage(HostPage);
        if (failure != null) {
            _hostStatus.text = failure;
        }
    }

    private void JoinGame() {
        if (Busy) {
            return;
        }

        if (!TryPort(_joinPort, out var port)) {
            _joinStatus.text = Lang.T("El puerto no es válido", "The port is not valid");
            return;
        }

        if (string.IsNullOrWhiteSpace(_joinAddress.text)) {
            _joinStatus.text = Lang.T("Escribe la dirección del host", "Enter the host address");
            return;
        }

        SaveFields(port);
        if (!Coop.Join(_joinAddress.text, port, _joinCode.text, PlayerName())) {
            _joinStatus.text = CoopRunner.Instance != null ? CoopRunner.Instance.Status : string.Empty;
            return;
        }

        // El código no se guarda: se borra del campo en cuanto se usa. La página se queda mostrando el estado hasta entrar
        _joinCode.text = string.Empty;
        _joinTried = true;
    }

    // =====================================================================================================
    // Steam y partidas recientes
    // =====================================================================================================

    private static string SteamAccessLabel() => Settings.Current.SteamAccess switch {
        Settings.SteamAccessInvited => Lang.T("Steam: Solo invitados", "Steam: Invited only"),
        Settings.SteamAccessNobody => Lang.T("Steam: Nadie", "Steam: Nobody"),
        _ => Lang.T("Steam: Amigos", "Steam: Friends")
    };

    /// <summary>
    /// «Partidas por Steam»: quién entra por Steam en las partidas que hosteas (Amigos, Solo invitados, Nadie). Se guarda
    /// en los ajustes y vale para la próxima partida que se abra.
    /// </summary>
    private void CycleSteamAccess() {
        Settings.Current.SteamAccess = (Settings.Current.SteamAccess + 1) % 3;
        Settings.Save();
        SetButtonText(_steamAccessButton, SteamAccessLabel());
        _hostStatus.text = Settings.Current.SteamAccess switch {
            Settings.SteamAccessInvited => Lang.T("Solo entra por Steam quien invites desde la pausa.", "Only the people you invite from the pause menu can join through Steam."),
            Settings.SteamAccessNobody => Lang.T("La partida no se abre por Steam: solo por dirección y código.", "The game isn't opened on Steam: only by address and code."),
            _ => Lang.T("Tus amigos de Steam pueden unirse desde su lista de amigos o desde este menú.", "Your Steam friends can join from their friends list or from this menu.")
        };
    }

    /// <summary>Amigos de Steam que tienen una partida de SilksongCoop abierta (sin Steam, la lista queda vacía).</summary>
    private void RefreshSteamFriends() {
        Clear(_friendList);
        _friendsStatus.text = string.Empty;
        var steam = SteamLink.Platform;
        System.Collections.Generic.List<SteamFriendGame> games;
        try {
            games = steam != null ? steam.FriendGames() : new System.Collections.Generic.List<SteamFriendGame>();
        } catch (Exception e) {
            // Sin los nombres: la lista de amigos no va al registro
            Log.Warn($"No se pudo leer la lista de amigos de Steam: {e.GetType().Name}");
            games = new System.Collections.Generic.List<SteamFriendGame>();
        }

        foreach (var game in games.Take(MaxFriendRows)) {
            var lobby = game.Lobby;
            AddButton(_friendList, Lang.F("Unirse a {0}", "Join {0}", game.Name), () => JoinSteam(lobby), 34, 1000);
        }

        if (games.Count == 0) {
            AddText(_friendList, Lang.T("Ningún amigo tiene una partida abierta.", "No friend has a game open."), 32);
        }

        if (CurrentPage == FriendsPage) {
            SelectFirst();
        }
    }

    private void JoinSteam(ulong lobby) {
        if (Busy) {
            return;
        }

        SaveFields();
        if (!CoopSaves.CanStart) {
            _friendsStatus.text = Lang.T("Únete desde el menú principal", "Join from the main menu");
            return;
        }

        Coop.JoinSteamLobby(lobby, PlayerName());
        // La página de unirse muestra el estado hasta entrar (ShowPage la deja limpia: el intento se marca después)
        ShowPage(JoinPage);
        _joinTried = true;
    }

    /// <summary>Las partidas por dirección guardadas que siguen siendo válidas (la más reciente primero).</summary>
    private static System.Collections.Generic.List<RecentGame> RecentGames() =>
        (Settings.Current.RecentGames ?? new System.Collections.Generic.List<RecentGame>())
        .Where(g => g != null && !string.IsNullOrEmpty(g.Address) && RoomCode.IsValid(RoomCode.Normalize(g.RoomCode)))
        .Take(Settings.MaxRecentGames).ToList();

    /// <summary>
    /// «Partidas recientes»: un botón por cada una (la más reciente arriba). Se enseña el nombre del host y no su
    /// dirección: lo que se ve en una pantalla compartida no debe dar acceso a la partida.
    /// </summary>
    private void RefreshRecentGames() {
        Clear(_recentList);
        var recent = RecentGames();
        foreach (var game in recent) {
            var target = game;
            var who = string.IsNullOrEmpty(game.HostName) ? target.Address : game.HostName;
            AddButton(_recentList, Lang.F("Volver con {0}", "Rejoin {0}", who), () => JoinRecent(target), 34, 1000);
        }

        if (recent.Count == 0) {
            AddText(_recentList, Lang.T("Aún no has entrado en ninguna partida por dirección.", "You haven't joined any game by address yet."), 32);
        }

        if (CurrentPage == RecentPage) {
            SelectFirst();
        }
    }

    private void JoinRecent(RecentGame game) {
        if (Busy) {
            return;
        }

        _joinAddress.text = game.Address;
        _joinPort.text = game.Port.ToString();
        var code = RoomCode.Normalize(game.RoomCode);
        _joinCode.text = code.Substring(0, RoomCode.Length / 2) + "-" + code.Substring(RoomCode.Length / 2);
        JoinGame();
        // ShowPage limpia el estado de la página de unirse: se conserva lo que dejó el intento (el motivo si falló)
        var status = _joinStatus.text;
        var tried = _joinTried;
        ShowPage(JoinPage);
        _joinStatus.text = status;
        _joinTried = tried;
    }

    /// <summary>Abre en el explorador la carpeta de los mundos coop (la crea si aún no existe).</summary>
    private static void OpenWorldsFolder() {
        try {
            System.IO.Directory.CreateDirectory(WorldStore.Root);
            Application.OpenURL(new Uri(WorldStore.Root + System.IO.Path.DirectorySeparatorChar).AbsoluteUri);
        } catch (Exception e) {
            Log.Warn($"No se pudo abrir la carpeta de los mundos ({WorldStore.Root}): {e.Message}");
        }
    }

    /// <summary>
    /// Rellena la dirección, el puerto y el código con lo copiado (el «Copiar código» del panel de la pausa copia solo el
    /// código; también vale algo como "203.0.113.7:26950 ABCD-EFGH" que mande el host por el chat): basta con uno de ellos, y
    /// lo que no venga se deja como estaba.
    /// </summary>
    private void PasteInvite() {
        if (!TryParseInvite(GUIUtility.systemCopyBuffer, out var address, out var port, out var code)) {
            _joinStatus.text = Lang.T("No hay una dirección ni un código copiados", "No address or code copied");
            return;
        }

        if (address != null) {
            _joinAddress.text = address;
        }

        if (port is { } value) {
            _joinPort.text = value.ToString();
        }

        if (code != null) {
            _joinCode.text = code.Substring(0, RoomCode.Length / 2) + "-" + code.Substring(RoomCode.Length / 2);
        }

        SaveFields();
        _joinStatus.text = code != null && address != null
            ? Lang.T("Dirección y código pegados", "Address and code pasted")
            : code != null
                ? Lang.T("Código pegado", "Code pasted")
                : Lang.T("Dirección pegada", "Address pasted");
        // Solo qué se pegó, nunca su contenido (el código no va al registro)
        var pasted = new[] { address != null ? "dirección" : null, port != null ? "puerto" : null, code != null ? "código" : null };
        Log.Info($"Pegado del portapapeles: {string.Join(", ", pasted.Where(p => p != null))}");
    }

    /// <summary>
    /// Saca de un texto la dirección del host (con su puerto si lo lleva: "host:puerto" o "[IPv6]:puerto") y el código de
    /// la partida. Cada palabra cuenta como código si tiene su formato y no parece una dirección.
    /// </summary>
    internal static bool TryParseInvite(string text, out string address, out int? port, out string code) {
        address = null;
        port = null;
        code = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 512) {
            return false;
        }

        foreach (var raw in text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)) {
            var token = raw.Trim();
            var looksLikeAddress = token.IndexOf('.') >= 0 || token.IndexOf(':') >= 0 ||
                                   token.Equals("localhost", StringComparison.OrdinalIgnoreCase);
            var normalized = RoomCode.Normalize(token);
            if (!looksLikeAddress && code == null && RoomCode.IsValid(normalized)) {
                code = normalized;
                continue;
            }

            if (!looksLikeAddress || address != null) {
                continue;
            }

            var host = token;
            string portText = null;
            if (token.StartsWith("[", StringComparison.Ordinal)) {
                // IPv6 con puerto: [::1]:26950
                var close = token.IndexOf(']');
                if (close > 1) {
                    host = token.Substring(1, close - 1);
                    if (close + 1 < token.Length && token[close + 1] == ':') {
                        portText = token.Substring(close + 2);
                    }
                }
            } else if (token.IndexOf(':') == token.LastIndexOf(':') && token.IndexOf(':') > 0) {
                // host:puerto (con varios ":" es una IPv6 sin puerto)
                var colon = token.IndexOf(':');
                host = token.Substring(0, colon);
                portText = token.Substring(colon + 1);
            }

            if (host.Length == 0 || host.Length > 64) {
                continue;
            }

            address = host;
            if (portText != null && int.TryParse(portText, out var value) && value is > 0 and < 65536) {
                port = value;
            }
        }

        return address != null || code != null;
    }

    private void LeaveGame() {
        Coop.Leave();
        _codeVisible = false;
        RefreshStatusSoon();
    }

    private void ToggleCode() {
        _codeVisible = !_codeVisible;
        RefreshStatusSoon();
    }

    private void CopyCode() {
        var code = CoopRunner.Instance?.Session?.RoomCode;
        if (!string.IsNullOrEmpty(code)) {
            GUIUtility.systemCopyBuffer = code;
        }
    }

    private string PlayerName() {
        var name = _name.text.Trim();
        return name.Length > 0 ? name : Settings.Current.PlayerName;
    }

    /// <summary>Guarda el nombre y el último puerto y dirección. El código de la partida no se guarda.</summary>
    private void SaveFields(int? port = null) {
        var settings = Settings.Current;
        if (!string.IsNullOrWhiteSpace(_name.text)) {
            settings.PlayerName = _name.text.Trim();
        }

        settings.LastAddress = _joinAddress.text.Trim();
        if (port != null) {
            settings.Port = port.Value;
        } else if (TryPort(_hostPort, out var hostPort)) {
            settings.Port = hostPort;
        }

        Settings.Save();
    }

    // =====================================================================================================
    // Estado
    // =====================================================================================================

    /// <summary>Cuándo se vuelven a armar los textos de estado y de la sala (como el panel de la pausa, no en cada frame).</summary>
    private float _nextStatusRefresh;

    private const float StatusRefreshSeconds = 0.25f;

    /// <summary>Para refrescar en cuanto termina un cambio de página (sin esperar al siguiente turno).</summary>
    private bool _statusWasBusy;

    /// <summary>Que el siguiente frame vuelva a armar los textos (tras pulsar algo que los cambia).</summary>
    private void RefreshStatusSoon() => _nextStatusRefresh = 0f;

    private void Update() {
        var runner = CoopRunner.Instance;
        // Armar los textos (estado, código, jugadores de la sala) hacía cadenas nuevas cada frame: cada cuarto de segundo, y
        // en seguida al terminar un cambio de página o tras pulsar un botón que los cambia
        var pageSettled = _statusWasBusy && !Busy;
        _statusWasBusy = Busy;
        if (pageSettled || Time.unscaledTime >= _nextStatusRefresh) {
            _nextStatusRefresh = Time.unscaledTime + StatusRefreshSeconds;
            RefreshStatus(runner);
        }

        if (runner != null) {
            ShowRoomToGuest(runner);
        }

        // Con el mundo en marcha, la pantalla del mod se cierra para dejar paso al juego (hosteando o al entrar el invitado)
        if (!Coop.InWorld) {
            _hiddenForWorld = false;
        } else if (!_hiddenForWorld && !Busy && Screen.gameObject.activeInHierarchy) {
            _hiddenForWorld = true;
            UIManager.instance.StartCoroutine(HideForWorld());
        }
    }

    private void RefreshStatus(CoopRunner runner) {
        var session = runner?.Session;
        var status = runner != null ? runner.Status : string.Empty;
        if (CurrentPage == StartPage) {
            SetText(_startStatus, Time.unscaledTime < _startNoticeUntil ? _startNotice : status);
            _leaveButton.gameObject.SetActive(session != null);
            var hosting = session != null && session.IsHost;
            _codeRow.SetActive(hosting);
            if (hosting) {
                // Oculto por defecto: lo que se ve en una pantalla compartida o en un directo no debe dar acceso a la partida
                var code = _codeVisible ? session.RoomCode : "****-****";
                SetText(_codeText, Lang.F("Código: {0}", "Code: {0}", code));
                SetButtonText(_showCodeButton, _codeVisible ? Lang.T("Ocultar código", "Hide code") : Lang.T("Mostrar código", "Show code"));
            }
        } else if (CurrentPage == JoinPage && (session != null || _joinTried)) {
            // El mundo del host manda el estado mientras llega y se entra; sin él, el de la conexión
            var world = runner?.World.JoinStatus;
            SetText(_joinStatus, session != null && !string.IsNullOrEmpty(world) ? world : status);
        } else if (CurrentPage == HostPage && session != null && !string.IsNullOrEmpty(_hostStatus.text)) {
            SetText(_hostStatus, status);
        }

        if (CurrentPage == LobbyPage && !Busy) {
            RefreshLobby();
        }
    }

    private IEnumerator HideForWorld() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(Screen));
        Busy = false;
    }

    private static void SetText(Text label, string text) {
        if (label.text != text) {
            label.text = text;
        }
    }

    private static IEnumerator FadeSprite(SpriteRenderer sprite, float target) {
        if (sprite == null) {
            yield break;
        }

        var color = sprite.color;
        var start = color.a;
        for (var t = 0f; t < 1f; t += Time.unscaledDeltaTime * 3.2f) {
            color.a = Mathf.Lerp(start, target, t);
            sprite.color = color;
            yield return null;
        }

        color.a = target;
        sprite.color = color;
    }

    // =====================================================================================================
    // Diagnóstico
    // =====================================================================================================

    internal void TestOpen() => Open();

    internal void TestBack() => OnBack();

    /// <summary>Dónde está el menú: pantalla visible, página y textos de la página.</summary>
    internal string TestState() =>
        $"abierto={Screen.gameObject.activeInHierarchy} página={CurrentPage} ocupado={Busy} textos=[{TestDescribe()}]";
}
