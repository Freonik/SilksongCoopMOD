using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Marcas de la FSM de un enemigo que lee otra FSM de la sala. En Cog_07 las moscas reparadoras guardan si se alertaron
/// (variable «Alerted», puesta al entrar en «Alerted» o «Cry Start») y la escena de la reparación la lee al salir para
/// decidir si salió bien. En la marioneta la FSM está apagada y la marca no cambiaba: cada PC daba un resultado distinto
/// (y quien no movía las moscas podía dar por buena una reparación que en el otro PC había fallado).
/// <para>
/// En el PC que mueve al enemigo, al entrar en uno de esos estados se avisa a la sala; los demás ponen la marca a
/// verdadero en su marioneta. Así la escena da lo mismo en todos.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Estado en que el enemigo se marca → variable sí/no que se pone a verdadero.</summary>
    private static readonly Dictionary<string, string> FlagStates = new(StringComparer.Ordinal) {
        ["Alerted"] = "Alerted",
        ["Cry Start"] = "Alerted"
    };

    /// <summary>Marcas ya avisadas en esta sala (enemigo, FSM, variable): una vez cada una.</summary>
    private readonly HashSet<(uint, string, string)> _alertFlagsSent = new();

    private int _alertFlagsApplied;

    private static void InstallFlags(Harmony harmony) {
        var enterState = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enterState == null) {
            Log.Warn("No se encontró Fsm.EnterState: las alertas de los enemigos no llegarán a sus marionetas");
            return;
        }

        harmony.Patch(enterState, prefix: new HarmonyMethod(typeof(EnemySync), nameof(FlagEnterPrefix)));
    }

    private static void FlagEnterPrefix(Fsm __instance, FsmState state) {
        var sync = _current;
        if (sync == null || state == null || _applyingRoomEvent || sync._session == null || !sync._session.CanSend ||
            !FlagStates.TryGetValue(state.Name ?? string.Empty, out var variable)) {
            return;
        }

        try {
            var enemy = sync.EnemyOfFsm(__instance);
            if (enemy == null || enemy.Puppet || enemy.Dead || __instance.Variables.FindFsmBool(variable) == null ||
                sync._alertFlagsSent.Count > 256 || !sync._alertFlagsSent.Add((enemy.Id, __instance.Name, variable))) {
                return;
            }

            sync._writeRoomEvent.ActionIndex = 0;
            sync.SendRoomEvent(EnemyFrame.RoomEventKind.Flag, enemy.Id, variable, __instance.Name);
            Log.Info($"{enemy.Root.name}: {variable} (entra en {state.Name}); se avisa a la sala");
        } catch (Exception e) {
            Log.Warn($"Marca de {__instance.Name}: {e.Message}");
        }
    }

    /// <summary>Otro PC marcó a uno de sus enemigos: la marca se pone en la marioneta de aquí.</summary>
    private void ApplyFlag(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Root == null) {
            return;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm.Fsm == null || fsm.FsmName != received.Event) {
                continue;
            }

            var flag = fsm.FsmVariables.FindFsmBool(received.FromState);
            if (flag != null && !flag.Value) {
                flag.Value = true;
                _alertFlagsApplied++;
                Log.Info($"{enemy.Root.name}: {received.FromState} como en el PC de {from.Id}");
            }
        }
    }
}
