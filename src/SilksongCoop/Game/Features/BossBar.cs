using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GlobalEnums;
using SilksongCoop.Game.Enemies;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Barra de vida de los jefes, abajo en el centro y con su nombre (el de su entrada del diario, en el idioma del juego), con
/// el aspecto del HUD de Silksong: letra de los títulos del juego, blanco hueso sobre fondo oscuro como las máscaras y el
/// carrete de seda. Los jefes son los que reconoce <see cref="EnemySync"/> (los que tienen estados de calma). Funciona igual
/// en el PC que no mueve al jefe, porque la vida de las marionetas se sincroniza. La vida máxima es la mayor vista (algunos
/// la suben al empezar). Con el ajuste del anfitrión «Barra del jefe» apagado no se dibuja.
/// </summary>
internal sealed class BossBar {
    private const int MaxBars = 3;

    /// <summary>Distancia entre una barra y la siguiente (hacia arriba).</summary>
    private const float BarStep = 78f;

    /// <summary>Cuánto suben los avisos con una barra visible (hasta encima de su nombre).</summary>
    private const float NoticeLift = 125f;

    /// <summary>Vida a partir de la cual no se dibuja barra (objetos que el juego hace prácticamente invencibles).</summary>
    private const int MaxSensibleHealth = 5000;

    /// <summary>Lo que tiene que moverse un jefe desde donde apareció para darlo por despierto.</summary>
    private const float WakeDistance = 0.5f;

    /// <summary>Cada cuánto se vuelve a mirar qué jefes hay en la sala.</summary>
    private const float RefreshSeconds = 0.4f;

    private static readonly FieldInfo JournalRecordField =
        typeof(EnemyDeathEffects).GetField("journalRecord", BindingFlags.NonPublic | BindingFlags.Instance);

    private sealed class Tracked {
        public HealthManager Health;
        public Renderer Renderer;
        public int MaxHealth;
        public string Name;
        public Vector3 StartPosition;

        /// <summary>Ya lleva el título de jefe que mostró el juego (ver <see cref="TitleName"/>).</summary>
        public bool Titled;

        /// <summary>Su nombre es el del objeto, no el del diario (otra parte del jefe, como la cola del ciempiés).</summary>
        public bool Unnamed;

        /// <summary>Ya se movió o recibió daño: está peleando (ver <see cref="Engaged"/>).</summary>
        public bool Engaged;

        /// <summary>También es una NPC que ofrece el combate (Shakra, Garmond): llega y se mueve sin pelear todavía.</summary>
        public bool Npc;

        /// <summary>Lo vio la última búsqueda (si no, ya no es de la sala).</summary>
        public bool Seen;
    }

    private sealed class Bar {
        public RectTransform Root;
        public Text Name;
        public Image Fill;
        public Tracked Shown;
        public int Hp = -1;
    }

    private readonly List<Tracked> _tracked = new();
    private readonly List<EnemySync.BarTarget> _found = new();
    private readonly Bar[] _bars = new Bar[MaxBars];
    private RectTransform _root;
    private bool _visible;
    private float _nextRefresh;

    public void Detach() {
        _tracked.Clear();
        _nextRefresh = 0f;
        SetVisible(false);
    }

    /// <summary>Mira qué jefes hay y apunta los nuevos; los que ya no están se olvidan.</summary>
    private void Refresh() {
        _found.Clear();
        EnemySync.CollectBarTargets(_found, bosses: true);
        foreach (var tracked in _tracked) {
            tracked.Seen = false;
        }

        foreach (var target in _found) {
            var health = target.Health;
            // Solo la vida que reciben los golpes (la primera del objeto): una segunda en el mismo objeto no baja nunca
            if (health.GetComponent<HealthManager>() != health) {
                continue;
            }

            var known = _tracked.Find(t => t.Health == health);
            if (known != null) {
                known.Seen = true;
                continue;
            }

            _tracked.Add(new Tracked {
                Health = health, Renderer = target.Renderer, MaxHealth = Math.Max(target.InitialHp, health.hp), Name = BossName(health, out var unnamed),
                Unnamed = unnamed, Npc = health.GetComponentInParent<NPCControlBase>() != null,
                StartPosition = health.transform.position, Seen = true
            });
        }

        _tracked.RemoveAll(t => !t.Seen || t.Health == null);

        // El título que mostró el juego al empezar la pelea es para el jefe más fuerte de la sala. Sin jefes no se busca:
        // buscarlo recorre todos los objetos de la sala (también los apagados) y en cada sala nueva eran 40 ms de tirón
        var title = _tracked.Count > 0 ? TitleName() : null;
        if (title != null) {
            Tracked strongest = null;
            foreach (var tracked in _tracked) {
                if (strongest == null || tracked.MaxHealth > strongest.MaxHealth) {
                    strongest = tracked;
                }
            }

            if (strongest != null && strongest.Name != title) {
                strongest.Name = title;
                strongest.Titled = true;
            }

            // Las demás partes sin nombre propio son del mismo jefe: la cola del Tragacampanas salía como
            // «Giant Centipede Butt»
            foreach (var tracked in _tracked) {
                if (tracked.Unnamed && tracked.Name != title) {
                    tracked.Name = title;
                }
            }
        }
    }

    /// <summary>
    /// El título de jefe que mostró el juego en esta sala, en su idioma: el juego arma el texto con la hoja «Titles» y la
    /// clave de <c>DisplayBossTitle</c> más «_MAIN» (o «_SUB» si no hay). Null si aún no se mostró o no existe esa clave.
    /// </summary>
    private static string _missingTitle;
    private static string _searchedScene;
    private static string _roomTitle;
    private static string _roomTitleText;

    /// <summary>
    /// Algunos jefes traen su propio título en la sala en vez de <c>DisplayBossTitle</c>: Lace perdida tiene «Boss
    /// Title», con el texto ya puesto (en el idioma del juego) en su hijo «Title Text». Null si la sala no lo tiene.
    /// </summary>
    private static string FindTitleText() {
        foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (t == null || t.name != "Title Text" || !t.gameObject.scene.IsValid() || !UnderBossTitle(t)) {
                continue;
            }

            // El título va en piezas como el del juego: superíndice, principal y subtítulo («Lace» + «Perdida»)
            string super = null, main = null, sub = null;
            foreach (var component in t.GetComponentsInChildren<Component>(true)) {
                var property = component != null ? component.GetType().GetProperty("text") : null;
                if (property?.PropertyType != typeof(string) || property.GetValue(component) is not string text) {
                    continue;
                }

                text = Regex.Replace(text.Replace("<br>", " "), "<[^>]+>", string.Empty);
                text = Regex.Replace(text, @"\s+", " ").Trim();
                if (text.Length == 0 || text.Contains("#!#")) {
                    continue;
                }

                var name = component.name;
                if (name.IndexOf("Sup", StringComparison.OrdinalIgnoreCase) >= 0) {
                    super ??= text;
                } else if (name.IndexOf("Sub", StringComparison.OrdinalIgnoreCase) >= 0) {
                    sub ??= text;
                } else {
                    main ??= text;
                }
            }

            if (main != null) {
                var title = string.Join(" ", new[] { super, main, sub }.Where(part => !string.IsNullOrEmpty(part)));
                Log.Info($"Barra del jefe: título de la sala «{title}»");
                return title;
            }
        }

        return null;
    }

    private static bool UnderBossTitle(Transform t) {
        for (var parent = t.parent; parent != null; parent = parent.parent) {
            if (parent.name == "Boss Title") {
                return true;
            }
        }

        return false;
    }

    private static string TitleName() {
        var key = EnemySync.BossTitleKey;
        if (string.IsNullOrEmpty(key)) {
            // Sin título mostrado todavía (o la intro corta no lo muestra): el de las FSM de la sala, una vez por sala
            var scene = CoopRunner.CurrentScene();
            if (_searchedScene != scene) {
                _searchedScene = scene;
                try {
                    _roomTitle = EnemySync.FindRoomBossTitle();
                    _roomTitleText = string.IsNullOrEmpty(_roomTitle) ? FindTitleText() : null;
                } catch (Exception e) {
                    _roomTitle = null;
                    _roomTitleText = null;
                    Log.Warn($"Barra del jefe: no se pudo buscar el título en la sala ({e.Message})");
                }
            }

            key = _roomTitle;
            if (string.IsNullOrEmpty(key)) {
                return _roomTitleText;
            }
        }

        try {
            foreach (var suffix in new[] { "_MAIN", "_SUB" }) {
                var text = TeamCherry.Localization.Language.Get(key + suffix, "Titles");
                if (!string.IsNullOrWhiteSpace(text) && !text.Contains("#!#") && text != key + suffix) {
                    return Regex.Replace(text.Replace("<br>", " "), "<[^>]+>", string.Empty).Trim();
                }
            }
        } catch (Exception e) {
            Log.Warn($"Barra del jefe: no se pudo leer el título {key} ({e.GetType().Name}: {e.Message})");
            return null;
        }

        if (_missingTitle != key) {
            _missingTitle = key;
            Log.Info($"Barra del jefe: el título {key} no tiene texto en «Titles»; se usa el nombre del diario");
        }

        return null;
    }

    private void Build() {
        _root = CoopHudCanvas.NewGroup("Jefes");
        _root.anchorMin = _root.anchorMax = new Vector2(0.5f, 0f);
        for (var i = 0; i < MaxBars; i++) {
            var bar = new Bar();
            bar.Root = CoopHudCanvas.NewGroup($"Jefe {i + 1}", _root);
            bar.Root.anchoredPosition = new Vector2(0f, 90f + i * BarStep);
            bar.Fill = CoopHudCanvas.NewBar("Vida", bar.Root, new Vector2(900f, 18f), CoopHudCanvas.Bone, out _);
            // La letra de los títulos del juego, en blanco hueso como el resto del HUD
            bar.Name = CoopHudCanvas.NewText("Nombre", bar.Root, 30, TextAnchor.MiddleCenter, title: true);
            bar.Name.color = CoopHudCanvas.Bone;
            bar.Name.rectTransform.anchoredPosition = new Vector2(0f, 32f);
            bar.Root.gameObject.SetActive(false);
            _bars[i] = bar;
        }

        _root.gameObject.SetActive(false);
    }

    private void SetVisible(bool visible) {
        if (!visible) {
            Notice.SetLift(0f);
        }

        if (_visible == visible) {
            return;
        }

        _visible = visible;
        if (_root != null) {
            _root.gameObject.SetActive(visible);
        }
    }

    /// <summary>Llamar en LateUpdate.</summary>
    public void Update(string scene) {
        var gm = GameManager.instance;
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        if (scene.Length == 0 || gm == null || gm.isPaused || camera == null || !HostSettings.ShowBossBar ||
            CoopHudCanvas.GameHudHidden() || gm.GameState != GameState.PLAYING) {
            SetVisible(false);
            return;
        }

        if (Time.unscaledTime >= _nextRefresh) {
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            try {
                Refresh();
            } catch (Exception e) {
                Log.Error("Al buscar los jefes para su barra", e);
                _tracked.Clear();
            }
        }

        if (_tracked.Count == 0) {
            SetVisible(false);
            return;
        }

        if (_root == null) {
            Build();
        }

        CoopHudCanvas.Sync();
        SetVisible(true);
        var used = 0;
        foreach (var tracked in _tracked) {
            var health = tracked.Health;
            if (health == null || used >= MaxBars || !health.gameObject.activeInHierarchy || health.isDead || health.hp <= 0 ||
                health.hp >= MaxSensibleHealth || !OnScreen(camera, tracked)) {
                continue;
            }

            if (health.hp > tracked.MaxHealth) {
                tracked.MaxHealth = health.hp;
            }

            if (!Engaged(tracked)) {
                continue;
            }

            var bar = _bars[used++];
            if (!bar.Root.gameObject.activeSelf) {
                bar.Root.gameObject.SetActive(true);
            }

            if (bar.Shown != tracked) {
                bar.Shown = tracked;
                bar.Name.text = tracked.Name;
                bar.Hp = -1;
            }

            if (bar.Hp != health.hp) {
                bar.Hp = health.hp;
                CoopHudCanvas.SetFill(bar.Fill, tracked.MaxHealth > 0 ? (float) health.hp / tracked.MaxHealth : 0f);
            }
        }

        for (var i = used; i < MaxBars; i++) {
            if (_bars[i].Root.gameObject.activeSelf) {
                _bars[i].Root.gameObject.SetActive(false);
                _bars[i].Shown = null;
            }
        }

        // Los avisos (abajo a la derecha) suben por encima de las barras para no pisarlas
        Notice.SetLift(used > 0 ? NoticeLift + (used - 1) * BarStep : 0f);
    }

    /// <summary>
    /// Si ya está peleando: se movió desde donde apareció o recibió daño. Los que esperan quietos su turno no tienen barra.
    /// Se mira así y no por su lógica porque en los PCs que no lo mueven está parada.
    /// </summary>
    private static bool Engaged(Tracked tracked) {
        if (!tracked.Engaged) {
            var health = tracked.Health;
            // Una NPC que ofrece el combate llega y se mueve antes de aceptarlo: cuenta desde el primer golpe
            tracked.Engaged = health.hp < tracked.MaxHealth ||
                              (!tracked.Npc && (health.transform.position - tracked.StartPosition).sqrMagnitude > WakeDistance * WakeDistance);
        }

        return tracked.Engaged;
    }

    /// <summary>Si el jefe está a la vista (o cerca del borde): antes de que aparezca no se muestra su barra.</summary>
    private static bool OnScreen(Camera camera, Tracked tracked) {
        if (tracked.Renderer != null && !tracked.Renderer.enabled) {
            return false;
        }

        var viewport = camera.WorldToViewportPoint(tracked.Health.transform.position);
        return viewport.z > 0f && viewport.x > -0.2f && viewport.x < 1.2f && viewport.y > -0.2f && viewport.y < 1.2f;
    }

    /// <summary>
    /// Nombre del jefe en el idioma del juego mientras no hay título de pelea (ver <see cref="TitleName"/>): el de su entrada
    /// del diario (la que lleva su efecto de muerte); si no tiene, el del objeto limpio.
    /// </summary>
    private static string BossName(HealthManager health, out bool unnamed) {
        unnamed = false;
        try {
            var deathEffects = health.GetComponent<EnemyDeathEffects>();
            if (deathEffects != null && JournalRecordField?.GetValue(deathEffects) is EnemyJournalRecord record) {
                var localized = (string) record.DisplayName;
                if (!string.IsNullOrEmpty(localized) && !localized.Contains("#!#")) {
                    return localized.Replace("<br>", " ").Trim();
                }
            }
            // Sin efecto de muerte con su entrada (los combates de una NPC): la que apunta su FSM al vencerla
            var fromFsm = JournalRecordInFsm(health.gameObject);
            if (fromFsm != null) {
                var localized = (string) fromFsm.DisplayName;
                if (!string.IsNullOrEmpty(localized) && !localized.Contains("#!#")) {
                    return localized.Replace("<br>", " ").Trim();
                }
            }
        } catch (Exception e) {
            Log.Warn($"Barra del jefe: no se pudo leer su nombre del diario ({e.GetType().Name}: {e.Message})");
        }

        unnamed = true;
        var name = Regex.Replace(health.gameObject.name, @"\(Clone\)|\(\d+\)|\bNew\b|\d+$", string.Empty).Trim();
        var builder = new StringBuilder(name.Length);
        foreach (var c in name) {
            builder.Append(c == '_' ? ' ' : c);
        }

        return builder.ToString().Trim();
    }

    /// <summary>La entrada del diario que guarda alguna acción de las FSM del objeto (como «RecordJournalKill»).</summary>
    private static EnemyJournalRecord JournalRecordInFsm(GameObject go) {
        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            var states = fsm != null ? fsm.FsmStates : null;
            if (states == null) {
                continue;
            }

            foreach (var state in states) {
                if (state.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action == null || action.GetType().Name.IndexOf("Journal", StringComparison.Ordinal) < 0) {
                        continue;
                    }

                    foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
                        var value = field.GetValue(action);
                        if (value is EnemyJournalRecord record) {
                            return record;
                        }

                        if (value is HutongGames.PlayMaker.FsmObject { Value: EnemyJournalRecord inObject }) {
                            return inObject;
                        }
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Resumen en texto de su estado.</summary>
    public string Describe() {
        var text = new StringBuilder();
        foreach (var tracked in _tracked) {
            if (tracked.Health != null) {
                text.Append($"{tracked.Name} {tracked.Health.hp}/{tracked.MaxHealth}; ");
            }
        }

        return text.Length == 0 ? "ninguno" : text.ToString();
    }
}
