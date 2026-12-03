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
        if (sync == null || state == null || _applyingRoomEvent || _applyingDirector || _context != null ||
            sync._roomFsmIds.Count == 0 || !sync._roomFsmIds.ContainsKey(__instance)) {
            return;
        }

        var hero = HeroController.instance;
        if (hero == null || !hero.controlReqlinquished) {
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

    /// <summary>La FSM de la sala lleva una escena reclamada aquí: cada estado en que entra se avisa a los demás.</summary>
    private void LeadScene(Fsm fsm, string stateName) {
        if (!_ledScenes.Contains(fsm) || _session == null || !_session.CanSend ||
            !_roomFsmIds.TryGetValue(fsm, out var id)) {
            return;
        }

        _writeRoomEvent.ActionIndex = 0;
        SendRoomEvent(EnemyFrame.RoomEventKind.SceneState, id, stateName, fsm.Name);
    }

    /// <summary>
    /// En los demás PC: la escena que empezó otro jugador sigue aquí desde el mismo estado (la sala pasa al recuerdo,
    /// cámara fija, rejas), sin la parte de antes, que era suya (diálogo, enlace).
    /// </summary>
    private void ApplySceneState(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_roomFsms.TryGetValue(received.FsmId, out var fsm) || fsm == null || fsm.Fsm == null ||
            _ledScenes.Contains(fsm.Fsm) || fsm.ActiveStateName == received.FromState) {
            return;
        }

        try {
            var previous = fsm.ActiveStateName;
            if (WaitsForInteract(fsm.Fsm.ActiveState)) {
                // Allí empezó con una interacción con este objeto, y su escena apaga sus colisiones (el santuario en
                // «Look Back»). Aquí no pasó por ese estado: si siguieran encendidas, tapaban la interacción del objeto
                // de al lado (el espíritu que sale tras la pelea, en el mismo sitio) y el aviso no hacía nada
                foreach (var collider in fsm.GetComponents<Collider2D>()) {
                    collider.enabled = false;
                }
            }

            fsm.Fsm.SetState(received.FromState);
            _roomEventsApplied++;
            Log.Info($"{fsm.name}/{fsm.FsmName}: de {previous} a {received.FromState}, como en la escena del PC de {from.Id}");
        } catch (Exception e) {
            Log.Warn($"Seguir la escena {fsm.name}/{fsm.FsmName} en {received.FromState}: {e.Message}");
        }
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
