using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// NPC que ofrecen un combate y son a la vez un jefe del reparto (Shakra, Garmond, Pinstress). Su charla la lleva su FSM,
/// que solo corre en el PC que la mueve: en los demás es marioneta, no ofrece hablar y un invitado no podía aceptar el
/// duelo. Ahora quien se acerca (el más cercano, a menos de <see cref="NpcClaimRange"/>) la reclama mientras está en calma
/// y el reparto se la pasa, y mientras su Hornet habla con ella (sin mando, al lado) cuenta como ocupada: el turno de
/// ataque no se la lleva a mitad de la charla.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>A qué distancia de la NPC se la reclama para poder hablarle.</summary>
    private const float NpcClaimRange = 3f;

    /// <summary>Hasta dónde cuenta una Hornet sin mando como «hablando con ella».</summary>
    private const float NpcTalkRange = 6f;

    private const float NpcClaimInterval = 0.5f;

    private float _nextNpcClaim;

    private static bool IsNpcFighter(Enemy enemy) {
        if (enemy.NpcChecked) {
            return enemy.NpcFighter;
        }

        // Sin clasificar todavía (al escanear la sala, la marioneta se hace antes de mirar quién es jefe): no se apunta,
        // o se quedaba en «no» para toda la sala en el PC donde empieza como marioneta
        if (enemy.CalmStates == null || enemy.Root == null) {
            return false;
        }

        enemy.NpcChecked = true;
        enemy.NpcFighter = enemy.Root.GetComponentInChildren<NPCControlBase>(true) != null;
        return enemy.NpcFighter;
    }

    /// <summary>En el dueño: su Hornet está hablando con la NPC (sin mando y al lado).</summary>
    private static bool TalkingHere(Enemy enemy) {
        var hero = HeroController.instance;
        return hero != null && hero.controlReqlinquished && IsNpcFighter(enemy) && CanTalkNow(enemy) &&
               Vector2.Distance(hero.transform.position, enemy.Transform.position) < NpcTalkRange;
    }

    /// <summary>
    /// Si ahora se le puede hablar: alguna de sus charlas está encendida. El capitán pirata lleva dentro las del final
    /// («Final Intro NPC», «Final Defeat NPC»), apagadas durante la pelea; contaban igual, y quien se le acercaba lo
    /// reclamaba a mitad de un ataque, que se cortaba al cambiar de dueño.
    /// </summary>
    private static bool CanTalkNow(Enemy enemy) => enemy.Root != null && enemy.Root.GetComponentInChildren<NPCControlBase>(false) != null;

    /// <summary>
    /// En el dueño: una NPC de charla que el jefe lleva dentro está a mitad de su diálogo (la intro del capitán pirata en
    /// Bay_Treasure_Island: «Final Intro NPC» habla mientras su FSM principal sigue en «Final Idle», que es calma). El turno de
    /// ataque se lo llevaba a mitad de la charla: la FSM de la NPC seguía en el otro PC desde «Convo» y abría la charla
    /// también allí, y en este se quedaba sin terminar. Cuenta el estado con una acción de diálogo o que espera el fin de
    /// una línea o de la charla, y el que lleva directo a uno así.
    /// </summary>
    private static bool NpcInDialogue(Enemy enemy) {
        if (enemy.Root == null) {
            return false;
        }

        enemy.NpcFsms ??= NpcFsmsOf(enemy);
        foreach (var npc in enemy.NpcFsms) {
            if (npc == null || !npc.enabled || !npc.gameObject.activeInHierarchy) {
                continue;
            }

            var state = npc.Fsm?.ActiveState;
            if (state == null) {
                continue;
            }

            if (IsDialogueState(state)) {
                return true;
            }

            // El paso justo antes de la charla (la NPC acaba de atrapar a Hornet y la coloca). Solo el paso que sigue solo
            // (FINISHED): la espera con INTERACT también lleva a una charla, y no por eso está hablando
            foreach (var transition in state.Transitions) {
                var next = transition?.EventName == "FINISHED" ? npc.Fsm.GetState(transition.ToState) : null;
                if (next != null && IsDialogueState(next)) {
                    return true;
                }
            }
        }

        return false;
    }

    private static readonly System.Collections.Generic.Dictionary<HutongGames.PlayMaker.FsmState, bool> DialogueStates = new();

    private static bool IsDialogueState(HutongGames.PlayMaker.FsmState state) {
        if (DialogueStates.TryGetValue(state, out var known)) {
            return known;
        }

        var dialogue = false;
        foreach (var transition in state.Transitions) {
            var name = transition?.EventName;
            if (name == "CONVO_END" || name == "LINE_END") {
                dialogue = true;
            }
        }

        foreach (var action in state.Actions) {
            var type = action?.GetType().Name;
            if (type != null && (type.StartsWith("RunDialogue", System.StringComparison.Ordinal) ||
                                 type.StartsWith("EndDialogue", System.StringComparison.Ordinal))) {
                dialogue = true;
            }
        }

        if (DialogueStates.Count > 4096) {
            DialogueStates.Clear();
        }

        DialogueStates[state] = dialogue;
        return dialogue;
    }

    /// <summary>En la marioneta: si la Hornet de aquí es la más cercana y está al lado, la reclama para poder hablarle.</summary>
    private void CheckNpcClaims(float now) {
        if (now < _nextNpcClaim) {
            return;
        }

        _nextNpcClaim = now + NpcClaimInterval;
        var hero = HeroController.instance;
        if (hero == null || hero.controlReqlinquished) {
            return;
        }

        foreach (var enemy in _enemies.Values) {
            if (!enemy.Puppet || enemy.Dead || enemy.Busy || enemy.Root == null || !enemy.Root.activeInHierarchy ||
                !IsNpcFighter(enemy) || !CanTalkNow(enemy)) {
                continue;
            }

            Vector2 at = enemy.Transform.position;
            var mine = Vector2.Distance(hero.transform.position, at);
            if (mine > NpcClaimRange || CloserPartner(at, mine)) {
                continue;
            }

            if (now - enemy.ClaimSentAt < ClaimResendSeconds) {
                continue;
            }

            var me = _session.LocalId;
            enemy.ClaimedBy = me;
            enemy.ClaimUntil = now + ClaimSeconds;
            enemy.ClaimSentAt = now;
            _claimsSent++;
            _writeRoomEvent.ActionIndex = 0;
            SendRoomEvent(EnemyFrame.RoomEventKind.Claim, enemy.Id, "NPC", "acercarse");
            Util.Log.Info($"Reclamo {enemy.Root.name}: la Hornet de aquí está a su lado para hablarle");
            if (_session.IsLocalSceneOwner) {
                _nextAssign = 0f;
            }
        }
    }

    private static readonly System.Reflection.MethodInfo HideInteractionMethod =
        HarmonyLib.AccessTools.Method(typeof(InteractableBase), "HideInteraction");

    private static readonly System.Reflection.MethodInfo ShowInteractionMethod =
        HarmonyLib.AccessTools.Method(typeof(InteractableBase), "ShowInteraction");

    /// <summary>
    /// Su charla vuelve a este PC: mientras era marioneta el componente estuvo apagado, y al apagarse el juego lo saca de la
    /// lista de lo que se puede usar sin bajar su marca de «letrero a la vista»; al encenderlo no volvía a ofrecer «Hablar»
    /// aunque Hornet estuviera al lado. Se esconde y se vuelve a mostrar con la cuenta de quién está dentro (si está activo).
    /// </summary>
    private static void RefreshInteraction(Enemy enemy, InteractableBase interactable) {
        if (interactable.IsDisabled || HideInteractionMethod == null || ShowInteractionMethod == null) {
            return;
        }

        try {
            HideInteractionMethod.Invoke(interactable, null);
            ShowInteractionMethod.Invoke(interactable, null);
            Util.Log.Info($"{enemy.Root.name}: su charla vuelve a este PC; se puede hablar con ella aquí");
        } catch (System.Exception e) {
            Util.Log.Warn($"{enemy.Root.name}: no se pudo rehacer su letrero de charla ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>
    /// En la marioneta de una NPC que ofrece pelea, su charla (Pinstress la tiene en su hijo «NPC») no se ofrece. Si no, la
    /// Hornet de aquí le hablaba y aceptaba en una FSM que el mod vuelve a apagar: se quedaba sin mando en la oferta y la
    /// pelea no empezaba en ningún PC. Se habla con ella al reclamarla (vuelve con lo demás al tomarla). Se llama al hacerla
    /// marioneta y al clasificarla como jefe, que al escanear la sala llega después.
    /// </summary>
    private static void HideNpcTalk(Enemy enemy) {
        if (!enemy.Puppet || enemy.Root == null || !IsNpcFighter(enemy)) {
            return;
        }

        foreach (var npc in enemy.Root.GetComponentsInChildren<NPCControlBase>()) {
            if (npc != null && npc.enabled && npc.gameObject != enemy.Root) {
                npc.enabled = false;
                enemy.Disabled.Add(npc);
            }
        }
    }

    /// <summary>Si otro jugador de la sala está más cerca de ese punto.</summary>
    private bool CloserPartner(Vector2 at, float mine) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player.Scene != _scene) {
                continue;
            }

            if (_players.TryGetAvatarPosition(player.Id, out var position) && Vector2.Distance(position, at) < mine) {
                return true;
            }
        }

        return false;
    }
}
