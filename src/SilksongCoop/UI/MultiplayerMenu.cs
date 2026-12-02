using System;
using System.Collections;
using GlobalEnums;
using SilksongCoop.Game;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Menú "Multijugador" del menú principal: botón bajo "Iniciar partida" (copia del botón del juego) y pantalla con páginas:
/// inicio (nombre, estado y salir de la partida), hostear (puerto) y unirse (dirección, puerto y código).
/// <para>
/// Todavía no hay mundos coop: tras hostear o unirse, el jugador vuelve al menú principal y entra a su partida con
/// «Iniciar partida» como siempre. Cuando existan los mundos coop, aquí se elegirá el mundo al hostear.
/// </para>
/// </summary>
internal sealed class MultiplayerMenu : GameStyledMenu {
    public static MultiplayerMenu Instance { get; private set; }

    private const int StartPage = 0;
    private const int HostPage = 1;
    private const int JoinPage = 2;

    private static MenuButton _mainMenuButton;

    private InputField _name;
    private InputField _hostPort;
    private InputField _joinAddress;
    private InputField _joinPort;
    private InputField _joinCode;
    private Text _startStatus;
    private Text _startHint;
    private Text _hostStatus;
    private Text _joinStatus;
    private Text _codeText;
    private GameObject _codeRow;
    private MenuButton _showCodeButton;
    private MenuButton _leaveButton;
    private bool _codeVisible;

    /// <summary>Añade el botón y la pantalla si el menú principal aún no los tiene. Barato: llamar cada frame.</summary>
    public static void EnsureInstalled() {
        var ui = UIManager.instance;
        if (_mainMenuButton != null) {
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
            // Sin reintentar cada frame: el menú del juego sigue como estaba
            _mainMenuButton = ui.mainMenuButtons.startButton;
        }
    }

    private static void Build(UIManager ui) {
        var startButton = ui.mainMenuButtons.startButton;
        var buttonObject = Instantiate(startButton.gameObject, startButton.transform.parent);
        buttonObject.name = "MultiplayerButton";
        buttonObject.transform.SetSiblingIndex(startButton.transform.GetSiblingIndex() + 1);
        var button = buttonObject.GetComponent<MenuButton>();
        MakeCustom(button, Lang.T("Multijugador", "Multiplayer"), () => Instance?.Open());
        ConnectNavigation(ui, button);

        // El grupo vertical de los botones del juego da el alto justo: se amplía para uno más
        var listRect = (RectTransform) startButton.transform.parent;
        listRect.sizeDelta += new Vector2(0f, ((RectTransform) startButton.transform).sizeDelta.y);

        Instance = CreateScreen<MultiplayerMenu>(ui, "MultiplayerMenuScreen", Lang.T("Multijugador", "Multiplayer"));
        Instance.BuildPages();
        _mainMenuButton = button;
        Log.Info("Menú Multijugador añadido al menú principal");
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
        AddSpace(start, 10);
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
        _startHint = AddText(start, Lang.T(
            "Después vuelve al menú principal y entra a tu partida con «Iniciar partida» como siempre.",
            "Then go back to the main menu and enter your save with \"Start Game\" as usual."), 30);
        _startHint.color = new Color(1f, 1f, 1f, 0.6f);

        var host = NewPage(HostPage);
        AddText(host, Lang.T("Abre una partida en este PC. Tus amigos se unen con tu dirección y el código que sale al abrirla.",
            "Open a game on this PC. Your friends join with your address and the code shown once it is open."), 36);
        AddSpace(host, 20);
        _hostPort = AddInput(host, Lang.T("Puerto", "Port"), settings.Port.ToString(), 5, InputField.ContentType.IntegerNumber);
        AddSpace(host, 30);
        AddButton(host, Lang.T("Hostear", "Host"), HostGame);
        _hostStatus = AddText(host, string.Empty, 34);

        var join = NewPage(JoinPage);
        AddText(join, Lang.T("Pide al host su dirección y el código de la partida.", "Ask the host for their address and the game code."), 38);
        AddSpace(join, 20);
        _joinAddress = AddInput(join, Lang.T("Dirección del host", "Host address"), settings.LastAddress, 64, InputField.ContentType.Standard);
        _joinPort = AddInput(join, Lang.T("Puerto", "Port"), settings.Port.ToString(), 5, InputField.ContentType.IntegerNumber);
        _joinCode = AddInput(join, Lang.T("Código", "Code"), string.Empty, 9, InputField.ContentType.Custom);
        _joinCode.onValidateInput = (_, _, c) => c == '-' || char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '\0';
        AddSpace(join, 30);
        AddButton(join, Lang.T("Unirse", "Join"), JoinGame);
        _joinStatus = AddText(join, string.Empty, 34);

        ShowPage(StartPage, instant: true);
    }

    // =====================================================================================================
    // Navegación
    // =====================================================================================================

    private void Open() {
        if (Busy) {
            return;
        }

        ShowPage(StartPage, instant: true);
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
        if (page == HostPage) {
            _hostStatus.text = string.Empty;
        } else if (page == JoinPage) {
            _joinStatus.text = string.Empty;
        }
    }

    // =====================================================================================================
    // Acciones
    // =====================================================================================================

    private static bool TryPort(InputField field, out int port) =>
        int.TryParse(field.text, out port) && port is > 0 and < 65536;

    private void HostGame() {
        if (Busy) {
            return;
        }

        if (!TryPort(_hostPort, out var port)) {
            _hostStatus.text = Lang.T("El puerto no es válido", "The port is not valid");
            return;
        }

        SaveFields(port);
        var code = Coop.Host(PlayerName(), port);
        if (code == null) {
            // El runner dejó el motivo en su estado (puerto ocupado...)
            _hostStatus.text = CoopRunner.Instance != null ? CoopRunner.Instance.Status : string.Empty;
            return;
        }

        _codeVisible = false;
        ShowPage(StartPage);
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

        // El código no se guarda: se borra del campo en cuanto se usa
        _joinCode.text = string.Empty;
        ShowPage(StartPage);
    }

    private void LeaveGame() {
        Coop.Leave();
        _codeVisible = false;
    }

    private void ToggleCode() {
        _codeVisible = !_codeVisible;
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

    private void Update() {
        var runner = CoopRunner.Instance;
        var session = runner?.Session;
        var status = runner != null ? runner.Status : string.Empty;
        if (CurrentPage == StartPage) {
            SetText(_startStatus, status);
            _leaveButton.gameObject.SetActive(session != null);
            var hosting = session != null && session.IsHost;
            _codeRow.SetActive(hosting);
            _startHint.gameObject.SetActive(session != null);
            if (hosting) {
                // Oculto por defecto: lo que se ve en una pantalla compartida o en un directo no debe dar acceso a la partida
                var code = _codeVisible ? session.RoomCode : "****-****";
                SetText(_codeText, Lang.F("Código: {0}", "Code: {0}", code));
                SetButtonText(_showCodeButton, _codeVisible ? Lang.T("Ocultar código", "Hide code") : Lang.T("Mostrar código", "Show code"));
            }
        } else if (CurrentPage == JoinPage && session != null) {
            SetText(_joinStatus, status);
        }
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
