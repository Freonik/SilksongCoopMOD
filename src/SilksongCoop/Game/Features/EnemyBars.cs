using System;
using System.Collections.Generic;
using GlobalEnums;
using SilksongCoop.Game.Enemies;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Barras de vida pequeñas sobre los enemigos heridos (ajuste del anfitrión «Barras de enemigos», apagado por defecto), con el
/// aspecto del HUD de Silksong (blanco hueso sobre fondo oscuro). Los jefes no: tienen la suya abajo (<see cref="BossBar"/>).
/// La vida máxima es la mayor vista; en el PC que no mueve al enemigo se lee la vida de la marioneta, que se sincroniza. Las
/// barras se crean una vez y cada frame solo se mueven, se encienden o se apagan.
/// </summary>
internal sealed class EnemyBars {
    private const int MaxBars = 16;

    /// <summary>Vida a partir de la cual no se dibuja barra (objetos que el juego hace prácticamente invencibles).</summary>
    private const int MaxSensibleHealth = 5000;

    /// <summary>Más de esto de vida máxima para tener barra (los de un golpe no la necesitan).</summary>
    private const int MinMaxHealth = 2;

    /// <summary>Altura de la barra sobre lo alto del enemigo, en unidades del juego.</summary>
    private const float HeightAbove = 0.35f;

    /// <summary>Cada cuánto se vuelve a mirar qué enemigos hay en la sala.</summary>
    private const float RefreshSeconds = 0.4f;

    private static readonly Vector2 BarSize = new(110f, 12f);

    private sealed class Tracked {
        public HealthManager Health;
        public Renderer Renderer;
        public int MaxHealth;

        /// <summary>Lo vio la última búsqueda (si no, ya no es de la sala).</summary>
        public bool Seen;
    }

    private sealed class Bar {
        public RectTransform Root;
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

    /// <summary>Mira qué enemigos hay y apunta los nuevos; los que ya no están se olvidan.</summary>
    private void Refresh() {
        _found.Clear();
        EnemySync.CollectBarTargets(_found, bosses: false);
        foreach (var tracked in _tracked) {
            tracked.Seen = false;
        }

        foreach (var target in _found) {
            var health = target.Health;
            var known = _tracked.Find(t => t.Health == health);
            if (known != null) {
                known.Seen = true;
                continue;
            }

            _tracked.Add(new Tracked { Health = health, Renderer = target.Renderer, MaxHealth = Math.Max(target.InitialHp, health.hp), Seen = true });
        }

        _tracked.RemoveAll(t => !t.Seen || t.Health == null);
    }

    private void Build() {
        _root = CoopHudCanvas.NewGroup("Enemigos");
        for (var i = 0; i < MaxBars; i++) {
            var bar = new Bar();
            bar.Fill = CoopHudCanvas.NewBar($"Enemigo {i + 1}", _root, BarSize, CoopHudCanvas.Bone, out bar.Root);
            bar.Root.gameObject.SetActive(false);
            _bars[i] = bar;
        }

        _root.gameObject.SetActive(false);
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

    /// <summary>Llamar en LateUpdate.</summary>
    public void Update(string scene) {
        var gm = GameManager.instance;
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        if (scene.Length == 0 || gm == null || gm.isPaused || camera == null || !HostSettings.ShowEnemyBars ||
            CoopHudCanvas.GameHudHidden() || gm.GameState != GameState.PLAYING) {
            // Apagadas, no se sigue a nadie
            if (_tracked.Count > 0) {
                _tracked.Clear();
            }

            SetVisible(false);
            return;
        }

        if (Time.unscaledTime >= _nextRefresh) {
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            try {
                Refresh();
            } catch (Exception e) {
                Log.Error("Al buscar los enemigos para sus barras", e);
                _tracked.Clear();
            }
        }

        if (_root == null) {
            Build();
        }

        CoopHudCanvas.Sync();
        SetVisible(true);
        var used = 0;
        foreach (var tracked in _tracked) {
            var health = tracked.Health;
            if (health == null || used >= MaxBars || !health.gameObject.activeInHierarchy || health.isDead || health.hp <= 0) {
                continue;
            }

            if (health.hp > tracked.MaxHealth) {
                tracked.MaxHealth = health.hp;
            }

            // Solo heridos, a la vista y con una vida con sentido
            if (health.hp >= tracked.MaxHealth || tracked.MaxHealth < MinMaxHealth ||
                tracked.MaxHealth >= MaxSensibleHealth || !TryPlace(camera, tracked, out var point)) {
                continue;
            }

            var bar = _bars[used++];
            if (!bar.Root.gameObject.activeSelf) {
                bar.Root.gameObject.SetActive(true);
            }

            if (bar.Shown != tracked) {
                bar.Shown = tracked;
                bar.Hp = -1;
            }

            bar.Root.anchoredPosition = point;
            if (bar.Hp != health.hp) {
                bar.Hp = health.hp;
                CoopHudCanvas.SetFill(bar.Fill, (float) health.hp / tracked.MaxHealth);
            }
        }

        for (var i = used; i < MaxBars; i++) {
            if (_bars[i].Root.gameObject.activeSelf) {
                _bars[i].Root.gameObject.SetActive(false);
                _bars[i].Shown = null;
            }
        }
    }

    /// <summary>Punto del lienzo sobre el enemigo; false si no se ve (oculto o fuera de la pantalla).</summary>
    private static bool TryPlace(Camera camera, Tracked tracked, out Vector2 point) {
        point = default;
        var renderer = tracked.Renderer;
        if (renderer != null && !renderer.enabled) {
            return false;
        }

        Vector3 top;
        if (renderer != null) {
            var bounds = renderer.bounds;
            top = new Vector3(bounds.center.x, bounds.max.y + HeightAbove, bounds.center.z);
        } else {
            top = tracked.Health.transform.position + new Vector3(0f, 1.5f, 0f);
        }

        var viewport = camera.WorldToViewportPoint(top);
        if (viewport.z <= 0f || viewport.x < -0.05f || viewport.x > 1.05f || viewport.y < -0.05f || viewport.y > 1.1f) {
            return false;
        }

        return CoopHudCanvas.WorldToCanvas(camera, top, out point);
    }

    /// <summary>Resumen: cuántos se siguen y cuántas barras se ven.</summary>
    public string Describe() {
        var shown = 0;
        foreach (var bar in _bars) {
            if (bar != null && bar.Root.gameObject.activeSelf) {
                shown++;
            }
        }

        return $"seguidos={_tracked.Count} barras={shown} activo={HostSettings.ShowEnemyBars}";
    }
}
