using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Game.Players.Sounds;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Pasto y plantas que se mueven al paso de los compañeros, sin red: en cada PC, lo que toca la marioneta de otro
/// jugador se empuja como lo empuja Hornet local al entrar en él (<see cref="GrassBehaviour"/>,
/// <see cref="GrassSpriteBehaviour"/> y <see cref="Grass"/>). El corte no: es del golpe y del mundo.
/// <para>
/// La marioneta no tiene colisión ni la etiqueta <c>Player</c> (muchas cosas del juego reaccionan a ella), así que se mira
/// cada poco qué pasto toca su caja (la de Hornet local) y se llama a la misma entrada del juego con una caja apagada,
/// sin etiqueta ni componentes de daño: el pasto solo mira su posición para el lado, y con eso no se corta nunca.
/// </para>
/// <para>
/// El sonido del empuje en el PC del compañero ya llega con sus sonidos (suena con su Hornet dentro): el de aquí se calla
/// para no oírlo dos veces. Si un pasto no suena por esa vía, no llega por la red y sí suena aquí.
/// </para>
/// </summary>
internal sealed class PartnerGrass {
    /// <summary>Cada cuánto se mira lo que toca cada marioneta (unas 20 veces por segundo).</summary>
    private const float CheckInterval = 0.05f;

    /// <summary>Espera tras cambiar de sala antes de buscar su pasto (lo crea al cargar).</summary>
    private const float ScanDelay = 0.5f;

    /// <summary>Lo que se mueve en horizontal entre dos miradas para contar como andar por el pasto.</summary>
    private const float MoveThreshold = 0.05f;

    private const int MaxHits = 32;

    private sealed class Walker {
        public HashSet<Collider2D> Inside = new();
        public HashSet<Collider2D> Next = new();
        public float LastX;
        public float NextCheck;
    }

    /// <summary>Un pasto: quién reacciona y su entrada del juego.</summary>
    private readonly struct Plant {
        public readonly Component Component;
        public readonly MethodInfo Enter;

        /// <summary>Si vuelve a moverse al andar por dentro (solo <see cref="GrassBehaviour"/>, como con Hornet).</summary>
        public readonly bool Repeats;

        public Plant(Component component, MethodInfo enter, bool repeats) {
            Component = component;
            Enter = enter;
            Repeats = repeats;
        }
    }

    private static readonly MethodInfo BehaviourEnter = AccessTools.Method(typeof(GrassBehaviour), "OnTriggerEnter2D");
    private static readonly MethodInfo SpriteEnter = AccessTools.Method(typeof(GrassSpriteBehaviour), "OnTriggerEnter2D");
    private static readonly MethodInfo RagEnter = AccessTools.Method(typeof(Grass), "OnTriggerEnter2D");

    /// <summary>Colisión de cada pasto de la sala y quién reacciona a ella.</summary>
    private readonly Dictionary<Collider2D, Plant> _grass = new();

    private readonly Dictionary<ushort, Walker> _walkers = new();
    private readonly Collider2D[] _hits = new Collider2D[MaxHits];
    private readonly object[] _enterArgs = new object[1];
    private ContactFilter2D _filter;
    private string _scene = string.Empty;
    private float _scanAt = -1f;

    /// <summary>
    /// Lo que le llega al pasto como «quién entró»: una caja apagada (no choca con nada), sin etiqueta ni componentes,
    /// que se pone donde está la marioneta.
    /// </summary>
    private BoxCollider2D _probe;

    private Vector2 _size = new(0.5f, 1.3f);
    private Vector2 _offset;

    /// <summary>Pasto de la sala.</summary>
    public int GrassCount => _grass.Count;

    /// <summary>Veces que la marioneta de un compañero empujó pasto.</summary>
    public int Pushes { get; private set; }

    /// <summary>La sala local cambió: su pasto se busca un poco después y lo tocado se olvida.</summary>
    public void SetScene(string scene) {
        if (scene == _scene) {
            return;
        }

        _scene = scene;
        _grass.Clear();
        _scanAt = scene.Length > 0 ? Time.unscaledTime + ScanDelay : -1f;
        foreach (var walker in _walkers.Values) {
            walker.Inside.Clear();
            walker.Next.Clear();
        }
    }

    /// <summary>La marioneta de un jugador se dibujó en <paramref name="position"/>: empuja el pasto en el que entra.</summary>
    public void Touch(ushort playerId, Vector3 position) {
        var now = Time.unscaledTime;
        if (_scanAt >= 0f && now >= _scanAt) {
            Scan();
        }

        if (_grass.Count == 0) {
            return;
        }

        if (!_walkers.TryGetValue(playerId, out var walker)) {
            walker = _walkers[playerId] = new Walker { LastX = position.x };
        }

        if (now < walker.NextCheck) {
            return;
        }

        walker.NextCheck = now + CheckInterval;
        var moving = Mathf.Abs(position.x - walker.LastX) >= MoveThreshold;
        walker.LastX = position.x;
        var count = Physics2D.OverlapBox((Vector2) position + _offset, _size, 0f, _filter, _hits);
        var next = walker.Next;
        next.Clear();
        for (var i = 0; i < count; i++) {
            var hit = _hits[i];
            _hits[i] = null;
            if (hit == null || !_grass.TryGetValue(hit, out var plant) || plant.Component == null) {
                continue;
            }

            next.Add(hit);
            // Al entrar, como OnTriggerEnter2D; andando por dentro, GrassBehaviour se vuelve a mover (como con Hornet)
            if (!walker.Inside.Contains(hit) || (moving && plant.Repeats)) {
                Push(plant, position);
            }
        }

        walker.Next = walker.Inside;
        walker.Inside = next;
    }

    /// <summary>La marioneta de un jugador dejó la sala (o el jugador se fue).</summary>
    public void Forget(ushort playerId) => _walkers.Remove(playerId);

    public void Destroy() {
        if (_probe != null) {
            Object.Destroy(_probe.gameObject);
            _probe = null;
        }

        _grass.Clear();
        _walkers.Clear();
    }

    private void Push(Plant plant, Vector3 position) {
        if (_probe == null) {
            var probe = new GameObject("SilksongCoop paso del compañero");
            Object.DontDestroyOnLoad(probe);
            _probe = probe.AddComponent<BoxCollider2D>();
            _probe.isTrigger = true;
            _probe.enabled = false;
        }

        _probe.transform.position = position;
        _enterArgs[0] = _probe;
        SoundCapture.MuteLocal = true;
        try {
            plant.Enter.Invoke(plant.Component, _enterArgs);
            Pushes++;
        } catch (System.Exception e) {
            // Un pasto que falla se quita de la lista (no se vuelve a intentar en cada paso)
            Util.Log.Warn($"Pasto del compañero: {plant.Component.name} falló ({e.InnerException?.Message ?? e.Message})");
            RemovePlant(plant.Component);
        } finally {
            SoundCapture.MuteLocal = false;
            _enterArgs[0] = null;
        }
    }

    private void RemovePlant(Component component) {
        var gone = new List<Collider2D>();
        foreach (var pair in _grass) {
            if (pair.Value.Component == component) {
                gone.Add(pair.Key);
            }
        }

        foreach (var collider in gone) {
            _grass.Remove(collider);
        }
    }

    /// <summary>El pasto de la sala: sus colisiones y en qué capas están (solo esas se miran).</summary>
    private void Scan() {
        _scanAt = -1f;
        _grass.Clear();
        var hero = HeroController.instance;
        var box = hero != null ? hero.GetComponent<BoxCollider2D>() : null;
        if (box != null) {
            _size = box.size;
            _offset = box.offset;
        }

        var layers = 0;
        layers |= Add(Object.FindObjectsByType<GrassBehaviour>(FindObjectsSortMode.None), BehaviourEnter, true);
        layers |= Add(Object.FindObjectsByType<GrassSpriteBehaviour>(FindObjectsSortMode.None), SpriteEnter, false);
        layers |= Add(Object.FindObjectsByType<Grass>(FindObjectsSortMode.None), RagEnter, false);
        _filter = new ContactFilter2D { useTriggers = true, useLayerMask = true, layerMask = layers };
        if (_grass.Count > 0) {
            Util.Log.Info($"Pasto de la sala para los compañeros: {_grass.Count} colisiones");
        }
    }

    private int Add<T>(T[] found, MethodInfo enter, bool repeats) where T : Component {
        if (enter == null) {
            return 0;
        }

        var layers = 0;
        foreach (var grass in found) {
            // Solo lo que reacciona ahora (GrassBehaviour lejos del plano de Hornet pierde sus colisiones)
            if (grass is Behaviour { isActiveAndEnabled: false }) {
                continue;
            }

            foreach (var collider in grass.GetComponents<Collider2D>()) {
                if (!collider.isTrigger || _grass.ContainsKey(collider)) {
                    continue;
                }

                _grass[collider] = new Plant(grass, enter, repeats);
                layers |= 1 << collider.gameObject.layer;
            }
        }

        return layers;
    }
}
