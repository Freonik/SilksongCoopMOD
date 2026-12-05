using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que un enemigo le hace al carrete de seda de la Hornet de su dueño. La Doncella de la Canción (FSM «Silk Suck») chupa
/// la seda de la Hornet del PC que la mueve: al empezar suma un uso «Drain» al carrete (<c>AddUsingSilk</c>, el carrete
/// se ve drenando) y lo quita al parar (<c>RemoveUsingSilk</c>, con una variable que dice si lo sumó). Es un contador: lo
/// que se suma hay que quitarlo.
/// <list type="bullet">
/// <item>Si la Doncella pasa a otro PC a mitad de la succión, su FSM se apaga antes de parar: el carrete de esta Hornet
/// seguía drenando para siempre. Al soltarla se lleva la FSM a su estado de parada, que quita el uso y apaga los hilos.</item>
/// <item>Quien la toma sigue desde el estado del dueño (chupando) sin haber sumado el uso: su carrete no drenaba aunque
/// perdía seda. Se la lleva al estado que lo suma, que sigue solo a chupar.</item>
/// </list>
/// Así la seda solo se la quita a la Hornet que de verdad chupa, la del PC que la mueve (la más cercana).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Antes de apagar sus FSM: lo que el enemigo sumó al carrete de este PC se quita como al parar.</summary>
    private void ReleaseSilkUse(Enemy enemy) {
        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm == null || !fsm.enabled || fsm.Fsm == null) {
                continue;
            }

            FsmState stop = null;
            var added = false;
            foreach (var state in fsm.FsmStates) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action is not RemoveUsingSilk remove || remove.DidAddTracker == null) {
                        continue;
                    }

                    added |= remove.DidAddTracker.Value;
                    // El estado de parada completo (también apaga los hilos), mejor que el que solo quita el uso
                    if (stop == null || state.Actions.Length > stop.Actions.Length) {
                        stop = state;
                    }
                }
            }

            if (!added || stop == null || stop.Name == fsm.ActiveStateName) {
                continue;
            }

            try {
                fsm.SetState(stop.Name);
                Log.Info($"{enemy.Path} pasa a otro PC chupando seda: la FSM {fsm.FsmName} va a {stop.Name} (el carrete deja de drenar aquí)");
            } catch (Exception e) {
                Log.Warn($"Soltar la seda de {enemy.Path} ({fsm.FsmName}): {e.Message}");
            }
        }
    }

    /// <summary>
    /// Después de tomarlo con traspaso: si una FSM quedó en el estado al que lleva el que suma el uso del carrete (o en uno
    /// que vuelve a él), sin haberlo sumado aquí, va al que lo suma.
    /// </summary>
    private void ResumeSilkUse(Enemy enemy) {
        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm == null || !fsm.enabled || fsm.Fsm == null) {
                continue;
            }

            FsmState adder = null;
            AddUsingSilk add = null;
            foreach (var state in fsm.FsmStates) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action is AddUsingSilk found) {
                        adder = state;
                        add = found;
                        break;
                    }
                }

                if (adder != null) {
                    break;
                }
            }

            if (adder == null || (add.DidAddTracker != null && add.DidAddTracker.Value)) {
                continue;
            }

            var next = FinishedTarget(adder);
            var active = fsm.Fsm.ActiveState;
            if (next == null || active == null || active == adder ||
                (active.Name != next && FinishedTarget(active) != next)) {
                continue;
            }

            try {
                fsm.SetState(adder.Name);
                Log.Info($"{enemy.Path} llega chupando seda: la FSM {fsm.FsmName} pasa por {adder.Name} (el carrete drena aquí)");
            } catch (Exception e) {
                Log.Warn($"Seguir chupando seda con {enemy.Path} ({fsm.FsmName}): {e.Message}");
            }
        }
    }

    /// <summary>A qué estado lleva el <c>FINISHED</c> de un estado (o null).</summary>
    private static string FinishedTarget(FsmState state) {
        if (state?.Transitions == null) {
            return null;
        }

        foreach (var transition in state.Transitions) {
            if (transition?.EventName == "FINISHED") {
                return transition.ToState;
            }
        }

        return null;
    }
}
