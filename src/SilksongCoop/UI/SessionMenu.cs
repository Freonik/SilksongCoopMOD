using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GlobalEnums;
using SilksongCoop.Game;
using SilksongCoop.Game.Features;
using SilksongCoop.Game.World;
using SilksongCoop.Session;
using SilksongCoop.Steam;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// «Multijugador» en el menú de pausa (solo durante una partida coop). Páginas: Partida (mundo, código oculto hasta pedirlo,
/// jugadores con su ping, reportar un problema y cerrar o salir), Compañeros (vida, seda, rosarios y dónde está cada uno;
/// regalar rosarios, ir con él, expulsar, desatascarse y recargar la sala), Tu Hornet (ajustes de este PC: capa, skins,
/// volumen de revivir y mensajes rápidos) y Ajustes de la partida (los decide el
/// anfitrión; los invitados los ven sin poder cambiarlos). El botón es una copia del de «Opciones» de la pausa y la pantalla
/// tiene el mismo estilo que el resto de menús.
/// </summary>
internal sealed class SessionMenu : GameStyledMenu {
    public static SessionMenu Instance { get; private set; }

    private const int MainPage = 0;
    private const int LeavePage = 1;
    private const int PartnersPage = 2;
    private const int SettingsPage = 3;
    private const int ReportPage = 4;
    private const int HornetPage = 5;

    // Subpáginas de «Ajustes de la partida»: «Volver» desde ellas va a SettingsPage
    private const int HealthGroupPage = 6;
    private const int ReviveGroupPage = 7;
    private const int MatchGroupPage = 8;
    private const int MapGroupPage = 9;
    private const int ScreenGroupPage = 10;
    private const int TravelGroupPage = 11;

    private const int MaxPartnerRows = 3;

    /// <summary>Separación entre botones de una fila: los cursores del juego asoman a los lados del texto.</summary>
    private const float RowSpacing = LeftRowSpacing;

    /// <summary>Separación entre los botones de cada compañero (cuatro en una fila: con más no caben en 1920).</summary>
    private const float PartnerSpacing = LeftRowSpacing;

    /// <summary>Un grupo de ajustes del anfitrión: su botón en «Ajustes de la partida» y su subpágina.</summary>
    private sealed class SettingsGroup {
        public int Page;
        public string Name;
        public string Title;
        public string TitleEn;
        public HostOption[] Options;
    }

    /// <summary>
    /// Grupos en el orden en que se ven: lo de más peso (vida) primero y, dentro de cada uno, también. Como mucho 6 por grupo:
    /// con más, la página no cabe hasta «Volver».
    /// </summary>
    private static readonly SettingsGroup[] SettingsGroups = HostSettings.Groups.Select(group => new SettingsGroup {
        Page = GroupPageOf(group.Name), Name = group.Name, Title = group.Title, TitleEn = group.TitleEn, Options = group.Options
    }).ToArray();

    private static int GroupPageOf(string name) => name switch {
        "vida" => HealthGroupPage,
        "revivir" => ReviveGroupPage,
        "pantalla" => ScreenGroupPage,
        "mapa" => MapGroupPage,
        "viajes" => TravelGroupPage,
        _ => MatchGroupPage
    };

    private static bool IsGroupPage(int page) =>
        page is HealthGroupPage or ReviveGroupPage or MatchGroupPage or MapGroupPage or ScreenGroupPage or TravelGroupPage;

    private const string ButtonName = "MultiplayerButton";

    /// <summary>Tiempo para pulsar «Expulsar» por segunda vez.</summary>
    private const float KickConfirmSeconds = 5f;

    /// <summary>Cantidades de rosarios que se pueden dar (0 = todos).</summary>
    private static readonly int[] RosaryAmounts = { 10, 50, 100, 200, 500, 0 };

    private static Selectable _pauseButton;
    private static RectTransform _controls;
    private static Vector2 _controlsSize;
    private static bool _usesLayout;
    private static Vector2 _optionsPosition;
    private static float _buttonHeight;
    private static MenuButtonList _list;
    private static Array _originalEntries;
    private static readonly List<(RectTransform Rect, Vector2 Position)> OriginalLayout = new();
    private static readonly List<(Selectable Item, Navigation Navigation)> OriginalNavigation = new();
    private static bool _buttonShown;
    private static bool _buildFailed;
    private static float _nextBuildTry;
    private static TeamCherry.Localization.LanguageCode _builtLanguage;

    private Text _header;
    private Text _code;
    private MenuButton _showAddress;
    private MenuButton _inviteSteam;
    private bool _addressVisible;
    private GameObject _codeButtons;
    private MenuButton _showCode;
    private Text _playersTitle;
    private Text _pauseNote;
    private Text _players;
    private GameObject _pagesRow;
    private MenuButton _leave;
    private Text _leaveQuestion;
    private Text _leaveDetail;
    private MenuButton _leaveConfirm;
    private bool _codeVisible;
    private float _nextRefresh;

    private Text _ownRosaries;
    private MenuButton _amountButton;
    private MenuButton _quickChatButton;
    private MenuButton _capeButton;
    private MenuButton _toneButton;
    private MenuButton _skinButton;
    private MenuButton _othersSkinsButton;
    private MenuButton _reviveVolumeButton;
    private int _amountIndex = 2;
    private readonly Text[] _partnerTexts = new Text[MaxPartnerRows];
    private readonly GameObject[] _partnerRows = new GameObject[MaxPartnerRows];
    private readonly GameObject[] _partnerGaps = new GameObject[MaxPartnerRows];

    /// <summary>La lista de compañeros (su hueco entre filas se aprieta con más de dos, ver <see cref="CompactPartners"/>).</summary>
    private VerticalLayoutGroup _partnersLayout;

    /// <summary>Si la lista de compañeros está apretada ahora (para no tocar el diseño en cada refresco).</summary>
    private bool _partnersCompact;

    /// <summary>Hueco entre filas y letra del estado de cada compañero con la lista apretada (más de dos compañeros).</summary>
    private const float CompactPartnerGap = 12f;

    private const float CompactPartnerTextScale = 30f / 35f;

    /// <summary>Letra del estado de cada compañero tal como se armó (para volver a ella).</summary>
    private int _partnerTextSize;
    private readonly MenuButton[] _giveButtons = new MenuButton[MaxPartnerRows];
    private readonly MenuButton[] _goToButtons = new MenuButton[MaxPartnerRows];
    private readonly MenuButton[] _kickButtons = new MenuButton[MaxPartnerRows];
    private readonly MenuButton[] _duelButtons = new MenuButton[MaxPartnerRows];
    private readonly ushort[] _partnerIds = new ushort[MaxPartnerRows];
    private int _kickArmed = -1;

    /// <summary>
    /// Jugador de la fila armada: las filas se vuelven a repartir en cada Refresh y, si el armado se iba, el siguiente subía a
    /// esa fila y el segundo toque lo expulsaba a él (con el aviso aún diciendo el nombre del otro).
    /// </summary>
    private ushort _kickArmedId;
    private float _kickArmedUntil;
    private Text _partnersMessage;
    private GameObject _levelRow;
    private MenuButton _matchButton;
    private MenuButton _undoMatchButton;
    private int _lastMatchVersion;
    private int _lastGiftCount;

    private readonly Dictionary<HostOption, MenuButton> _settingButtons = new();
    private readonly List<Text> _settingsNotes = new();

    // =====================================================================================================
    // Botón de la pausa
    // =====================================================================================================

    /// <summary>
    /// Crea el botón de la pausa y la pantalla si faltan, y muestra el botón solo durante una partida coop. Barato: llamar
    /// cada frame.
    /// </summary>
    public static void UpdateInstalled(bool inSession) {
        var ui = UIManager.instance;
        if (ui == null || ui.pauseMenuScreen == null || ui.extrasMenuScreen == null) {
            return;
        }

        // Se cambió el idioma en las opciones: el botón y la pantalla se vuelven a armar en el nuevo (no con el panel abierto)
        if (_pauseButton != null && Instance != null && Lang.Current != _builtLanguage && !Instance.gameObject.activeInHierarchy) {
            Teardown();
        }

        if (_pauseButton == null) {
            if (_buildFailed) {
                // Se intentó y falló: no se reintenta cada frame (la pausa sigue como la del juego)
                return;
            }

            // Los botones de la pausa no siempre existen en el título: se busca cada segundo hasta que estén
            if (Time.unscaledTime < _nextBuildTry) {
                return;
            }

            _nextBuildTry = Time.unscaledTime + 1f;
            var options = FindPauseOptions(ui);
            if (options == null) {
                return;
            }

            try {
                Build(ui, options);
            } catch (Exception e) {
                Log.Error("No se pudo añadir Multijugador al menú de pausa", e);
                _buildFailed = true;
                return;
            }
        }

        if (_buttonShown != inSession) {
            SetButtonVisible(inSession);
        }
    }

    /// <summary>Deja la pausa como la del juego y quita el botón y la pantalla, para armarlos otra vez en el idioma nuevo.</summary>
    private static void Teardown() {
        try {
            SetButtonVisible(false);
            Destroy(_pauseButton.gameObject);
            Destroy(Instance.gameObject);
            Log.Info($"Idioma del juego cambiado a {Lang.Current}: el Multijugador de la pausa se arma otra vez");
        } catch (Exception e) {
            Log.Error("No se pudo rehacer el Multijugador de la pausa en el idioma nuevo", e);
        }

        _pauseButton = null;
        Instance = null;
        _nextBuildTry = 0f;
    }

    /// <summary>El botón «Opciones» de la pausa (un <c>PauseMenuButton</c> en Silksong; un <c>MenuButton</c> si cambia).</summary>
    private static Selectable FindPauseOptions(UIManager ui) {
        var screen = ui.pauseMenuScreen;
        var pauseButton = screen.GetComponentsInChildren<PauseMenuButton>(true)
            .FirstOrDefault(b => b.pauseButtonType == PauseMenuButton.PauseButtonType.Options);
        if (pauseButton != null) {
            return pauseButton;
        }

        return screen.GetComponentsInChildren<MenuButton>(true).FirstOrDefault(b => b.name.Contains("Options"));
    }

    /// <summary>
    /// El botón de la pausa del juego hace lo suyo según su tipo (Opciones abre las opciones): el nuestro, copia del de
    /// Opciones, abre el panel.
    /// </summary>
    public static void Install(HarmonyLib.Harmony harmony) {
        var submit = HarmonyLib.AccessTools.Method(typeof(PauseMenuButton), nameof(PauseMenuButton.OnSubmit));
        if (submit == null) {
            Log.Warn("No se encontró PauseMenuButton.OnSubmit: el botón Multijugador de la pausa no abrirá el panel");
            return;
        }

        harmony.Patch(submit, prefix: new HarmonyLib.HarmonyMethod(typeof(SessionMenu), nameof(PauseSubmitPrefix)));

        var toggle = HarmonyLib.AccessTools.Method(typeof(GameManager), nameof(GameManager.PauseGameToggle), new[] { typeof(bool) });
        if (toggle == null) {
            Log.Warn("No se encontró GameManager.PauseGameToggle: Esc en el panel Multijugador cerrará la pausa entera");
            return;
        }

        harmony.Patch(toggle, prefix: new HarmonyLib.HarmonyMethod(typeof(SessionMenu), nameof(PauseTogglePrefix)));
    }

    /// <summary>
    /// Esc es también la tecla de pausa: con el panel Multijugador abierto, el juego quitaba la pausa entera (se cerraba
    /// todo en vez de volver atrás). Con el panel abierto, la tecla de pausa hace lo mismo que «Volver»: de una página
    /// a la anterior y, desde la principal, a la pausa.
    /// </summary>
    private static bool PauseTogglePrefix(ref System.Collections.IEnumerator __result) {
        var menu = Instance;
        try {
            if (menu == null || menu.Screen == null || !menu.Screen.gameObject.activeInHierarchy ||
                GameManager.instance == null || !GameManager.instance.isPaused) {
                return true;
            }

            menu.OnBack();
            __result = Nothing();
            return false;
        } catch (Exception e) {
            Log.Warn($"Esc en el panel Multijugador: {e.Message}");
            return true;
        }
    }

    private static System.Collections.IEnumerator Nothing() {
        yield break;
    }

    private static bool PauseSubmitPrefix(PauseMenuButton __instance) {
        if (__instance == null || __instance.name != ButtonName) {
            return true;
        }

        try {
            if (__instance.interactable) {
                if (__instance.flashEffect != null) {
                    __instance.flashEffect.ResetTrigger("Flash");
                    __instance.flashEffect.SetTrigger("Flash");
                }

                __instance.ForceDeselect();
                Instance?.OpenFromPause();
            }
        } catch (Exception e) {
            Log.Error("El botón Multijugador de la pausa", e);
        }

        return false;
    }

    private static void Build(UIManager ui, Selectable options) {
        _controls = (RectTransform) options.transform.parent;
        _controlsSize = _controls.sizeDelta;
        _usesLayout = _controls.GetComponent<LayoutGroup>() != null;
        var optionsRect = (RectTransform) options.transform;
        _optionsPosition = optionsRect.anchoredPosition;
        // Paso entre botones: la distancia al botón de encima (con su diseño), o su alto
        _buttonHeight = optionsRect.rect.height;
        var index = options.transform.GetSiblingIndex();
        if (!_usesLayout && index > 0 && _controls.GetChild(index - 1) is RectTransform above) {
            var gap = Mathf.Abs(above.anchoredPosition.y - _optionsPosition.y);
            if (gap > 1f) {
                _buttonHeight = gap;
            }
        }

        if (_buttonHeight <= 1f) {
            _buttonHeight = 80f;
        }

        var buttonObject = Instantiate(options.gameObject, _controls);
        buttonObject.name = ButtonName;
        buttonObject.transform.SetSiblingIndex(index + 1);
        RemoveLocalization(buttonObject);
        var button = buttonObject.GetComponent<Selectable>();
        if (button is MenuButton menuButton) {
            // Como MakeCustom, pero sin quitar lo que hace Cancelar en la pausa (quitarla, como en los demás botones)
            menuButton.OnSubmitPressed = new UnityEngine.Events.UnityEvent();
            menuButton.OnSubmitPressed.AddListener(() => Instance?.OpenFromPause());
            menuButton.buttonType = MenuButton.MenuButtonType.Activate;
            foreach (var trigger in menuButton.GetComponents<UnityEngine.EventSystems.EventTrigger>()) {
                trigger.triggers.RemoveAll(t => t.eventID is UnityEngine.EventSystems.EventTriggerType.Submit
                    or UnityEngine.EventSystems.EventTriggerType.PointerClick);
            }
        }

        var label = buttonObject.GetComponentInChildren<Text>(true);
        if (label != null) {
            label.text = Lang.T("Multijugador", "Multiplayer");
        }

        _pauseButton = button;
        buttonObject.SetActive(false);
        _buttonShown = false;

        // Lo que se mueve para hacerle sitio: los botones (sin diseño automático) y los adornos de arriba y abajo
        OriginalLayout.Clear();
        foreach (Transform child in _controls) {
            if (child != buttonObject.transform && child is RectTransform rect) {
                OriginalLayout.Add((rect, rect.anchoredPosition));
            }
        }

        foreach (Transform child in _controls.parent) {
            if (child != _controls && child.name.Contains("Fleur") && child is RectTransform rect) {
                OriginalLayout.Add((rect, rect.anchoredPosition));
            }
        }

        _list = ui.pauseMenuScreen.GetComponentInChildren<MenuButtonList>(true);
        _originalEntries = _list != null ? EntriesField?.GetValue(_list) as Array : null;
        OriginalNavigation.Clear();
        foreach (Transform child in _controls) {
            var selectable = child.GetComponent<Selectable>();
            if (selectable != null && selectable != button) {
                OriginalNavigation.Add((selectable, selectable.navigation));
            }
        }

        Instance = CreateScreen<SessionMenu>(ui, "MultiplayerSessionScreen", Lang.T("Multijugador", "Multiplayer"));
        Instance.BuildPages();
        _builtLanguage = Lang.Current;
        Log.Info($"Multijugador añadido al menú de pausa ({options.GetType().Name}, paso {_buttonHeight:0}, " +
                 $"{(_usesLayout ? "con" : "sin")} diseño automático, lista {(_originalEntries != null ? "sí" : "no")})");
    }

    private static readonly System.Reflection.FieldInfo EntriesField = HarmonyLib.AccessTools.Field(typeof(MenuButtonList), "entries");

    private static readonly Type EntryType = typeof(MenuButtonList).GetNestedType("Entry",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

    private static readonly System.Reflection.FieldInfo EntrySelectable =
        EntryType != null ? HarmonyLib.AccessTools.Field(EntryType, "selectable") : null;

    /// <summary>Muestra u oculta el botón: con él, los botones y adornos se separan un paso para hacerle sitio.</summary>
    private static void SetButtonVisible(bool visible) {
        _buttonShown = visible;
        foreach (var (rect, position) in OriginalLayout) {
            if (rect != null) {
                rect.anchoredPosition = position;
            }
        }

        _controls.sizeDelta = _controlsSize;
        _pauseButton.gameObject.SetActive(visible);
        var half = _buttonHeight / 2f;
        if (visible) {
            if (_usesLayout) {
                _controls.sizeDelta = _controlsSize + new Vector2(0f, _buttonHeight);
            }

            foreach (var (rect, position) in OriginalLayout) {
                if (rect == null) {
                    continue;
                }

                var inList = rect.parent == _controls;
                if (inList && _usesLayout) {
                    continue;
                }

                // Lo que está a la altura de Opciones o encima sube medio paso; lo de debajo baja medio paso
                var up = inList ? position.y >= _optionsPosition.y - 0.5f : rect.name.Contains("Top");
                rect.anchoredPosition = position + new Vector2(0f, up ? half : -half);
            }

            if (!_usesLayout) {
                ((RectTransform) _pauseButton.transform).anchoredPosition = _optionsPosition - new Vector2(0f, half);
            }
        }

        UpdateNavigation(visible);
    }

    /// <summary>
    /// El botón en la navegación de la pausa: la lista de botones del juego (<c>MenuButtonList</c>) la rehace cada vez que
    /// se abre con sus entradas, así que se añade una entrada para él después de la de Opciones; sin lista, a mano.
    /// </summary>
    private static void UpdateNavigation(bool visible) {
        foreach (var (item, navigation) in OriginalNavigation) {
            if (item != null) {
                item.navigation = navigation;
            }
        }

        if (_list != null && _originalEntries != null && EntryType != null && EntrySelectable != null) {
            try {
                if (!visible) {
                    EntriesField.SetValue(_list, _originalEntries);
                } else {
                    var entries = Array.CreateInstance(EntryType, _originalEntries.Length + 1);
                    var target = 0;
                    var options = OriginalNavigation.Count > 0 ? FindPauseOptions(UIManager.instance) : null;
                    for (var i = 0; i < _originalEntries.Length; i++) {
                        var entry = _originalEntries.GetValue(i);
                        entries.SetValue(entry, target++);
                        if (options != null && ReferenceEquals(EntrySelectable.GetValue(entry), options)) {
                            var ours = Activator.CreateInstance(EntryType, true);
                            EntrySelectable.SetValue(ours, _pauseButton);
                            entries.SetValue(ours, target++);
                        }
                    }

                    if (target == entries.Length) {
                        EntriesField.SetValue(_list, entries);
                    }
                }

                // La navegación de la lista solo se rehace en los botones con navegación explícita
                var nav = _pauseButton.navigation;
                nav.mode = Navigation.Mode.Explicit;
                _pauseButton.navigation = nav;
                _list.SetupActive();
                return;
            } catch (Exception e) {
                Log.Warn($"La lista de botones de la pausa: {e.Message}");
            }
        }

        if (!visible) {
            return;
        }

        var items = _controls.Cast<Transform>().Where(t => t.gameObject.activeSelf)
            .Select(t => t.GetComponent<Selectable>()).Where(s => s != null).ToList();
        for (var i = 0; i < items.Count; i++) {
            items[i].navigation = new Navigation {
                mode = Navigation.Mode.Explicit,
                selectOnUp = items[(i + items.Count - 1) % items.Count],
                selectOnDown = items[(i + 1) % items.Count]
            };
        }
    }

    /// <summary>El juego quitó la pausa (con el botón de pausa o al morir): si el panel estaba abierto, se cierra.</summary>
    public static void OnUnpaused() {
        if (Instance == null || Instance.Screen == null || !Instance.Screen.gameObject.activeSelf) {
            return;
        }

        var group = Instance.Screen.ScreenCanvasGroup;
        if (group != null) {
            group.alpha = 0f;
        }

        Instance.Screen.gameObject.SetActive(false);
        Instance.Busy = false;
    }

    // =====================================================================================================
    // Páginas
    // =====================================================================================================

    private void BuildPages() {
        // Todas las páginas son del menú: centradas, con los tres tamaños de letra de la base, y lo que es una lista va en
        // una columna centrada con sus elementos a la izquierda (AddList)
        var main = NewPage(MainPage, menu: true);
        _header = AddText(main, string.Empty, HeadingSize, title: true);
        // El código en su línea y, debajo, sus dos botones en una fila: con el texto y los botones en la misma fila, el
        // texto tenía un ancho fijo y al mostrar el código no cabía
        _code = AddText(main, string.Empty, InfoSize);
        _codeButtons = AddMenuRow(main, "Code", spacing: RowSpacing);
        _showCode = AddButton(_codeButtons, Lang.T("Mostrar código", "Show code"), ToggleCode);
        AddButton(_codeButtons, Lang.T("Copiar código", "Copy code"), CopyCode);
        _showAddress = AddButton(_codeButtons, Lang.T("Mostrar mi IP", "Show my IP"), ToggleAddress);
        // En la misma fila y no en otra: una línea más en esta página deja sin alto (invisibles) los textos de arriba. Solo sale
        // con la sala de Steam abierta (ver Refresh); abre el panel de Steam para invitar a amigos
        _inviteSteam = AddButton(_codeButtons, Lang.T("Invitar por Steam", "Invite via Steam"), InviteSteamFriends);
        AddSection(main);
        _playersTitle = AddText(main, Lang.T("Jugadores", "Players"), HeadingSize, title: true);
        // La lista de jugadores, a la izquierda dentro de su columna: centradas, unas líneas más largas que otras no se
        // veían alineadas
        _players = AddParagraph(AddList(main, "Players"), InfoSize, natural: true);
        AddSection(main);
        var pages = AddMenuRow(main, "Pages", spacing: RowSpacing);
        _pagesRow = pages;
        // Tres botones en una fila; cada uno mide su texto (FitToText) y el aire entre ellos es RowSpacing
        AddButton(pages, Lang.T("Compañeros", "Partners"), () => ShowPage(PartnersPage));
        AddButton(pages, Lang.T("Tu Hornet", "Your Hornet"), () => ShowPage(HornetPage));
        AddButton(pages, Lang.T("Ajustes de la partida", "Game settings"), () => ShowPage(SettingsPage));
        AddButton(main, Lang.T("Reportar un problema", "Report a problem"), () => ShowReportPage(ReportPage));
        _leave = AddButton(main, Lang.T("Cerrar partida", "Close game"), OnLeaveButton);
        // Una nota corta al pie: la pausa no para el juego (solo si el anfitrión no lo cambió; ver Refresh)
        _pauseNote = AddText(main, Lang.T("La pausa no detiene el juego", "Pausing does not stop the game"), InfoSize);
        _pauseNote.fontSize = 24;
        _pauseNote.color = new Color(1f, 1f, 1f, 0.6f);
        _pauseNote.GetComponent<LayoutElement>().preferredHeight = 30f;

        var leave = NewPage(LeavePage, menu: true);
        _leaveQuestion = AddText(leave, string.Empty, HeadingSize, title: true);
        _leaveDetail = AddParagraph(leave, InfoSize);
        AddSection(leave);
        AddButton(leave, Lang.T("Cancelar", "Cancel"), () => ShowPage(MainPage));
        _leaveConfirm = AddButton(leave, Lang.T("Cerrar partida", "Close game"), Leave);

        BuildPartnersPage();
        BuildHornetPage();
        BuildSettingsPage();
        BuildReportPage(ReportPage, menu: true);
        ShowPage(MainPage, instant: true);
    }

    private void BuildPartnersPage() {
        var page = NewPage(PartnersPage, menu: true);
        // Tus rosarios y cuántos se dan, en una fila centrada (la cantidad pasa a la siguiente al pulsarla)
        // Con el aire de las filas: la flecha de selección del botón cabe sin tapar el texto
        var top = AddMenuRow(page, "Rosaries");
        _ownRosaries = AddText(top, string.Empty, InfoSize);
        _amountButton = AddButton(top, string.Empty, NextAmount);
        // Los compañeros, una lista: su estado a la izquierda y, debajo, sus botones
        var partners = AddList(page, "Partners");
        _partnersLayout = partners.GetComponent<VerticalLayoutGroup>();
        for (var i = 0; i < MaxPartnerRows; i++) {
            var row = i;
            // El aire entre bloques (arriba de cada compañero) se oculta con el compañero que no está
            AddSection(partners);
            _partnerGaps[i] = partners.transform.GetChild(partners.transform.childCount - 1).gameObject;
            // Su estado cabe en una línea casi siempre; si no, el texto parte en dos
            _partnerTexts[i] = AddParagraph(partners, InfoSize, natural: true);
            _partnerTextSize = _partnerTexts[i].fontSize;
            _partnerRows[i] = AddMenuRow(partners, $"Partner{i + 1}", spacing: PartnerSpacing);
            // Sin el nombre: va en la línea de encima, y con él los botones no cabían en la fila
            _giveButtons[i] = AddButton(_partnerRows[i], Lang.T("Dar rosarios", "Give rosaries"), () => Give(row));
            _goToButtons[i] = AddButton(_partnerRows[i], Lang.T("Ir a su lado", "Go to them"), () => GoTo(row));
            _duelButtons[i] = AddButton(_partnerRows[i], Lang.T("Duelo", "Duel"), () => Duel(row));
            _kickButtons[i] = AddButton(_partnerRows[i], Lang.T("Expulsar", "Kick"), () => Kick(row));
        }

        AddSection(page);
        AddText(page, Lang.T("Ayuda", "Help"), HeadingSize, title: true);
        var help = AddMenuRow(page, "Help", spacing: RowSpacing);
        AddButton(help, Lang.T("Desatascar", "Unstuck"), () => Resume(CoopRunner.Instance?.Travel.RequestUnstuck()));
        AddButton(help, Lang.T("Recargar la sala", "Reload room"), () => Resume(CoopRunner.Instance?.Travel.RequestReload()));
        // Solo para invitados: igualar su personaje al del host desde un banco (y deshacerlo)
        _levelRow = AddMenuRow(page, "Level", spacing: RowSpacing);
        _matchButton = AddButton(_levelRow, Lang.T("Ponerme al nivel del host", "Match the host's level"), MatchLevel);
        _undoMatchButton = AddButton(_levelRow, Lang.T("Deshacer", "Undo"), UndoMatch);
        _partnersMessage = AddParagraph(page, InfoSize);
    }

    /// <summary>Pide el nivel del host o, con el resumen a la vista, lo aplica.</summary>
    private void MatchLevel() {
        var match = CoopRunner.Instance?.MatchHost;
        if (match == null) {
            return;
        }

        if (match.WaitingConfirm) {
            match.Confirm();
        } else {
            match.Request();
        }

        Refresh();
    }

    private void UndoMatch() {
        CoopRunner.Instance?.MatchHost.Undo();
        Refresh();
    }

    /// <summary>
    /// La fila de «Ponerme al nivel del host»: solo para invitados, y sin el permiso del host y sin nada que deshacer no
    /// tiene nada que ofrecer. Lo último que pasó sale en el mensaje de la página, una vez por cambio.
    /// </summary>
    private void RefreshLevelRow(GameSession session) {
        var match = CoopRunner.Instance.MatchHost;
        var show = !session.IsHost && (HostSettings.AllowMatchHost || match.CanUndo);
        _levelRow.SetActive(show);
        if (!show) {
            return;
        }

        _matchButton.gameObject.SetActive(HostSettings.AllowMatchHost);
        SetButtonText(_matchButton, match.WaitingConfirm ? Lang.T("Confirmar", "Confirm")
            : Lang.T("Ponerme al nivel del host", "Match the host's level"));
        _undoMatchButton.gameObject.SetActive(match.CanUndo);
        if (match.StatusVersion != _lastMatchVersion) {
            _lastMatchVersion = match.StatusVersion;
            _partnersMessage.text = match.Status;
        }
    }

    /// <summary>Ajustes de este PC (no del mundo), dos listas: aspecto y sonido.</summary>
    private void BuildHornetPage() {
        var page = NewPage(HornetPage, menu: true);
        // Aspecto, ajustes de este PC que los demás ven en su marioneta: capa y skin (una lista: a la izquierda dentro de
        // su columna)
        var look = AddList(page, "Look");
        _capeButton = AddButton(look, string.Empty, () => {
            CapeColor.Next();
            Refresh();
        });
        // Volver al color de siempre sin dar la vuelta entera a la lista
        AddButton(look, Lang.T("Capa: volver al color original", "Cloak: back to the original color"), () => {
            CapeColor.Reset();
            Refresh();
        });
        // El tono se pone en todo Hornet (no solo en la capa) y los demás lo ven igual en su marioneta
        _toneButton = AddButton(look, string.Empty, () => {
            CapeColor.NextTone();
            Refresh();
        });
        _skinButton = AddButton(look, string.Empty, () => {
            Skins.NextLocalSkin();
            Refresh();
        });
        _othersSkinsButton = AddButton(look, string.Empty, () => {
            Skins.SetShowOthers(!Skins.ShowOthers);
            Refresh();
        });
        AddButton(look, Lang.T("Abrir la carpeta de skins", "Open the skins folder"), OpenSkinsFolder);
        var note = AddParagraph(look, InfoSize, natural: true);
        note.text = Lang.T("Skins con el formato de Patchwork. Cómo ponerlas: en el README.",
            "Skins in Patchwork's format. How to add them: see the README.");
        note.color = new Color(1f, 1f, 1f, 0.7f);
        // Sonido y mensajes, aparte pero en la misma columna: en dos listas centradas cada una por su cuenta, sus bordes
        // izquierdos no coincidían
        AddSection(look);
        _reviveVolumeButton = AddButton(look, string.Empty, () => {
            ReviveAudio.NextVolume();
            Refresh();
        });
        _quickChatButton = AddButton(look, string.Empty, () => {
            QuickChat.SetEnabled(!QuickChat.Enabled);
            Refresh();
        });
    }

    /// <summary>Abre la carpeta de skins (la crea si no existe).</summary>
    private static void OpenSkinsFolder() {
        try {
            var folder = Skins.SkinsFolder;
            System.IO.Directory.CreateDirectory(folder);
            Application.OpenURL(new Uri(folder + System.IO.Path.DirectorySeparatorChar).AbsoluteUri);
        } catch (Exception e) {
            Log.Warn($"No se pudo abrir la carpeta de skins: {e.Message}");
        }
    }

    private void BuildSettingsPage() {
        // Las opciones que no estén en ningún grupo (por si se añade una a HostSettings.Options) van al grupo de «Partida»
        var grouped = SettingsGroups.SelectMany(g => g.Options).ToHashSet();
        var extra = HostSettings.Options.Where(o => !grouped.Contains(o)).ToArray();
        if (extra.Length > 0) {
            Log.Warn($"Ajustes de la partida sin grupo en el menú: {string.Join(", ", extra.Select(o => o.Key))}");
        }

        var page = NewPage(SettingsPage, menu: true);
        _settingsNotes.Add(AddParagraph(page, InfoSize));
        AddSection(page);
        var groups = AddList(page, "Groups");
        foreach (var group in SettingsGroups) {
            var target = group.Page;
            AddButton(groups, Lang.T(group.Title, group.TitleEn), () => ShowPage(target));

            var groupPage = NewPage(group.Page, menu: true);
            _settingsNotes.Add(AddParagraph(groupPage, InfoSize));
            AddSection(groupPage);
            var options = group.Page == MatchGroupPage ? group.Options.Concat(extra) : group.Options;
            var list = AddList(groupPage, "Options");
            foreach (var option in options) {
                var chosen = option;
                _settingButtons[option] = AddButton(list, string.Empty, () => {
                    HostSettings.Set(chosen, (HostSettings.Get(chosen) + 1) % chosen.Choices);
                    Refresh();
                });
            }
        }
    }

    // =====================================================================================================
    // Navegación
    // =====================================================================================================

    private void OpenFromPause() {
        if (Busy || CoopRunner.Instance?.Session == null && !Coop.IsWorldHost) {
            return;
        }

        _codeVisible = false;
        _addressVisible = false;
        _reopenError = null;
        _kickArmed = -1;
        _partnersMessage.text = string.Empty;
        Refresh();
        ShowPage(MainPage, instant: true);
        UIManager.instance.StartCoroutine(OpenRoutine());
    }

    private IEnumerator OpenRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(ui.pauseMenuScreen));
        // Si en el camino se quitó la pausa, no se abre
        if (GameManager.instance == null || !GameManager.instance.isPaused) {
            Busy = false;
            yield break;
        }

        yield return ui.StartCoroutine(ui.ShowMenu(Screen));
        Busy = false;
        SelectFirst();
    }

    protected override void OnBack() {
        if (Busy) {
            return;
        }

        if (IsGroupPage(CurrentPage)) {
            ShowPage(SettingsPage);
            return;
        }

        if (CurrentPage != MainPage) {
            ShowPage(MainPage);
            return;
        }

        UIManager.instance.StartCoroutine(BackToPauseRoutine());
    }

    private IEnumerator BackToPauseRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(Screen));
        Busy = false;
        // Con la pausa ya quitada (botón de pausa a la vez que Volver), no se vuelve a abrir
        if (GameManager.instance != null && GameManager.instance.isPaused) {
            ui.UIGoToPauseMenu();
        }
    }

    /// <summary>Si la acción se aceptó, vuelve al juego (se hace al quitar la pausa); si no, dice por qué.</summary>
    private void Resume(string error) {
        if (error != null) {
            _partnersMessage.text = error;
            return;
        }

        UIManager.instance.StartCoroutine(ResumeRoutine());
    }

    private IEnumerator ResumeRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(Screen));
        ui.UIGoToPauseMenu();
        Busy = false;
        // Quitar la pausa como con el botón de pausa. Mientras el menú de pausa termina de aparecer, el juego ignora quitarla
        // (ignoreUnpause): se espera a que acabe
        yield return new WaitForSecondsRealtime(0.3f);
        var until = Time.unscaledTime + 3f;
        while (Time.unscaledTime < until && IgnoreUnpauseField?.GetValue(ui) is true) {
            yield return null;
        }

        if (GameManager.instance != null && GameManager.instance.isPaused) {
            ui.TogglePauseGame();
        }
    }

    private static readonly System.Reflection.FieldInfo IgnoreUnpauseField = typeof(UIManager).GetField("ignoreUnpause",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    protected override void OnPageShowing(int page) {
        _showingPage = true;
        try {
            Refresh();
        } finally {
            _showingPage = false;
        }
    }

    /// <summary>Si el refresco viene de cambiar de página (ver <see cref="RefreshClosed"/>).</summary>
    private bool _showingPage;

    // =====================================================================================================
    // Contenido
    // =====================================================================================================

    private void Update() {
        if (Time.unscaledTime >= _nextRefresh) {
            _nextRefresh = Time.unscaledTime + 0.5f;
            Refresh();
        }
    }

    private void Refresh() {
        var runner = CoopRunner.Instance;
        var session = runner?.Session;
        if (session == null) {
            RefreshClosed();
            return;
        }

        _playersTitle.gameObject.SetActive(true);
        _pagesRow.SetActive(true);
        // Solo en el invitado: en el anfitrión, con el código y su fila, una línea más no cabe y Unity deja sin alto los textos
        // de arriba (y él es quien elige ese ajuste en «Ajustes de la partida»; el aviso de la primera pausa le llega igual)
        _pauseNote.gameObject.SetActive(PauseKeepsRunning.Active && !session.IsHost);
        var world = CoopSaves.ActiveWorld;
        _header.text = session.IsHost
            ? world != null ? Lang.F("Mundo «{0}»", "World \"{0}\"", world.Name) : Lang.T("Partida abierta", "Game open")
            : session.IsActive ? Lang.T("Conectada a la partida del host", "Connected to the host's game")
            : Lang.T("Conectando...", "Connecting...");
        _code.gameObject.SetActive(session.IsHost);
        _codeButtons.SetActive(session.IsHost);
        if (session.IsHost) {
            SetButtonText(_showAddress, _addressVisible ? Lang.T("Ocultar mi IP", "Hide my IP") : Lang.T("Mostrar mi IP", "Show my IP"));
            _code.text = _codeVisible
                ? Lang.F("Código de la partida: {0}", "Game code: {0}", session.RoomCode)
                : Lang.T("Código de la partida: ****-****", "Game code: ****-****");
            // La IP de este PC en la red local (para quien entra por dirección), oculta hasta pulsarla como el código. Va en
            // la misma línea: una línea más no cabía en la página y Unity dejaba sin alto (invisibles) los textos de arriba
            if (_addressVisible && session.Port == 0) {
                // Sin puerto abierto la partida solo está por Steam: no hay dirección que dar
                _code.text += Lang.T("   ·   solo por Steam", "   ·   Steam only");
            } else if (_addressVisible) {
                _code.text += Lang.F("   ·   tu IP: {0}, puerto {1}", "   ·   your IP: {0}, port {1}", CoopRunner.LocalAddresses(),
                    session.Port);
            }
            SetButtonText(_showCode, _codeVisible ? Lang.T("Ocultar código", "Hide code") : Lang.T("Mostrar código", "Show code"));
            var lobbyOpen = SteamLink.Current is { Lobby: not 0 };
            if (_inviteSteam.gameObject.activeSelf != lobbyOpen) {
                _inviteSteam.gameObject.SetActive(lobbyOpen);
            }
        }

        var text = new StringBuilder();
        foreach (var player in session.Players.OrderBy(p => p.Id)) {
            text.Append(player.Name);
            if (player.IsLocal) {
                text.Append(Lang.T(" (tú)", " (you)"));
            }

            text.Append(player.Id == GameSession.HostPlayerId ? "  ·  host" : $"  ·  {player.Ping} ms");
            text.Append('\n');
        }

        _players.text = text.ToString().TrimEnd('\n');

        var leaveText = session.IsHost ? Lang.T("Cerrar partida", "Close game") : Lang.T("Salir de la partida", "Leave game");
        SetButtonText(_leave, leaveText);
        SetButtonText(_leaveConfirm, leaveText);
        _leaveQuestion.text = session.IsHost ? Lang.T("¿Cerrar la partida?", "Close the game?") : Lang.T("¿Salir de la partida?", "Leave the game?");
        _leaveDetail.text = session.IsHost
            ? Lang.T("Los demás jugadores se desconectan y su progreso se guarda en tu mundo. Tú sigues jugando.",
                "The other players are disconnected and their progress is saved in your world. You keep playing.")
            : Lang.T("Tu personaje se guarda en el mundo del host y vuelves al menú principal.",
                "Your character is saved in the host's world and you go back to the main menu.");
        RefreshPartners(session);
        RefreshHornet();
        RefreshSettings(session.IsHost);
    }

    /// <summary>En el mundo propio con la partida cerrada: se dice así y el botón de abajo la vuelve a abrir.</summary>
    private void RefreshClosed() {
        if (!Coop.IsWorldHost) {
            return;
        }

        // Las páginas de compañeros, ajustes y salir solo tienen sentido con partida. Solo desde el refresco de cada medio
        // segundo: al cambiar de página, ShowPage refresca antes de cambiar CurrentPage y se volvería a llamar sin fin
        if (!_showingPage && (CurrentPage is PartnersPage or HornetPage or SettingsPage or LeavePage || IsGroupPage(CurrentPage))) {
            ShowPage(MainPage);
            return;
        }

        _header.text = Lang.F("Mundo «{0}»", "World \"{0}\"", CoopSaves.ActiveWorld.Name);
        _code.gameObject.SetActive(false);
        _codeButtons.SetActive(false);
        _playersTitle.gameObject.SetActive(false);
        _pagesRow.SetActive(false);
        if (_reopenError == null) {
            _players.text = Lang.T("La partida está cerrada: nadie más puede unirse a este mundo.",
                "The game is closed: nobody else can join this world.");
        } else {
            _players.text = _reopenError;
        }

        SetButtonText(_leave, Lang.T("Abrir la partida", "Open the game"));
    }

    /// <summary>Por qué no se pudo volver a abrir la partida (hasta cerrar el panel).</summary>
    private string _reopenError;

    /// <summary>Abre el panel de Steam para invitar a amigos a la sala de la partida.</summary>
    private static void InviteSteamFriends() {
        try {
            SteamLink.Current?.OpenInviteDialog();
        } catch (Exception e) {
            Log.Warn($"No se pudo abrir el panel de invitaciones de Steam: {e.GetType().Name}");
        }
    }

    private void OnLeaveButton() {
        if (CoopRunner.Instance?.Session != null) {
            ShowPage(LeavePage);
            return;
        }

        if (Coop.ReopenWorld() == null) {
            _reopenError = Lang.F("No se pudo abrir la partida: {0}", "Couldn't open the game: {0}",
                CoopRunner.Instance?.Status ?? "?");
        } else {
            _reopenError = null;
            Notice.Show(Lang.T("Partida abierta: ya pueden unirse", "Game open: players can join"), 3f);
        }

        Refresh();
    }

    private void RefreshPartners(GameSession session) {
        var runner = CoopRunner.Instance;
        var pd = PlayerData.instance;
        _ownRosaries.text = pd != null ? Lang.F("Tus rosarios: {0}", "Your rosaries: {0}", pd.geo) : string.Empty;
        var amount = RosaryAmounts[_amountIndex];
        SetButtonText(_amountButton, amount == 0 ? Lang.T("Cantidad: todos", "Amount: all")
            : Lang.F("Cantidad: {0}", "Amount: {0}", amount));
        // Cada resultado nuevo se muestra, aunque su texto sea igual al anterior (dos regalos iguales seguidos)
        if (runner.Gifts.MessageCount != _lastGiftCount) {
            _lastGiftCount = runner.Gifts.MessageCount;
            _partnersMessage.text = runner.Gifts.LastMessage;
        }

        if (_kickArmed >= 0 && Time.unscaledTime > _kickArmedUntil) {
            _kickArmed = -1;
        }

        var row = 0;
        foreach (var player in session.Players.OrderBy(p => p.Id)) {
            if (player.IsLocal || row >= MaxPartnerRows) {
                continue;
            }

            var entry = runner.Vitals.Get(player.Id);
            var line = new StringBuilder(player.Name);
            if (entry == null) {
                line.Append(Lang.T("  ·  esperando datos", "  ·  waiting for data"));
            } else if (entry.Dead) {
                line.Append(Lang.T("  ·  muerta", "  ·  dead"));
            } else {
                line.Append(Lang.F("  ·  {0}/{1} de vida", "  ·  {0}/{1} health", entry.Health, entry.MaxHealth));
                if (entry.Blue > 0) {
                    line.Append(Lang.F(" (+{0})", " (+{0})", entry.Blue));
                }

                line.Append(Lang.F("  ·  {0}/{1} de seda", "  ·  {0}/{1} silk", entry.Silk, entry.SilkMax));
                line.Append(Lang.F("  ·  {0} rosarios", "  ·  {0} rosaries", entry.Rosaries));
                line.Append("  ·  ");
                line.Append(entry.Busy ? Lang.T("cambiando de sala o en una escena", "changing rooms or in a cutscene")
                    : Zones.Name(entry.Zone));
                if (entry.Paused) {
                    line.Append(Lang.T("  ·  en pausa", "  ·  paused"));
                } else if (entry.AtBench) {
                    line.Append(Lang.T("  ·  en un banco", "  ·  at a bench"));
                }
            }

            _partnerIds[row] = player.Id;
            _partnerTexts[row].text = line.ToString();
            _partnerTexts[row].gameObject.SetActive(true);
            _partnerRows[row].SetActive(true);
            _partnerGaps[row].SetActive(true);
            SetButtonText(_giveButtons[row], Lang.T("Dar rosarios", "Give rosaries"));
            SetEnabled(_giveButtons[row], HostSettings.RosaryGifts);
            // Si acaba de viajar desde esta sala, el botón lleva al mismo destino; si está viendo un final, a verlo con él
            // (siempre aceptándolo aquí)
            var invited = runner.Invites.HasInvite(player.Id);
            var ending = runner.Endings.HasInvite(player.Id);
            SetButtonText(_goToButtons[row], ending ? Lang.T("Ver el final", "Watch the ending")
                : invited ? Lang.T("Viajar también", "Travel too") : Lang.T("Ir a su lado", "Go to them"));
            SetEnabled(_goToButtons[row], ending || invited || HostSettings.PartnerTravel);
            SetButtonText(_duelButtons[row], runner.Duel.ButtonText(player.Id));
            _kickButtons[row].gameObject.SetActive(session.IsHost);
            SetButtonText(_kickButtons[row], _kickArmed == row && _kickArmedId == player.Id
                ? Lang.T("¿Seguro?", "Sure?") : Lang.T("Expulsar", "Kick"));
            row++;
        }

        // Con la lista apretada solo queda el hueco de arriba del primero
        CompactPartners(row > 2);
        for (var i = 1; i < row; i++) {
            _partnerGaps[i].SetActive(!_partnersCompact);
        }

        for (var i = row; i < MaxPartnerRows; i++) {
            _partnerTexts[i].gameObject.SetActive(i == 0);
            _partnerTexts[i].text = i == 0 ? Lang.T("No hay compañeros conectados", "No partners connected") : string.Empty;
            _partnerRows[i].SetActive(false);
            _partnerGaps[i].SetActive(i == 0);
        }

        RefreshLevelRow(session);
        // El mensaje de abajo solo ocupa sitio si dice algo
        _partnersMessage.gameObject.SetActive(!string.IsNullOrEmpty(_partnersMessage.text));
    }

    /// <summary>
    /// Con cuatro jugadores (tres compañeros) la página sale unos 240 px más alta que con dos (cuentas sobre las medidas de
    /// GameStyledMenu, sin comprobarlo en pantalla): cada compañero suma su hueco de bloque, su estado y su fila de botones,
    /// y Unity deja sin alto (invisibles) los textos cuando no caben. Con más de dos se quitan los huecos entre compañeros,
    /// se aprieta el aire entre filas y el estado va con letra algo más pequeña, y la página queda más o menos como con
    /// dos; con uno o dos, como siempre.
    /// </summary>
    private void CompactPartners(bool compact) {
        if (compact == _partnersCompact || _partnersLayout == null) {
            return;
        }

        _partnersCompact = compact;
        _partnersLayout.spacing = compact ? CompactPartnerGap : RowGap;
        foreach (var text in _partnerTexts) {
            if (text != null && _partnerTextSize > 0) {
                text.fontSize = compact ? Mathf.RoundToInt(_partnerTextSize * CompactPartnerTextScale) : _partnerTextSize;
            }
        }
    }

    /// <summary>Los textos de la página «Tu Hornet» (ajustes de este PC).</summary>
    private void RefreshHornet() {
        SetButtonText(_capeButton, Lang.F("Color de la capa: {0}", "Cloak color: {0}", CapeColor.Name(CapeColor.Current)));
        SetButtonText(_toneButton, Lang.F("Tono de Hornet: {0}", "Hornet tone: {0}", CapeColor.ToneName(CapeColor.CurrentTone)));
        SetButtonText(_skinButton, Skins.LoadFailed && Skins.LocalSkinName.Length > 0
            ? Lang.F("Skin: {0} (no se pudo leer)", "Skin: {0} (couldn't be read)", Skins.LocalSkinLabel)
            : Lang.F("Skin: {0}", "Skin: {0}", Skins.LocalSkinLabel));
        SetButtonText(_othersSkinsButton, Skins.ShowOthers ? Lang.T("Skins de los demás: Sí", "Others' skins: Yes")
            : Lang.T("Skins de los demás: No", "Others' skins: No"));
        SetButtonText(_reviveVolumeButton, Lang.F("Volumen de revivir: {0} %", "Revive volume: {0} %", Settings.Current.ReviveVolume));
        SetButtonText(_quickChatButton, QuickChat.Enabled ? Lang.T("Mensajes rápidos: Sí", "Quick messages: Yes")
            : Lang.T("Mensajes rápidos: No", "Quick messages: No"));
    }

    private void RefreshSettings(bool editable) {
        foreach (var pair in _settingButtons) {
            SetButtonText(pair.Value, $"{pair.Key.Label}: {pair.Key.ValueLabel(HostSettings.Get(pair.Key))}");
            SetEnabled(pair.Value, editable);
        }

        var note = editable
            ? Lang.T("Se aplican a todos al momento y se guardan en este mundo.", "They apply to everyone right away and are saved in this world.")
            : Lang.T("Los decide el host: aquí solo se ven.", "The host decides them: here you can only see them.");
        foreach (var label in _settingsNotes) {
            label.text = note;
        }
    }

    private static void SetEnabled(MenuButton button, bool enabled) {
        if (button.interactable != enabled) {
            button.interactable = enabled;
        }

        var label = button.GetComponentInChildren<Text>(true);
        if (label != null) {
            var color = label.color;
            color.a = enabled ? 1f : 0.4f;
            label.color = color;
        }
    }

    // =====================================================================================================
    // Acciones
    // =====================================================================================================

    private void NextAmount() {
        _amountIndex = (_amountIndex + 1) % RosaryAmounts.Length;
        Refresh();
    }

    private void Give(int row) {
        var runner = CoopRunner.Instance;
        var pd = PlayerData.instance;
        var amount = RosaryAmounts[_amountIndex];
        if (amount == 0 && pd != null) {
            amount = pd.geo;
        }

        var error = runner?.Gifts.Give(_partnerIds[row], amount);
        _partnersMessage.text = error ?? Lang.T("Enviando...", "Sending...");
    }

    private void GoTo(int row) {
        var runner = CoopRunner.Instance;
        var id = _partnerIds[row];
        Resume(runner == null ? null
            : runner.Endings.HasInvite(id) ? runner.Endings.Accept(id)
            : runner.Invites.HasInvite(id) ? runner.Invites.Accept(id)
            : runner.Travel.Request(id));
    }

    /// <summary>Duelo con ese compañero: retarlo, aceptar su reto o terminarlo (y se vuelve al juego).</summary>
    private void Duel(int row) => Resume(CoopRunner.Instance?.Duel.Press(_partnerIds[row]));

    /// <summary>El anfitrión expulsa a ese compañero: la primera pulsación pide confirmar y la segunda lo expulsa.</summary>
    private void Kick(int row) {
        var session = CoopRunner.Instance?.Session;
        if (session == null || !session.IsHost) {
            return;
        }

        var id = _partnerIds[row];
        var name = session.TryGetPlayer(id, out var player) ? player.Name : "?";
        if (_kickArmed != row || _kickArmedId != id || Time.unscaledTime > _kickArmedUntil) {
            _kickArmed = row;
            _kickArmedId = id;
            _kickArmedUntil = Time.unscaledTime + KickConfirmSeconds;
            _partnersMessage.text = Lang.F("Pulsa «¿Seguro?» para expulsar a {0}", "Press \"Sure?\" to kick {0}", name);
            Refresh();
            return;
        }

        _kickArmed = -1;
        _partnersMessage.text = session.Kick(id)
            ? Lang.F("Expulsaste a {0}: no podrá volver a esta partida", "You kicked {0}: they can't rejoin this game", name)
            : Lang.F("No se pudo expulsar a {0}", "Couldn't kick {0}", name);
        Refresh();
    }

    private void CopyCode() {
        var session = CoopRunner.Instance?.Session;
        if (session != null && session.IsHost) {
            GUIUtility.systemCopyBuffer = session.RoomCode;
            Notice.Show(Lang.T("Código copiado", "Code copied"), 2f);
        }
    }

    private void ToggleCode() {
        _codeVisible = !_codeVisible;
        Refresh();
    }

    private void ToggleAddress() {
        _addressVisible = !_addressVisible;
        Refresh();
    }

    private void Leave() {
        var runner = CoopRunner.Instance;
        if (runner?.Session == null) {
            return;
        }

        if (!runner.Session.IsHost) {
            // Mundo del host: se sale al menú como con «Salir al menú» (el personaje se envía al host al guardar)
            UIManager.instance.StartCoroutine(LeaveToMenuRoutine());
            return;
        }

        runner.CloseGame();
        UIManager.instance.StartCoroutine(BackToPauseRoutine());
    }

    private IEnumerator LeaveToMenuRoutine() {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.HideMenu(Screen));
        Busy = false;
        if (Coop.InWorld) {
            ui.UIReturnToMainMenu();
        } else {
            Coop.Leave();
            ui.UIGoToPauseMenu();
        }
    }

    // =====================================================================================================
    // Diagnóstico
    // =====================================================================================================

    /// <summary>Abre el panel como el botón de la pausa (con la pausa ya abierta).</summary>
    internal bool TestOpen() {
        if (GameManager.instance == null || !GameManager.instance.isPaused || !_buttonShown) {
            return false;
        }

        OpenFromPause();
        return true;
    }

    internal void TestBack() => OnBack();

    /// <summary>
    /// Muestra una página: partida, compañeros, tuhornet, ajustes, salir, reportar, o una subpágina de ajustes
    /// (ajustes-vida, ajustes-revivir, ajustes-pantalla, ajustes-mapa, ajustes-viajes, ajustes-partida; también sin el prefijo).
    /// </summary>
    internal bool TestPage(string name) {
        var page = name switch {
            "partida" => MainPage,
            "compañeros" or "companeros" => PartnersPage,
            "tuhornet" or "hornet" => HornetPage,
            "ajustes" => SettingsPage,
            "salir" => LeavePage,
            "reportar" => ReportPage,
            _ => SettingsGroups.FirstOrDefault(g => name == "ajustes-" + g.Name || name == g.Name)?.Page ?? -1
        };
        if (page < 0) {
            return false;
        }

        if (page == ReportPage) {
            ShowReportPage(page);
        } else {
            ShowPage(page, instant: true);
        }

        return true;
    }

    internal string TestState() =>
        $"botón={_buttonShown} arriba={_pauseButton?.navigation.selectOnUp?.name} abajo={_pauseButton?.navigation.selectOnDown?.name} abierto={Screen != null && Screen.gameObject.activeInHierarchy} página={CurrentPage} ocupado={Busy} " +
        $"textos=[{TestDescribe()}]";
}
