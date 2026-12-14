using System;
using System.Globalization;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Enemigos que se borran solos sin morir. Al empezar la arena de Ant_05b, el Bone Hunter Child del campamento
/// («Camp Leaver») se mete bajo tierra y su FSM lo destruye (acción <c>DestroySelf</c>). Eso solo pasa en el PC que lo
/// mueve: en los demás la marioneta, con la FSM apagada, se quedaba dormida en el suelo, y si luego la tomaba otro PC
/// peleaba sin poder morir (su vida era 9 999 999). Reporte del 14/12.
/// <list type="bullet">
/// <item>En el PC que lo mueve, al entrar en <c>DestroySelf</c> sobre el objeto con su <c>HealthManager</c>, se avisa a la
/// sala (<see cref="EnemyFrame.RoomEventKind.Removed"/>) y queda apuntado como muerto.</item>
/// <item>Los demás destruyen su copia, como el juego en el PC que lo mueve (su oleada lo cuenta así igual), y lo apuntan
/// como muerto: quien entre después en la sala lo recibe con los «ya muertos» y no lo ve.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    private int _removedSent;
    private int _removedApplied;

    private static void InstallRemoved(Harmony harmony) {
        var enter = AccessTools.Method(typeof(DestroySelf), nameof(DestroySelf.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró DestroySelf.OnEnter: un enemigo que se borra solo seguirá en la pantalla de los demás");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(DestroySelfPrefix)));
    }

    private static void DestroySelfPrefix(DestroySelf __instance) {
        var sync = _current;
        if (sync == null || sync._session == null) {
            return;
        }

        try {
            var owner = __instance.Fsm?.GameObject;
            var health = owner != null ? owner.GetComponent<HealthManager>() : null;
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || enemy.Puppet || enemy.Dead ||
                enemy.Controller != sync._session.LocalId) {
                return;
            }

            enemy.Dead = true;
            sync._removedSent++;
            Log.Info($"{owner.name}: se borra solo sin morir (DestroySelf en {__instance.State?.Name}); se avisa a la sala");
            if (sync._session.CanSend) {
                sync._writeRoomEvent.ActionIndex = 0;
                sync.SendRoomEvent(EnemyFrame.RoomEventKind.Removed, enemy.Id,
                    sync._session.LocalId.ToString(CultureInfo.InvariantCulture), "1");
            }
        } catch (Exception e) {
            Log.Warn($"Enemigo que se borra solo: {e.Message}");
        }
    }

    private void ApplyRemoved(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Dead) {
            return;
        }

        enemy.Dead = true;
        if (enemy.Root == null) {
            return;
        }

        // Lo mismo que borró su FSM: el objeto con el HealthManager
        var target = enemy.Health != null ? enemy.Health.gameObject : enemy.Root;
        _removedApplied++;
        Log.Info($"{target.name}: en el PC de {from.Id} se borró solo sin morir; aquí también");
        UnityEngine.Object.Destroy(target);
    }
}
