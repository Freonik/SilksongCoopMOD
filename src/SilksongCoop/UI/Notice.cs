using System.Linq;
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

    /// <summary>Último aviso mostrado (para el registro de pruebas).</summary>
    public static string Last { get; private set; } = string.Empty;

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
        rect.anchoredPosition = new Vector2(-60f, 50f);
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
