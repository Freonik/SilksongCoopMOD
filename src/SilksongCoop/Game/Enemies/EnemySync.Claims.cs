using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Escenas que empieza un jugador y que mueven a un enemigo: el santuario de la Primera Tejedora la saca de su jaula, la
/// lanza hacia arriba y espera a que caiga antes de devolverle el mando a Hornet. Esa FSM corre solo en el PC del que la
/// activó, y si allí el enemigo es marioneta no se mueve (su física y su FSM están apagadas): Hornet se queda sin mando
/// para siempre. Mientras la Hornet de aquí está sin mando, si una FSM de la sala de este PC entra en un estado que toca a
/// un enemigo, este PC lo reclama (el reparto se lo da enseguida y lo mantiene con él un rato) y lleva esa escena: los
/// demás PC la siguen desde ese estado, y así la sala cambia igual en todos (la estatua, el recuerdo, la cámara).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Cuánto dura un reclamo desde el último estado que tocó al enemigo.</summary>
    private const float ClaimSeconds = 15f;

    /// <summary>Entre dos avisos del mismo reclamo.</summary>
    private const float ClaimResendSeconds = 1f;

    /// <summary>Campos de cada tipo de acción que apuntan a un objeto (el dueño de la acción o uno dado).</summary>
    private static readonly Dictionary<Type, FieldInfo[]> ClaimTargetFields = new();

    /// <summary>FSM de la sala cuya escena lleva este PC (la que reclamó un enemigo aquí).</summary>
    private readonly HashSet<Fsm> _ledScenes = new();

    private int _claimsSent;
    private int _claimsReceived;

    private static void InstallClaims(Harmony harmony) {
        var enterState = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enterState == null) {
            Log.Warn("No se encontró Fsm.EnterState: las escenas de un jugador que mueven a un enemigo de otro PC pueden quedarse paradas");
            return;
        }

        harmony.Patch(enterState, prefix: new HarmonyMethod(typeof(EnemySync), nameof(ClaimEnterPrefix)));
    }

    private static void ClaimEnterPrefix(Fsm __instance, FsmState state) {
        var sync = _current;
        if (sync == null || state == null || sync._roomFsmIds.Count == 0 || !sync._roomFsmIds.ContainsKey(__instance)) {
            return;
        }

        // De qué estado viene (al entrar, el activo ya es el nuevo)
        sync._lastEntered.TryGetValue(__instance, out var previous);
        sync._lastEntered[__instance] = state;

        if (sync._followedByFsm.TryGetValue(__instance, out var followed)) {
            // Lo que esta FSM ya recorrió aquí por su cuenta no se le vuelve a poner
            if (followed.Visited.Count < 256) {
                followed.Visited.Add(state.Name);
            }

            return;
        }

        if (_applyingRoomEvent || _applyingDirector || _context != null) {
            return;
        }

        // Una interacción de aquí que lleva a una escena que mueve a un enemigo (el santuario de la Primera Pecadora): la
        // escena entera (diálogo incluido) sale también en los demás PC, que la siguen desde este estado
        if (!sync._ledScenes.Contains(__instance) && EnteredByInteract(__instance, previous, state) &&
            sync.LeadsToEnemy(__instance, state)) {
            sync._ledScenes.Add(__instance);
            Log.Info($"La escena de {__instance.Name} empieza con una interacción de aquí: los demás la ven desde {state.Name}");
        }

        var hero = HeroController.instance;
        // Caída (sin mando hasta que la levanten) no es una escena: con ella en el suelo, la zona de los pinchos de
        // Bone_02 que manda «GO UP» a la calavera que la toca reclamaba a la calavera y se avisaba 50 veces por segundo
        if (hero == null || !hero.controlReqlinquished || Features.Revive.LocalDowned || IsEnemyMessenger(__instance)) {
            sync.LeadScene(__instance, state.Name);
            return;
        }

        try {
            foreach (var action in state.Actions) {
                if (action == null || !action.Enabled) {
                    continue;
                }

                foreach (var field in FieldsOf(action.GetType())) {
                    var target = field.GetValue(action) switch {
                        FsmOwnerDefault owner => __instance.GetOwnerDefaultTarget(owner),
                        FsmGameObject gameObject => gameObject.Value,
                        _ => null
                    };

                    if (target != null) {
                        sync.ClaimTouched(target, __instance, state.Name);
                    }
                }
            }
        } catch (Exception e) {
            Log.Warn($"Mirar a quién mueve {__instance.Name}/{state.Name}: {e.Message}");
        }

        sync.LeadScene(__instance, state.Name);
    }

    /// <summary>
    /// FSM «enemy_message» de la sala (101 en 22 salas): una zona que, cuando la toca un enemigo, le manda un evento (darse
    /// la vuelta: «GO UP», «GO LEFT»…). La toca el enemigo, no el jugador: no es una escena, y en la marioneta el evento
    /// no hace nada (lo obedece el PC que la mueve, donde también la toca).
    /// </summary>
    private static bool IsEnemyMessenger(Fsm fsm) => fsm.Name == "enemy_message";

    /// <summary>La FSM de la sala lleva una escena reclamada aquí: cada estado en que entra se avisa a los demás.</summary>
    private void LeadScene(Fsm fsm, string stateName) {
        if (!_ledScenes.Contains(fsm) || _session == null || !_session.CanSend ||
            !_roomFsmIds.TryGetValue(fsm, out var id)) {
            return;
        }

        // Una escena no pasa por el mismo estado más de unas veces por segundo: si lo hace es un bucle de la FSM
        if (Flooding(id, "escena " + stateName)) {
            return;
        }

        _writeRoomEvent.ActionIndex = 0;
        SendRoomEvent(EnemyFrame.RoomEventKind.SceneState, id, stateName, fsm.Name);
    }

    /// <summary>
    /// En los demás PC: los estados de la escena que lleva otro jugador. Se recorren en orden y sin cortar al que va
    /// detrás: quien lee el diálogo o tiene que enlazar sigue a su ritmo (su FSM avanza sola por los mismos estados) y
    /// solo se le empuja al siguiente si se queda parado (ver <see cref="UpdateFollowedScenes"/>).
    /// </summary>
    private void ApplySceneState(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_roomFsms.TryGetValue(received.FsmId, out var fsm) || fsm == null || fsm.Fsm == null ||
            _ledScenes.Contains(fsm.Fsm)) {
            return;
        }

        if (!_followedByFsm.TryGetValue(fsm.Fsm, out var followed)) {
            followed = new FollowedScene { Fsm = fsm, Leader = from.Id, LastState = fsm.ActiveStateName };
            _followedByFsm[fsm.Fsm] = followed;
            Log.Info($"{fsm.name}/{fsm.FsmName}: sigo la escena del PC de {from.Id} desde {received.FromState}");
        }

        if (followed.Queue.Count < 64) {
            followed.Queue.Add(received.FromState);
        }
    }

    /// <summary>Una escena de otro PC que esta FSM de la sala sigue aquí.</summary>
    private sealed class FollowedScene {
        public PlayMakerFSM Fsm;
        public ushort Leader;

        /// <summary>Estados por los que pasó allí y aquí aún no.</summary>
        public readonly List<string> Queue = new();

        /// <summary>Estados por los que pasó aquí desde que la sigue.</summary>
        public readonly HashSet<string> Visited = new();

        public string LastState;
        public float Since;
    }

    /// <summary>FSM de la sala que siguen la escena de otro PC.</summary>
    private readonly Dictionary<Fsm, FollowedScene> _followedByFsm = new();

    /// <summary>Lo que espera al jugador (diálogo, enlazar) tiene este margen antes de empujarlo con los demás.</summary>
    private const float FollowPlayerWaitSeconds = 45f;

    /// <summary>Un estado que no espera al jugador y en el que esta copia se queda atrás.</summary>
    private const float FollowStuckSeconds = 1.5f;

    private void UpdateFollowedScenes() {
        if (_followedByFsm.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        foreach (var followed in _followedByFsm.Values) {
            var fsm = followed.Fsm;
            if (fsm == null || fsm.Fsm == null) {
                continue;
            }

            var current = fsm.ActiveStateName;
            if (current != followed.LastState) {
                followed.LastState = current;
                followed.Since = now;
            }

            // Lo que ya hizo aquí por su cuenta sale de la cola
            while (followed.Queue.Count > 0 && (followed.Queue[0] == current || followed.Visited.Contains(followed.Queue[0]))) {
                followed.Queue.RemoveAt(0);
            }

            if (followed.Queue.Count == 0) {
                continue;
            }

            var state = fsm.Fsm.ActiveState;
            var waitsInteract = WaitsForInteract(state);
            var limit = waitsInteract ? 0f : WaitsForPlayer(state) ? FollowPlayerWaitSeconds : FollowStuckSeconds;
            if (now - followed.Since < limit) {
                continue;
            }

            var next = followed.Queue[0];
            followed.Queue.RemoveAt(0);
            try {
                if (waitsInteract) {
                    // Allí empezó con una interacción con este objeto, y su escena apaga sus colisiones (el santuario en
                    // «Look Back»). Si aquí siguieran encendidas, tapaban la interacción del objeto de al lado (el
                    // espíritu que sale tras la pelea, en el mismo sitio) y el aviso no hacía nada
                    foreach (var collider in fsm.GetComponents<Collider2D>()) {
                        collider.enabled = false;
                    }
                }

                _applyingRoomEvent = true;
                fsm.Fsm.SetState(next);
                _roomEventsApplied++;
                Log.Info($"{fsm.name}/{fsm.FsmName}: de {current} a {next}, como en la escena del PC de {followed.Leader}");
            } catch (Exception e) {
                Log.Warn($"Seguir la escena {fsm.name}/{fsm.FsmName} en {next}: {e.Message}");
            } finally {
                _applyingRoomEvent = false;
            }
        }
    }

    /// <summary>Si el estado espera al jugador: un diálogo o que enlace (o cualquier otra entrada).</summary>
    private static bool WaitsForPlayer(FsmState state) {
        if (state?.Actions == null) {
            return false;
        }

        foreach (var action in state.Actions) {
            var name = action?.GetType().Name;
            if (name != null && (name.Contains("Dialogue") || name.StartsWith("ListenFor", StringComparison.Ordinal) ||
                                 name.Contains("WaitForInput"))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Último estado en que entró cada FSM de la sala.</summary>
    private readonly Dictionary<Fsm, FsmState> _lastEntered = new();

    /// <summary>
    /// Si se entra en este estado por el INTERACT del anterior. Si no se sabe el anterior (entró antes de revisar la
    /// sala, como el «Idle» del santuario), basta con que algún estado lleve a este con INTERACT.
    /// </summary>
    private static bool EnteredByInteract(Fsm fsm, FsmState previous, FsmState state) {
        if (previous != null) {
            return InteractLeadsTo(previous, state.Name);
        }

        foreach (var candidate in fsm.States) {
            if (InteractLeadsTo(candidate, state.Name)) {
                return true;
            }
        }

        return false;
    }

    private static bool InteractLeadsTo(FsmState from, string to) {
        if (from?.Transitions == null) {
            return false;
        }

        foreach (var transition in from.Transitions) {
            if (transition?.EventName == "INTERACT" && transition.ToState == to) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Si desde este estado, siguiendo sus transiciones, la FSM llega a mover a un enemigo de la sala.</summary>
    private readonly Dictionary<Fsm, bool> _leadsToEnemy = new();

    private bool LeadsToEnemy(Fsm fsm, FsmState start) {
        if (_leadsToEnemy.TryGetValue(fsm, out var known)) {
            return known;
        }

        var found = false;
        try {
            var seen = new HashSet<string>();
            var pending = new Queue<FsmState>();
            pending.Enqueue(start);
            while (pending.Count > 0 && seen.Count < 64 && !found) {
                var state = pending.Dequeue();
                if (state == null || !seen.Add(state.Name)) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action == null || !action.Enabled) {
                        continue;
                    }

                    foreach (var field in FieldsOf(action.GetType())) {
                        var target = field.GetValue(action) switch {
                            FsmOwnerDefault owner => fsm.GetOwnerDefaultTarget(owner),
                            FsmGameObject gameObject => gameObject.Value,
                            _ => null
                        };

                        var health = target != null ? target.GetComponentInParent<HealthManager>(true) : null;
                        if (health != null && _byHealth.ContainsKey(health)) {
                            found = true;
                            break;
                        }
                    }

                    if (found) {
                        break;
                    }
                }

                foreach (var transition in state.Transitions) {
                    var next = transition?.ToFsmState ?? fsm.GetState(transition?.ToState);
                    if (next != null) {
                        pending.Enqueue(next);
                    }
                }
            }
        } catch (Exception e) {
            Log.Warn($"Mirar si {fsm.Name} lleva a un enemigo: {e.Message}");
        }

        _leadsToEnemy[fsm] = found;
        return found;
    }

    private static FieldInfo[] FieldsOf(Type type) {
        if (ClaimTargetFields.TryGetValue(type, out var fields)) {
            return fields;
        }

        var found = new List<FieldInfo>();
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
            if (field.FieldType == typeof(FsmOwnerDefault) || field.FieldType == typeof(FsmGameObject)) {
                found.Add(field);
            }
        }

        fields = found.ToArray();
        ClaimTargetFields[type] = fields;
        return fields;
    }

    private void ClaimTouched(GameObject target, Fsm fsm, string stateName) {
        var health = target.GetComponentInParent<HealthManager>(true);
        // También si ya es de aquí: el reclamo evita que el reparto se lo lleve a mitad de la escena
        if (health == null || !_byHealth.TryGetValue(health, out var enemy) || enemy.Dead || _session == null ||
            !_session.CanSend) {
            return;
        }

        if (_followedByFsm.ContainsKey(fsm)) {
            // Esta escena la lleva otro PC: el enemigo es de quien la empezó
            return;
        }

        if (_fightElsewhere && enemy.Puppet && enemy.CalmStates != null) {
            // La pelea con este jefe ya va en el PC de otro (quien entra tarde): una escena de aquí no se lo quita
            return;
        }

        var now = Time.unscaledTime;
        var me = _session.LocalId;
        if (enemy.ClaimedBy != 0 && enemy.ClaimedBy != me && now < enemy.ClaimUntil) {
            // Ya lo reclamó otro (los dos empezaron la misma escena): se queda con él
            return;
        }

        enemy.ClaimedBy = me;
        enemy.ClaimUntil = now + ClaimSeconds;
        if (_ledScenes.Add(fsm)) {
            Log.Info($"La escena de {fsm.Name} la lleva este PC: los demás la siguen desde {stateName}");
        }

        if (now - enemy.ClaimSentAt < ClaimResendSeconds) {
            return;
        }

        enemy.ClaimSentAt = now;
        _claimsSent++;
        _writeRoomEvent.ActionIndex = 0;
        SendRoomEvent(EnemyFrame.RoomEventKind.Claim, enemy.Id, fsm.Name, stateName);
        Log.Info($"Reclamo {enemy.Root.name}: lo mueve {fsm.Name}/{stateName} con la Hornet de aquí sin mando");
        if (_session.IsLocalSceneOwner) {
            _nextAssign = 0f;
        }
    }

    /// <summary>Otro PC reclamó un enemigo para su escena: el reparto se lo da (lo decide el dueño de la sala).</summary>
    private void ApplyClaim(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Dead || enemy.Root == null) {
            return;
        }

        var now = Time.unscaledTime;
        if (enemy.ClaimedBy != 0 && enemy.ClaimedBy != from.Id && now < enemy.ClaimUntil) {
            return;
        }

        enemy.ClaimedBy = from.Id;
        enemy.ClaimUntil = now + ClaimSeconds;
        _claimsReceived++;
        Log.Info($"{from.Id} reclama {enemy.Root.name} para {received.FromState}/{received.Event}");
        if (_session.IsLocalSceneOwner) {
            _nextAssign = 0f;
        }
    }

    private static bool WaitsForInteract(FsmState state) {
        if (state?.Transitions == null) {
            return false;
        }

        foreach (var transition in state.Transitions) {
            if (transition?.EventName == "INTERACT") {
                return true;
            }
        }

        return false;
    }

    /// <summary>En el reparto: quien lo reclamó, si sigue en la sala y puede moverlo; 0 si no hay reclamo.</summary>
    private ushort ClaimedController(Enemy enemy, float now) {
        if (enemy.ClaimedBy == 0) {
            return 0;
        }

        if (now >= enemy.ClaimUntil) {
            enemy.ClaimedBy = 0;
            return 0;
        }

        foreach (var candidate in _candidates) {
            if (candidate.Key == enemy.ClaimedBy) {
                return enemy.ClaimedBy;
            }
        }

        return 0;
    }
}
