using System;
using SilksongCoop.Session;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Jefes que mueren por su propia FSM, sin <c>HealthManager.Die</c>: el Rey de Coral se queda sin vida y su FSM pasa a
/// «Heart Death Start» (corazón, diálogo final y salida de la memoria). En los otros PC la marioneta tiene la FSM apagada
/// y se quedaba con 1 de vida y la pantalla en blanco. Cuando el dueño ve un jefe sin vida en un estado de muerte de su
/// FSM principal, avisa a la sala: cada PC suelta su marioneta y sigue esa FSM desde el mismo estado, como hace con los
/// cadáveres. Desde ahí nadie lo mueve.
/// </summary>
internal sealed partial class EnemySync {
    private int _finalsSent;
    private int _finalsApplied;

    /// <summary>En el dueño: jefes sin vida que entraron en la muerte de su FSM.</summary>
    private void CheckFinalSequences() {
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Released || enemy.CalmStates == null || enemy.MainFsm == null ||
                !enemy.MainFsm.enabled || enemy.Health == null || enemy.Health.isDead || enemy.Health.hp > 0) {
                continue;
            }

            var state = enemy.MainFsm.ActiveStateName;
            if (string.IsNullOrEmpty(state) || state.IndexOf("Death", StringComparison.OrdinalIgnoreCase) < 0) {
                continue;
            }

            SendFinalSequence(enemy, state);
        }
    }

    /// <summary>
    /// En el dueño, al morir con <c>HealthManager.Die</c> y muerte especial: un jefe cuya FSM principal pasó en ese
    /// momento a un estado de muerte y se marcó muerto ella misma (ZERO HP → «Death Stagger», con SetIsDead, en la
    /// Hilandera) termina por su FSM, no con el cadáver de Die.
    /// </summary>
    private bool EnteredOwnDeath(Enemy enemy, string before) {
        if (enemy.CalmStates == null || enemy.MainFsm == null || !enemy.MainFsm.enabled || enemy.Root == null ||
            !enemy.Root.activeInHierarchy) {
            return false;
        }

        var state = enemy.MainFsm.ActiveStateName;
        return !string.IsNullOrEmpty(state) && state != before &&
               state.IndexOf("Death", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>Avisa a la sala de que el jefe sigue el final de su FSM desde <paramref name="state"/>.</summary>
    private void SendFinalSequence(Enemy enemy, string state) {
        enemy.Released = true;
        enemy.Dead = true;
        _finalsSent++;
        Log.Info($"{enemy.Root.name} sin vida entra en {enemy.MainFsm.FsmName}/{state}: cada PC sigue su final por su cuenta");
        if (_session != null && _session.CanSend) {
            _writeRoomEvent.ActionIndex = 0;
            SendRoomEvent(EnemyFrame.RoomEventKind.FinalSequence, enemy.Id, state, enemy.MainFsm.FsmName);
        }
    }

    /// <summary>En los demás: la marioneta se suelta y su FSM principal sigue desde el estado del dueño.</summary>
    private void ApplyFinalSequence(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Released || enemy.Dead || enemy.Root == null ||
            enemy.MainFsm == null || enemy.MainFsm.FsmName != received.Event) {
            return;
        }

        if (enemy.Puppet) {
            TakeControl(enemy, null, $"final propio del jefe, como en el PC de {from.Id}");
        }

        enemy.Released = true;
        enemy.Dead = true;
        if (enemy.Health != null && enemy.Health.hp > 0) {
            enemy.Health.hp = 0;
        }

        try {
            if (enemy.MainFsm.ActiveStateName != received.FromState) {
                enemy.MainFsm.SetState(received.FromState);
            }

            _finalsApplied++;
            Log.Info($"{enemy.Root.name}: su final sigue aquí desde {received.Event}/{received.FromState}, como en el PC de {from.Id}");
        } catch (Exception e) {
            Log.Warn($"Final de {enemy.Path}: la FSM {received.Event} no pudo ir a {received.FromState} ({e.Message})");
        }
    }
}
