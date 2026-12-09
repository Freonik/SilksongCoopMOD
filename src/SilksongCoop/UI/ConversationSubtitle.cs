using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Panel tipo subtítulo abajo en el centro de la zona de juego, con el nombre de un compañero y la línea que está leyendo de su
/// charla con un personaje. No bloquea nada: no recibe clics ni toca el movimiento. Aparece y desaparece con un fundido
/// corto. Se crea una vez y se reutiliza (como en el coop de Hollow Knight).
/// </summary>
internal sealed class ConversationSubtitle : MonoBehaviour {
    private const float FadeSpeed = 6f;

    private static ConversationSubtitle _instance;
    private Text _name;
    private Text _body;
    private CanvasGroup _group;
    private CanvasScaler _scaler;
    private RectTransform _area;
    private RectTransform _panel;
    private Rect _viewport;
    private bool _visible;

    // Cerca del borde de abajo: a 200 tapaba a las Hornet, que suelen ir en la parte baja de la imagen
    private const float BaseY = 40f;
    private const float PanelHeight = 230f;

    /// <summary>Borde de arriba del panel (en unidades de referencia) mientras se ve; 0 si no se ve. Los avisos se suben por encima.</summary>
    public static float TopY => _instance != null && _instance._group.alpha > 0.01f ? _instance._panel.anchoredPosition.y + PanelHeight : 0f;

    /// <summary>Si el panel se ve (o está apareciendo).</summary>
    public static bool Visible => _instance != null && _instance._visible;

    /// <summary>Muestra (o cambia) el texto del panel con un fundido de entrada.</summary>
    public static void Show(string header, string text) {
        if (_instance == null) {
            Create();
        }

        _instance._name.text = header;
        _instance._body.text = text;
        _instance._visible = true;
    }

    /// <summary>Oculta el panel con un fundido de salida.</summary>
    public static void Hide() {
        if (_instance != null) {
            _instance._visible = false;
        }
    }

    private static void Create() {
        var root = new GameObject("SilksongCoopSubtitle", typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));
        DontDestroyOnLoad(root);
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 505;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        // El área sigue la zona de la cámara del juego (16:9), no la pantalla entera
        var areaObject = new GameObject("Zona de juego", typeof(RectTransform));
        areaObject.transform.SetParent(root.transform, false);

        var background = new GameObject("Fondo", typeof(RectTransform), typeof(Image));
        background.transform.SetParent(areaObject.transform, false);
        var backgroundRect = (RectTransform) background.transform;
        backgroundRect.anchorMin = new Vector2(0.5f, 0f);
        backgroundRect.anchorMax = new Vector2(0.5f, 0f);
        backgroundRect.pivot = new Vector2(0.5f, 0f);
        // Por encima de las barras de jefe (el aviso, abajo a la derecha, se sube por encima de este panel)
        backgroundRect.anchoredPosition = new Vector2(0f, BaseY);
        backgroundRect.sizeDelta = new Vector2(1100f, PanelHeight);
        var image = background.GetComponent<Image>();
        image.color = new Color(0f, 0f, 0f, 0.55f);
        image.raycastTarget = false;

        var font = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Perpetua")) ??
                   Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        // El nombre va en una franja fija de arriba (40 px) y el texto en el resto
        var name = CreateText("Nombre", background.transform, font, 26, new Color(0.75f, 0.75f, 0.75f),
            TextAnchor.MiddleCenter, new Vector2(0f, 1f), Vector2.one, new Vector2(30f, -44f), new Vector2(-30f, -4f));
        var body = CreateText("Texto", background.transform, font, 32, Color.white, TextAnchor.UpperCenter,
            Vector2.zero, Vector2.one, new Vector2(30f, 10f), new Vector2(-30f, -46f));

        _instance = root.AddComponent<ConversationSubtitle>();
        _instance._name = name;
        _instance._body = body;
        _instance._group = root.GetComponent<CanvasGroup>();
        _instance._scaler = scaler;
        _instance._area = (RectTransform) areaObject.transform;
        _instance._panel = backgroundRect;
        _instance._group.alpha = 0f;
        _instance._group.blocksRaycasts = false;
        _instance._group.interactable = false;
    }

    private static Text CreateText(string objectName, Transform parent, Font font, int size, Color color, TextAnchor anchor,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax) {
        var textObject = new GameObject(objectName, typeof(RectTransform), typeof(Text), typeof(Shadow));
        textObject.transform.SetParent(parent, false);
        var rect = (RectTransform) textObject.transform;
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
        var text = textObject.GetComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.alignment = anchor;
        text.color = color;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        textObject.GetComponent<Shadow>().effectDistance = new Vector2(2f, -2f);
        return text;
    }

    private void Update() {
        CoopHudCanvas.FitToCamera(_scaler, _area, ref _viewport);
        // Sobre las barras de jefe: su borde de arriba es el aviso levantado menos el hueco que se les deja
        var y = Mathf.Max(BaseY, Notice.Lift > 0f ? Notice.Lift + 25f : 0f);
        if (!Mathf.Approximately(_panel.anchoredPosition.y, y)) {
            _panel.anchoredPosition = new Vector2(0f, y);
        }

        // Como el resto del HUD del mod, se esconde con el del juego (mapa, inventario, cinemáticas)
        var target = _visible && !CoopHudCanvas.GameHudHidden() ? 1f : 0f;
        _group.alpha = Mathf.MoveTowards(_group.alpha, target, Time.unscaledDeltaTime * FadeSpeed);
    }
}
