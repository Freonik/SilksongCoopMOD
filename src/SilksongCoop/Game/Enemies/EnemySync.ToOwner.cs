using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Eventos que una FSM de la sala de este PC le manda a un enemigo que aquí es marioneta (aceptar el reto de la Reina
/// Cazadora, tocar un gong que despierta al jefe). La FSM de la marioneta está apagada y PlayMaker ni siquiera se lo
/// entrega (una FSM desactivada sale de su lista), así que se mira al mandarlo y se le pasa al PC que lo mueve. Los
/// controles de pelea no: sus cambios ya se repiten en todos los PC y cada uno le manda lo suyo al dueño desde su copia.
/// Con las demás, el dueño no lo repite si ese evento ya le llegó hace poco de su propia sala.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Lo que el dueño recibió hace menos de esto, de su propia sala, no se repite.</summary>
    private const float RecentEventSeconds = 2f;

    /// <summary>Último momento en que una FSM de un enemigo de este PC recibió cada evento.</summary>
    private readonly Dictionary<(Fsm, string), float> _localEvents = new();

    /// <summary>Último envío al dueño de cada evento de una marioneta (para no mandarlo varias veces seguidas).</summary>
    private readonly Dictionary<(Fsm, string), float> _forwarded = new();

    private int _eventsToOwner;
    private int _eventsFromPuppets;

    private static void InstallToOwner(Harmony harmony) {
        var send = AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEventTarget), typeof(FsmEvent) });
        if (send == null) {
            Log.Error("No se encontró Fsm.Event(FsmEventTarget, FsmEvent): lo que la sala de un invitado le mande a un jefe no llegará a quien lo mueve");
            return;
        }

        harmony.Patch(send, prefix: new HarmonyMethod(typeof(EnemySync), nameof(SendEventPrefix)));
    }

    /// <summary>Una FSM de la sala de este PC manda un evento: si va a una marioneta, se le pasa a su dueño.</summary>
    private static void SendEventPrefix(Fsm __instance, FsmEventTarget eventTarget, FsmEvent fsmEvent) {
        var sync = _current;
        if (sync == null || _applyingRoomEvent || _context != null || __instance == null || eventTarget == null ||
            fsmEvent == null || IsLocalOnly(fsmEvent.Name ?? string.Empty)) {
            return;
        }

        // De una FSM de la sala, o de una que sigue encendida en una marioneta (el golpe de garras que tocó a la Hornet
        // de aquí avisa a su jefe)
        var fromRoom = sync._roomFsmIds.ContainsKey(__instance) && !sync._bossControls.Contains(__instance);
        if (!fromRoom && !sync.IsLocalOnPuppetFsm(__instance)) {
            return;
        }

        try {
            GameObject target;
            string fsmName = null;
            var children = false;
            switch (eventTarget.target) {
                case FsmEventTarget.EventTarget.GameObject:
                    target = __instance.GetOwnerDefaultTarget(eventTarget.gameObject);
                    children = eventTarget.sendToChildren != null && eventTarget.sendToChildren.Value;
                    break;
                case FsmEventTarget.EventTarget.GameObjectFSM:
                    target = __instance.GetOwnerDefaultTarget(eventTarget.gameObject);
                    fsmName = eventTarget.fsmName?.Value;
                    break;
                case FsmEventTarget.EventTarget.FSMComponent:
                    target = eventTarget.fsmComponent != null ? eventTarget.fsmComponent.gameObject : null;
                    fsmName = eventTarget.fsmComponent != null ? eventTarget.fsmComponent.FsmName : null;
                    break;
                default:
                    return;
            }

            if (target == null) {
                return;
            }

            var health = target.GetComponentInParent<HealthManager>(true);
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet || enemy.Dead) {
                return;
            }

            var fsms = children ? target.GetComponentsInChildren<PlayMakerFSM>(true) : target.GetComponents<PlayMakerFSM>();
            foreach (var fsm in fsms) {
                if (fsm != null && fsm.Fsm != null && (fsmName == null || fsm.FsmName == fsmName) &&
                    sync.EnemyOfFsm(fsm.Fsm) == enemy) {
                    sync.ForwardToOwner(fsm.Fsm, enemy, fsmEvent.Name);
                }
            }
        } catch (Exception e) {
            Log.Warn($"Mirar a quién va el evento {fsmEvent.Name} de {__instance.Name}: {e.Message}");
        }
    }

    /// <summary>Si es una FSM de <see cref="LocalOnPuppetFsms"/> corriendo en una marioneta de este PC.</summary>
    private bool IsLocalOnPuppetFsm(Fsm fsm) {
        if (Array.IndexOf(LocalOnPuppetFsms, fsm.Name) < 0) {
            return false;
        }

        var enemy = EnemyOfFsm(fsm);
        return enemy != null && enemy.Puppet && !enemy.Dead;
    }

    /// <summary>En el dueño: un evento le llega a la FSM de uno de sus enemigos (para no repetirlo si llega de otro PC).</summary>
    private void NoteOwnEvent(Fsm fsm, string name) {
        if (_localEvents.Count > 2048) {
            _localEvents.Clear();
        }

        _localEvents[(fsm, name)] = Time.unscaledTime;
    }

    private void ForwardToOwner(Fsm fsm, Enemy enemy, string name) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var now = Time.unscaledTime;
        if (_forwarded.TryGetValue((fsm, name), out var last) && now - last < RecentEventSeconds) {
            return;
        }

        if (_forwarded.Count > 512) {
            _forwarded.Clear();
        }

        _forwarded[(fsm, name)] = now;
        _eventsToOwner++;
        _writeRoomEvent.ActionIndex = 0;
        SendRoomEvent(EnemyFrame.RoomEventKind.ToOwner, enemy.Id, fsm.Name, name);
    }

    /// <summary>En el PC que mueve al enemigo: el evento que una FSM de la sala de otro PC le mandó a su marioneta.</summary>
    private void ApplyToOwner(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Puppet || enemy.Dead || enemy.Root == null) {
            return;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm.Fsm == null || fsm.FsmName != received.FromState) {
                continue;
            }

            var name = received.Event;
            if (_localEvents.TryGetValue((fsm.Fsm, name), out var at) && Time.unscaledTime - at < RecentEventSeconds) {
                continue;
            }

            // Cada FSM del enemigo que lo recibió allí: solo la que lo espera aquí (las demás lo ignorarían igual)
            if (!Moves(fsm.Fsm, name)) {
                continue;
            }

            _eventsFromPuppets++;
            Log.Info($"Evento {name} para {enemy.Root.name}/{fsm.FsmName} desde la sala del PC de {from.Id}: se hace aquí");
            fsm.SendEvent(name);
        }
    }
}
