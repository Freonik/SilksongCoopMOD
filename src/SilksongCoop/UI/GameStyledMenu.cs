using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Base de las pantallas del mod con el aspecto de los menús del juego: copia de la pantalla "Extras" (título, adorno,
/// "Volver" y sus transiciones) con el contenido vaciado y dividido en páginas, y piezas para rellenarlas (botones
/// copiados de los del juego, textos y campos de texto con su letra).
/// <para>Las rutinas corren en el UIManager: la pantalla se desactiva al ocultarse y cortaría las suyas.</para>
/// </summary>
internal abstract class GameStyledMenu : MonoBehaviour {
    protected MenuScreen Screen;

    /// <summary>Los menús del mod creados (el de Multijugador del título y el de la pausa).</summary>
    private static readonly List<GameStyledMenu> Menus = new();

    /// <summary>
    /// Si se ve un menú del mod: su columna de botones va en el centro y «Volver» abajo, donde los avisos largos de abajo a la
    /// derecha llegaban al ocupar dos líneas (<see cref="Notice"/> les deja libre el centro).
    /// </summary>
    public static bool AnyOpen {
        get {
            for (var i = Menus.Count - 1; i >= 0; i--) {
                var menu = Menus[i];
                if (menu == null) {
                    Menus.RemoveAt(i);
                } else if (menu.Screen != null && menu.Screen.gameObject.activeInHierarchy) {
                    return true;
                }
            }

            return false;
        }
    }
    protected Font TitleFont;
    protected Font BodyFont;
    private GameObject _buttonTemplate;
    private RectTransform _content;
    private CanvasGroup _contentGroup;
    private readonly Dictionary<int, GameObject> _pages = new();
    private readonly Dictionary<int, Selectable> _firstSelectable = new();

    /// <summary>Títulos de sección (letra de títulos).</summary>
    protected const int HeadingSize = 44;

    /// <summary>Todos los botones de las páginas del menú (letra de títulos).</summary>
    protected const int ButtonSize = 40;

    /// <summary>
    /// Textos informativos (estado de los compañeros, código, jugadores, notas). Van con la letra de títulos, un poco más
    /// pequeña que la de los botones: con la letra de texto (Perpetua) salían a la mitad de alto que los botones.
    /// </summary>
    protected const int InfoSize = 35;

    /// <summary>Hueco entre filas de una página del menú.</summary>
    protected const float RowGap = 32f;

    /// <summary>Hueco entre bloques de una página del menú.</summary>
    protected const float SectionGap = 84f;

    private const float LeftButtonHeight = 76f;

    /// <summary>
    /// Aire entre los textos de dos botones de una misma fila: el cursor del juego (la flor de cada lado) asoma unos 90 px
    /// y no debe tapar el texto del vecino.
    /// </summary>
    protected const float LeftRowSpacing = 150f;
    private const float ParagraphWidth = 1800f;

    /// <summary>Cuánto más abajo llega el contenido que en la pantalla de extras del juego (ver Prepare).</summary>
    private const float ContentExtraBottom = 50f;

    protected int CurrentPage { get; private set; }
    protected bool Busy { get; set; }

    /// <summary>El botón "Volver" de abajo, el mismo en todas las páginas.</summary>
    protected MenuButton BackButton { get; private set; }

    /// <summary>Crea la pantalla (copia de Extras) con su componente de menú.</summary>
    protected static T CreateScreen<T>(UIManager ui, string name, string title) where T : GameStyledMenu {
        var extras = ui.extrasMenuScreen;
        var screenObject = Instantiate(extras.gameObject, extras.transform.parent);
        screenObject.name = name;
        screenObject.SetActive(false);
        // La lista de botones del juego apunta a los botones de Extras, que se vacían: sin ella no hay nada que mantener
        var list = screenObject.GetComponent<MenuButtonList>();
        if (list != null) {
            DestroyImmediate(list);
        }

        var menu = screenObject.AddComponent<T>();
        menu.Screen = screenObject.GetComponent<MenuScreen>();
        Menus.Add(menu);
        menu.TitleFont = ui.mainMenuButtons.startButton.GetComponentInChildren<Text>(true).font;
        menu.BodyFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Perpetua")) ??
                        menu.TitleFont;
        menu.Prepare(title);
        return menu;
    }

    private void Prepare(string title) {
        RemoveLocalization(gameObject);
        foreach (var name in new[] { "CheatCodeListener", "ImportSavePrompt" }) {
            var extra = transform.Find(name);
            if (extra != null) {
                Destroy(extra.gameObject);
            }
        }

        transform.Find("Title").GetComponent<Text>().text = title;
        _content = (RectTransform) transform.Find("Content");
        _contentGroup = _content.GetComponent<CanvasGroup>();
        var template = _content.GetComponentsInChildren<MenuButton>(true).First(b => b.name == "CreditsButton");
        _buttonTemplate = Instantiate(template.gameObject, transform);
        _buttonTemplate.SetActive(false);
        foreach (Transform child in _content) {
            Destroy(child.gameObject);
        }

        ConfigureVertical(_content.GetComponent<VerticalLayoutGroup>());
        // El contenido baja hasta cerca de "Volver": las páginas del mod tienen más filas que la de extras del juego
        _content.offsetMin = new Vector2(_content.offsetMin.x, _content.offsetMin.y - ContentExtraBottom);

        BackButton = transform.Find("Controls").GetComponentInChildren<MenuButton>(true);
        Screen.backButton = BackButton;
        MakeCustom(BackButton, Lang.T("Volver", "Back"), OnBack);
        CancelGoesBack(BackButton);
    }

    /// <summary>"Volver" o Escape.</summary>
    protected abstract void OnBack();

    // =====================================================================================================
    // Páginas
    // =====================================================================================================

    /// <summary>
    /// Crea una página. Con <paramref name="menu"/>, es una página del menú: centrada, con los tres tamaños de letra y aire
    /// entre filas (las listas, con <see cref="AddList"/>); si no, centrada y sin separación, como en el menú del título.
    /// </summary>
    protected GameObject NewPage(int page, bool menu = false) {
        var pageObject = new GameObject($"Page{page}", typeof(RectTransform), typeof(VerticalLayoutGroup));
        pageObject.transform.SetParent(_content, false);
        ConfigureVertical(pageObject.GetComponent<VerticalLayoutGroup>(), menu);
        if (menu) {
            pageObject.AddComponent<MenuPage>();
        }

        _pages[page] = pageObject;
        return pageObject;
    }

    /// <summary>Marca de una página del menú (ver <see cref="IsMenu"/>).</summary>
    private sealed class MenuPage : MonoBehaviour {
    }

    /// <summary>
    /// Una lista dentro de una página del menú: una columna que mide lo que su elemento más ancho, centrada en la página,
    /// con sus elementos (botones, textos y filas) alineados a la izquierda. Centradas, unas frases más largas que otras
    /// no quedaban alineadas.
    /// </summary>
    protected static GameObject AddList(GameObject parent, string name = "List") {
        var list = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup));
        list.transform.SetParent(parent.transform, false);
        var layout = list.GetComponent<VerticalLayoutGroup>();
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = false;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.spacing = RowGap;
        return list;
    }

    protected void ShowPage(int page, bool instant = false) {
        OnPageShowing(page);
        if (instant || !gameObject.activeInHierarchy) {
            SwitchTo(page);
            return;
        }

        UIManager.instance.StartCoroutine(SwitchRoutine(page));
    }

    /// <summary>Antes de mostrar una página (para refrescar su contenido).</summary>
    protected virtual void OnPageShowing(int page) {
    }

    private IEnumerator SwitchRoutine(int page) {
        Busy = true;
        var ui = UIManager.instance;
        yield return ui.StartCoroutine(ui.FadeOutCanvasGroup(_contentGroup));
        SwitchTo(page);
        yield return ui.StartCoroutine(ui.FadeInCanvasGroup(_contentGroup));
        Busy = false;
        // SwitchTo corrió con el contenido fundido (sin nada que se pueda usar): la navigación de la página nueva y el
        // resaltado por defecto se calculaban sin sus piezas y quedaban los de antes hasta la siguiente comprobación
        Screen.defaultHighlight = FirstSelectable(page);
        UpdateNavigation();
        SelectFirst();
    }

    private float _nextNavigationCheck;

    /// <summary>Lo último seleccionado dentro de esta pantalla (para devolverlo si la selección se pierde).</summary>
    private GameObject _lastSelected;

    private void LateUpdate() {
        if (Screen == null || !Screen.gameObject.activeInHierarchy) {
            return;
        }

        StopEditingOnControllerCancel();
        KeepSelection();
        if (Time.unscaledTime < _nextNavigationCheck) {
            return;
        }

        _nextNavigationCheck = Time.unscaledTime + 0.5f;
        UpdateNavigation();
    }

    /// <summary>
    /// Con un campo escribiendo, el campo se queda con la navegación y con Cancelar (no llegan a <see cref="CancelToBack"/>)
    /// y con el mando no hay teclado en pantalla: sin esto quien juega con mando se quedaba atrapado en el campo. El botón
    /// de cancelar del mando (B / círculo) deja de escribir; Escape ya lo atiende el propio campo.
    /// </summary>
    private void StopEditingOnControllerCancel() {
        var eventSystem = EventSystem.current;
        var selected = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
        if (selected == null || !selected.transform.IsChildOf(Screen.transform)) {
            return;
        }

        var input = selected.GetComponent<InputField>();
        if (input == null || !input.isFocused) {
            return;
        }

        var device = InControl.InputManager.ActiveDevice;
        if (device != null && device.Action2.WasPressed) {
            input.DeactivateInputField();
        }
    }

    /// <summary>
    /// Que siempre haya algo seleccionado, como en los menús del juego: si lo seleccionado se oculta o deja de poderse usar
    /// («Mostrar código» para el invitado, «Salir de la partida», «Estoy listo»...), el mando se quedaba sin nada que mover.
    /// Se vuelve a lo último seleccionado si sigue usable (un clic del ratón en un hueco deja la selección vacía y así no salta
    /// a otro botón) y si no, a la primera pieza de la página o a «Volver». No se toca mientras cambia de página o se abre o
    /// cierra (esas rutinas eligen al terminar), ni si la selección es de otra pantalla.
    /// </summary>
    private void KeepSelection() {
        var eventSystem = EventSystem.current;
        if (Busy || eventSystem == null) {
            return;
        }

        var current = eventSystem.currentSelectedGameObject;
        if (current != null && !current.transform.IsChildOf(Screen.transform)) {
            return;
        }

        if (Usable(current)) {
            _lastSelected = current;
            return;
        }

        var target = Usable(_lastSelected) ? _lastSelected : null;
        if (target == null) {
            var first = FirstSelectable(CurrentPage);
            target = first != null && Usable(first.gameObject) ? first.gameObject : null;
        }

        // Sin nada usable (la pantalla misma fundiéndose) se espera: elegir algo que no se puede usar no sirve de nada
        if (target == null || target == current) {
            return;
        }

        eventSystem.SetSelectedGameObject(target);
        _lastSelected = target;
        // Lo que se ocultó cambió las filas: la navegación se rehace ya en vez de esperar a la siguiente comprobación
        UpdateNavigation();
    }

    private static bool Usable(GameObject item) {
        if (item == null || !item.activeInHierarchy) {
            return false;
        }

        var selectable = item.GetComponent<Selectable>();
        return selectable != null && selectable.IsInteractable();
    }

    /// <summary>
    /// Navegación con el mando y las flechas entre las piezas de la página, hecha con su posición: filas de arriba abajo,
    /// izquierda y derecha dentro de la fila, y arriba y abajo a la pieza de la fila vecina más cercana en horizontal; de
    /// la última, a "Volver". Los botones del juego se crean con navegación explícita sin destinos, y la automática de
    /// Unity se saltaría los campos de texto, así que se rehace cada medio segundo (las páginas cambian).
    /// </summary>
    private void UpdateNavigation() {
        if (!_pages.TryGetValue(CurrentPage, out var pageObject) || pageObject == null || !pageObject.activeInHierarchy) {
            return;
        }

        var items = pageObject.GetComponentsInChildren<Selectable>(false)
            .Where(item => item.IsInteractable() && item.transform is RectTransform)
            .Select(item => (Item: item, Center: CenterOf(item), Height: HeightOf(item)))
            .OrderByDescending(entry => entry.Center.y)
            .ToList();
        var rows = new List<List<(Selectable Item, Vector3 Center, float Height)>>();
        foreach (var entry in items) {
            var row = rows.Count > 0 ? rows[rows.Count - 1] : null;
            if (row != null && Mathf.Abs(row[0].Center.y - entry.Center.y) < Mathf.Max(row[0].Height, entry.Height) * 0.5f) {
                row.Add(entry);
            } else {
                rows.Add(new List<(Selectable, Vector3, float)> { entry });
            }
        }

        foreach (var row in rows) {
            row.Sort((a, b) => a.Center.x.CompareTo(b.Center.x));
        }

        var back = BackButton != null && BackButton.gameObject.activeInHierarchy && BackButton.IsInteractable() ? BackButton : null;
        for (var r = 0; r < rows.Count; r++) {
            var row = rows[r];
            for (var i = 0; i < row.Count; i++) {
                var x = row[i].Center.x;
                row[i].Item.navigation = new Navigation {
                    mode = Navigation.Mode.Explicit,
                    selectOnLeft = i > 0 ? row[i - 1].Item : null,
                    selectOnRight = i < row.Count - 1 ? row[i + 1].Item : null,
                    selectOnUp = r > 0 ? Nearest(rows[r - 1], x) : null,
                    selectOnDown = r < rows.Count - 1 ? Nearest(rows[r + 1], x) : back
                };
            }
        }

        if (back != null) {
            back.navigation = new Navigation {
                mode = Navigation.Mode.Explicit,
                selectOnUp = rows.Count > 0 ? Nearest(rows[rows.Count - 1], CenterOf(back).x) : null
            };
        }
    }

    private static Selectable Nearest(List<(Selectable Item, Vector3 Center, float Height)> row, float x) {
        var best = row[0];
        foreach (var entry in row) {
            if (Mathf.Abs(entry.Center.x - x) < Mathf.Abs(best.Center.x - x)) {
                best = entry;
            }
        }

        return best.Item;
    }

    private static Vector3 CenterOf(Selectable item) {
        var rect = (RectTransform) item.transform;
        return rect.TransformPoint(rect.rect.center);
    }

    private static float HeightOf(Selectable item) {
        var rect = (RectTransform) item.transform;
        return Mathf.Abs(rect.rect.height * rect.lossyScale.y);
    }

    private void SwitchTo(int page) {
        CurrentPage = page;
        foreach (var pair in _pages) {
            pair.Value.SetActive(pair.Key == page);
        }

        Screen.defaultHighlight = FirstSelectable(page);
        if (Screen.gameObject.activeInHierarchy) {
            UpdateNavigation();
        }

        SelectFirst();
    }

    /// <summary>El que se resalta al mostrar la página: uno que se pueda usar, y mejor que no sea un campo de texto.</summary>
    private Selectable FirstSelectable(int page) {
        if (_firstSelectable.TryGetValue(page, out var first) && first != null && first.gameObject.activeInHierarchy &&
            first.IsInteractable()) {
            return first;
        }

        if (!_pages.TryGetValue(page, out var pageObject)) {
            return null;
        }

        var all = pageObject.GetComponentsInChildren<Selectable>(false);
        var usable = all.FirstOrDefault(s => s.IsInteractable() && s is not InputField) ??
                     all.FirstOrDefault(s => s.IsInteractable());
        if (usable != null) {
            return usable;
        }

        // Una página sin nada que usar (todo oculto o desactivado) deja el mando en «Volver». Solo con la página a la vista:
        // a mitad de un cambio de página el contenido está fundido y no hay nada usable, y se resaltaría «Volver» un momento
        if (pageObject.activeInHierarchy && (_contentGroup == null || _contentGroup.interactable) && BackButton != null &&
            BackButton.gameObject.activeInHierarchy && BackButton.IsInteractable()) {
            return BackButton;
        }

        return all.FirstOrDefault();
    }

    protected void SelectFirst() {
        var first = FirstSelectable(CurrentPage);
        if (gameObject.activeInHierarchy && first != null && EventSystem.current != null) {
            EventSystem.current.SetSelectedGameObject(first.gameObject);
        }
    }

    /// <summary>Elemento que se resalta al mostrar la página (si no, el primero que haya).</summary>
    protected void SetFirst(int page, Selectable selectable) => _firstSelectable[page] = selectable;

    // =====================================================================================================
    // Piezas
    // =====================================================================================================

    /// <summary>
    /// Botón copiado del juego. En una página del menú va con <see cref="ButtonSize"/> (se ignora
    /// <paramref name="fontSize"/>) y mide lo que su texto; en una lista, con el texto pegado a su borde izquierdo.
    /// </summary>
    protected MenuButton AddButton(GameObject parent, string text, Action action, int fontSize = 0, float width = 0) {
        var menu = IsMenu(parent);
        return CreateButton(parent, text, action, menu ? ButtonSize : fontSize, width, menu, IsLeft(parent));
    }

    private MenuButton CreateButton(GameObject parent, string text, Action action, int fontSize, float width, bool menu,
        bool alignLeft) {
        var buttonObject = Instantiate(_buttonTemplate, parent.transform, false);
        buttonObject.name = text;
        buttonObject.SetActive(true);
        var button = buttonObject.GetComponent<MenuButton>();
        MakeCustom(button, text, action);
        CancelGoesBack(button);
        if (menu) {
            // El botón del juego vuelve a su tamaño de letra (45) cada vez que se muestra; en estas páginas manda ButtonSize
            foreach (var scaler in buttonObject.GetComponentsInChildren<ChangeTextFontScaleOnHandHeld>(true)) {
                DestroyImmediate(scaler);
            }
        }

        if (fontSize > 0) {
            buttonObject.GetComponentInChildren<Text>(true).fontSize = fontSize;
        }

        var element = buttonObject.AddComponent<LayoutElement>();
        element.preferredHeight = menu ? LeftButtonHeight : 84;
        if (width > 0) {
            element.preferredWidth = width;
            // De ancho fijo: en alemán, ruso o francés el texto es más largo y se salía; así se encoge hasta caber
            ShrinkToFit(buttonObject.GetComponentInChildren<Text>(true), width);
        }

        if (alignLeft) {
            AlignLabelLeft(button);
        }

        if (menu && width <= 0) {
            FitToText(button);
        }

        return button;
    }

    /// <summary>
    /// Que el texto se encoja (hasta el 60 % de su tamaño) en vez de salirse de su caja, que es de ancho fijo.
    /// <paramref name="width"/>: el ancho del botón, si el texto es el de un botón del juego.
    /// </summary>
    protected static void ShrinkToFit(Text label, float width = 0f) {
        if (label == null) {
            return;
        }

        // El texto de un botón del juego lleva un ContentSizeFitter que lo estira a su ancho natural (y un salto de línea al
        // final): el ajuste de Unity nunca lo encogía y en alemán el nombre del mundo se montaba sobre «Copias». Se calcula a
        // mano el tamaño con el que cabe
        if (width > 0f && label.GetComponent<ContentSizeFitter>() != null) {
            label.resizeTextForBestFit = false;
            var minSize = Mathf.Max(10, Mathf.RoundToInt(label.fontSize * 0.6f));
            var preferred = label.preferredWidth;
            if (preferred > width) {
                label.fontSize = Mathf.Max(minSize, Mathf.FloorToInt(label.fontSize * width * 0.97f / preferred));
            }

            return;
        }

        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        label.resizeTextForBestFit = true;
        label.resizeTextMaxSize = label.fontSize;
        label.resizeTextMinSize = Mathf.Max(10, Mathf.RoundToInt(label.fontSize * 0.6f));
    }

    /// <summary>
    /// En una página del menú el botón mide lo que su texto: centrado queda en su sitio, en una lista su texto empieza
    /// donde empieza la lista y en una fila el aire entre textos es siempre <see cref="LeftRowSpacing"/>, cambie el texto
    /// o el idioma.
    /// </summary>
    private static void FitToText(MenuButton button) {
        if (button == null) {
            return;
        }

        var label = button.GetComponentInChildren<Text>(true);
        var element = button.GetComponent<LayoutElement>();
        if (label != null && element != null) {
            element.preferredWidth = Mathf.Ceil(label.preferredWidth) + 4f;
        }
    }

    /// <summary>
    /// Pega el texto del botón a su borde izquierdo: el texto se ancla y se pivota a la izquierda (conserva la parte
    /// vertical) y los adornos de selección, que cuelgan de sus bordes, lo siguen.
    /// </summary>
    private static void AlignLabelLeft(MenuButton button) {
        var label = button.GetComponentInChildren<Text>(true);
        if (label == null) {
            return;
        }

        var rect = label.rectTransform;
        rect.anchorMin = new Vector2(0f, rect.anchorMin.y);
        rect.anchorMax = new Vector2(0f, rect.anchorMax.y);
        rect.pivot = new Vector2(0f, rect.pivot.y);
        rect.anchoredPosition = new Vector2(0f, rect.anchoredPosition.y);
        label.alignment = TextAnchor.MiddleLeft;
    }

    /// <summary>Si lo que se añade a este padre va alineado a la izquierda (una lista o una fila dentro de ella).</summary>
    protected static bool IsLeft(GameObject parent) {
        if (parent == null) {
            return false;
        }

        var vertical = parent.GetComponent<VerticalLayoutGroup>();
        if (vertical != null) {
            return vertical.childAlignment == TextAnchor.UpperLeft;
        }

        var horizontal = parent.GetComponent<HorizontalLayoutGroup>();
        return horizontal != null && horizontal.childAlignment == TextAnchor.MiddleLeft;
    }

    /// <summary>Si este padre está en una página del menú (ver <see cref="NewPage"/>).</summary>
    protected static bool IsMenu(GameObject parent) => parent != null && parent.GetComponentInParent<MenuPage>(true) != null;

    /// <summary>Aire entre bloques de una página: <see cref="SectionGap"/> en total entre las dos filas vecinas.</summary>
    protected static void AddSection(GameObject parent) =>
        AddSpace(parent, IsMenu(parent) ? SectionGap - 2f * RowGap : SectionGap);

    // =====================================================================================================
    // Cartel de Discord
    // =====================================================================================================

    private const float BannerWidth = 1200f;
    private const float BannerHeight = 150f;
    private const float BannerLogoHeight = 70f;

    /// <summary>Color de la marca de Discord (#5865F2), casi opaco.</summary>
    private static readonly Color BannerColor = new(0x58 / 255f, 0x65 / 255f, 0xF2 / 255f, 0.92f);

    /// <summary>Recurso incrustado con el símbolo oficial de Discord (blanco, 528×400, sin modificar).</summary>
    private const string DiscordLogoResource = "SilksongCoop.Assets.Discord-Symbol-White.png";

    private static Sprite _discordLogo;

    /// <summary>
    /// Cartel de Discord: una franja del color de la marca con su logo blanco a la izquierda, el título y una línea más
    /// pequeña debajo. Es un botón del juego por dentro (se elige con el mando y lleva sus adornos a los lados del título)
    /// y se pulsa entero.
    /// </summary>
    protected MenuButton AddDiscordBanner(GameObject parent, string title, string subtitle, Action action) {
        // En una fila propia: la página estira a todo el ancho lo que va suelto
        var menu = IsMenu(parent);
        var row = menu ? AddMenuRow(parent, "DiscordBanner", BannerHeight, 0f) : AddRow(parent, "DiscordBanner", BannerHeight + 16f, 0f);
        // El título del cartel va centrado en el cartel (con el logo a un lado), no pegado a la izquierda
        var button = CreateButton(row, title, action, menu ? ButtonSize : 36, BannerWidth, menu, false);
        button.GetComponent<LayoutElement>().preferredHeight = BannerHeight;
        var root = (RectTransform) button.transform;

        var background = new GameObject("Background", typeof(RectTransform), typeof(Image));
        background.transform.SetParent(root, false);
        background.transform.SetAsFirstSibling();
        Stretch((RectTransform) background.transform, 0f, 1f);
        background.GetComponent<Image>().color = BannerColor;

        var logo = DiscordLogo();
        // Margen a cada lado del texto de abajo: el del logo (y el mismo a la derecha, para que siga centrado)
        var textMargin = 24f;
        if (logo != null) {
            var logoObject = new GameObject("Logo", typeof(RectTransform), typeof(Image));
            logoObject.transform.SetParent(root, false);
            var logoRect = (RectTransform) logoObject.transform;
            logoRect.anchorMin = logoRect.anchorMax = new Vector2(0f, 0.5f);
            var width = BannerLogoHeight * logo.rect.width / logo.rect.height;
            logoRect.sizeDelta = new Vector2(width, BannerLogoHeight);
            logoRect.anchoredPosition = new Vector2(48f + width / 2f, 0f);
            textMargin = 48f + width + 12f;
            var image = logoObject.GetComponent<Image>();
            image.sprite = logo;
            image.preserveAspect = true;
            image.raycastTarget = false;
        }

        // El título es el texto del propio botón, en la mitad de arriba
        var label = button.GetComponentInChildren<Text>(true);
        label.fontStyle = FontStyle.Bold;
        var labelRect = label.rectTransform;
        labelRect.anchorMin = new Vector2(labelRect.anchorMin.x, 0.42f);
        labelRect.anchorMax = new Vector2(labelRect.anchorMax.x, 0.98f);

        var line = new GameObject("Subtitle", typeof(RectTransform), typeof(Text));
        line.transform.SetParent(root, false);
        var lineRect = (RectTransform) line.transform;
        Stretch(lineRect, 0.06f, 0.44f);
        // Sin pasar por debajo del logo: en alemán la línea es larga y empezaba encima de él
        lineRect.offsetMin = new Vector2(textMargin, lineRect.offsetMin.y);
        lineRect.offsetMax = new Vector2(-textMargin, lineRect.offsetMax.y);
        var text = line.GetComponent<Text>();
        text.font = BodyFont;
        text.fontSize = Mathf.RoundToInt((menu ? InfoSize : 26) * BodyScale);
        text.alignment = TextAnchor.MiddleCenter;
        text.color = new Color(1f, 1f, 1f, 0.92f);
        text.text = subtitle;
        text.raycastTarget = false;
        ShrinkToFit(text);
        return button;
    }

    /// <summary>Ocupa todo el ancho del padre, entre las alturas relativas dadas.</summary>
    private static void Stretch(RectTransform rect, float bottom, float top) {
        rect.anchorMin = new Vector2(0f, bottom);
        rect.anchorMax = new Vector2(1f, top);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    /// <summary>El logo, cargado una vez del recurso incrustado (null si no se pudo: el cartel queda sin él).</summary>
    private static Sprite DiscordLogo() {
        if (_discordLogo != null) {
            return _discordLogo;
        }

        try {
            using var stream = typeof(GameStyledMenu).Assembly.GetManifestResourceStream(DiscordLogoResource);
            if (stream == null) {
                Log.Warn($"Cartel de Discord: no está el recurso {DiscordLogoResource}");
                return null;
            }

            var bytes = new byte[stream.Length];
            var read = 0;
            while (read < bytes.Length) {
                var count = stream.Read(bytes, read, bytes.Length - read);
                if (count <= 0) {
                    break;
                }

                read += count;
            }

            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) {
                name = "DiscordSymbolWhite", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                // Que no lo descargue el juego al cambiar de escena
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (!texture.LoadImage(bytes)) {
                Log.Warn("Cartel de Discord: no se pudo leer el logo");
                return null;
            }

            _discordLogo = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            _discordLogo.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return _discordLogo;
        } catch (Exception e) {
            Log.Warn($"Cartel de Discord: no se pudo cargar el logo: {e.Message}");
            return null;
        }
    }

    /// <summary>Cambia el texto de un botón ya creado.</summary>
    protected static void SetButtonText(MenuButton button, string text) {
        var label = button.GetComponentInChildren<Text>(true);
        if (label != null && label.text != text) {
            label.text = text;
            if (IsMenu(button.transform.parent != null ? button.transform.parent.gameObject : null)) {
                FitToText(button);
            }
        }
    }

    protected Text AddText(GameObject parent, string text, int size, bool title = false) {
        var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
        textObject.transform.SetParent(parent.transform, false);
        var label = textObject.GetComponent<Text>();
        // Los informativos de las páginas del menú van con la letra de títulos (ver InfoSize)
        var menu = IsMenu(parent);
        var titleFont = title || size == InfoSize && menu;
        label.font = titleFont ? TitleFont : BodyFont;
        // La letra del texto normal (Perpetua) sale mucho más pequeña que la de los títulos al mismo tamaño
        label.fontSize = titleFont ? size : Mathf.RoundToInt(size * BodyScale);
        label.alignment = IsLeft(parent) ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
        label.color = new Color(1f, 1f, 1f, 0.9f);
        label.text = text;
        label.raycastTarget = false;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        textObject.GetComponent<LayoutElement>().preferredHeight = label.fontSize * (menu ? 1.3f : 1.6f);
        return label;
    }

    /// <summary>
    /// Texto de varias líneas: su alto sale del propio texto (el de <see cref="AddText"/> es de una línea). En una página
    /// del menú va centrado (en una lista, a la izquierda) y con un ancho fijo para que parta las líneas; con
    /// <paramref name="natural"/>, mide lo que su línea más larga (la lista de jugadores y la de compañeros, que no se parten).
    /// </summary>
    protected Text AddParagraph(GameObject parent, int size, bool natural = false) {
        var label = AddText(parent, string.Empty, size);
        var menu = IsMenu(parent);
        label.alignment = menu && !IsLeft(parent) ? TextAnchor.UpperCenter : TextAnchor.UpperLeft;
        var element = label.GetComponent<LayoutElement>();
        element.preferredHeight = -1f;
        if (menu && !natural) {
            element.preferredWidth = ParagraphWidth;
        }

        label.verticalOverflow = VerticalWrapMode.Overflow;
        return label;
    }

    // =====================================================================================================
    // Página «Reportar un problema» (la misma en el título y en la pausa)
    // =====================================================================================================

    private Text _reportIntro;
    private readonly Text[] _reportSteps = new Text[4];

    /// <summary>Hueco entre filas de la página de reporte del menú (ver BuildReportPage).</summary>
    private const float ReportRowGap = 12f;
    private Text _reportStatus;
    private Text _reportPrivacy;

    /// <summary>
    /// Con <paramref name="menu"/>, como las demás páginas del menú: título y botones centrados, y la explicación y los pasos
    /// en una lista, a la izquierda.
    /// </summary>
    protected void BuildReportPage(int page, bool menu = false) {
        var report = NewPage(page, menu);
        var steps = report;
        if (menu) {
            // Es casi toda texto: con el aire de las demás páginas no cabe y el diseño aplastaría los párrafos
            report.GetComponent<VerticalLayoutGroup>().spacing = ReportRowGap;
        }

        AddText(report, Lang.T("Reportar un problema", "Report a problem"), menu ? HeadingSize : 46, title: true);
        if (menu) {
            steps = AddList(report, "Steps");
            steps.GetComponent<VerticalLayoutGroup>().spacing = ReportRowGap;
        }

        _reportIntro = AddParagraph(steps, menu ? InfoSize : 36);
        if (!menu) {
            AddSpace(report, 8);
        }

        for (var i = 0; i < _reportSteps.Length; i++) {
            _reportSteps[i] = AddParagraph(steps, menu ? InfoSize : 32);
            _reportSteps[i].alignment = TextAnchor.MiddleLeft;
        }

        if (!menu) {
            AddSpace(report, 14);
        }

        // Solo Discord (ver BugReport): el cartel abre el servidor y la carpeta con el registro limpio; debajo, la carpeta sola
        AddDiscordBanner(report, Lang.T("Reportar en Discord", "Report on Discord"),
            Lang.T("Abre el servidor y tu registro limpio", "Opens the server and your clean log"), () => {
            if (!Game.Features.BugReport.ReportOnDiscord()) {
                SetReportStatus(Lang.T("No se pudo abrir Discord. La invitación está en el README.",
                    "Couldn't open Discord. The invite link is in the README."), false);
            }
        });
        AddButton(report, Lang.T("Abrir carpeta del registro", "Open log folder"), () => {
            if (!Game.Features.BugReport.OpenFolder()) {
                SetReportStatus(Lang.T("No se pudo abrir la carpeta. El README dice dónde está el SilksongCoop.log.",
                    "Couldn't open the folder. The README says where SilksongCoop.log is."), false);
            }
        }, 34);
        _reportStatus = AddText(report, string.Empty, menu ? InfoSize : 34);
        _reportPrivacy = AddParagraph(report, menu ? InfoSize : 28);
        _reportPrivacy.color = new Color(1f, 1f, 1f, 0.6f);
    }

    /// <summary>Prepara la copia limpia del registro y enseña la página.</summary>
    protected void ShowReportPage(int page) {
        // Los textos se ponen al abrirla, en el idioma de ahora
        _reportIntro.text = Lang.T("Gracias por avisar. Con el registro se puede ver qué pasó; sin él casi nunca. Repórtalo en el servidor de Discord:",
            "Thanks for letting us know. With the log we can see what happened; without it we almost never can. Report it on the Discord server:");
        var steps = new[] {
            Lang.T("Pulsa «Reportar en Discord»: se abren el servidor y la carpeta con tu registro ya limpio.",
                "Press \"Report on Discord\": the server opens, and so does the folder with your log already cleaned."),
            Lang.T("En #bug-reports pulsa «Report a bug»: elige Silksong, tu versión y si eras el host o el invitado, y cuenta qué pasó y cómo repetirlo.",
                "In #bug-reports press \"Report a bug\": pick Silksong, your version and whether you were the host or the guest, and say what happened and how to reproduce it."),
            Lang.T("Adjunta el SilksongCoop.log de la carpeta que se abrió (arrástralo al formulario).",
                "Attach the SilksongCoop.log from the folder that opened (drag it into the form)."),
            Lang.T("¿Sin cuenta de Discord? Crearla es gratis. El servidor está en inglés.",
                "No Discord account? Creating one is free. The server is in English.")
        };
        for (var i = 0; i < _reportSteps.Length; i++) {
            _reportSteps[i].text = $"{i + 1}. {steps[i]}";
        }

        _reportPrivacy.text = Lang.T("El registro va sin tu carpeta personal, tu nombre de usuario ni el del PC, direcciones IP, ID de Steam ni códigos de partida. Nada se envía solo: tú decides qué publicas en Discord.",
            "The log goes without your user folder, your user or PC name, IP addresses, Steam IDs or room codes. Nothing is sent on its own: you decide what you post on Discord.");
        SetReportStatus(Game.Features.BugReport.Prepare()
            ? Lang.T("Tu registro está listo en la carpeta (SilksongCoop.log).", "Your log is ready in the folder (SilksongCoop.log).")
            : Lang.T("No se pudo preparar el registro. El README dice dónde está el SilksongCoop.log.",
                "Couldn't prepare the log. The README says where SilksongCoop.log is."), true);
        ShowPage(page);
    }

    private void SetReportStatus(string text, bool good) {
        _reportStatus.text = text;
        _reportStatus.color = good ? new Color(0.75f, 1f, 0.78f, 0.95f) : new Color(1f, 0.6f, 0.55f, 0.95f);
    }

    /// <summary>Cuánto más grande se pone el texto normal que el tamaño pedido.</summary>
    private const float BodyScale = 1.35f;

    protected static void AddSpace(GameObject parent, float height) {
        var space = new GameObject("Space", typeof(RectTransform), typeof(LayoutElement));
        space.transform.SetParent(parent.transform, false);
        space.GetComponent<LayoutElement>().preferredHeight = height;
    }

    /// <summary>Fila horizontal centrada.</summary>
    protected static GameObject AddRow(GameObject parent, string name, float height, float spacing = 30) =>
        BuildRow(parent, name, height, spacing, TextAnchor.MiddleCenter);

    /// <summary>
    /// Fila de una página del menú: centrada, o pegada a la izquierda dentro de una lista, con el aire de las filas entre
    /// sus piezas.
    /// </summary>
    protected static GameObject AddMenuRow(GameObject parent, string name, float height = LeftButtonHeight, float spacing = LeftRowSpacing) =>
        BuildRow(parent, name, height, spacing, IsLeft(parent) ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter);

    private static GameObject BuildRow(GameObject parent, string name, float height, float spacing, TextAnchor alignment) {
        var row = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        row.transform.SetParent(parent.transform, false);
        row.GetComponent<LayoutElement>().preferredHeight = height;
        var layout = row.GetComponent<HorizontalLayoutGroup>();
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        layout.childAlignment = alignment;
        layout.spacing = spacing;
        return row;
    }

    /// <summary>Fila "etiqueta  [campo]" con un campo con el estilo del menú (letra del juego y subrayado).</summary>
    protected InputField AddInput(GameObject parent, string label, string value, int maxLength,
        InputField.ContentType contentType, float labelWidth = 480, float fieldWidth = 560) {
        var row = AddRow(parent, label, 80);
        var labelText = AddText(row, label, 38, title: true);
        labelText.alignment = TextAnchor.MiddleRight;
        var labelElement = labelText.GetComponent<LayoutElement>();
        labelElement.preferredWidth = labelWidth;
        labelElement.preferredHeight = 70;

        var fieldObject = new GameObject("Field", typeof(RectTransform), typeof(Image), typeof(InputField),
            typeof(LayoutElement));
        fieldObject.transform.SetParent(row.transform, false);
        var fieldElement = fieldObject.GetComponent<LayoutElement>();
        fieldElement.preferredWidth = fieldWidth;
        fieldElement.preferredHeight = 62;
        var background = fieldObject.GetComponent<Image>();
        background.color = new Color(0f, 0f, 0f, 0.35f);

        var underline = new GameObject("Underline", typeof(RectTransform), typeof(Image));
        underline.transform.SetParent(fieldObject.transform, false);
        var underlineRect = (RectTransform) underline.transform;
        underlineRect.anchorMin = Vector2.zero;
        underlineRect.anchorMax = new Vector2(1f, 0f);
        underlineRect.sizeDelta = new Vector2(0f, 2f);
        var underlineImage = underline.GetComponent<Image>();
        underlineImage.color = new Color(1f, 1f, 1f, 0.6f);
        underlineImage.raycastTarget = false;

        Text MakeText(string name, Color color) {
            var textObject = new GameObject(name, typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(fieldObject.transform, false);
            var rect = (RectTransform) textObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(18f, 4f);
            rect.offsetMax = new Vector2(-18f, -4f);
            var text = textObject.GetComponent<Text>();
            text.font = BodyFont;
            text.fontSize = 40;
            text.alignment = TextAnchor.MiddleLeft;
            text.color = color;
            text.supportRichText = false;
            return text;
        }

        var input = fieldObject.GetComponent<InputField>();
        input.textComponent = MakeText("Text", Color.white);
        input.placeholder = MakeText("Placeholder", new Color(1f, 1f, 1f, 0.3f));
        ((Text) input.placeholder).text = "…";
        input.characterLimit = maxLength;
        input.contentType = contentType;
        input.caretColor = Color.white;
        input.selectionColor = new Color(1f, 1f, 1f, 0.25f);
        input.text = value ?? string.Empty;
        input.targetGraphic = background;
        // Que se empiece a escribir al pulsar Aceptar (o al hacer clic), no solo con pasar por encima: escribiendo, el campo
        // se queda con la navegación y con el mando no se podía seguir bajando ni volver
        input.shouldActivateOnSelect = false;
        var colors = input.colors;
        colors.highlightedColor = new Color(1.3f, 1.3f, 1.3f);
        colors.selectedColor = new Color(1.5f, 1.5f, 1.5f);
        input.colors = colors;
        CancelGoesBack(input);
        return input;
    }

    /// <summary>Lleva Cancelar (B o Escape) sobre una pieza a la vuelta atrás del menú.</summary>
    private void CancelGoesBack(Selectable item) {
        if (item is MenuSelectable menuItem) {
            // La acción del juego (volver al menú de siempre) saltaría esta pantalla
            menuItem.cancelAction = GlobalEnums.CancelAction.DoNothing;
        }

        item.gameObject.AddComponent<CancelToBack>().Back = OnBack;
    }

    private sealed class CancelToBack : MonoBehaviour, ICancelHandler {
        public Action Back;

        public void OnCancel(BaseEventData eventData) {
            var input = GetComponent<InputField>();
            if (input != null && input.isFocused) {
                // Con el campo escribiendo, Cancelar solo deja de escribir
                input.DeactivateInputField();
                return;
            }

            Back?.Invoke();
        }
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    /// <summary>Convierte un botón copiado del juego en uno propio: texto fijo y acción al pulsarlo.</summary>
    protected static void MakeCustom(MenuButton button, string text, Action action) {
        RemoveLocalization(button.gameObject);
        // Lo que hacía el botón original (abrir otra pantalla, empezar una partida) se quita; queda el aspecto
        button.OnSubmitPressed = new UnityEngine.Events.UnityEvent();
        button.OnSubmitPressed.AddListener(() => action());
        button.buttonType = MenuButton.MenuButtonType.Activate;
        foreach (var trigger in button.GetComponents<EventTrigger>()) {
            // Se conserva el resaltado al pasar el ratón; lo que cancele o acepte se quita
            trigger.triggers.RemoveAll(t => t.eventID is EventTriggerType.Cancel or EventTriggerType.Submit
                or EventTriggerType.PointerClick);
        }

        SetButtonText(button, text);
    }

    protected static void RemoveLocalization(GameObject root) {
        foreach (var localize in root.GetComponentsInChildren<AutoLocalizeTextUI>(true)) {
            DestroyImmediate(localize);
        }
    }

    private static void ConfigureVertical(VerticalLayoutGroup layout, bool menu = false) {
        layout.childControlHeight = true;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;
        // En las del menú cada pieza mide lo suyo y queda centrada (las listas, una columna a la izquierda por dentro)
        layout.childForceExpandWidth = !menu;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.spacing = menu ? RowGap : 0f;
    }

    // =====================================================================================================
    // Diagnóstico
    // =====================================================================================================

    /// <summary>Pulsa el botón visible cuyo texto empieza así.</summary>
    internal bool TestClick(string text) {
        var button = GetComponentsInChildren<MenuButton>(false).FirstOrDefault(b =>
            b.GetComponentInChildren<Text>(true)?.text.StartsWith(text, StringComparison.OrdinalIgnoreCase) == true);
        if (button == null) {
            return false;
        }

        button.OnSubmit(new BaseEventData(EventSystem.current));
        return true;
    }

    /// <summary>Escribe en el campo visible con esa etiqueta.</summary>
    internal bool TestType(string label, string value) {
        var row = GetComponentsInChildren<HorizontalLayoutGroup>(false).FirstOrDefault(r => r.name == label);
        var input = row?.GetComponentInChildren<InputField>();
        if (input == null) {
            return false;
        }

        input.text = value;
        return true;
    }

    /// <summary>Textos visibles de la página, separados por barras (para comprobar sin captura).</summary>
    internal string TestDescribe() {
        if (!_pages.TryGetValue(CurrentPage, out var page)) {
            return string.Empty;
        }

        return string.Join(" | ", page.GetComponentsInChildren<Text>(false)
            .Select(t => t.text.Trim()).Where(t => t.Length > 0));
    }
}
