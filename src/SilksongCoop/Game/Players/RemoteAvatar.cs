using System.Diagnostics;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Lo que se ve de un jugador remoto en la sala: su sprite (los mismos sprites de Hornet, sin física ni colisión, y sin
/// la etiqueta Player ni componentes de héroe: así ningún disparador de la sala la cuenta como jugador) y su nombre
/// encima. La raíz no se voltea para que el nombre no salga al revés; se voltea el sprite.
/// </summary>
internal sealed class RemoteAvatar {
    private readonly GameObject _root;
    private readonly Transform _spriteTransform;
    private readonly tk2dSprite _sprite;
    private readonly MeshRenderer _renderer;
    private readonly float _scale;
    private readonly GameObject _label;

    private tk2dSpriteCollectionData _collection;
    private int _spriteId = -1;
    private bool _facingRight;
    private bool _visible = true;
    private bool _nameVisible = true;

    /// <summary>Parpadeo de invulnerabilidad: va y vuelve entre su color y uno medio transparente.</summary>
    private readonly Color _normalColor;

    private static readonly Color InvulnerableColor = new(1f, 1f, 1f, 0.5f);
    private const float PulseDuration = 0.3f;
    private bool _pulsing;
    private bool _pulseReverse;
    private float _pulseTime;

    /// <summary>Lo que tardaron el sprite y el nombre de la última marioneta creada (para el registro, si tarda).</summary>
    public static string LastBuild { get; private set; } = string.Empty;

    public RemoteAvatar(string name, HeroController hero, Font font) {
        var start = Stopwatch.GetTimestamp();
        _root = new GameObject($"SilksongCoop jugador remoto {name}");
        Object.DontDestroyOnLoad(_root);

        var heroTransform = hero.transform;
        _scale = Mathf.Abs(heroTransform.localScale.x);
        var heroSprite = hero.GetComponent<tk2dSprite>();
        var heroRenderer = hero.GetComponent<MeshRenderer>();

        var spriteObject = new GameObject("Sprite");
        // Capa por defecto, no la del héroe: las regiones y disparadores de la sala filtran por la capa del héroe
        _spriteTransform = spriteObject.transform;
        _spriteTransform.SetParent(_root.transform, false);
        _spriteTransform.localScale = new Vector3(_scale, Mathf.Abs(heroTransform.localScale.y), 1f);
        _sprite = spriteObject.AddComponent<tk2dSprite>();
        _sprite.SetSprite(heroSprite.Collection, heroSprite.spriteId);
        _normalColor = _sprite.color;
        _renderer = spriteObject.GetComponent<MeshRenderer>();
        if (heroRenderer != null) {
            // Mismo orden de dibujo que Hornet local (con uno menor quedaría detrás de capas del escenario)
            _renderer.sortingLayerID = heroRenderer.sortingLayerID;
            _renderer.sortingOrder = heroRenderer.sortingOrder;
        }

        var spriteDone = Stopwatch.GetTimestamp();
        if (font != null) {
            _label = NewLabel(name, font);
            _label.transform.SetParent(_root.transform, false);
            _label.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            var labelRenderer = _label.GetComponent<MeshRenderer>();
            if (heroRenderer != null) {
                labelRenderer.sortingLayerID = heroRenderer.sortingLayerID;
                labelRenderer.sortingOrder = heroRenderer.sortingOrder + 10;
            }
        }

        _root.transform.position = heroTransform.position;
        var msPerTick = 1000.0 / Stopwatch.Frequency;
        LastBuild = $"sprite {(spriteDone - start) * msPerTick:0.0}, nombre {(Stopwatch.GetTimestamp() - spriteDone) * msPerTick:0.0}";
    }

    /// <summary>El nombre sobre la marioneta: un TextMesh con la letra de los títulos.</summary>
    private static GameObject NewLabel(string name, Font font) {
        var label = new GameObject("Nombre");
        var text = label.AddComponent<TextMesh>();
        text.font = font;
        text.text = name;
        text.fontSize = 48;
        text.characterSize = 0.1f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(1f, 1f, 1f, 0.85f);
        label.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        return label;
    }

    /// <summary>
    /// Prepara las letras de esos nombres como lo hará la marioneta, con un nombre que se borra al momento. La primera vez
    /// que el juego dibuja esa letra a ese tamaño tarda cientos de ms (carga sus letras de reserva): mejor durante una
    /// carga, con la pantalla en negro, que cuando aparece el compañero. Devuelve lo que tardó, en ms.
    /// </summary>
    public static double WarmLabel(string names, Font font) {
        var start = Stopwatch.GetTimestamp();
        var label = NewLabel(names, font);
        label.SetActive(false);
        Object.Destroy(label);
        return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }

    /// <summary>Profundidad extra respecto al jugador local: el propio queda delante si se solapan.</summary>
    private const float BehindLocal = 0.0005f;

    public Vector3 Position => _root.transform.position;

    /// <summary>Raíz de la marioneta: de ella cuelgan su sprite y las copias del espejo (para las skins).</summary>
    public GameObject Root => _root;

    public bool Visible => _visible;

    /// <summary>El transform volteado del sprite: equivale a la raíz de Hornet (de él cuelgan las copias del espejo).</summary>
    public Transform Body => _spriteTransform;

    /// <summary>Sprite principal (el espejo le pone el color, el material y los destellos de su jugador).</summary>
    public tk2dSprite MainSprite => _sprite;

    public MeshRenderer MainRenderer => _renderer;

    /// <summary>
    /// El aspecto lo manda el espejo (parpadeos, tintes y destellos exactos): el parpadeo propio se apaga. Al soltarlo
    /// vuelve el color normal.
    /// </summary>
    public bool ExternalLook {
        get => _externalLook;
        set {
            if (value == _externalLook) {
                return;
            }

            _externalLook = value;
            _pulsing = false;
            _sprite.color = _normalColor;
        }
    }

    private bool _externalLook;

    /// <summary>Dibuja el estado (ya interpolado). <paramref name="z"/> es la profundidad de Hornet local.</summary>
    public void Apply(in PlayerSnapshot state, float z) {
        _root.transform.position = new Vector3(state.X, state.Y, z + BehindLocal);

        if (state.FacingRight != _facingRight) {
            _facingRight = state.FacingRight;
            // El sprite de Hornet mira a la izquierda: escala negativa = mira a la derecha (HeroController.FaceRight)
            var scale = _spriteTransform.localScale;
            scale.x = _facingRight ? -_scale : _scale;
            _spriteTransform.localScale = scale;
        }

        if (state.Visible != _visible) {
            _visible = state.Visible;
            _renderer.enabled = _visible;
        }

        var collection = Visuals.VisualAssets.FindCollection(state.Collection);
        if (collection != null && (collection != _collection || state.SpriteId != _spriteId) &&
            state.SpriteId < collection.spriteDefinitions.Length) {
            _collection = collection;
            _spriteId = state.SpriteId;
            _sprite.SetSprite(collection, state.SpriteId);
        }

        UpdatePulse(state.Invulnerable);
    }

    private void UpdatePulse(bool invulnerable) {
        if (_externalLook) {
            return;
        }

        if (!invulnerable) {
            if (_pulsing) {
                _pulsing = false;
                _sprite.color = _normalColor;
            }

            return;
        }

        if (!_pulsing) {
            _pulsing = true;
            _pulseReverse = false;
            _pulseTime = 0f;
        }

        _pulseTime += _pulseReverse ? -Time.deltaTime : Time.deltaTime;
        if (_pulseTime > PulseDuration) {
            _pulseTime = PulseDuration;
            _pulseReverse = true;
        } else if (_pulseTime < 0f) {
            _pulseTime = 0f;
            _pulseReverse = false;
        }

        _sprite.color = Color.Lerp(_normalColor, InvulnerableColor, _pulseTime / PulseDuration);
    }

    /// <summary>Muestra u oculta el nombre (se oculta si su Hornet no se ve).</summary>
    public void SetNameVisible(bool visible) {
        if (visible == _nameVisible || _label == null) {
            return;
        }

        _nameVisible = visible;
        _label.SetActive(visible);
    }

    public void Destroy() {
        if (_root != null) {
            Object.Destroy(_root);
        }
    }
}
