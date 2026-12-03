using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// FSM de la sala que eligen al azar entre hijos con enemigos (el «Wave Spawner» de Cog_05 enciende al cargar una de seis
/// oleadas con <c>GetRandomChild</c>). Cada PC tiraba sus dados: en uno salía una oleada y en otro otra, y en el compañero
/// los enemigos que movía el otro PC quedaban dentro de una oleada apagada (invisibles) mientras se veían otros quietos.
/// Manda la elección del dueño de la sala: la avisa (y la repite cada tanto, para quien llega después) y los demás la
/// toman, al elegir si ya les llegó o cambiando la que encendieron si les llega después.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Delante del aviso de una elección, en un evento de registro: «#rc:clave:hijo».</summary>
    private const string ChoiceMark = "#rc:";

    /// <summary>Cada cuánto repite el dueño de la sala sus elecciones mientras hay compañeros en ella.</summary>
    private const float ChoiceResendSeconds = 3f;

    /// <summary>Elecciones guardadas como mucho (las de salas ya descargadas se borran).</summary>
    private const int MaxRoomChoices = 64;

    /// <summary>Una elección al azar de una FSM de la sala, en este PC.</summary>
    private sealed class RoomChoice {
        public string Scene;
        public Fsm Fsm;
        public GetRandomChild Action;
        public GameObject Parent;
        public GameObject Chosen;
        public bool Sent;
    }

    private readonly Dictionary<uint, RoomChoice> _roomChoices = new();

    /// <summary>Elecciones del dueño que llegaron antes de que esta FSM eligiera aquí.</summary>
    private readonly Dictionary<uint, string> _pendingChoices = new();

    private readonly List<uint> _staleChoices = new();
    private float _nextChoiceResend;
    private int _choicesSent;
    private int _choicesApplied;

    private static void InstallRoomChoices(Harmony harmony) {
        var enter = AccessTools.Method(typeof(GetRandomChild), nameof(GetRandomChild.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró GetRandomChild.OnEnter: lo que una sala elige al azar (oleadas) puede salir distinto en cada PC");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RoomChoicePrefix)),
            postfix: new HarmonyMethod(typeof(EnemySync), nameof(RoomChoicePostfix)));
    }

    /// <summary>Si ya llegó la elección del dueño de la sala, se toma esa en vez de tirar los dados.</summary>
    private static bool RoomChoicePrefix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._pendingChoices.Count == 0) {
            return true;
        }

        try {
            if (!sync.IsRoomChoice(__instance, out var key, out var parent) ||
                !sync._pendingChoices.TryGetValue(key, out var name)) {
                return true;
            }

            var chosen = parent.transform.Find(name);
            if (chosen == null) {
                return true;
            }

            sync._pendingChoices.Remove(key);
            sync._choicesApplied++;
            Log.Info($"{parent.name}: sale {name}, como en el PC del dueño de la sala");
            __instance.storeResult.Value = chosen.gameObject;
            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Elección de la sala: {e.Message}");
            return true;
        }
    }

    /// <summary>Apunta lo que salió (en el dueño, para avisarlo; en los demás, para cambiarlo si llega otra cosa).</summary>
    private static void RoomChoicePostfix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null) {
            return;
        }

        try {
            var chosen = __instance.storeResult?.Value;
            if (chosen == null || !sync.IsRoomChoice(__instance, out var key, out var parent)) {
                return;
            }

            if (sync._roomChoices.Count >= MaxRoomChoices) {
                sync.PruneRoomChoices();
                if (sync._roomChoices.Count >= MaxRoomChoices) {
                    return;
                }
            }

            sync._roomChoices[key] = new RoomChoice {
                Scene = parent.scene.name, Fsm = __instance.Fsm, Action = __instance, Parent = parent, Chosen = chosen
            };
        } catch (Exception e) {
            Log.Warn($"Apuntar la elección de la sala: {e.Message}");
        }
    }

    /// <summary>
    /// Una elección de una FSM de la sala (no de un enemigo ni de un director) entre hijos que llevan enemigos. La clave
    /// sale de la ruta de la FSM y su estado, igual en todos los PC.
    /// </summary>
    private bool IsRoomChoice(GetRandomChild action, out uint key, out GameObject parent) {
        key = 0;
        parent = null;
        var fsm = action.Fsm;
        var owner = fsm?.GameObject;
        if (owner == null || owner.GetComponentInParent<HealthManager>(true) != null || DirectorOf(fsm) != null) {
            return false;
        }

        parent = fsm.GetOwnerDefaultTarget(action.gameObject);
        if (parent == null || parent.GetComponentInChildren<HealthManager>(true) == null) {
            return false;
        }

        key = EnemyFrame.Hash(PathOf(owner.transform) + "/" + fsm.Name + "/" + fsm.ActiveStateName);
        return true;
    }

    /// <summary>En el dueño de la sala: avisa de sus elecciones nuevas y las repite cada tanto si hay compañeros.</summary>
    private void SendRoomChoices(float now) {
        if (_roomChoices.Count == 0 || !_session.IsLocalSceneOwner) {
            return;
        }

        var resend = now >= _nextChoiceResend;
        if (resend) {
            _nextChoiceResend = now + ChoiceResendSeconds;
            if (!PartnersHere()) {
                return;
            }
        }

        foreach (var pair in _roomChoices) {
            var choice = pair.Value;
            if (choice.Scene != _scene || choice.Chosen == null || choice.Sent && !resend) {
                continue;
            }

            var text = ChoiceMark + pair.Key.ToString("x8") + ":" + choice.Chosen.name;
            if (!choice.Sent) {
                choice.Sent = true;
                _choicesSent++;
                SendRoomEvent(EnemyFrame.RoomEventKind.Register, 0, string.Empty, text);
                continue;
            }

            // La repetición, sin llenar el registro
            _writeRoomEvent.SceneHash = _sceneHash;
            _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Register;
            _writeRoomEvent.FsmId = 0;
            _writeRoomEvent.FromState = string.Empty;
            _writeRoomEvent.Event = text;
            _writeRoomEvent.ActionIndex = 0;
            _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
            _session.End();
        }
    }

    private bool PartnersHere() {
        foreach (var player in _session.Players) {
            if (!player.IsLocal && player.Scene == _scene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>En los demás: la elección del dueño de la sala. False si el evento no es una elección.</summary>
    private bool ApplyRoomChoice(int from, string text) {
        if (!text.StartsWith(ChoiceMark, StringComparison.Ordinal)) {
            return false;
        }

        var body = text.Substring(ChoiceMark.Length);
        var colon = body.IndexOf(':');
        if (colon != 8 || !uint.TryParse(body.Substring(0, 8), System.Globalization.NumberStyles.HexNumber, null, out var key) ||
            body.Length == colon + 1 || _session.IsLocalSceneOwner) {
            return true;
        }

        var name = body.Substring(colon + 1);
        if (!_roomChoices.TryGetValue(key, out var choice) || choice.Parent == null) {
            // Aquí aún no eligió: elegirá esta
            if (_pendingChoices.Count < MaxRoomChoices) {
                _pendingChoices[key] = name;
            }

            return true;
        }

        if (choice.Chosen != null && choice.Chosen.name == name) {
            return true;
        }

        var chosen = choice.Parent.transform.Find(name);
        if (chosen == null) {
            Log.Warn($"{choice.Parent.name}: el dueño de la sala (PC de {from}) eligió {Clip(name)}, que aquí no existe");
            return true;
        }

        // Lo que encendió aquí la elección propia se apaga, y se enciende la del dueño
        var local = choice.Chosen;
        if (local != null && local != chosen.gameObject && local.activeSelf && !chosen.gameObject.activeSelf) {
            local.SetActive(false);
            chosen.gameObject.SetActive(true);
        }

        choice.Action.storeResult.Value = chosen.gameObject;
        choice.Chosen = chosen.gameObject;
        _choicesApplied++;
        Log.Info($"{choice.Parent.name}: sale {name} en vez de {(local != null ? local.name : "nada")}, como en el PC del dueño de la sala");
        return true;
    }

    /// <summary>Quita las elecciones de FSM que ya no existen (salas descargadas).</summary>
    private void PruneRoomChoices() {
        _staleChoices.Clear();
        foreach (var pair in _roomChoices) {
            if (pair.Value.Parent == null || pair.Value.Fsm?.GameObject == null) {
                _staleChoices.Add(pair.Key);
            }
        }

        foreach (var key in _staleChoices) {
            _roomChoices.Remove(key);
        }
    }
}
