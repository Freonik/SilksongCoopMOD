using System;
using System.Collections.Generic;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players;

/// <summary>
/// La oscuridad de las salas oscuras con un agujero de luz por jugador (como en HKMultiplayer). En el juego la oscuridad
/// es la <c>Vignette</c> de Hornet (<c>HeroController.vignette</c>): un sprite negro con un agujero a su alrededor,
/// dibujado encima de todo; un compañero fuera de ese agujero no se veía. Mientras haya compañeros en una sala oscura, la
/// <c>Vignette</c> no se dibuja y en su lugar va una malla del tamaño de la pantalla: en cada vértice, la oscuridad es la
/// menor entre la de la <c>Vignette</c> donde está y la misma centrada en cada compañero (su textura se lee una vez).
/// Así cada uno lleva su agujero, con la forma y el borde del juego. El agujero propio se mide desde la
/// <c>Vignette</c> y no desde Hornet, porque la cámara del caído la lleva al compañero que mira.
/// </summary>
internal sealed class PartnerDarkness {
    /// <summary>Vértices de la malla a lo ancho y a lo alto (el color se interpola entre ellos).</summary>
    private const int Columns = 72;

    private const int Rows = 42;

    /// <summary>Lo que la malla sobresale de la vista, por si la cámara se mueve dentro del frame.</summary>
    private const float Margin = 2f;

    /// <summary>
    /// Ancho máximo de la copia legible de la textura. La del juego mide 2048x1363: 11 MB leídos a saltos para ~3000
    /// vértices por jugador, con cuadros de hasta 13 ms. La malla tiene 72x42 vértices y la viñeta es un degradado suave:
    /// con 512 de ancho sobra.
    /// </summary>
    private const int MaxReadWidth = 512;

    private GameObject _object;
    private Mesh _mesh;
    private MeshRenderer _renderer;
    private Material _material;
    private readonly Vector3[] _vertices = new Vector3[Columns * Rows];
    private readonly Color32[] _colors = new Color32[Columns * Rows];

    /// <summary>Sprite de la <c>Vignette</c> leído y su alfa (copia legible de su trozo de textura).</summary>
    private Sprite _sprite;

    private Color32[] _texels;
    private int _width;
    private int _height;

    /// <summary>Lo que se dejó de dibujar (la <c>Vignette</c> y los rectángulos negros de su borde), para devolverlo.</summary>
    private SpriteRenderer _vignette;

    private readonly List<Renderer> _border = new();
    private bool _active;

    /// <summary>Desplazamiento de cada compañero respecto al caballero local en este frame.</summary>
    private readonly List<Vector2> _offsets = new();

    public bool Active => _active;

    /// <summary>
    /// El nivel de oscuridad que se ve ahora: el de la FSM de la viñeta («Darkness Level»), que cambian la sala al cargar y
    /// las zonas oscuras al entrar y salir. Sin esa FSM, el de la sala.
    /// </summary>
    private static int CurrentDarkness(HeroController hero, int sceneLevel) {
        try {
            var level = hero.vignetteFSM != null ? hero.vignetteFSM.FsmVariables.GetFsmInt("Darkness Level") : null;
            if (level != null) {
                return level.Value;
            }
        } catch (Exception) {
            // Sin la FSM de la viñeta: el de la sala
        }

        return sceneLevel;
    }

    /// <summary>
    /// Pone o quita la oscuridad con agujeros. <paramref name="partners"/>: posiciones de los compañeros que se ven en la
    /// sala. Llamar cada frame, después de mover los avatares.
    /// </summary>
    public void Update(HeroController hero, List<Vector3> partners) {
        var vignette = hero != null ? hero.vignette : null;
        // La textura se lee en cuanto hay Vignette, aunque no haga falta todavía: así su coste cae en la carga del mundo
        // y no en el primer cuadro con un compañero en una sala oscura (medio segundo parado en un PC de pruebas)
        if (vignette != null && vignette.sprite != null && vignette.sprite != _sprite) {
            var readStart = FrameCost.Now;
            Read(vignette.sprite);
            FrameCost.Probe("Darkness.Read", readStart);
        }

        var scene = GameManager.instance != null ? GameManager.instance.sm : null;
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        // La oscuridad de ahora, no la de la sala: una zona oscura (DarknessRegion) oscurece parte de una sala clara
        if (vignette == null || camera == null || scene == null || CurrentDarkness(hero, scene.darknessLevel) < 1 || partners.Count == 0 ||
            !vignette.enabled || !vignette.gameObject.activeInHierarchy || vignette.sprite == null ||
            !Read(vignette.sprite)) {
            Restore();
            return;
        }

        if (_vignette != vignette) {
            Restore();
            _vignette = vignette;
            _border.Clear();
            var border = vignette.transform.Find("Darkness Border");
            if (border != null) {
                _border.AddRange(border.GetComponentsInChildren<Renderer>(true));
            }
        }

        var prepareStart = FrameCost.Now;
        Prepare(vignette);
        FrameCost.Probe("Darkness.Prepare", prepareStart);
        _active = true;
        vignette.forceRenderingOff = true;
        foreach (var renderer in _border) {
            if (renderer != null) {
                renderer.forceRenderingOff = true;
            }
        }

        var center = (Vector2) vignette.transform.position;
        _offsets.Clear();
        foreach (var partner in partners) {
            _offsets.Add((Vector2) partner - center);
        }

        var fillStart = FrameCost.Now;
        Fill(vignette, camera);
        var fillMs = (FrameCost.Now - fillStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _fillFrames++;
        _fillTotalMs += fillMs;
        _fillWorstMs = Math.Max(_fillWorstMs, fillMs);
        FrameCost.Probe("Darkness.Fill", fillStart);
    }

    // Lo que tarda la malla mientras está puesta (para el registro, al quitarla)
    private int _fillFrames;
    private double _fillTotalMs;
    private double _fillWorstMs;

    /// <summary>Vuelve a dibujar la <c>Vignette</c> del juego y esconde la malla.</summary>
    public void Restore() {
        if (_active) {
            _active = false;
            if (_fillFrames > 0) {
                Log.Info($"Oscuridad con compañeros: {_fillFrames} cuadros, media {_fillTotalMs / _fillFrames:0.00} ms, máx. {_fillWorstMs:0.0} ms");
                _fillFrames = 0;
                _fillTotalMs = 0;
                _fillWorstMs = 0;
            }

            if (_vignette != null) {
                _vignette.forceRenderingOff = false;
            }

            foreach (var renderer in _border) {
                if (renderer != null) {
                    renderer.forceRenderingOff = false;
                }
            }
        }

        if (_renderer != null && _renderer.enabled) {
            _renderer.enabled = false;
        }
    }

    public void Destroy() {
        Restore();
        if (_object != null) {
            Object.Destroy(_object);
        }

        if (_mesh != null) {
            Object.Destroy(_mesh);
        }

        if (_material != null) {
            Object.Destroy(_material);
        }
    }

    /// <summary>Crea la malla la primera vez y le pone el material y el orden de dibujo de la <c>Vignette</c>.</summary>
    private void Prepare(SpriteRenderer vignette) {
        if (_object == null) {
            _object = new GameObject("SilksongCoop oscuridad con compañeros");
            Object.DontDestroyOnLoad(_object);
            _mesh = new Mesh { name = "Oscuridad" };
            _mesh.MarkDynamic();
            var triangles = new int[(Columns - 1) * (Rows - 1) * 6];
            var t = 0;
            for (var row = 0; row < Rows - 1; row++) {
                for (var column = 0; column < Columns - 1; column++) {
                    var i = row * Columns + column;
                    triangles[t++] = i;
                    triangles[t++] = i + Columns;
                    triangles[t++] = i + 1;
                    triangles[t++] = i + 1;
                    triangles[t++] = i + Columns;
                    triangles[t++] = i + Columns + 1;
                }
            }

            _mesh.vertices = _vertices;
            _mesh.colors32 = _colors;
            _mesh.triangles = triangles;
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
        }

        if (_material == null) {
            // El de la Vignette (Sprites/Default): tiñe con el color de cada vértice; la textura, blanca
            _material = new Material(vignette.sharedMaterial) { mainTexture = Texture2D.whiteTexture };
            _renderer.sharedMaterial = _material;
        }

        _object.layer = vignette.gameObject.layer;
        _renderer.sortingLayerID = vignette.sortingLayerID;
        _renderer.sortingOrder = vignette.sortingOrder;
        if (!_renderer.enabled) {
            _renderer.enabled = true;
        }
    }

    /// <summary>Coloca la malla sobre lo que ve la cámara (en la profundidad de la Vignette) y calcula su oscuridad.</summary>
    private void Fill(SpriteRenderer vignette, Camera camera) {
        var transform = vignette.transform;
        var z = transform.position.z;
        var distance = z - camera.transform.position.z;
        var min = camera.ViewportToWorldPoint(new Vector3(0f, 0f, distance));
        var max = camera.ViewportToWorldPoint(new Vector3(1f, 1f, distance));
        min.x -= Margin;
        min.y -= Margin;
        max.x += Margin;
        max.y += Margin;

        // Coordenadas de textura (u, v) de un punto del mundo: lineales en x e y, así que se precalculan una vez por cuadro.
        // Antes, cada muestra multiplicaba la matriz y mezclaba colores enteros: ~1 ms por cuadro con un compañero
        var m = transform.worldToLocalMatrix;
        var bounds = _sprite.bounds;
        var invWidth = 1f / bounds.size.x;
        var invHeight = 1f / bounds.size.y;
        var ux = m.m00 * invWidth;
        var uy = m.m01 * invWidth;
        var u0 = (m.m02 * z + m.m03 - bounds.min.x) * invWidth;
        var vx = m.m10 * invHeight;
        var vy = m.m11 * invHeight;
        var v0 = (m.m12 * z + m.m13 - bounds.min.y) * invHeight;
        var partners = _offsets.Count;
        if (_offsetU.Length < partners) {
            _offsetU = new float[partners];
            _offsetV = new float[partners];
        }

        for (var k = 0; k < partners; k++) {
            var offset = _offsets[k];
            _offsetU[k] = ux * offset.x + uy * offset.y;
            _offsetV[k] = vx * offset.x + vy * offset.y;
        }

        var tint = vignette.color;
        for (var row = 0; row < Rows; row++) {
            var y = Mathf.Lerp(min.y, max.y, row / (float) (Rows - 1));
            for (var column = 0; column < Columns; column++) {
                var x = Mathf.Lerp(min.x, max.x, column / (float) (Columns - 1));
                var u = ux * x + uy * y + u0;
                var v = vx * x + vy * y + v0;

                // La menor oscuridad entre el agujero propio y el de cada compañero (se compara el alfa; el color, del elegido)
                var bestU = u;
                var bestV = v;
                var bestAlpha = AlphaAt(u, v);
                for (var k = 0; k < partners; k++) {
                    var otherU = u - _offsetU[k];
                    var otherV = v - _offsetV[k];
                    var alpha = AlphaAt(otherU, otherV);
                    if (alpha < bestAlpha) {
                        bestAlpha = alpha;
                        bestU = otherU;
                        bestV = otherV;
                    }
                }

                var darkest = Sample(bestU, bestV);
                var index = row * Columns + column;
                _vertices[index] = new Vector3(x, y, z);
                _colors[index] = new Color32((byte) (darkest.r * tint.r), (byte) (darkest.g * tint.g),
                    (byte) (darkest.b * tint.b), (byte) (darkest.a * tint.a));
            }
        }

        var upload = FrameCost.Now;
        _mesh.vertices = _vertices;
        _mesh.colors32 = _colors;
        _mesh.RecalculateBounds();
        FrameCost.Probe("Darkness.Upload", upload);
    }

    private float[] _offsetU = new float[4];
    private float[] _offsetV = new float[4];

    /// <summary>Alfa (0–255) de la Vignette en (u, v) con mezcla bilineal; fuera de su sprite, opaco.</summary>
    private float AlphaAt(float u, float v) {
        if (u < 0f || u > 1f || v < 0f || v > 1f) {
            return 255f;
        }

        var fx = u * (_width - 1);
        var fy = v * (_height - 1);
        var x0 = (int) fx;
        var y0 = (int) fy;
        var x1 = x0 + 1 < _width ? x0 + 1 : _width - 1;
        var y1 = y0 + 1 < _height ? y0 + 1 : _height - 1;
        var tx = fx - x0;
        var ty = fy - y0;
        var row0 = y0 * _width;
        var row1 = y1 * _width;
        float a00 = _texels[row0 + x0].a, a10 = _texels[row0 + x1].a, a01 = _texels[row1 + x0].a, a11 = _texels[row1 + x1].a;
        var bottom = a00 + (a10 - a00) * tx;
        var top = a01 + (a11 - a01) * tx;
        return bottom + (top - bottom) * ty;
    }

    /// <summary>Color de la Vignette en (u, v); fuera de su sprite, negro (lo tapan sus bordes).</summary>
    private Color32 Sample(float u, float v) {
        if (u < 0f || u > 1f || v < 0f || v > 1f) {
            return new Color32(0, 0, 0, 255);
        }

        var fx = u * (_width - 1);
        var fy = v * (_height - 1);
        var x0 = (int) fx;
        var y0 = (int) fy;
        var x1 = Mathf.Min(x0 + 1, _width - 1);
        var y1 = Mathf.Min(y0 + 1, _height - 1);
        var tx = fx - x0;
        var ty = fy - y0;
        var bottom = Color32.Lerp(_texels[y0 * _width + x0], _texels[y0 * _width + x1], tx);
        var top = Color32.Lerp(_texels[y1 * _width + x0], _texels[y1 * _width + x1], tx);
        return Color32.Lerp(bottom, top, ty);
    }

    /// <summary>
    /// Copia legible del trozo de textura del sprite (la del juego no se puede leer desde el código: se pasa por una
    /// RenderTexture). Una vez por sprite. Solo se copia el trozo del sprite y se lee sin esperar a la tarjeta gráfica
    /// (<see cref="AsyncGPUReadback"/>): copiar el atlas entero y leerlo con <c>ReadPixels</c> paraba el juego hasta 3 s al
    /// entrar en una sala oscura. Mientras llega, se ve la oscuridad del juego.
    /// </summary>
    private bool Read(Sprite sprite) {
        if (sprite == _sprite) {
            return _texels != null;
        }

        _sprite = sprite;
        _texels = null;
        var texture = sprite.texture;
        var rect = sprite.textureRect;
        var scale = Mathf.Min(1f, MaxReadWidth / Mathf.Max(1f, rect.width));
        var width = Mathf.Max(1, (int) (rect.width * scale));
        var height = Mathf.Max(1, (int) (rect.height * scale));
        var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var released = false;
        void Release() {
            if (!released) {
                released = true;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        try {
            // Solo el trozo del sprite: escala y desplazamiento en coordenadas de la textura
            Graphics.Blit(texture, target, new Vector2(rect.width / texture.width, rect.height / texture.height),
                new Vector2(rect.x / texture.width, rect.y / texture.height));
            if (!SystemInfo.supportsAsyncGPUReadback) {
                ReadNow(sprite, target, width, height);
                Release();
                return _texels != null;
            }

            AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32, request => {
                Release();
                if (sprite != _sprite) {
                    return;
                }

                if (request.hasError) {
                    Log.Warn($"Oscuridad con compañeros: no se pudo leer {sprite.name}");
                    return;
                }

                _width = width;
                _height = height;
                _texels = request.GetData<Color32>().ToArray();
                Log.Info($"Oscuridad con compañeros: leída la textura {sprite.name} ({width}x{height})");
            });
        } catch (Exception e) {
            Release();
            Log.Warn($"Oscuridad con compañeros: no se pudo leer {sprite.name}: {e.Message}");
        }

        return _texels != null;
    }

    /// <summary>Lectura en el momento, para las tarjetas que no leen sin esperar.</summary>
    private void ReadNow(Sprite sprite, RenderTexture target, int width, int height) {
        var previous = RenderTexture.active;
        try {
            RenderTexture.active = target;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            _width = width;
            _height = height;
            _texels = copy.GetPixels32();
            Object.Destroy(copy);
            Log.Info($"Oscuridad con compañeros: leída la textura {sprite.name} ({width}x{height}, en el momento)");
        } finally {
            RenderTexture.active = previous;
        }
    }
}
