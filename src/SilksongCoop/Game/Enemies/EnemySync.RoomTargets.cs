using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Objetos de la sala que un jefe lanza contra Hornet y que la persiguen: la lente del Ángel Azul de Sea of Sorrow
/// («Angel_Lense_Grab», Bay_Cave_10) se pone encima de su variable <c>Hero</c> cada frame durante casi dos segundos y
/// atrapa a quien toca. El aviso del jefe llega a todos los PC de la sala, pero en cada uno <c>Hero</c> es su propia
/// Hornet: la lente iba en cada pantalla a por una Hornet distinta y atrapaba a todas.
/// <list type="bullet">
/// <item>Al repetir aquí un aviso del PC que mueve al jefe, si la FSM que lo recibe solo usa <c>Hero</c> para ponerse
/// encima (<c>SetPositionToObject2D</c>, también la V2) y nunca para mover, frenar o tocar a Hornet, el destino de esas
/// acciones pasa a ser la marioneta de ese jugador (<c>Hero</c> es una variable global de PlayMaker: no se toca, solo el
/// campo de esas acciones de esa FSM). Así la lente va en todas las pantallas a por el mismo jugador, y en este PC solo
/// atrapa a su Hornet si de verdad la toca.</item>
/// <item>Cuando el jefe pasa a moverlo este PC (su FSM manda el aviso aquí), vuelve a ser la Hornet de este PC.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    private const string HeroVariable = "Hero";

    /// <summary>Lo cambiado de una FSM: cada acción de colocar con el destino que tenía.</summary>
    private sealed class FollowSwap {
        public readonly List<(FsmStateAction Action, FieldInfo Field, object Original)> Fields = new();
        public FsmGameObject Target;
    }

    /// <summary>FSM de la sala que persiguen a una marioneta en vez de a la Hornet de aquí.</summary>
    private readonly Dictionary<Fsm, FollowSwap> _followTargets = new();

    /// <summary>Si la FSM solo usa <c>Hero</c> para ponerse encima de él (se mira una vez por FSM).</summary>
    private readonly Dictionary<Fsm, bool> _followsHero = new();

    private int _followRetargets;

    private void ClearRoomTargets() {
        _followTargets.Clear();
        _followsHero.Clear();
    }

    /// <summary>Repitiendo un aviso de otro PC: la FSM que persigue a Hornet persigue a la marioneta de quien lo mandó.</summary>
    private void FollowSender(Fsm fsm, ushort playerId) {
        try {
            if (fsm == null || !FollowsHero(fsm)) {
                return;
            }

            var avatar = _players?.AvatarRoot(playerId);
            if (avatar == null) {
                return;
            }

            if (_followTargets.TryGetValue(fsm, out var swap)) {
                if (swap.Target.Value == avatar) {
                    return;
                }

                swap.Target.Value = avatar;
            } else {
                swap = new FollowSwap { Target = new FsmGameObject { Value = avatar } };
                foreach (var (action, field) in PlacingActions(fsm)) {
                    swap.Fields.Add((action, field, field.GetValue(action)));
                    field.SetValue(action, swap.Target);
                }

                _followTargets[fsm] = swap;
            }

            if (++_followRetargets <= 20) {
                Log.Info($"{fsm.GameObjectName}/{fsm.Name}: persigue a la Hornet del jugador {playerId}, como en su PC");
            }
        } catch (Exception e) {
            Log.Warn($"Cambiar a quién persigue {fsm?.GameObjectName}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>El aviso sale de este PC: la FSM vuelve a perseguir a la Hornet de aquí.</summary>
    private void RestoreFollow(Fsm fsm) {
        if (fsm == null || !_followTargets.TryGetValue(fsm, out var original)) {
            return;
        }

        _followTargets.Remove(fsm);
        try {
            foreach (var (action, field, value) in original.Fields) {
                field.SetValue(action, value);
            }
        } catch (Exception e) {
            Log.Warn($"Devolver a quién persigue {fsm.GameObjectName}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Las acciones de colocar de la FSM cuyo destino es <c>Hero</c>, con su campo.</summary>
    private static IEnumerable<(FsmStateAction, FieldInfo)> PlacingActions(Fsm fsm) {
        foreach (var state in fsm.States) {
            if (state?.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (action == null || !action.GetType().Name.StartsWith("SetPositionToObject", StringComparison.Ordinal)) {
                    continue;
                }

                var field = action.GetType().GetField("targetObject", BindingFlags.Public | BindingFlags.Instance);
                if (field?.GetValue(action) is FsmGameObject { UseVariable: true, Name: HeroVariable }) {
                    yield return (action, field);
                }
            }
        }
    }

    private bool FollowsHero(Fsm fsm) {
        if (_followsHero.TryGetValue(fsm, out var follows)) {
            return follows;
        }

        follows = ScanFollowsHero(fsm);
        _followsHero[fsm] = follows;
        return follows;
    }

    /// <summary>
    /// Sí: alguna acción se pone encima de <c>Hero</c> (su <c>targetObject</c>) y ninguna lo usa como objeto sobre el que
    /// actúa (su <c>gameObject</c>, o cualquier otro campo de objeto que no sea un destino al que mirar o ir).
    /// </summary>
    private static bool ScanFollowsHero(Fsm fsm) {
        if (fsm.States == null) {
            return false;
        }

        var places = false;
        foreach (var state in fsm.States) {
            if (state?.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (action == null) {
                    continue;
                }

                var typeName = action.GetType().Name;
                foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                    var value = field.GetValue(action);
                    var usesHero = value switch {
                        FsmGameObject go => go.UseVariable && go.Name == HeroVariable,
                        FsmOwnerDefault owner => owner.OwnerOption == OwnerDefaultOption.SpecifyGameObject &&
                                                 owner.GameObject != null && owner.GameObject.UseVariable &&
                                                 owner.GameObject.Name == HeroVariable,
                        _ => false
                    };
                    if (!usesHero) {
                        continue;
                    }

                    if (field.Name == "targetObject" && typeName.StartsWith("SetPositionToObject", StringComparison.Ordinal)) {
                        places = true;
                    } else if (field.Name != "targetObject" && field.Name != "target" && field.Name != "objectB") {
                        // La mueve, la frena, la daña o la mira como propia: es de cada PC
                        return false;
                    }
                }
            }
        }

        return places;
    }
}
