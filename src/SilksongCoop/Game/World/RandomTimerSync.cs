using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los efectos de fondo que una sala enciende al azar cada poco (<c>ActivateRandomChildrenTimer</c>: los cañonazos que
/// caen al agua durante el asalto pirata de Bay_01), iguales en todas las pantallas. Cada PC elegía con su propio azar qué
/// hijo encender y cuándo, y en uno salía un chorro de agua junto al muelle que en el otro no estaba.
/// <list type="bullet">
/// <item>Con compañeros en la sala, solo el dueño de la sala (<see cref="GameSession.IsLocalSceneOwner"/>) deja correr el
/// temporizador; avisa de cada hijo que se enciende y los demás PC encienden ese mismo, con el suyo parado.</item>
/// <item>Los que dependen de dónde está Hornet (radio o zona del héroe) siguen siendo de cada PC: salen junto a cada
/// una.</item>
/// <item>Solo, o sin sesión, nada cambia.</item>
/// </list>
/// </summary>
internal sealed class RandomTimerSync {
    /// <summary>Hijos que el temporizador encendió en el PC del dueño de la sala (dueño → la sala).</summary>
    public const MessageType Message = (MessageType) 135;

    private const int MaxSceneBytes = 96;
    private const int MaxChildrenPerMessage = 16;

    /// <summary>Más temporizadores que estos en una sala no se tocan (salas raras: mejor dejarlas como están).</summary>
    private const int MaxTimers = 64;

    private static AccessTools.FieldRef<ActivateRandomChildrenTimer, float> _heroRadius;
    private static AccessTools.FieldRef<ActivateRandomChildrenTimer, TrackTriggerObjects> _heroTrigger;
    private static bool _ready;
    private static RandomTimerSync _current;

    /// <summary>Mientras se llama a <c>Enable</c> desde aquí, para que el parche no lo pare.</summary>
    private static bool _enabling;

    private sealed class Timer {
        public ActivateRandomChildrenTimer Component;
        public uint Id;
        public bool[] WasActive = Array.Empty<bool>();

        /// <summary>Dos con la misma ruta: no se sabe cuál es cuál en el otro PC, y se deja de lado.</summary>
        public bool Duplicate;
    }

    private readonly List<Timer> _timers = new();
    private readonly Dictionary<uint, Timer> _byId = new();
    private readonly List<ushort> _turnedOn = new();
    private GameSession _session;
    private string _scene = string.Empty;
    /// <summary>Búsquedas de temporizadores: las primeras pronto y luego cada vez menos (ver <see cref="ScanSchedule"/>).</summary>
    private readonly ScanSchedule _scans = new(0.3f);
    private bool _holding;
    private int _sent;
    private int _applied;

    static RandomTimerSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var type = typeof(ActivateRandomChildrenTimer);
        try {
            _heroRadius = AccessTools.FieldRefAccess<ActivateRandomChildrenTimer, float>("heroRadius");
            _heroTrigger = AccessTools.FieldRefAccess<ActivateRandomChildrenTimer, TrackTriggerObjects>("heroTrigger");
        } catch (Exception e) {
            Log.Warn($"Efectos de fondo al azar: ActivateRandomChildrenTimer cambió ({e.Message}); cada PC los elegirá a su azar");
            return;
        }

        var onEnable = AccessTools.DeclaredMethod(type, "OnEnable");
        var enable = AccessTools.DeclaredMethod(type, nameof(ActivateRandomChildrenTimer.Enable));
        if (onEnable == null || enable == null) {
            Log.Warn("Efectos de fondo al azar: ActivateRandomChildrenTimer no es como se esperaba; cada PC los elegirá a su azar");
            return;
        }

        harmony.Patch(onEnable, postfix: new HarmonyMethod(typeof(RandomTimerSync), nameof(OnEnablePostfix)));
        harmony.Patch(enable, prefix: new HarmonyMethod(typeof(RandomTimerSync), nameof(EnablePrefix)));
        _ready = true;
        Log.Info("Efectos de fondo al azar (cañonazos del asalto pirata) iguales en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _current = this;
        Clear();
        _sent = _applied = 0;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        Release();
        _session = null;
        if (_current == this) {
            _current = null;
        }

        Clear();
    }

    private void Clear() {
        _timers.Clear();
        _byId.Clear();
        _scene = string.Empty;
        _holding = false;
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (!_ready || _session == null || string.IsNullOrEmpty(scene)) {
            return;
        }

        if (scene != _scene) {
            _timers.Clear();
            _byId.Clear();
            _holding = false;
            _scene = scene;
            _scans.Restart();
        }

        var gm = GameManager.instance;
        if (gm == null || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        try {
            if (_scans.Due()) {
                Scan();
            }

            if (_timers.Count == 0) {
                return;
            }

            var hold = PartnersHere() > 0 && !_session.IsLocalSceneOwner;
            if (hold != _holding) {
                _holding = hold;
                foreach (var timer in _timers) {
                    if (timer.Component == null) {
                        continue;
                    }

                    if (hold) {
                        timer.Component.Disable();
                    } else {
                        EnableOwn(timer.Component);
                    }
                }

                Log.Info($"Efectos de fondo al azar de {_scene}: {_timers.Count} temporizadores " +
                         (hold ? "parados; los elige el dueño de la sala" : "en marcha aquí") +
                         $" (enviados {_sent}, aplicados {_applied})");
            }

            if (!hold && PartnersHere() > 0 && _session.CanSend) {
                SendTurnedOn();
            } else {
                Remember();
            }
        } catch (Exception e) {
            Log.Warn($"Efectos de fondo al azar: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Los temporizadores de la sala que no dependen de dónde está Hornet.</summary>
    private void Scan() {
        // La sala se volvió a cargar entera: se empieza de cero (también los repetidos de antes)
        var alive = false;
        foreach (var timer in _timers) {
            alive |= timer.Component != null;
        }

        if (!alive) {
            _timers.Clear();
            _byId.Clear();
        }

        var found = Object.FindObjectsByType<ActivateRandomChildrenTimer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var component in found) {
            if (_timers.Count >= MaxTimers) {
                break;
            }

            if (component == null || !component.gameObject.scene.IsValid() || !component.gameObject.scene.isLoaded ||
                !component.gameObject.scene.name.StartsWith(_scene, StringComparison.Ordinal) ||
                _heroRadius(component) > Mathf.Epsilon || _heroTrigger(component) != null) {
                continue;
            }

            var id = Fnv(LootSeeds.RoomPath(component.transform));
            if (_byId.TryGetValue(id, out var known)) {
                if (known.Duplicate || known.Component == component) {
                    continue;
                }

                if (known.Component == null) {
                    // La sala se volvió a cargar (otra vez la misma): el de antes ya no existe
                    known.Component = component;
                    known.WasActive = Array.Empty<bool>();
                    if (_holding) {
                        component.Disable();
                    }
                } else {
                    known.Component = null;
                    known.Duplicate = true;
                }

                continue;
            }

            var timer = new Timer { Component = component, Id = id };
            _timers.Add(timer);
            _byId[id] = timer;
            if (_holding) {
                component.Disable();
            }
        }
    }

    /// <summary>Lo encendido desde la última vez, a la sala (dueño).</summary>
    private void SendTurnedOn() {
        foreach (var timer in _timers) {
            var component = timer.Component;
            if (component == null) {
                continue;
            }

            _turnedOn.Clear();
            var children = component.transform;
            if (timer.WasActive.Length != children.childCount) {
                timer.WasActive = new bool[children.childCount];
                for (var i = 0; i < children.childCount; i++) {
                    timer.WasActive[i] = children.GetChild(i).gameObject.activeSelf;
                }

                continue;
            }

            for (var i = 0; i < children.childCount && i <= ushort.MaxValue; i++) {
                var active = children.GetChild(i).gameObject.activeSelf;
                if (active && !timer.WasActive[i] && component.isActiveAndEnabled &&
                    _turnedOn.Count < MaxChildrenPerMessage) {
                    _turnedOn.Add((ushort) i);
                }

                timer.WasActive[i] = active;
            }

            if (_turnedOn.Count == 0) {
                continue;
            }

            var writer = _session.Begin(Message);
            writer.WriteString(Cut(_scene));
            writer.WriteUInt(timer.Id);
            writer.WriteByte((byte) _turnedOn.Count);
            foreach (var index in _turnedOn) {
                writer.WriteUShort(index);
            }

            _session.End();
            _sent++;
            if (_sent <= 3) {
                Log.Info($"Efectos de fondo al azar de {_scene}: se avisa de {_turnedOn.Count} encendidos de " +
                         $"{component.name} ({component.transform.GetChild(_turnedOn[0]).name}; aviso {_sent})");
            }
        }
    }

    /// <summary>Sin enviar: se apunta cómo están, para que al pasar a ser dueño no se avise de lo ya encendido.</summary>
    private void Remember() {
        foreach (var timer in _timers) {
            var children = timer.Component != null ? timer.Component.transform : null;
            if (children == null) {
                continue;
            }

            if (timer.WasActive.Length != children.childCount) {
                timer.WasActive = new bool[children.childCount];
            }

            for (var i = 0; i < children.childCount; i++) {
                timer.WasActive[i] = children.GetChild(i).gameObject.activeSelf;
            }
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var id = reader.ReadUInt();
        var count = reader.ReadByte();
        if (count > MaxChildrenPerMessage) {
            return;
        }

        _turnedOn.Clear();
        for (var i = 0; i < count; i++) {
            _turnedOn.Add(reader.ReadUShort());
        }

        if (from == null || from.IsLocal || scene != _scene || !_holding || !_byId.TryGetValue(id, out var timer) ||
            timer.Component == null || !timer.Component.isActiveAndEnabled) {
            return;
        }

        var children = timer.Component.transform;
        foreach (var index in _turnedOn) {
            if (index < children.childCount) {
                children.GetChild(index).gameObject.SetActive(true);
                _applied++;
            }
        }
    }

    /// <summary>Al salir de la sesión, los parados vuelven a correr.</summary>
    private void Release() {
        if (!_holding) {
            return;
        }

        foreach (var timer in _timers) {
            if (timer.Component != null) {
                EnableOwn(timer.Component);
            }
        }

        _holding = false;
    }

    private static void EnableOwn(ActivateRandomChildrenTimer component) {
        _enabling = true;
        try {
            component.Enable();
        } finally {
            _enabling = false;
        }
    }

    /// <summary>Al encenderse otra vez arranca su rutina: si este PC no lo lleva, se para ya (antes de su primera espera).</summary>
    private static void OnEnablePostfix(ActivateRandomChildrenTimer __instance) {
        var sync = _current;
        if (sync != null && sync._holding && sync.Tracks(__instance)) {
            __instance.Disable();
        }
    }

    /// <summary>Lo que lo vuelva a encender (una FSM, el juego) no lo pone en marcha en un PC que no lo lleva.</summary>
    private static bool EnablePrefix(ActivateRandomChildrenTimer __instance) {
        var sync = _current;
        return _enabling || sync == null || !sync._holding || !sync.Tracks(__instance);
    }

    private bool Tracks(ActivateRandomChildrenTimer component) {
        foreach (var timer in _timers) {
            if (timer.Component == component) {
                return true;
            }
        }

        return false;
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
