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
    private float _shownAt;
    private float _until;

    /// <summary>Cuánto se sube el aviso sobre su sitio (para no pisar la barra del jefe).</summary>
    private static float _lift;

    private const float BaseY = 50f;

    /// <summary>Último aviso mostrado (para el registro de pruebas).</summary>
    public static string Last { get; private set; } = string.Empty;

    /// <summary>
    /// Un aviso informativo (qué hizo o le pasó a otro jugador): el anfitrión puede apagarlos con «Avisos». Los importantes
    /// (errores, esperas y lo que pide una acción) van con <see cref="Show"/> y salen siempre.
    /// </summary>
    public static void Info(string text, float seconds = 4f) {
        if (HostSettings.ShowNotices) {
            Show(text, seconds);
        }
    }

    public static void Show(string text, float seconds = 4f) {
        if (string.IsNullOrEmpty(text)) {
            return;
        }

        Last = text;
        if (_instance == null) {
            Create();
        }

        _instance._text.text = text;
        _instance._shownAt = Time.unscaledTime;
        _instance._until = Time.unscaledTime + seconds;
        _instance.gameObject.SetActive(true);
    }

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

        Show(text, seconds);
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
        if (_instance != null) {
            ((RectTransform) _instance._text.transform).anchoredPosition = new Vector2(-60f, BaseY + lift);
        }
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
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        var group = root.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(Outline));
        textObject.transform.SetParent(root.transform, false);
        var rect = (RectTransform) textObject.transform;
        // Abajo a la derecha, donde el HUD del juego y el del compañero (arriba) no tienen nada
        rect.anchorMin = new Vector2(0.45f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-60f, BaseY + _lift);
        rect.sizeDelta = new Vector2(0f, 140f);
        var text = textObject.GetComponent<Text>();
        text.font = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Perpetua")) ??
                    Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 36;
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
    }

    private void Update() {
        var now = Time.unscaledTime;
        if (now >= _until) {
            gameObject.SetActive(false);
            return;
        }

        _group.alpha = Mathf.Min(Mathf.Clamp01((now - _shownAt) / FadeSeconds), Mathf.Clamp01((_until - now) / FadeSeconds));
    }
}
