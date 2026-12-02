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

    public RemoteAvatar(string name, HeroController hero, Font font) {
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

        if (font != null) {
            _label = new GameObject("Nombre");
            _label.transform.SetParent(_root.transform, false);
            _label.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            var text = _label.AddComponent<TextMesh>();
            text.font = font;
            text.text = name;
            text.fontSize = 48;
            text.characterSize = 0.1f;
            text.anchor = TextAnchor.LowerCenter;
            text.alignment = TextAlignment.Center;
            text.color = new Color(1f, 1f, 1f, 0.85f);
            var labelRenderer = _label.GetComponent<MeshRenderer>();
            labelRenderer.sharedMaterial = font.material;
            if (heroRenderer != null) {
                labelRenderer.sortingLayerID = heroRenderer.sortingLayerID;
                labelRenderer.sortingOrder = heroRenderer.sortingOrder + 10;
            }
        }

        _root.transform.position = heroTransform.position;
    }

    /// <summary>Profundidad extra respecto al jugador local: el propio queda delante si se solapan.</summary>
    private const float BehindLocal = 0.0005f;

    public Vector3 Position => _root.transform.position;

    public bool Visible => _visible;

    /// <summary>El transform volteado del sprite: equivale a la raíz de Hornet (de él cuelgan las copias del espejo).</summary>
    public Transform Body => _spriteTransform;

    private static readonly int FlashAmountId = Shader.PropertyToID("_FlashAmount");
    private static readonly int FlashColorId = Shader.PropertyToID("_FlashColor");
    private MaterialPropertyBlock _flashBlock;
    private bool _flashing;

    /// <summary>El color lo manda el espejo (parpadeos y tintes exactos): el parpadeo propio se apaga.</summary>
    private bool _externalLook;

    /// <summary>Color y destello del sprite principal tal como se ven en el PC de su jugador.</summary>
    public void SetMainLook(Color32 color, float flash, Color flashColor) {
        _externalLook = true;
        _pulsing = false;
        _sprite.color = color;
        if (flash > 0f || _flashing) {
            _flashBlock ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_flashBlock);
            _flashBlock.SetFloat(FlashAmountId, flash);
            _flashBlock.SetColor(FlashColorId, flashColor);
            _renderer.SetPropertyBlock(_flashBlock);
            _flashing = flash > 0f;
        }
    }

    /// <summary>Dibuja el estado (ya interpolado). <paramref name="z"/> es la profundidad de Hornet local.</summary>
    public void Apply(in PlayerSnapshot state, HeroSprites sprites, float z) {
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

        var collection = sprites.Get(state.Collection);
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
