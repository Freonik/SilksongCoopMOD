using System;
using System.Collections.Generic;
using System.Globalization;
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

        // Los registros (SendEventToRegister) llegan a su FSM sin pasar por Fsm.Event: el poste que llama a Shakra
        var receive = AccessTools.Method(typeof(EventRegister), "ReceiveEvent", Type.EmptyTypes);
        if (receive == null) {
            Log.Warn("No se encontró EventRegister.ReceiveEvent: un registro del escenario que llama a un enemigo de otro PC no le llegará");
        } else {
            harmony.Patch(receive, prefix: new HarmonyMethod(typeof(EnemySync), nameof(ReceiveRegisterPrefix)));
        }
    }

    private static readonly System.Reflection.FieldInfo RegisterTargetField = AccessTools.Field(typeof(EventRegister), "targetFsm");
    private static readonly System.Reflection.FieldInfo RegisterAliasModeField = AccessTools.Field(typeof(EventRegister), "aliasEventMode");
    private static readonly System.Reflection.FieldInfo RegisterAliasField = AccessTools.Field(typeof(EventRegister), "aliasEvent");

    /// <summary>
    /// Un registro de este PC le llega a un enemigo que aquí es marioneta (su FSM está apagada y no lo recibe): se le pasa al
    /// PC que lo mueve. Así, el poste que golpea un invitado llama a Shakra aunque la mueva el anfitrión.
    /// </summary>
    private static void ReceiveRegisterPrefix(EventRegister __instance) {
        var sync = _current;
        if (sync == null || _applyingRoomEvent || __instance == null || sync._session == null) {
            return;
        }

        try {
            var name = __instance.SubscribedEvent;
            if (RegisterAliasModeField?.GetValue(__instance) is Enum mode && Convert.ToInt32(mode) != 0 &&
                RegisterAliasField?.GetValue(__instance) is string alias && alias.Length > 0) {
                name = alias;
            }

            // El bind de un jugador lo avisa PartnerBindAwareness con su blasón (aquí la FSM del dueño miraría el suyo)
            if (string.IsNullOrEmpty(name) || IsLocalOnly(name) || name == "STARTED BIND") {
                return;
            }

            var health = __instance.GetComponentInParent<HealthManager>(true);
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet || enemy.Dead) {
                return;
            }

            var target = RegisterTargetField?.GetValue(__instance) as PlayMakerFSM;
            var fsms = target != null ? new[] { target } : __instance.GetComponents<PlayMakerFSM>();
            foreach (var fsm in fsms) {
                if (fsm != null && fsm.Fsm != null && sync.EnemyOfFsm(fsm.Fsm) == enemy) {
                    Log.Info($"Registro {name} para {enemy.Root.name}/{fsm.FsmName}, que aquí es marioneta: se le pasa al PC de {enemy.Controller}");
                    sync.ForwardToOwner(fsm.Fsm, fsm.Fsm, enemy, name);
                }
            }
        } catch (Exception e) {
            Log.Warn($"Registro para una marioneta: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Una FSM de la sala de este PC manda un evento: si va a una marioneta, se le pasa a su dueño.</summary>
    private static void SendEventPrefix(Fsm __instance, FsmEventTarget eventTarget, FsmEvent fsmEvent) {
        var sync = _current;
        if (sync == null || _applyingRoomEvent || _context != null || __instance == null || eventTarget == null ||
            fsmEvent == null || IsLocalOnly(fsmEvent.Name ?? string.Empty)) {
            return;
        }

        // Solo de una FSM de la sala. Lo que un golpe múltiple que sigue encendido en una marioneta le manda a su jefe
        // («MULTI HIT CONNECT») no pasa al dueño: allí el jefe responde atrapando y acuchillando a {Hero}, que es la Hornet
        // de ese PC, no la que recibió el golpe. Con Lace perdida, cada golpe a un jugador arrastraba y dejaba sin mando al
        // del otro PC. El golpe ya hiere a la Hornet de aquí por su cuenta (su FSM de heridas la suelta sola)
        if (!sync._roomFsmIds.ContainsKey(__instance) || sync._bossControls.Contains(__instance)) {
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
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || enemy.Dead) {
                return;
            }

            if (!enemy.Puppet) {
                // Lo hace la sala de aquí con un enemigo de aquí: si otro PC lo coloca después con la misma FSM, no se repite
                if (sync._roomFsmIds.TryGetValue(__instance, out var ownRoomId) && sync._roomPlacements.Count < 512) {
                    sync._roomPlacements.Add((ownRoomId, enemy.Id, fsmEvent.Name));
                }

                return;
            }

            var fsms = children ? target.GetComponentsInChildren<PlayMakerFSM>(true) : target.GetComponents<PlayMakerFSM>();
            foreach (var fsm in fsms) {
                if (fsm != null && fsm.Fsm != null && (fsmName == null || fsm.FsmName == fsmName) &&
                    sync.EnemyOfFsm(fsm.Fsm) == enemy) {
                    sync.ForwardToOwner(__instance, fsm.Fsm, enemy, fsmEvent.Name);
                }
            }
        } catch (Exception e) {
            Log.Warn($"Mirar a quién va el evento {fsmEvent.Name} de {__instance.Name}: {e.Message}");
        }
    }

    /// <summary>Lo que tiene que haberse movido la marioneta para entender que la colocó la sala de este PC.</summary>
    private const float PlacedDistance = 1f;

    /// <summary>Dónde colocó al enemigo una FSM de la sala de otro PC, a la espera del evento que le mandó después.</summary>
    private sealed class Placement {
        public Vector2 Position;
        public uint RoomFsmId;
        public string State;
    }

    /// <summary>Sitios que llegaron y esperan su evento, por enemigo.</summary>
    private readonly Dictionary<uint, Placement> _pendingPlacements = new();

    /// <summary>En el dueño: (FSM de la sala, enemigo, evento) que ya hizo su propia sala en esta visita.</summary>
    private readonly HashSet<(uint, uint, string)> _roomPlacements = new();

    private void NotePlacement(SessionPlayer from, Enemy enemy, string text) {
        var parts = text.Split(new[] { ';' }, 4);
        if (parts.Length != 4 ||
            !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !uint.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var roomId) ||
            !IsSane(x) || !IsSane(y)) {
            Log.Warn($"Sitio no válido para {enemy.Root.name} desde el PC de {from.Id}: se ignora");
            return;
        }

        if (_pendingPlacements.Count < 256) {
            _pendingPlacements[enemy.Id] = new Placement { Position = new Vector2(x, y), RoomFsmId = roomId, State = parts[3] };
        }
    }

    /// <summary>En el dueño: lo pone donde lo colocó la sala del otro PC y apaga la FSM de aquí que lo habría hecho.</summary>
    private void PlaceFromRoom(SessionPlayer from, Enemy enemy, Placement placement) {
        var t = enemy.Transform;
        t.position = new Vector3(placement.Position.x, placement.Position.y, t.position.z);
        if (enemy.Body != null) {
            enemy.Body.position = placement.Position;
            enemy.Body.linearVelocity = Vector2.zero;
        }

        var stopped = string.Empty;
        if (_roomFsms.TryGetValue(placement.RoomFsmId, out var room) && room != null && room.enabled) {
            room.enabled = false;
            stopped = $"; {room.name}/{room.FsmName} de aquí se apaga (ya lo hizo allí)";
        }

        Log.Info($"{enemy.Root.name}: a ({placement.Position.x:0.0}, {placement.Position.y:0.0}), donde lo puso la sala del PC de {from.Id}{stopped}");
    }

    /// <summary>En el dueño: un evento le llega a la FSM de uno de sus enemigos (para no repetirlo si llega de otro PC).</summary>
    private void NoteOwnEvent(Fsm fsm, string name) {
        if (_localEvents.Count > 2048) {
            _localEvents.Clear();
        }

        _localEvents[(fsm, name)] = Time.unscaledTime;
    }

    private void ForwardToOwner(Fsm sender, Fsm fsm, Enemy enemy, string name) {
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

        // La FSM de la sala que manda el evento lo colocó antes aquí (la trampilla de Cog_05 pone al autómata en su sitio
        // y le manda SPAWN): en la marioneta eso no cuenta, así que el sitio va con el evento
        var position = (Vector2) enemy.Transform.position;
        if (enemy.HasDrawn && Vector2.Distance(position, enemy.Drawn) > PlacedDistance &&
            _roomFsmIds.TryGetValue(sender, out var senderId)) {
            Log.Info($"{enemy.Root.name}: {sender.GameObjectName} lo puso aquí en ({position.x:0.0}, {position.y:0.0}); el sitio va con {name}");
            SendRoomEvent(EnemyFrame.RoomEventKind.ToOwner, enemy.Id, PoseMark,
                position.x.ToString("R", CultureInfo.InvariantCulture) + ";" + position.y.ToString("R", CultureInfo.InvariantCulture) +
                ";" + senderId.ToString("x8") + ";" + sender.ActiveStateName);
            _writeRoomEvent.ActionIndex = 0;
        }

        SendRoomEvent(EnemyFrame.RoomEventKind.ToOwner, enemy.Id, fsm.Name, name);
    }

    /// <summary>En el PC que mueve al enemigo: el evento que una FSM de la sala de otro PC le mandó a su marioneta.</summary>
    private void ApplyToOwner(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Puppet || enemy.Dead || enemy.Root == null) {
            return;
        }

        if (received.FromState == PoseMark) {
            NotePlacement(from, enemy, received.Event);
            return;
        }

        // Colocado por una FSM de la sala del otro PC: si la de aquí ya lo hizo, no se repite; si no, se hace aquí y la de
        // aquí se apaga (ya hizo su trabajo: no lo vuelve a colocar cuando entre este jugador)
        Placement placement = null;
        if (_pendingPlacements.TryGetValue(enemy.Id, out var pending)) {
            _pendingPlacements.Remove(enemy.Id);
            if (_roomPlacements.Contains((pending.RoomFsmId, enemy.Id, received.Event))) {
                Log.Info($"{enemy.Root.name}: la sala de aquí ya lo colocó y le mandó {received.Event}; no se repite");
                return;
            }

            placement = pending;

            // Lo normal: la FSM de la sala de aquí hace lo mismo que la del otro PC desde ese estado (coloca al enemigo,
            // esconde lo suyo y le manda el evento), como si este jugador hubiera entrado
            if (_roomFsms.TryGetValue(pending.RoomFsmId, out var room) && room != null && room.enabled &&
                room.gameObject.activeInHierarchy && room.Fsm != null && room.Fsm.GetState(pending.State) != null) {
                Log.Info($"{room.name}/{room.FsmName}: de {room.ActiveStateName} a {pending.State}, como en el PC de {from.Id} " +
                         $"(coloca a {enemy.Root.name} y le manda {received.Event} aquí)");
                room.Fsm.SetState(pending.State);
                return;
            }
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

            if (placement != null) {
                PlaceFromRoom(from, enemy, placement);
                placement = null;
            }

            _eventsFromPuppets++;
            Log.Info($"Evento {name} para {enemy.Root.name}/{fsm.FsmName} desde la sala del PC de {from.Id}: se hace aquí");
            fsm.SendEvent(name);
        }
    }
}
