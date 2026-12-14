using System.Linq;
using SilksongCoop.Game.Features;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Aviso corto abajo a la derecha de la pantalla, con la letra del juego (un regalo recibido, por qué no se pudo ir con un compañero).
/// Un solo aviso a la vez: el nuevo sustituye al anterior. Se ve también con la pausa abierta y no toca el control.
/// </summary>
internal sealed class Notice : MonoBehaviour {
    private const float FadeSeconds = 0.4f;

    private static Notice _instance;
    private Text _text;
    private CanvasGroup _group;
    private CanvasScaler _scaler;
    private RectTransform _area;
    private Rect _viewport;

    /// <summary>Si el aviso actual es informativo: se esconde mientras el HUD del juego está oculto.</summary>
    private bool _info;

    private float _shownAt;
    private float _until;

    /// <summary>Cuánto se sube el aviso sobre su sitio (para no pisar la barra del jefe).</summary>
    private static float _lift;

    /// <summary>Lo que se sube el aviso por las barras de jefe (el subtítulo de una charla se sube igual).</summary>
    public static float Lift => _lift;

    private const float BaseY = 50f;

    /// <summary>Dónde empieza el aviso por la izquierda (parte del ancho): jugando, y en el título o con un menú del mod.</summary>
    private const float HudLeft = 0.45f;

    private const float MenuLeft = 0.6f;

    /// <summary>Último aviso mostrado (para el registro de pruebas).</summary>
    public static string Last { get; private set; } = string.Empty;

    /// <summary>
    /// Un aviso informativo (qué hizo o le pasó a otro jugador): el anfitrión puede apagarlos con «Avisos». Los importantes
    /// (errores, esperas y lo que pide una acción) van con <see cref="Show"/> y salen siempre.
    /// </summary>
    public static void Info(string text, float seconds = 4f) {
        if (HostSettings.ShowNotices) {
            Show(text, seconds, info: true);
        }
    }

    /// <summary>
    /// Un aviso importante: sale siempre, también con el HUD del juego oculto. Los informativos (<see cref="Info"/>) en cambio
    /// se esconden mientras hay un mapa, el inventario o una cinemática, y salen al volver si aún no caducaron.
    /// </summary>
    public static void Show(string text, float seconds = 4f) => Show(text, seconds, info: false);

    /// <summary>
    /// Un aviso importante con letra más grande, para el menú principal (la versión nueva del mod): ahí no hay partida que
    /// tapar y se lee desde el sofá.
    /// </summary>
    public static void ShowLarge(string text, float seconds) => Show(text, seconds, info: false, LargeFontSize);

    private const int FontSize = 36;
    private const int LargeFontSize = 48;

    private static void Show(string text, float seconds, bool info, int fontSize = FontSize) {
        if (string.IsNullOrEmpty(text)) {
            return;
        }

        Last = text;
        if (_instance == null) {
            Create();
        }

        _instance._text.text = text;
        _instance._text.fontSize = fontSize;
        _instance._shownAt = Time.unscaledTime;
        _instance._until = Time.unscaledTime + seconds;
        _instance._info = info;
        _instance.gameObject.SetActive(true);
        _instance.Layout();
    }

    /// <summary>
    /// Un aviso importante que espera su turno: sale cuando acaba el que se ve (y no antes de <paramref name="delay"/>
    /// segundos), en vez de taparlo o quedar tapado. Es para lo que se avisa a la vez que otra cosa y no debe perderse, como el
    /// resumen de la partida junto al aviso de que se cerró. Solo guarda uno: el siguiente sustituye al que aún espera.
    /// </summary>
    public static void Later(string text, float seconds = 4f, float delay = 0.5f) {
        if (string.IsNullOrEmpty(text)) {
            return;
        }

        if (_instance == null) {
            Create();
            _instance._until = 0f;
        }

        _queued = text;
        _queuedSeconds = seconds;
        _queuedAt = Time.unscaledTime + delay;
        _instance.gameObject.SetActive(true);
    }

    private static string _queued;
    private static float _queuedSeconds;
    private static float _queuedAt;

    /// <summary>
    /// Un aviso que dura mientras se siga llamando (una espera): si ya se ve ese mismo texto solo se alarga, sin volver a
    /// aparecer de cero; si no, se muestra como uno nuevo.
    /// </summary>
    public static void Keep(string text, float seconds = 1.5f) {
        if (_instance != null && _instance.gameObject.activeSelf && _instance._text.text == text &&
            Time.unscaledTime < _instance._until) {
            _instance._until = Mathf.Max(_instance._until, Time.unscaledTime + seconds);
            return;
        }

        Show(text, seconds, info: false);
    }

    /// <summary>
    /// Sube los avisos esa altura (con la barra de un jefe a la vista, para no pisarla). Barato: solo cambia algo si cambia
    /// la altura.
    /// </summary>
    public static void SetLift(float lift) {
        if (Mathf.Approximately(_lift, lift)) {
            return;
        }

        _lift = lift;
    }

    /// <summary>Quita el aviso si es ese texto (acabó la espera); si ya lo tapó otro, no lo toca.</summary>
    public static void Hide(string text) {
        if (_instance != null && _instance.gameObject.activeSelf && _instance._text.text == text) {
            _instance._until = Mathf.Min(_instance._until, Time.unscaledTime + FadeSeconds);
        }
    }

    private static void Create() {
        var root = new GameObject("SilksongCoopNotice", typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));
        DontDestroyOnLoad(root);
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        // El área sigue la zona de la cámara del juego (16:9), no la pantalla entera
        var areaObject = new GameObject("Zona de juego", typeof(RectTransform));
        areaObject.transform.SetParent(root.transform, false);
        var group = root.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(Outline));
        textObject.transform.SetParent(areaObject.transform, false);
        var rect = (RectTransform) textObject.transform;
        // Abajo a la derecha, donde el HUD del juego y el del compañero (arriba) no tienen nada
        rect.anchorMin = new Vector2(HudLeft, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-60f, BaseY + _lift);
        rect.sizeDelta = new Vector2(0f, 140f);
        var text = textObject.GetComponent<Text>();
        text.font = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Perpetua")) ??
                    Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = FontSize;
        text.alignment = TextAnchor.LowerRight;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.color = new Color(1f, 1f, 1f, 0.95f);
        text.raycastTarget = false;
        var outline = textObject.GetComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
        outline.effectDistance = new Vector2(2f, -2f);

        _instance = root.AddComponent<Notice>();
        _instance._text = text;
        _instance._group = group;
        _instance._scaler = scaler;
        _instance._area = (RectTransform) areaObject.transform;
    }

    /// <summary>
    /// Pone el aviso en su sitio: dentro de la zona de la cámara, por encima de las barras de jefe y, si hay una charla de un
    /// compañero a la vista, por encima de su subtítulo para no pisarlo.
    /// </summary>
    private void Layout() {
        CoopHudCanvas.FitToCamera(_scaler, _area, ref _viewport);
        // En el título (sus menús llevan la columna de botones en el centro, con «Salir del juego» abajo) o con un menú del mod
        // a la vista (botones y «Volver»), el aviso no entra en la columna central: en dos líneas llegaba a pisarlos
        var gm = GameManager.UnsafeInstance;
        var atTitle = gm != null && gm.GameState == GlobalEnums.GameState.MAIN_MENU;
        var left = atTitle || GameStyledMenu.AnyOpen ? MenuLeft : HudLeft;
        var lift = Mathf.Max(_lift, ConversationSubtitle.TopY > 0f ? ConversationSubtitle.TopY + 10f - BaseY : 0f);
        var rect = (RectTransform) _text.transform;
        if (!Mathf.Approximately(rect.anchorMin.x, left)) {
            rect.anchorMin = new Vector2(left, 0f);
        }

        var position = new Vector2(-60f, BaseY + lift);
        if (rect.anchoredPosition != position) {
            rect.anchoredPosition = position;
        }
    }

    private void Update() {
        var now = Time.unscaledTime;
        if (now >= _until) {
            if (_queued == null) {
                gameObject.SetActive(false);
                return;
            }

            _group.alpha = 0f;
            if (now >= _queuedAt) {
                var text = _queued;
                _queued = null;
                Show(text, _queuedSeconds, info: false);
            }

            return;
        }

        Layout();
        // Un aviso informativo espera (su tiempo sigue corriendo) mientras el HUD del juego está oculto
        if (_info && CoopHudCanvas.GameHudHidden()) {
            _group.alpha = 0f;
            return;
        }

        _group.alpha = Mathf.Min(Mathf.Clamp01((now - _shownAt) / FadeSeconds), Mathf.Clamp01((_until - now) / FadeSeconds));
    }
}
