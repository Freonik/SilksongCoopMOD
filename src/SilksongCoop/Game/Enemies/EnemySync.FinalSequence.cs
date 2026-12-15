using System;
using System.Globalization;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Jefes que mueren por su propia FSM, sin <c>HealthManager.Die</c>: el Rey de Coral se queda sin vida y su FSM pasa a
/// «Heart Death Start» (corazón, diálogo final y salida de la memoria). En los otros PC la marioneta tiene la FSM apagada
/// y se quedaba con 1 de vida y la pantalla en blanco. Cuando el dueño ve un jefe sin vida en un estado de muerte de su
/// FSM principal, avisa a la sala: cada PC suelta su marioneta y sigue esa FSM desde el mismo estado, como hace con los
/// cadáveres. Desde ahí nadie lo mueve. Las NPC que ofrecen pelea pierden igual: su «ZERO HP» va a «Set Defeated»
/// (Pinstress), que la marca muerta y en el mismo cuadro sigue a su aturdimiento, y después vuelve a sentarse para dar la
/// recompensa. Matarla con Die en los demás PC la quitaba de la sala; ahora cada PC sigue su derrota desde ese estado y cada
/// Hornet le habla en el suyo.
/// </summary>
internal sealed partial class EnemySync {
    private int _finalsSent;
    private int _finalsApplied;

    /// <summary>El PC que lo movía manda dónde está durante este tiempo como mucho (Trobbio camina y cae unos 10 s).</summary>
    private const float FinalLeadSeconds = 30f;

    /// <summary>Posiciones por segundo durante el final.</summary>
    private const float FinalPosesPerSecond = 15f;

    /// <summary>Se manda si se movió al menos esto, o cada segundo para el que llegue tarde.</summary>
    private const float FinalPoseStep = 0.02f;

    /// <summary>Rapidez con que el cuerpo va hacia la posición del otro PC (más alto, más pegado).</summary>
    private const float FinalFollowRate = 14f;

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

    /// <summary>
    /// En el dueño, al morir con muerte especial: una NPC que ofrece pelea y que su FSM marcó muerta al perder. Devuelve el
    /// estado al que lleva «ZERO HP» (la transición global de su FSM principal), desde donde la siguen los demás PC.
    /// </summary>
    private static string NpcFighterDefeat(Enemy enemy) {
        if (!IsNpcFighter(enemy) || enemy.MainFsm == null || !enemy.MainFsm.enabled) {
            return null;
        }

        var transitions = enemy.MainFsm.FsmGlobalTransitions;
        if (transitions == null) {
            return null;
        }

        foreach (var transition in transitions) {
            if (transition != null && transition.EventName == ZeroHpEvent && !string.IsNullOrEmpty(transition.ToState)) {
                return transition.ToState;
            }
        }

        return null;
    }

    /// <summary>En el aviso del final: el jefe ya estaba marcado muerto (<c>isDead</c>) en el PC que lo movía.</summary>
    private const byte FinalDeadMark = 1;

    /// <summary>Avisa a la sala de que el jefe sigue el final de su FSM desde <paramref name="state"/>.</summary>
    private void SendFinalSequence(Enemy enemy, string state) {
        enemy.Released = true;
        enemy.Dead = true;
        enemy.FinalLeadUntil = Time.unscaledTime + FinalLeadSeconds;
        enemy.FinalPoseAt = 0f;
        _finalsSent++;
        Log.Info($"{enemy.Root.name} sin vida entra en {enemy.MainFsm.FsmName}/{state}: cada PC sigue su final por su cuenta");
        if (_session != null && _session.CanSend) {
            // 1 si el juego ya lo da por muerto aquí (su FSM lo marcó al morir): los demás lo marcan igual
            _writeRoomEvent.ActionIndex = (byte) (enemy.Health != null && enemy.Health.isDead ? FinalDeadMark : 0);
            SendRoomEvent(EnemyFrame.RoomEventKind.FinalSequence, enemy.Id, state, enemy.MainFsm.FsmName);
        }
    }

    /// <summary>En los demás: la marioneta se suelta y su FSM principal sigue desde el estado del dueño.</summary>
    private void ApplyFinalSequence(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (received.FromState == PoseMark) {
            ApplyFinalPose(received);
            return;
        }

        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Released || enemy.Dead || enemy.Root == null ||
            enemy.MainFsm == null || enemy.MainFsm.FsmName != received.Event) {
            return;
        }

        if (enemy.Puppet) {
            TakeControl(enemy, null, $"final propio del jefe, como en el PC de {from.Id}");
        }

        enemy.Released = true;
        enemy.Dead = true;
        enemy.FinalFollow = true;
        if (enemy.Health != null && enemy.Health.hp > 0) {
            enemy.Health.hp = 0;
        }

        // Muerto también para el juego, como en el dueño. Si no, el siguiente daño volvía a mandar ZERO HP y el final
        // empezaba otra vez: al morir el Cuarto Coro, sus rocas explotan y le quitan 500 a la cabeza, y en el otro PC moría
        // dos veces
        if (received.ActionIndex == FinalDeadMark && enemy.Health != null) {
            enemy.Health.isDead = true;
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

    /// <summary>En el PC que lo movía: dónde está el jefe durante su final, mientras se mueva.</summary>
    private void SendFinalPoses(float now) {
        foreach (var enemy in _enemies.Values) {
            if (enemy.FinalLeadUntil < 0f) {
                continue;
            }

            if (now > enemy.FinalLeadUntil || enemy.Root == null || !enemy.Root.activeInHierarchy) {
                enemy.FinalLeadUntil = -1f;
                continue;
            }

            if (now - enemy.FinalPoseAt < 1f / FinalPosesPerSecond) {
                continue;
            }

            Vector2 position = FinalMover(enemy).position;
            if ((position - enemy.FinalPoseSent).sqrMagnitude < FinalPoseStep * FinalPoseStep && now - enemy.FinalPoseAt < 1f) {
                continue;
            }

            enemy.FinalPoseAt = now;
            enemy.FinalPoseSent = position;
            // Sin SendRoomEvent: no se apunta cada posición en el registro
            _writeRoomEvent.SceneHash = _sceneHash;
            _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.FinalSequence;
            _writeRoomEvent.FsmId = enemy.Id;
            _writeRoomEvent.FromState = PoseMark;
            _writeRoomEvent.Event = string.Format(CultureInfo.InvariantCulture, "{0:F3};{1:F3}", position.x, position.y);
            _writeRoomEvent.ActionIndex = 0;
            _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
            _session.End();
        }
    }

    /// <summary>En los demás: adónde va el cuerpo del jefe que sigue su final.</summary>
    private void ApplyFinalPose(EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || !enemy.FinalFollow || enemy.Root == null) {
            return;
        }

        var parts = received.Event.Split(';');
        if (parts.Length != 2 ||
            !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !IsSane(x) || !IsSane(y)) {
            return;
        }

        if (!enemy.HasFinalTarget) {
            Log.Info($"{enemy.Root.name}: su cuerpo sigue la posición del final del otro PC");
        }

        enemy.FinalTarget = new Vector2(x, y);
        enemy.HasFinalTarget = true;
    }

    /// <summary>
    /// Lo que se mueve durante el final: el armazón si el jefe es de piezas (la cabeza del Cuarto Coro cuelga de él y su
    /// animación de muerte la coloca), o el propio enemigo. Mover la cabeza la separaba del cuerpo al morir.
    /// </summary>
    private static Transform FinalMover(Enemy enemy) => enemy.Rig != null ? enemy.Rig : enemy.Transform;

    /// <summary>Cada frame: los jefes que siguen su final van hacia donde están en el PC que los movía.</summary>
    private void UpdateFinalFollow() {
        var blend = 1f - Mathf.Exp(-FinalFollowRate * Time.unscaledDeltaTime);
        foreach (var enemy in _enemies.Values) {
            if (!enemy.FinalFollow || !enemy.HasFinalTarget || enemy.Root == null || !enemy.Root.activeInHierarchy) {
                continue;
            }

            var t = FinalMover(enemy);
            Vector2 current = t.position;
            if ((current - enemy.FinalTarget).sqrMagnitude < 0.0001f) {
                continue;
            }

            var next = Vector2.Lerp(current, enemy.FinalTarget, blend);
            t.position = new Vector3(next.x, next.y, t.position.z);
            if (enemy.Body != null && t == enemy.Transform) {
                enemy.Body.position = next;
            }
        }
    }
}
