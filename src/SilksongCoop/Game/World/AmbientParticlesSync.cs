using System;
using System.Collections.Generic;
using System.Text;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Las partículas de ambiente de la sala (burbujas, polvo, esporas, gotas: los sistemas en bucle que no son de un enemigo
/// ni de Hornet), iguales en todas las pantallas. Cada PC las sacaba con su propio azar y desde que cargó la sala: las
/// burbujas grandes de la cueva del Kelp (Bay_Cave_11) salían en sitios distintos en cada PC.
/// <list type="bullet">
/// <item>Cada sistema usa una semilla fija sacada de su ruta en la sala, la misma en todos los PC. A los que aún no
/// empezaron (apagados al cargar, como los de una arena que se enciende con la pelea) se les pone antes de que empiecen.
/// También a los efectos de un solo disparo de la sala y de sus enemigos (la explosión de sal del Kelp): como empiezan a
/// la vez en todos los PC, salen iguales. Los de Hornet no: son de cada uno.</item>
/// <item>Cuando hay compañeros en la sala y cambia quién está, el dueño de la sala (<see cref="GameSession.IsLocalSceneOwner"/>)
/// avisa y todos los PC de la sala vuelven a empezar a la vez los que están en marcha, ya llenos (simulados lo que dura una
/// partícula), con esa semilla: desde ahí salen en el mismo sitio.</item>
/// <item>Solo, o sin sesión, nada cambia.</item>
/// </list>
/// </summary>
internal sealed class AmbientParticlesSync {
    /// <summary>Volver a empezar las partículas de ambiente de la sala (dueño de la sala → la sala).</summary>
    public const MessageType Message = (MessageType) 134;

    private const int MaxSceneBytes = 96;

    /// <summary>Lo más que se simula al volver a empezar un sistema (lo que dura su partícula más larga).</summary>
    private const float MaxPrewarm = 12f;

    /// <summary>Paso fijo de esa simulación: igual en todos los PC, para que quede igual.</summary>
    private const float PrewarmStep = 1f / 30f;

    /// <summary>Más sistemas que estos en una sala no se tocan (salas raras: mejor dejarlas como están).</summary>
    private const int MaxSystems = 300;

    private GameSession _session;
    private string _scene = string.Empty;
    /// <summary>Búsquedas de sistemas por sembrar: las primeras pronto y luego cada vez menos (ver <see cref="ScanSchedule"/>).</summary>
    private readonly ScanSchedule _scans = new(0.6f);

    /// <summary>
    /// Revisión de los sistemas de la sala, a trozos (de golpe eran 5–12 ms: el nombre de la escena y tres subidas por los
    /// padres por cada uno). De paso siembra los que esperan y deja la lista de los de ambiente para volver a empezar.
    /// </summary>
    private RoomSweep<ParticleSystem> _sweep;

    private readonly HashSet<ParticleSystem> _swept = new();
    private readonly List<ParticleSystem> _sweptLoopers = new();
    private int _sweptSeedable;

    /// <summary>Los de ambiente en bucle de la última revisión completa (null: demasiados); se usa al volver a empezar.</summary>
    private List<ParticleSystem> _loopers;

    private bool _loopersReady;

    /// <summary>Un «volver a empezar» pedido antes de tener la lista: sale al acabar la revisión.</summary>
    private string _restartWanted;

    /// <summary>
    /// Cuándo se pidió el «volver a empezar» en curso: lo que tarde en llegar a cada sistema (esperar la lista, el reparto
    /// en cuadros) se simula de más con pasos fijos, para que quede donde estaría si hubiera empezado al pedirlo.
    /// </summary>
    private float _restartAskedAt;

    /// <summary>Lo más que se recupera así (más, y la diferencia ya no se nota en el polvo de ambiente).</summary>
    private const float MaxCatchUp = 2f;

    private Scene _sceneChecked;
    private bool _sceneMatches;

    /// <summary>Cuándo mirar otra vez si entró alguien (barato: no recorre la sala).</summary>
    private float _nextPartnerCheck;
    private int _partnersSeen = -1;
    private readonly HashSet<ParticleSystem> _seeded = new();
    private int _restarts;
    private int _received;

    /// <summary>
    /// Sistemas que esperan volver a empezar: van a trozos de <see cref="RestartBudgetMs"/> por cuadro (simular hasta 300
    /// de golpe eran 5–11 ms). Cada uno sale igual que antes (misma semilla y pasos fijos), unos cuadros después. Uno grande
    /// también se reparte: sus pasos de simulación siguen en el cuadro siguiente (parado entre medias, no avanza solo).
    /// </summary>
    private readonly List<ParticleSystem> _restartQueue = new();

    private int _restartIndex;

    /// <summary>El sistema que se está llenando ahora y los pasos que le faltan.</summary>
    private ParticleSystem _current;

    private bool _hasCurrent;

    /// <summary>Hijos del que se está llenando que estaban parados (búferes reutilizados).</summary>
    private readonly List<ParticleSystem> _currentIdle = new();

    private readonly List<ParticleSystem> _children = new();
    private int _stepsLeft;
    private int _restarted;
    private string _restartWhy;
    private const double RestartBudgetMs = 1.5;

    static AmbientParticlesSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
        RoomIndex.Track<ParticleSystem>();
    }

    public void Attach(GameSession session) {
        _session = session;
        _scene = string.Empty;
        _partnersSeen = -1;
        _seeded.Clear();
        _restarts = _received = 0;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        _session = null;
        _seeded.Clear();
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null || string.IsNullOrEmpty(scene)) {
            return;
        }

        if (scene != _scene) {
            _scene = scene;
            _restartQueue.Clear();
            _restartIndex = 0;
            _hasCurrent = false;
            _current = null;
            _seeded.Clear();
            _sweep?.Stop();
            _swept.Clear();
            _sweptLoopers.Clear();
            _loopers = null;
            _loopersReady = false;
            _restartWanted = null;
            _sceneChecked = default;
            _partnersSeen = -1;
            _scans.Restart();
            _nextPartnerCheck = Time.unscaledTime + 0.5f;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        try {
            if (_restartIndex < _restartQueue.Count || _hasCurrent) {
                ContinueRestart();
            }

            if (_scans.Due()) {
                BeginSweep();
            }

            if (_sweep is { Running: true } && RoomWork.TryClaim() && _sweep.Step()) {
                FinishSweep();
            }

            if (Time.unscaledTime < _nextPartnerCheck) {
                return;
            }

            _nextPartnerCheck = Time.unscaledTime + 0.5f;
            var partners = PartnersHere();
            if (partners != _partnersSeen) {
                var grew = partners > _partnersSeen && partners > 0;
                _partnersSeen = partners;
                if (grew && _session.IsLocalSceneOwner && _session.CanSend) {
                    var writer = _session.Begin(Message);
                    writer.WriteString(Cut(_scene));
                    _session.End();
                    Restart("alguien entró en la sala");
                }
            }
        } catch (Exception e) {
            Log.Warn($"Partículas de ambiente: {e.GetType().Name}: {e.Message}");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        if (from == null || from.IsLocal || scene != _scene) {
            return;
        }

        _received++;
        try {
            // Los que esperan apagados ya llevan su semilla de la revisión de la sala
            Restart($"aviso del jugador {from.Id}");
        } catch (Exception e) {
            Log.Warn($"Partículas de ambiente: no se pudieron volver a empezar ({e.GetType().Name}: {e.Message})");
        }
    }

    private int PartnersHere() {
        var local = _session.LocalPlayer;
        if (local == null || string.IsNullOrEmpty(local.Scene)) {
            return 0;
        }

        var count = 0;
        foreach (var player in _session.Players) {
            if (player != null && !player.IsLocal && player.Scene == local.Scene) {
                count++;
            }
        }

        return count;
    }

    private void BeginSweep() {
        _sweep ??= new RoomSweep<ParticleSystem>(Visit);
        _swept.Clear();
        _sweptLoopers.Clear();
        _sweptSeedable = 0;
        _sweep.Begin();
    }

    /// <summary>
    /// Un sistema de la sala: si es de los de arriba (los hijos van con su padre) y no es de Hornet, de una marioneta ni de
    /// un enemigo en marcha. Los que esperan apagados reciben ya su semilla fija; los de ambiente en bucle van a la lista.
    /// </summary>
    private void Visit(ParticleSystem system) {
        if (system == null || !_swept.Add(system)) {
            return;
        }

        var go = system.gameObject;
        var scene = go.scene;
        if (scene != _sceneChecked) {
            _sceneChecked = scene;
            _sceneMatches = scene.IsValid() && scene.name.StartsWith(_scene, StringComparison.Ordinal);
        }

        if (!_sceneMatches) {
            return;
        }

        // Los de Hornet o de una marioneta del mod son de cada uno; los de un enemigo solo llevan semilla (van con él)
        var transform = system.transform;
        if (HeroOwnership.IsOwned(transform) || transform.root.name.StartsWith("SilksongCoop", StringComparison.Ordinal) ||
            system.GetComponentInParent<HeroController>(true) != null) {
            return;
        }

        // Un hijo de otro sistema va con él
        var parent = transform.parent;
        if (parent != null && parent.GetComponentInParent<ParticleSystem>(true) != null) {
            return;
        }

        // Semilla fija para los que aún no empezaron: cuando empiecen, saldrán igual en todos los PC
        if (!_seeded.Contains(system) && ++_sweptSeedable <= MaxSystems * 4 && AllStopped(system)) {
            Seed(system);
            _seeded.Add(system);
        }

        if (system.main.loop && system.GetComponentInParent<HealthManager>(true) == null) {
            _sweptLoopers.Add(system);
        }
    }

    private void FinishSweep() {
        _swept.Clear();
        _loopers = _sweptLoopers.Count > MaxSystems ? null : new List<ParticleSystem>(_sweptLoopers);
        _loopersReady = true;
        if (_restartWanted != null) {
            var why = _restartWanted;
            var asked = _restartAskedAt;
            _restartWanted = null;
            Restart(why);
            _restartAskedAt = asked;
        }
    }

    /// <summary>Todos a la vez, ya llenos: los que están en marcha vuelven a empezar con su semilla.</summary>
    private void Restart(string why) {
        if (_restartWanted == null) {
            _restartAskedAt = Time.unscaledTime;
        }

        if (!_loopersReady) {
            // Aún sin la lista de esta sala: en cuanto acabe la revisión
            _restartWanted = why;
            if (_sweep is not { Running: true }) {
                BeginSweep();
            }

            return;
        }

        var systems = _loopers;
        if (systems == null) {
            Log.Info($"Partículas de ambiente de {_scene}: demasiados sistemas, se dejan como están");
            return;
        }

        // Uno a medio llenar se suelta tal cual: si sigue en marcha, vuelve a empezar con los demás
        if (_hasCurrent && _current != null) {
            PlayAsBefore(_current);
        }

        _hasCurrent = false;
        _current = null;
        _restartQueue.Clear();
        _restartQueue.AddRange(systems);
        _restartIndex = 0;
        _restarted = 0;
        _restartWhy = why;
        ContinueRestart();
    }

    private void ContinueRestart() {
        var limit = System.Diagnostics.Stopwatch.GetTimestamp() +
                    (long) (RestartBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        while (System.Diagnostics.Stopwatch.GetTimestamp() < limit) {
            if (!_hasCurrent) {
                if (_restartIndex >= _restartQueue.Count) {
                    break;
                }

                var system = _restartQueue[_restartIndex++];
                // Solo los que están en marcha: uno parado lo paró el juego (la nube de seda de un santuario de tejedora
                // sale solo al ganar la habilidad, con el grito) y encenderlo aquí lo dejaba puesto para siempre
                if (system != null && system.gameObject.activeInHierarchy && system.isPlaying) {
                    BeginOne(system);
                }

                continue;
            }

            if (_current == null) {
                // Destruido a medio llenar
                _hasCurrent = false;
                continue;
            }

            // Paso fijo: el mismo resultado en todos los PC, aunque se reparta en varios cuadros
            while (_stepsLeft > 0 && System.Diagnostics.Stopwatch.GetTimestamp() < limit) {
                _current.Simulate(PrewarmStep, true, false, false);
                _stepsLeft--;
            }

            if (_stepsLeft > 0) {
                break;
            }

            PlayAsBefore(_current);
            _restarted++;
            _hasCurrent = false;
            _current = null;
        }

        if (_hasCurrent || _restartIndex < _restartQueue.Count) {
            return;
        }

        _restartQueue.Clear();
        _restartIndex = 0;
        _restarts++;
        Log.Info($"Partículas de ambiente de {_scene}: {_restarted} sistemas vuelven a empezar ({_restartWhy}; " +
                 $"veces {_restarts}, avisos recibidos {_received})");
    }

    /// <summary>Vacía un sistema y lo siembra; sus pasos de simulación los da <see cref="ContinueRestart"/>.</summary>
    private void BeginOne(ParticleSystem system) {
        // Los hijos parados siguen parados al terminar (la simulación de abajo también los llena)
        _currentIdle.Clear();
        system.GetComponentsInChildren(true, _children);
        foreach (var child in _children) {
            if (child != system && !child.isPlaying) {
                _currentIdle.Add(child);
            }
        }

        _children.Clear();
        system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        Seed(system);
        _seeded.Add(system);
        var prewarm = Mathf.Min(MaxPrewarm, Lifetime(system));
        _stepsLeft = 0;
        if (prewarm > 0f) {
            var late = Mathf.Clamp(Time.unscaledTime - _restartAskedAt, 0f, MaxCatchUp);
            _stepsLeft = Mathf.CeilToInt(prewarm / PrewarmStep) + Mathf.RoundToInt(late / PrewarmStep);
            system.Simulate(0f, true, true, false);
        }

        _current = system;
        _hasCurrent = true;
    }

    /// <summary>Lo suelta en marcha como estaba: él y los hijos que iban; los que estaban parados, vacíos y parados.</summary>
    private void PlayAsBefore(ParticleSystem system) {
        system.Play(true);
        foreach (var idle in _currentIdle) {
            if (idle != null) {
                idle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        _currentIdle.Clear();
    }

    private static float Lifetime(ParticleSystem system) {
        var main = system.main;
        var lifetime = main.startLifetime;
        return lifetime.mode switch {
            ParticleSystemCurveMode.Constant => lifetime.constant,
            ParticleSystemCurveMode.TwoConstants => lifetime.constantMax,
            _ => lifetime.constantMax > 0f ? lifetime.constantMax : main.duration
        };
    }

    private static bool AllStopped(ParticleSystem system) {
        foreach (var child in system.GetComponentsInChildren<ParticleSystem>(true)) {
            if (child.isPlaying) {
                return false;
            }
        }

        return true;
    }

    /// <summary>La semilla de cada sistema (y de sus hijos) sale de su ruta: la misma en todos los PC.</summary>
    private static void Seed(ParticleSystem system) {
        foreach (var child in system.GetComponentsInChildren<ParticleSystem>(true)) {
            if (child.isPlaying) {
                continue;
            }

            child.useAutoRandomSeed = false;
            child.randomSeed = Fnv(LootSeeds.RoomPath(child.transform));
        }
    }

    private static uint Fnv(string text) {
        var hash = 2166136261u;
        foreach (var c in text) {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    private static string Cut(string text) {
        if (Encoding.UTF8.GetByteCount(text) <= MaxSceneBytes) {
            return text;
        }

        return text.Substring(0, Math.Min(text.Length, MaxSceneBytes / 4));
    }
}
