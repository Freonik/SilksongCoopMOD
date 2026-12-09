using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SilksongCoop.UI;

/// <summary>
/// Lienzo de pantalla (uGUI) de las funciones del coop durante la partida: HUD del compañero y flechas. Se crea una vez y
/// se reutiliza; cada pieza se crea al principio y luego solo se mueve, se muestra o se oculta (sin memoria nueva por
/// frame). Coordenadas de referencia 1920×1080, origen abajo a la izquierda. Se llama «CoopHudCanvas» para no chocar con
/// la clase <c>HudCanvas</c> del propio juego.
/// <para>Como el HUD del juego, ocupa la zona de la cámara del juego (16:9; con otra proporción el juego deja franjas
/// negras) y escala con su alto: <see cref="Sync"/> lo ajusta al cambiar la ventana.</para>
/// </summary>
internal static class CoopHudCanvas {
    private static Canvas _canvas;
    private static CanvasScaler _scaler;
    private static RectTransform _root;

    /// <summary>Zona de la cámara del juego en píxeles de pantalla (la última aplicada).</summary>
    private static Rect _viewport;

    private static Font _bodyFont;
    private static Font _titleFont;
    private static Sprite _arrow;

    /// <summary>Raíz de las piezas (se crea al pedirla).</summary>
    public static RectTransform Root {
        get {
            if (_root == null) {
                Create();
            }

            return _root;
        }
    }

    /// <summary>Escala del lienzo: píxeles de pantalla por unidad de referencia.</summary>
    public static float ScaleFactor => _scaler != null ? _scaler.scaleFactor : 1f;

    /// <summary>Letra del texto del juego (Perpetua).</summary>
    public static Font BodyFont {
        get {
            if (_bodyFont == null) {
                _bodyFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Perpetua")) ??
                            Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }

            return _bodyFont;
        }
    }

    /// <summary>Letra de los títulos del juego (la del botón de inicio del menú, o Trajan).</summary>
    public static Font TitleFont {
        get {
            if (_titleFont == null) {
                try {
                    var ui = UIManager.instance;
                    var text = ui != null && ui.mainMenuButtons != null && ui.mainMenuButtons.startButton != null
                        ? ui.mainMenuButtons.startButton.GetComponentInChildren<Text>(true)
                        : null;
                    _titleFont = text != null ? text.font : null;
                } catch (Exception) {
                    // Sin menú: se busca por nombre
                }

                _titleFont ??= Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name.Contains("Trajan")) ?? BodyFont;
            }

            return _titleFont;
        }
    }

    private static void Create() {
        var root = new GameObject("SilksongCoop HUD", typeof(Canvas), typeof(CanvasScaler));
        Object.DontDestroyOnLoad(root);
        _canvas = root.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        // Debajo de los avisos y de los menús del mod
        _canvas.sortingOrder = 400;
        _scaler = root.GetComponent<CanvasScaler>();
        _scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        var viewport = new GameObject("Zona de juego", typeof(RectTransform));
        _root = (RectTransform) viewport.transform;
        _root.SetParent(root.transform, false);
        _root.anchorMin = _root.anchorMax = Vector2.zero;
        _root.pivot = Vector2.zero;
        _viewport = default;
        Sync();
    }

    /// <summary>
    /// Si el juego tiene su HUD escondido (inventario, mapa, diálogos, cinemáticas: su FSM de deslizamiento lo saca de la
    /// pantalla, y <see cref="HudGlobalHide"/> lo esconde en algunas escenas). El HUD del mod se esconde igual: el lienzo se
    /// dibuja encima de todo y salía sobre esas pantallas.
    /// </summary>
    public static bool GameHudHidden() {
        var cameras = GameCameras.instance;
        if (cameras == null || cameras.hudCanvasSlideOut == null) {
            // Sin HUD del juego (cargando): no hay nada que acompañar
            return true;
        }

        return !cameras.IsHudVisible || HudGlobalHide.IsHidden;
    }

    /// <summary>Ajusta el lienzo a la zona de la cámara del juego (barato: solo cambia algo si cambió la ventana).</summary>
    public static void Sync() {
        if (_root == null) {
            return;
        }

        var rect = HudArea();
        if (rect == _viewport || rect.height < 1f) {
            return;
        }

        _viewport = rect;
        var scale = rect.height / 1080f;
        _scaler.scaleFactor = scale;
        _root.anchoredPosition = rect.position / scale;
        _root.sizeDelta = rect.size / scale;
    }

    /// <summary>
    /// Ajusta un lienzo propio (de píxeles constantes) a la zona de la cámara del juego, igual que <see cref="Sync"/>: el
    /// área queda dentro de la imagen del juego y no en las franjas negras de una ventana que no es 16:9. Barato: solo cambia
    /// algo si cambió la zona. Devuelve false si todavía no hay una zona válida.
    /// </summary>
    public static bool FitToCamera(CanvasScaler scaler, RectTransform area, ref Rect last) {
        var rect = HudArea();
        if (rect.height < 1f) {
            return false;
        }

        if (rect == last) {
            return true;
        }

        last = rect;
        var scale = rect.height / 1080f;
        scaler.scaleFactor = scale;
        area.anchorMin = area.anchorMax = Vector2.zero;
        area.pivot = Vector2.zero;
        area.anchoredPosition = rect.position / scale;
        area.sizeDelta = rect.size / scale;
        return true;
    }

    /// <summary>
    /// La zona del HUD en píxeles de pantalla: la imagen del juego y, en una ventana más ancha que 16:9 (21:9, 32:9), su
    /// parte central de 16:9, que es donde el juego pone su propio HUD (la imagen sí llena todo el ancho).
    /// </summary>
    private static Rect HudArea() {
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        var rect = camera != null ? camera.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
        var wide = rect.height * 16f / 9f;
        if (rect.width > wide + 1f) {
            rect = new Rect(rect.x + (rect.width - wide) / 2f, rect.y, wide, rect.height);
        }

        return rect;
    }

    /// <summary>Contenedor vacío anclado abajo a la izquierda (para moverlo por posición).</summary>
    public static RectTransform NewGroup(string name, Transform parent = null) {
        var group = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform) group.transform;
        rect.SetParent(parent != null ? parent : Root, false);
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = Vector2.zero;
        return rect;
    }

    /// <summary>Texto con sombra.</summary>
    public static Text NewText(string name, Transform parent, int size, TextAnchor alignment, bool title = false) {
        var textObject = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(Shadow));
        var rect = (RectTransform) textObject.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.sizeDelta = new Vector2(900f, size * 1.5f);
        var text = textObject.GetComponent<Text>();
        text.font = title ? TitleFont : BodyFont;
        text.fontSize = size;
        text.alignment = alignment;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        textObject.GetComponent<Shadow>().effectDistance = new Vector2(2f, -2f);
        return text;
    }

    /// <summary>Imagen del sprite dado (o un rectángulo del color dado si no hay sprite).</summary>
    public static Image NewImage(string name, Transform parent, Sprite sprite, Vector2 size, Color color) {
        var imageObject = new GameObject(name, typeof(RectTransform), typeof(Image));
        var rect = (RectTransform) imageObject.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.sizeDelta = size;
        var image = imageObject.GetComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;
        image.preserveAspect = sprite != null;
        return image;
    }

    /// <summary>Blanco hueso del HUD de Silksong (el de las máscaras y el carrete de seda).</summary>
    public static readonly Color Bone = new(0.93f, 0.89f, 0.80f, 1f);

    /// <summary>Fondo oscuro del HUD de Silksong, algo violáceo.</summary>
    public static readonly Color Ink = new(0.05f, 0.04f, 0.07f, 0.88f);

    /// <summary>
    /// Barra horizontal con el aire del HUD de Silksong: filo de blanco hueso, fondo oscuro y relleno crema (el relleno se
    /// ajusta con <see cref="SetFill"/>).
    /// </summary>
    public static Image NewBar(string name, Transform parent, Vector2 size, Color fill, out RectTransform root) {
        var border = NewImage(name, parent, null, size, new Color(Bone.r, Bone.g, Bone.b, 0.85f));
        root = border.rectTransform;
        var inner = NewImage("Fondo", root, null, Vector2.zero, Ink);
        Stretch(inner.rectTransform, 2f);
        var bar = NewImage("Relleno", root, null, Vector2.zero, fill);
        Stretch(bar.rectTransform, 4f);
        return bar;
    }

    /// <summary>Cuánto se llena una barra (0 a 1).</summary>
    public static void SetFill(Image bar, float fraction) {
        var rect = bar.rectTransform;
        var max = rect.anchorMax;
        max.x = Mathf.Clamp01(fraction);
        rect.anchorMax = max;
    }

    private static void Stretch(RectTransform rect, float margin) {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(margin, margin);
        rect.offsetMax = new Vector2(-margin, -margin);
    }

    /// <summary>Posición en el lienzo de un punto del mundo (false si queda detrás de la cámara).</summary>
    public static bool WorldToCanvas(Camera camera, Vector3 world, out Vector2 position) {
        var screen = camera.WorldToScreenPoint(world);
        var scale = ScaleFactor;
        position = new Vector2((screen.x - _viewport.x) / scale, (screen.y - _viewport.y) / scale);
        return screen.z > 0f;
    }

    /// <summary>Tamaño de la zona de juego en unidades de referencia.</summary>
    public static Vector2 Size => Root.sizeDelta;

    /// <summary>Triángulo blanco que apunta a la derecha (flechas del borde), creado una vez.</summary>
    public static Sprite Arrow {
        get {
            if (_arrow == null) {
                const int size = 32;
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
                for (var x = 0; x < size; x++) {
                    for (var y = 0; y < size; y++) {
                        // Estrecha y larga: con la base tan ancha como el alto, girada, una esquina de la base parecía la punta
                        var inside = x >= 2 && x <= 30 && Mathf.Abs(y - 15.5f) <= (30 - x) * 0.3f;
                        texture.SetPixel(x, y, inside ? Color.white : Color.clear);
                    }
                }

                texture.Apply();
                _arrow = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
            }

            return _arrow;
        }
    }
}
