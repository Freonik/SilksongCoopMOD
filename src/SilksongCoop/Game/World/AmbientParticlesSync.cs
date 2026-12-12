using System;
using System.Collections.Generic;
using System.Text;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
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

    /// <summary>Cuándo mirar otra vez si entró alguien (barato: no recorre la sala).</summary>
    private float _nextPartnerCheck;
    private int _partnersSeen = -1;
    private readonly HashSet<ParticleSystem> _seeded = new();
    private int _restarts;
    private int _received;

    static AmbientParticlesSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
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
            _seeded.Clear();
            _partnersSeen = -1;
            _scans.Restart();
            _nextPartnerCheck = Time.unscaledTime + 0.5f;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        try {
            if (_scans.Due()) {
                SeedWaiting();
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
            SeedWaiting();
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

    /// <summary>
    /// Los sistemas de la sala, los de arriba (los hijos van con su padre), también los apagados: los de ambiente en bucle
    /// o, con <paramref name="seedOnly"/>, todos los que pueden llevar semilla fija.
    /// </summary>
    private List<ParticleSystem> Ambient(bool seedOnly = false) {
        var list = new List<ParticleSystem>();
        foreach (var system in Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            // Los que ya llevan su semilla no se vuelven a mirar al buscar los que esperan
            if (system == null || seedOnly && _seeded.Contains(system) || !IsAmbient(system, seedOnly)) {
                continue;
            }

            list.Add(system);
            if (list.Count > (seedOnly ? MaxSystems * 4 : MaxSystems)) {
                return null;
            }
        }

        return list;
    }

    private bool IsAmbient(ParticleSystem system, bool seedOnly) {
        var go = system.gameObject;
        if (!go.scene.IsValid() || !go.scene.name.StartsWith(_scene, StringComparison.Ordinal) || !seedOnly && !system.main.loop) {
            return false;
        }

        // Los de Hornet o de una marioneta del mod son de cada uno; los de un enemigo solo llevan semilla (van con él)
        var transform = system.transform;
        if (HeroOwnership.IsOwned(transform) || transform.root.name.StartsWith("SilksongCoop", StringComparison.Ordinal) ||
            system.GetComponentInParent<HeroController>(true) != null ||
            !seedOnly && system.GetComponentInParent<HealthManager>(true) != null) {
            return false;
        }

        // Un hijo de otro sistema va con él
        var parent = transform.parent;
        return parent == null || parent.GetComponentInParent<ParticleSystem>(true) == null;
    }

    /// <summary>Semilla fija para los que aún no empezaron: cuando empiecen, saldrán igual en todos los PC.</summary>
    private void SeedWaiting() {
        var systems = Ambient(true);
        if (systems == null) {
            return;
        }

        foreach (var system in systems) {
            if (_seeded.Contains(system)) {
                continue;
            }

            if (AllStopped(system)) {
                Seed(system);
                _seeded.Add(system);
            }
        }
    }

    /// <summary>Todos a la vez, ya llenos: los que están en marcha vuelven a empezar con su semilla.</summary>
    private void Restart(string why) {
        var systems = Ambient();
        if (systems == null) {
            Log.Info($"Partículas de ambiente de {_scene}: demasiados sistemas, se dejan como están");
            return;
        }

        var restarted = 0;
        foreach (var system in systems) {
            if (!system.gameObject.activeInHierarchy) {
                continue;
            }

            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            Seed(system);
            _seeded.Add(system);
            var prewarm = Mathf.Min(MaxPrewarm, Lifetime(system));
            if (prewarm > 0f) {
                // Paso fijo: el mismo resultado en todos los PC
                var steps = Mathf.CeilToInt(prewarm / PrewarmStep);
                system.Simulate(0f, true, true, false);
                for (var i = 0; i < steps; i++) {
                    system.Simulate(PrewarmStep, true, false, false);
                }
            }

            system.Play(true);
            restarted++;
        }

        _restarts++;
        Log.Info($"Partículas de ambiente de {_scene}: {restarted} sistemas vuelven a empezar a la vez ({why}; " +
                 $"veces {_restarts}, avisos recibidos {_received})");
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
