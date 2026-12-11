using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Las FSM de charla que un jefe lleva dentro, en su marioneta. El mod las apaga, pero Unity sigue mandando a un componente
/// apagado los avisos de sus zonas (entrar en «Start Range»), y PlayMaker los procesa igual: en el PC que no movía al
/// capitán pirata, su «Final Intro NPC» empezaba otra intro por su cuenta (la Hornet de ese PC atrapada en una segunda
/// charla, el mar subiendo) mientras la de verdad ya iba en el PC del dueño. Mientras siga apagada por el mod, no procesa
/// eventos; lo que el dueño hace con ella llega por los caminos del mod (traspaso, acciones repetidas).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>FSM con <c>NPCControlBase</c> que el mod apagó en una marioneta.</summary>
    private readonly HashSet<Fsm> _pausedNpcFsms = new();

    private readonly HashSet<Fsm> _npcEventsLogged = new();

    private static void InstallPuppetNpcEvents(Harmony harmony) {
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent");
        if (process == null) {
            Log.Warn("No se encontró Fsm.ProcessEvent: la charla de un jefe podría empezar también en el PC que no lo mueve");
            return;
        }

        // Antes que «Escenas juntos», que si no la tomaría por una escena que empieza aquí
        harmony.Patch(process, prefix: new HarmonyMethod(typeof(EnemySync), nameof(PuppetNpcEventPrefix)) {
            priority = Priority.First + 1
        });
    }

    private static bool PuppetNpcEventPrefix(Fsm __instance, object[] __args) {
        var sync = _current;
        if (sync == null || sync._pausedNpcFsms.Count == 0 || __instance == null || !sync._pausedNpcFsms.Contains(__instance) ||
            _applyingRoomEvent || _applyingDirector || _context != null) {
            return true;
        }

        var component = __instance.FsmComponent;
        // DISABLE: el aviso de PlayMaker al apagarla (el mod la apaga), como antes
        if (component == null || component.enabled || __args.Length > 0 && __args[0] == FsmEvent.Disable) {
            return true;
        }

        if (sync._npcEventsLogged.Add(__instance)) {
            var name = __args.Length > 0 && __args[0] is FsmEvent fsmEvent ? fsmEvent.Name : "?";
            Log.Info($"{component.name}/{__instance.Name}: es la charla de una marioneta; no empieza aquí ({name} en " +
                     $"{__instance.ActiveStateName}), la lleva el PC que mueve al jefe");
        }

        return false;
    }

    /// <summary>Al apagar una FSM de la marioneta: si es de charla, se anota.</summary>
    private void NotePausedNpcFsm(PlayMakerFSM fsm) {
        if (fsm.GetComponent<NPCControlBase>() != null) {
            _pausedNpcFsms.Add(fsm.Fsm);
        }
    }
}
