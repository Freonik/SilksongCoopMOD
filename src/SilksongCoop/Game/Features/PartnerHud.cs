using GlobalEnums;
using SilksongCoop.Game.Players;
using SilksongCoop.Session;
using SilksongCoop.UI;
using TeamCherry.Localization;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// HUD de los compañeros, con uGUI y el estilo del juego:
/// <list type="bullet">
/// <item>En la esquina superior derecha, alineado a la derecha y uno debajo de otro: su nombre con la letra del juego,
/// debajo sus máscaras (los sprites del HUD del juego, a unos 2/3 del tamaño de las propias, también las azules), una
/// fila corta de trozos de seda y, debajo, su estado (caída, en pausa, en un banco, o la zona si está en otra).</item>
/// <item>Sus máscaras sobre su cabeza (más o menos la mitad que las del HUD), encima de su nombre, unos segundos cuando le
/// cambia la vida.</item>
/// <item>Flechas en el borde de la pantalla hacia los compañeros de la sala que no se ven.</item>
/// </list>
/// Se esconde con el HUD del juego (menús, pausa, cinemáticas, inventario). Todo se crea al principio; cada frame solo se
/// mueve y se enciende o apaga, y los textos se rehacen solo al cambiar.
/// </summary>
internal sealed class PartnerHud {
    private const int MaxPartners = 3;
    private const int MaxMasks = 20;
    private const int MaxSilk = 20;
    private const int MaxArrows = 6;

    /// <summary>Lo que se ven sus máscaras sobre su cabeza tras cambiarle la vida.</summary>
    private const float OverheadSeconds = 3f;

    /// <summary>Alto de las máscaras del mini-HUD (unos 2/3 de las del HUD propio, ~48 a 1080 de alto) y de las de encima.</summary>
    private const float MaskHeight = 58f;

    private const float SmallMaskHeight = 44f;

    /// <summary>Alto de los trozos de seda.</summary>
    private const float SilkHeight = 30f;

    /// <summary>Separación con el borde de la pantalla (como el HUD propio) y entre compañeros.</summary>
    private static readonly Vector2 Margin = new(64f, 52f);

    private const float SlotHeight = 160f;

    /// <summary>Sobre la cabeza del compañero (el nombre queda a 1,6 por debajo).</summary>
    private const float OverheadOffset = 2.6f;

    /// <summary>Zona de las salas de paso (cinemáticas del juego): no se muestra.</summary>
    private const ushort NoZone = (ushort) MapZone.NONE;

    private static readonly Color DimMask = new(0.35f, 0.35f, 0.4f, 0.6f);
    private static readonly Color BlueTint = new(0.45f, 0.75f, 1f, 1f);
    private static readonly Color SilkOff = new(0.12f, 0.12f, 0.16f, 0.7f);

    // Claves del texto de estado (la zona va como su número, así que las claves especiales son negativas)
    private const int StatusNone = -1;
    private const int StatusDown = -10;
    private const int StatusPaused = -11;
    private const int StatusBench = -12;

    /// <summary>Fila de máscaras ya creada (se encienden las que hacen falta).</summary>
    private sealed class MaskRow {
        public RectTransform Root;
        public readonly Image[] Masks = new Image[MaxMasks];

        /// <summary>Alto de cada máscara; el ancho sale de la proporción del sprite.</summary>
        public float Height;

        /// <summary>Alineadas a la derecha de su raíz (mini-HUD) o centradas en ella (sobre la cabeza).</summary>
        public bool AlignRight;

        /// <summary>Ancho total de la fila dibujada.</summary>
        public float Width;

        // Lo último dibujado
        public int Health = -1;
        public int Max = -1;
        public int Blue = -1;
    }

    /// <summary>Fila de trozos de seda ya creada.</summary>
    private sealed class SilkRow {
        public RectTransform Root;
        public readonly Image[] Chunks = new Image[MaxSilk];

        // Lo último dibujado
        public int Silk = -1;
        public int Max = -1;
    }

    private sealed class Slot {
        public ushort Id;
        public RectTransform Panel;
        public Text Name;
        public Text Status;
        public MaskRow Masks;
        public MaskRow Overhead;
        public SilkRow Silk;
        public string ShownName;
        public int StatusKey = StatusNone - 1;

        /// <summary>Idioma con el que se escribió el estado: al cambiarlo se vuelve a escribir.</summary>
        public LanguageCode StatusLanguage;

        // Para saber cuándo le cambia la vida (y enseñar las máscaras sobre su cabeza)
        public int SeenHealth = -1;
        public int SeenMax = -1;
        public int SeenBlue = -1;
        public float HealthChangedAt = -100f;
    }

    private sealed class Arrow {
        public RectTransform Root;
        public RectTransform Pointer;
        public Text Label;
        public string ShownLabel;
    }

    private readonly Slot[] _slots = new Slot[MaxPartners];
    private readonly Arrow[] _arrows = new Arrow[MaxArrows];
    private RectTransform _root;
    private bool _visible;
    private GameSession _session;
    private PartnerVitals _vitals;
    private PlayerSync _players;

    public void Attach(GameSession session, PartnerVitals vitals, PlayerSync players) {
        _session = session;
        _vitals = vitals;
        _players = players;
    }

    /// <summary>Al salir de la partida se esconde y se destruye lo creado (la siguiente sesión lo rehace).</summary>
    public void Detach() {
        _session = null;
        _vitals = null;
        _players = null;
        _visible = false;
        if (_root != null) {
            Object.Destroy(_root.gameObject);
            _root = null;
        }

        for (var i = 0; i < MaxPartners; i++) {
            _slots[i] = null;
        }

        for (var i = 0; i < MaxArrows; i++) {
            _arrows[i] = null;
        }
    }

    private void Build() {
        _root = CoopHudCanvas.NewGroup("Compañeros");
        _root.anchorMin = Vector2.zero;
        _root.anchorMax = Vector2.one;
        _root.offsetMin = _root.offsetMax = Vector2.zero;
        for (var i = 0; i < MaxPartners; i++) {
            var slot = new Slot();
            slot.Panel = CoopHudCanvas.NewGroup($"Compañero {i + 1}", _root);
            slot.Panel.anchorMin = slot.Panel.anchorMax = Vector2.one;
            slot.Panel.anchoredPosition = new Vector2(-Margin.x, -Margin.y - i * SlotHeight);

            slot.Name = CoopHudCanvas.NewText("Nombre", slot.Panel, 30, TextAnchor.MiddleRight, title: true);
            slot.Name.rectTransform.pivot = new Vector2(1f, 0.5f);
            slot.Name.rectTransform.anchoredPosition = new Vector2(0f, -18f);

            slot.Masks = NewMaskRow(slot.Panel, MaskHeight, alignRight: true);
            slot.Masks.Root.anchoredPosition = new Vector2(0f, -62f);

            slot.Silk = NewSilkRow(slot.Panel);
            slot.Silk.Root.anchoredPosition = new Vector2(0f, -108f);

            slot.Status = CoopHudCanvas.NewText("Estado", slot.Panel, 24, TextAnchor.MiddleRight);
            slot.Status.rectTransform.pivot = new Vector2(1f, 0.5f);
            slot.Status.rectTransform.anchoredPosition = new Vector2(0f, -138f);
            slot.Status.color = new Color(1f, 1f, 1f, 0.8f);

            slot.Overhead = NewMaskRow(_root, SmallMaskHeight, alignRight: false);
            slot.Overhead.Root.anchorMin = slot.Overhead.Root.anchorMax = Vector2.zero;
            slot.Overhead.Root.gameObject.SetActive(false);
            slot.Panel.gameObject.SetActive(false);
            _slots[i] = slot;
        }

        for (var i = 0; i < MaxArrows; i++) {
            var arrow = new Arrow { Root = CoopHudCanvas.NewGroup($"Flecha {i + 1}", _root) };
            var pointer = CoopHudCanvas.NewImage("Punta", arrow.Root, CoopHudCanvas.Arrow, new Vector2(36f, 36f),
                new Color(1f, 1f, 1f, 0.9f));
            arrow.Pointer = pointer.rectTransform;
            arrow.Label = CoopHudCanvas.NewText("Nombre", arrow.Root, 24, TextAnchor.MiddleCenter);
            arrow.Root.gameObject.SetActive(false);
            _arrows[i] = arrow;
        }

        _root.gameObject.SetActive(false);
    }

    private static MaskRow NewMaskRow(RectTransform parent, float height, bool alignRight) {
        var row = new MaskRow { Root = CoopHudCanvas.NewGroup("Máscaras", parent), Height = height, AlignRight = alignRight };
        for (var i = 0; i < MaxMasks; i++) {
            var mask = CoopHudCanvas.NewImage($"Máscara {i + 1}", row.Root, HudSprites.FullMask, new Vector2(height, height),
                Color.white);
            mask.preserveAspect = false;
            mask.gameObject.SetActive(false);
            row.Masks[i] = mask;
        }

        return row;
    }

    private static SilkRow NewSilkRow(RectTransform parent) {
        var row = new SilkRow { Root = CoopHudCanvas.NewGroup("Seda", parent) };
        for (var i = 0; i < MaxSilk; i++) {
            var chunk = CoopHudCanvas.NewImage($"Seda {i + 1}", row.Root, HudSprites.SilkChunk,
                new Vector2(SilkHeight, SilkHeight), Color.white);
            chunk.preserveAspect = false;
            chunk.gameObject.SetActive(false);
            row.Chunks[i] = chunk;
        }

        return row;
    }

    private void SetVisible(bool visible) {
        if (_visible == visible) {
            return;
        }

        _visible = visible;
        if (_root != null) {
            _root.gameObject.SetActive(visible);
        }
    }

    /// <summary>Llamar en LateUpdate, después de dibujar a los remotos.</summary>
    public void Update(string scene) {
        var gm = GameManager.instance;
        var playing = _session != null && scene.Length > 0 && gm != null && !gm.isPaused &&
                      gm.GameState == GameState.PLAYING && HeroController.instance != null &&
                      !CoopHudCanvas.GameHudHidden();
        if (!playing) {
            // Con la pantalla a negro se arma ya: la primera vez eran ~8 ms en un cuadro de juego
            if (_root == null && _session != null && gm != null && (gm.IsInSceneTransition || gm.GameState == GameState.LOADING) &&
                HudSprites.TryLoad()) {
                Build();
                _root.gameObject.SetActive(false);
                _visible = false;
            }

            SetVisible(false);
            return;
        }

        if (_root == null) {
            if (!HudSprites.TryLoad()) {
                return;
            }

            Build();
        }

        CoopHudCanvas.Sync();
        SetVisible(true);
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        var localZone = (ushort) gm.GetCurrentMapZoneEnum();
        var slotIndex = 0;
        var showHealth = HostSettings.ShowPartnerHealth;
        foreach (var member in _session.Players) {
            if (member.Id == _session.LocalId || slotIndex >= MaxPartners) {
                continue;
            }

            // Sin «Vida del compañero» no sale su marco ni sus máscaras sobre la cabeza
            if (showHealth) {
                UpdateSlot(_slots[slotIndex++], member, scene, localZone, camera);
            }
        }

        for (var i = slotIndex; i < MaxPartners; i++) {
            HideSlot(_slots[i]);
        }

        UpdateArrows(scene, HostSettings.ShowArrows, camera);
    }

    private static void HideSlot(Slot slot) {
        if (slot.Panel.gameObject.activeSelf) {
            slot.Panel.gameObject.SetActive(false);
        }

        if (slot.Overhead.Root.gameObject.activeSelf) {
            slot.Overhead.Root.gameObject.SetActive(false);
        }

        slot.Id = 0;
    }

    private void UpdateSlot(Slot slot, SessionPlayer member, string scene, ushort localZone, Camera camera) {
        var vitals = _vitals != null ? _vitals.Get(member.Id) : null;
        if (slot.Id != member.Id) {
            slot.Id = member.Id;
            slot.ShownName = null;
            slot.StatusKey = StatusNone - 1;
            slot.SeenHealth = slot.SeenMax = slot.SeenBlue = -1;
            slot.HealthChangedAt = -100f;
            slot.Masks.Health = slot.Overhead.Health = -1;
            slot.Silk.Silk = -1;
        }

        if (!slot.Panel.gameObject.activeSelf) {
            slot.Panel.gameObject.SetActive(true);
        }

        if (!ReferenceEquals(slot.ShownName, member.Name)) {
            slot.ShownName = member.Name;
            slot.Name.text = member.Name;
        }

        // Estado: caída, en pausa, en un banco, o la zona si está en otra (el texto solo se rehace al cambiar)
        var dead = vitals != null && vitals.Dead;
        var elsewhere = member.Scene != scene;
        // En pausa se dice aunque esté en la misma sala: su Hornet se queda quieta y parecía que se había trabado
        // Con revivir apagado no hay caídos: quien está en el suelo muere de verdad y vuelve en un momento
        var statusKey = dead ? (HostSettings.ReviveEnabled ? StatusDown : StatusNone)
            : vitals != null && vitals.Paused ? StatusPaused
            : vitals != null && vitals.AtBench ? StatusBench
            // Sin zona (salas de paso como las cinemáticas del juego): nada, no "en None"
            : vitals != null && elsewhere && vitals.Zone != localZone && vitals.Zone != NoZone ? vitals.Zone
            : StatusNone;
        // El texto también depende del idioma: sin esto se quedaba en el de antes del cambio
        var language = Lang.Current;
        if (statusKey != slot.StatusKey || language != slot.StatusLanguage) {
            slot.StatusKey = statusKey;
            slot.StatusLanguage = language;
            slot.Status.text = statusKey switch {
                StatusDown => Lang.T("caída", "down"),
                StatusPaused => Lang.T("en pausa", "paused"),
                StatusBench => Lang.T("en un banco", "resting at a bench"),
                >= 0 => Lang.F("en {0}", "in {0}", Zones.Name((ushort) statusKey)),
                _ => string.Empty
            };
        }

        if (vitals == null) {
            SetMasks(slot.Masks, 0, 0, 0);
            SetSilk(slot.Silk, 0, 0);
            return;
        }

        var health = dead ? 0 : vitals.Health;
        var blue = dead ? 0 : vitals.Blue;
        SetMasks(slot.Masks, health, vitals.MaxHealth, blue);
        SetSilk(slot.Silk, vitals.Silk, vitals.SilkMax);

        // Cuándo le cambió la vida (la primera lectura no cuenta: no es un cambio)
        if (health != slot.SeenHealth || vitals.MaxHealth != slot.SeenMax || blue != slot.SeenBlue) {
            if (slot.SeenHealth >= 0) {
                slot.HealthChangedAt = Time.unscaledTime;
            }

            slot.SeenHealth = health;
            slot.SeenMax = vitals.MaxHealth;
            slot.SeenBlue = blue;
        }

        // Sobre su cabeza, unos segundos tras cambiarle la vida
        var point = Vector2.zero;
        var overhead = !dead && camera != null && Time.unscaledTime - slot.HealthChangedAt < OverheadSeconds &&
                       member.Scene == scene && _players.TryGetAvatarPosition(member.Id, out var position) &&
                       CoopHudCanvas.WorldToCanvas(camera, position + new Vector3(0f, OverheadOffset, 0f), out point);
        if (overhead != slot.Overhead.Root.gameObject.activeSelf) {
            slot.Overhead.Root.gameObject.SetActive(overhead);
        }

        if (overhead) {
            slot.Overhead.Root.anchoredPosition = point;
            SetMasks(slot.Overhead, health, vitals.MaxHealth, blue);
        }
    }

    /// <summary>Al cambiar los sprites se vuelven a poner.</summary>
    public void RefreshSprites() {
        foreach (var slot in _slots) {
            if (slot != null) {
                slot.Masks.Health = slot.Overhead.Health = -1;
                slot.Silk.Silk = -1;
            }
        }
    }

    /// <summary>Máscaras llenas, huecos de las perdidas y azules detrás. Solo cambia lo que cambió.</summary>
    private static void SetMasks(MaskRow row, int health, int max, int blue) {
        if (row.Health == health && row.Max == max && row.Blue == blue) {
            return;
        }

        row.Health = health;
        row.Max = max;
        row.Blue = blue;
        var total = Mathf.Min(max + blue, MaxMasks);
        var width = row.Height * HudSprites.FullAspect;
        var step = width + row.Height * 0.12f;
        row.Width = total > 0 ? step * total - (step - width) : 0f;
        for (var i = 0; i < MaxMasks; i++) {
            var mask = row.Masks[i];
            var active = i < total;
            if (mask.gameObject.activeSelf != active) {
                mask.gameObject.SetActive(active);
            }

            if (!active) {
                continue;
            }

            // Desde la izquierda de la fila; centro de cada máscara
            var x = i * step + width / 2f - (row.AlignRight ? row.Width : row.Width / 2f);
            mask.rectTransform.anchoredPosition = new Vector2(x, 0f);
            if (i >= max) {
                // Azules: la del juego si existe; si no, la normal teñida
                HudSprites.Apply(mask, HudSprites.BlueMask != null ? HudSprites.Kind.Blue : HudSprites.Kind.Full, row.Height);
                mask.color = HudSprites.BlueMask != null ? Color.white : BlueTint;
            } else if (i < health) {
                HudSprites.Apply(mask, HudSprites.Kind.Full, row.Height);
                mask.color = Color.white;
            } else {
                HudSprites.Apply(mask, HudSprites.EmptyMask != null ? HudSprites.Kind.Empty : HudSprites.Kind.Full, row.Height);
                mask.color = HudSprites.EmptyMask != null ? Color.white : DimMask;
            }
        }
    }

    /// <summary>Un trozo de seda por cada punto de seda máxima: encendidos hasta la seda actual y oscuros los demás.</summary>
    private static void SetSilk(SilkRow row, int silk, int max) {
        if (row.Silk == silk && row.Max == max) {
            return;
        }

        row.Silk = silk;
        row.Max = max;
        var total = Mathf.Clamp(max, 0, MaxSilk);
        var step = SilkHeight * HudSprites.SilkAspect + 4f;
        var width = step * total;
        for (var i = 0; i < MaxSilk; i++) {
            var chunk = row.Chunks[i];
            var active = i < total;
            if (chunk.gameObject.activeSelf != active) {
                chunk.gameObject.SetActive(active);
            }

            if (!active) {
                continue;
            }

            HudSprites.Apply(chunk, HudSprites.Kind.Silk, SilkHeight);
            chunk.rectTransform.anchoredPosition = new Vector2(i * step + step / 2f - width, 0f);
            chunk.color = i < silk ? Color.white : SilkOff;
        }
    }

    // ---- Flechas del borde ----

    private void UpdateArrows(string scene, bool show, Camera camera) {
        var used = 0;
        if (show && camera != null) {
            foreach (var member in _session.Players) {
                if (used >= MaxArrows) {
                    break;
                }

                if (member.Id == _session.LocalId || member.Scene != scene || !_players.TryGetAvatarPosition(member.Id, out var position)) {
                    continue;
                }

                var vitals = _vitals != null ? _vitals.Get(member.Id) : null;
                if (vitals != null && vitals.Dead) {
                    continue;
                }

                if (PlaceArrow(_arrows[used], camera, position, member.Name)) {
                    used++;
                }
            }
        }

        for (var i = used; i < MaxArrows; i++) {
            if (_arrows[i].Root.gameObject.activeSelf) {
                _arrows[i].Root.gameObject.SetActive(false);
            }
        }
    }

    /// <summary>Si el punto está fuera de pantalla, pone la flecha en el borde apuntando hacia él.</summary>
    private static bool PlaceArrow(Arrow arrow, Camera camera, Vector3 world, string name) {
        var behind = !CoopHudCanvas.WorldToCanvas(camera, world, out var point);
        var size = CoopHudCanvas.Size;
        if (!behind && point.x >= 0f && point.x <= size.x && point.y >= 0f && point.y <= size.y) {
            return false;
        }

        var center = size / 2f;
        var direction = point - center;
        if (behind) {
            direction = -direction;
        }

        if (direction.sqrMagnitude < 1f) {
            return false;
        }

        direction.Normalize();
        const float margin = 56f;
        var half = new Vector2(center.x - margin, center.y - margin);
        var scale = Mathf.Min(half.x / Mathf.Max(Mathf.Abs(direction.x), 0.0001f),
            half.y / Mathf.Max(Mathf.Abs(direction.y), 0.0001f));
        var at = center + direction * scale;
        if (!arrow.Root.gameObject.activeSelf) {
            arrow.Root.gameObject.SetActive(true);
        }

        arrow.Root.anchoredPosition = at;
        arrow.Pointer.localEulerAngles = new Vector3(0f, 0f, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);
        arrow.Label.rectTransform.anchoredPosition = -direction * 44f;
        var label = name ?? "?";
        if (!ReferenceEquals(arrow.ShownLabel, label)) {
            arrow.ShownLabel = label;
            arrow.Label.text = label;
        }

        return true;
    }
}
