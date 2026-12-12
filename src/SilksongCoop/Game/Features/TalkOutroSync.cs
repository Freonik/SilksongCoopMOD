using System;
using System.Collections.Generic;
using System.Text;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Finales de pelea que siguen a una charla: el jefe vencido se queda de rodillas hasta que alguien le habla, y al acabar la
/// charla su FSM hace el resto (el capitán pirata del asalto de Bay_01 se levanta, salta lejos, se va la tripulación y la
/// batalla termina). La charla solo corre en el PC de quien habla: en los demás el capitán seguía de rodillas para siempre
/// y la batalla sin terminar. Cuando la FSM de quien habló llega a la parte que ya no es charla, los demás PC de la sala
/// llevan la suya a ese mismo estado (si siguen esperando a que se le hable) y apagan su letrero de «Hablar».
/// <para>
/// Se salta lo que toca a la Hornet de quien habló (el empujón del cañonazo, su animación de reto): en los demás PC solo
/// se ve al capitán irse. Solo, o sin sesión, nada cambia.
/// </para>
/// </summary>
internal sealed class TalkOutroSync {
    /// <summary>La FSM de la charla de quien habló llegó a su final (→ la sala).</summary>
    public const MessageType Message = (MessageType) 136;

    private const int MaxSceneBytes = 96;
    private const int MaxNameBytes = 64;

    /// <summary>Lo que dura un aviso que llegó antes de que aquí se encendiera la NPC (se enciende con un segundo de retraso).</summary>
    private const float PendingSeconds = 10f;

    private sealed class Outro {
        public string ObjectName;
        public string FsmName;

        /// <summary>El primer estado que ya no es charla ni toca a la Hornet de quien habló.</summary>
        public string FollowState;

        /// <summary>Estados en los que la NPC sigue esperando a que se le hable: solo desde ellos se sigue al otro PC.</summary>
        public string[] WaitStates;
    }

    private static readonly Outro[] Outros = {
        // Capitán pirata vencido en el asalto de Bay_01: tras «Bay Outro 2» ruge, empuja a la Hornet con un cañonazo y salta
        new() { ObjectName = "Bay Defeat NPC", FsmName = "Control", FollowState = "Jump Away", WaitStates = new[] { "Idle" } }
    };

    private sealed class Tracked {
        public PlayMakerFSM Fsm;
        public Outro Outro;
        public string LastState;
    }

    private readonly List<Tracked> _tracked = new();
    private GameSession _session;
    private string _scene = string.Empty;
    /// <summary>Búsquedas de las NPC con final: las primeras pronto y luego cada vez menos (ver <see cref="ScanSchedule"/>).</summary>
    private readonly ScanSchedule _scans = new(0f);

    private string _pendingName;
    private string _pendingState;
    private float _pendingUntil;

    static TalkOutroSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        Clear();
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        _session = null;
        Clear();
    }

    private void Clear() {
        _tracked.Clear();
        _scene = string.Empty;
        _pendingName = null;
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null || string.IsNullOrEmpty(scene)) {
            return;
        }

        if (scene != _scene) {
            _tracked.Clear();
            _pendingName = null;
            _scene = scene;
            _scans.Restart();
        }

        try {
            if (_scans.Due()) {
                Scan();
            }

            if (_tracked.Count == 0) {
                return;
            }

            foreach (var tracked in _tracked) {
                if (tracked.Fsm == null) {
                    // Se descargó o se volvió a cargar: se busca otra vez ya
                    _scans.Soon();
                    continue;
                }

                var state = tracked.Fsm.enabled && tracked.Fsm.gameObject.activeInHierarchy ? tracked.Fsm.ActiveStateName : null;
                if (state == tracked.LastState) {
                    continue;
                }

                tracked.LastState = state;
                if (state == tracked.Outro.FollowState && _session.CanSend && PartnersHere() > 0) {
                    var writer = _session.Begin(Message);
                    writer.WriteString(Cut(_scene, MaxSceneBytes));
                    writer.WriteString(Cut(tracked.Outro.ObjectName, MaxNameBytes));
                    writer.WriteString(Cut(state, MaxNameBytes));
                    _session.End();
                    Log.Info($"Final tras charla de {tracked.Fsm.name}: llegó a {state}; se avisa a la sala");
                }
            }

            if (_pendingName != null) {
                if (Time.unscaledTime > _pendingUntil) {
                    Log.Info($"Final tras charla de {_pendingName}: la NPC no se encendió aquí a tiempo; se deja como está");
                    _pendingName = null;
                } else if (TryFollow(_pendingName, _pendingState, quiet: true)) {
                    _pendingName = null;
                }
            }
        } catch (Exception e) {
            Log.Warn($"Finales tras charla: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Scan() {
        _tracked.RemoveAll(t => t.Fsm == null);
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (fsm == null || !fsm.gameObject.scene.IsValid() || !fsm.gameObject.scene.isLoaded ||
                !fsm.gameObject.scene.name.StartsWith(_scene, StringComparison.Ordinal)) {
                continue;
            }

            var outro = Find(fsm.gameObject.name, fsm.FsmName);
            if (outro == null || IsTracked(fsm)) {
                continue;
            }

            _tracked.Add(new Tracked { Fsm = fsm, Outro = outro, LastState = fsm.enabled ? fsm.ActiveStateName : null });
        }
    }

    private static Outro Find(string objectName, string fsmName) {
        foreach (var outro in Outros) {
            if (outro.ObjectName == objectName && outro.FsmName == fsmName) {
                return outro;
            }
        }

        return null;
    }

    private bool IsTracked(PlayMakerFSM fsm) {
        foreach (var tracked in _tracked) {
            if (tracked.Fsm == fsm) {
                return true;
            }
        }

        return false;
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var name = reader.ReadString(MaxNameBytes);
        var state = reader.ReadString(MaxNameBytes);
        if (from == null || from.IsLocal || scene != _scene || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(state)) {
            return;
        }

        // Solo los finales conocidos y su estado de seguir: lo demás que llegue se ignora
        Outro known = null;
        foreach (var outro in Outros) {
            if (outro.ObjectName == name && outro.FollowState == state) {
                known = outro;
            }
        }

        if (known == null) {
            return;
        }

        Scan();
        if (!TryFollow(name, state, quiet: false)) {
            // La NPC se enciende un segundo después de que el jefe cae: puede que aquí todavía no
            _pendingName = name;
            _pendingState = state;
            _pendingUntil = Time.unscaledTime + PendingSeconds;
        }
    }

    private bool TryFollow(string name, string state, bool quiet) {
        foreach (var tracked in _tracked) {
            var fsm = tracked.Fsm;
            if (fsm == null || tracked.Outro.ObjectName != name || tracked.Outro.FollowState != state) {
                continue;
            }

            if (!fsm.enabled || !fsm.gameObject.activeInHierarchy) {
                if (!quiet) {
                    Log.Info($"Final tras charla de {name}: aquí la NPC todavía no está encendida; se espera");
                }

                continue;
            }

            var current = fsm.ActiveStateName;
            if (Array.IndexOf(tracked.Outro.WaitStates, current) < 0) {
                // Ya va por su cuenta (aquí también se le habló) o ya terminó
                Log.Info($"Final tras charla de {name}: aquí ya está en {current}; se deja seguir");
                return true;
            }

            try {
                fsm.GetComponent<InteractableBase>()?.Deactivate(false);
                fsm.Fsm.SetState(state);

                // Puesto desde aquí: no se vuelve a avisar
                tracked.LastState = fsm.ActiveStateName;
                Log.Info($"Final tras charla de {name}: otro PC habló y llegó a {state}; aquí pasa de {current} a {state}");
            } catch (Exception e) {
                Log.Warn($"Final tras charla de {name}: no se pudo seguir al otro PC ({e.GetType().Name}: {e.Message})");
            }

            return true;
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

    private static string Cut(string text, int maxBytes) {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) {
            return text;
        }

        var end = Math.Min(text.Length, maxBytes);
        while (end > 0 && Encoding.UTF8.GetByteCount(text.Substring(0, end)) > maxBytes) {
            end--;
        }

        return text.Substring(0, end);
    }
}
