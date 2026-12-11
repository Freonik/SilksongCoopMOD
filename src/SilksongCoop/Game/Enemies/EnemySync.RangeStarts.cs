using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Jefes que esperan a que alguien entre en una zona (el Trobbio Atormentado espera en «Wait» a que Hornet toque «Start
/// Range Meet»). Ese aviso de contacto solo llega a la FSM del PC donde Hornet entra, y allí el jefe puede ser marioneta
/// (su FSM está apagada y no lo oye); si el reparto se lo da después, ese PC ya está dentro y no vuelve a «entrar»: la
/// pelea no empezaba nunca. El dueño mira la zona que espera su FSM y, si cualquier jugador de la sala está dentro, manda
/// él el evento que habría mandado el contacto.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Cada cuánto mira el dueño las zonas que esperan sus jefes.</summary>
    private const float RangeStartInterval = 0.2f;

    /// <summary>Lo que hace falta de cada acción de zona: a qué objeto mira, qué contacto espera y qué evento manda.</summary>
    private sealed class RangeAction {
        public FieldInfo Target;
        public FieldInfo Trigger;
        public FieldInfo Tag;
        public FieldInfo Event;
    }

    /// <summary>Por tipo de acción: sus campos, o null si no es una acción de zona que se pueda repetir.</summary>
    private static readonly Dictionary<Type, RangeAction> RangeActions = new();

    private readonly List<Collider2D> _rangeColliders = new();
    private readonly List<KeyValuePair<ushort, Vector2>> _rangePlayers = new();

    /// <summary>Lo que espera la NPC de una intro con solo compañeros dentro antes de empezarla aquí (ver TryRangeStart).</summary>
    private const float NpcRangeRemoteGrace = 2f;
    private float _nextRangeCheck;
    private int _rangeStarts;

    private void CheckRangeStarts(float now) {
        if (now < _nextRangeCheck) {
            return;
        }

        _nextRangeCheck = now + RangeStartInterval;
        _rangePlayers.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Released || enemy.CalmStates == null || enemy.MainFsm == null ||
                !enemy.MainFsm.enabled || enemy.Root == null || !enemy.Root.activeInHierarchy ||
                enemy.Controller != _session.LocalId) {
                continue;
            }

            if (CheckRangeStart(enemy, enemy.MainFsm.Fsm, false)) {
                return;
            }

            enemy.NpcFsms ??= NpcFsmsOf(enemy);
            foreach (var npc in enemy.NpcFsms) {
                if (npc != null && npc.enabled && npc.gameObject.activeInHierarchy && CheckRangeStart(enemy, npc.Fsm, true)) {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Las NPC de charla que el jefe lleva dentro (la del capitán pirata en Bay_Treasure_Island, «Final Intro NPC», espera
    /// en «Idle» a que Hornet toque «Start Range» para su charla y la pelea). Se apagan con el jefe en la marioneta, así que
    /// les pasa lo mismo que a su FSM principal: si entra primero quien no lo mueve, nadie lo oye.
    /// </summary>
    private static PlayMakerFSM[] NpcFsmsOf(Enemy enemy) {
        var found = new List<PlayMakerFSM>();
        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm != null && fsm != enemy.MainFsm && fsm.GetComponent<NPCControlBase>() != null) {
                found.Add(fsm);
            }
        }

        return found.ToArray();
    }

    /// <summary>Mira las zonas que espera el estado actual de esa FSM. True si mandó su evento.</summary>
    private bool CheckRangeStart(Enemy enemy, Fsm fsm, bool npc) {
        var state = fsm?.ActiveState;
        if (state?.Actions == null) {
            return false;
        }

        foreach (var action in state.Actions) {
            if (action == null || !action.Enabled || RangeOf(action.GetType()) is not { } range) {
                continue;
            }

            try {
                if (TryRangeStart(enemy, fsm, state, action, range, npc)) {
                    return true;
                }
            } catch (Exception e) {
                Log.Warn($"Zona de {enemy.Root.name} en {state.Name}: {e.Message}");
            }
        }

        return false;
    }

    /// <summary>Manda el evento de la zona si hay un jugador dentro. True si lo mandó (la FSM ya cambió de estado).</summary>
    private bool TryRangeStart(Enemy enemy, Fsm fsm, FsmState state, FsmStateAction action, RangeAction range, bool npc) {
        // Solo entrar o seguir dentro: salir no es «alguien está dentro»
        var trigger = range.Trigger.GetValue(action)?.ToString() ?? string.Empty;
        if (trigger.IndexOf("Enter", StringComparison.Ordinal) < 0 && trigger.IndexOf("Stay", StringComparison.Ordinal) < 0) {
            return false;
        }

        // Una zona que pide otra etiqueta no es de Hornet
        if (range.Tag?.GetValue(action) is FsmString { Value: { Length: > 0 } tag } && tag != "Untagged" && tag != "Player") {
            return false;
        }

        if (range.Event.GetValue(action) is not FsmEvent sendEvent || string.IsNullOrEmpty(sendEvent.Name) ||
            range.Target.GetValue(action) is not FsmOwnerDefault owner) {
            return false;
        }

        var zone = fsm.GetOwnerDefaultTarget(owner);
        if (zone == null || !zone.activeInHierarchy) {
            return false;
        }

        _rangeColliders.Clear();
        zone.GetComponents(_rangeColliders);
        if (_rangePlayers.Count == 0) {
            GatherRangePlayers();
        }

        ushort remoteInside = 0;
        var localInside = false;
        foreach (var collider in _rangeColliders) {
            if (collider == null || !collider.enabled || !collider.isTrigger || !HeroCanTouch(collider.gameObject.layer)) {
                continue;
            }

            foreach (var player in _rangePlayers) {
                if (!collider.OverlapPoint(player.Value)) {
                    continue;
                }

                if (player.Key == _session.LocalId) {
                    localInside = true;
                } else if (remoteInside == 0) {
                    remoteInside = player.Key;
                }
            }
        }

        if (!localInside && remoteInside == 0) {
            enemy.RangeRemoteSince = -1f;
            return false;
        }

        // Retenido hasta que lleguen todos (escenas y jefes juntos): no se insiste ni se anota cada vez
        if (Features.SharedScenes.IsHolding(fsm)) {
            return false;
        }

        if (npc && !localInside && !WaitedForRemote(enemy, remoteInside, zone.name)) {
            return false;
        }

        enemy.RangeRemoteSince = -1f;
        _rangeStarts++;
        Log.Info($"{enemy.Root.name} empieza: hay un jugador dentro de {zone.name} ({state.Name} → {sendEvent.Name})");
        fsm.Event(sendEvent);
        return true;
    }

    /// <summary>
    /// Una NPC de intro (la charla antes de la pelea) con solo un compañero dentro de su zona: la charla se abriría en este
    /// PC, con la Hornet de aquí lejos, y quien llegó solo vería el subtítulo. Si este PC reparte (dueño de la sala), el jefe
    /// pasa a ese compañero, cuya FSM la empieza al ver a su Hornet dentro. Si no, o si el traspaso no llega, se empieza aquí
    /// pasados <see cref="NpcRangeRemoteGrace"/> s. True si ya toca empezarla aquí.
    /// </summary>
    private bool WaitedForRemote(Enemy enemy, ushort remote, string zoneName) {
        var now = Time.unscaledTime;
        if (enemy.RangeRemoteSince < 0f) {
            enemy.RangeRemoteSince = now;
            if (_session.IsLocalSceneOwner && (enemy.ClaimedBy == 0 || now >= enemy.ClaimUntil)) {
                enemy.ClaimedBy = remote;
                enemy.ClaimUntil = now + ClaimSeconds;
                _nextAssign = 0f;
                Log.Info($"{enemy.Root.name}: el jugador {remote} entró en {zoneName}, la zona de su charla; el jefe pasa a su PC para que la tenga él");
            }

            return false;
        }

        return now - enemy.RangeRemoteSince >= NpcRangeRemoteGrace;
    }

    private static readonly List<Collider2D> HeroColliders = new();

    /// <summary>
    /// Si alguna colisión de Hornet puede tocar una zona de esa capa. Una zona sin etiqueta que Hornet no toca es de otra
    /// cosa: «Enemy Range» de Shakra busca enemigos contra los que pelear, y mandarle el evento por un jugador la dejaba
    /// yendo y viniendo sin parar.
    /// </summary>
    private static bool HeroCanTouch(int zoneLayer) {
        var hero = HeroController.instance;
        if (hero == null) {
            return true;
        }

        // Su cuerpo (lo que entra en las zonas), no los cortes de sus ataques
        HeroColliders.Clear();
        hero.GetComponents(HeroColliders);
        foreach (var heroCollider in HeroColliders) {
            if (heroCollider != null && !Physics2D.GetIgnoreLayerCollision(zoneLayer, heroCollider.gameObject.layer)) {
                return true;
            }
        }

        return HeroColliders.Count == 0;
    }

    /// <summary>Dónde están los jugadores de la sala: Hornet de aquí y las de los demás PC.</summary>
    private void GatherRangePlayers() {
        foreach (var player in _session.Players) {
            if (player.Scene != _scene) {
                continue;
            }

            if (player.IsLocal) {
                var hero = HeroController.instance;
                if (hero != null) {
                    _rangePlayers.Add(new KeyValuePair<ushort, Vector2>(player.Id, hero.transform.position));
                }
            } else if (_players.TryGetAvatarPosition(player.Id, out var position)) {
                _rangePlayers.Add(new KeyValuePair<ushort, Vector2>(player.Id, position));
            }
        }
    }

    /// <summary>Los campos de una acción de zona (Trigger2dEvent), o null si este tipo no lo es.</summary>
    private static RangeAction RangeOf(Type type) {
        if (RangeActions.TryGetValue(type, out var known)) {
            return known;
        }

        RangeAction range = null;
        if (type.Name == "Trigger2dEvent") {
            var found = new RangeAction();
            foreach (var field in AccessTools.GetDeclaredFields(type)) {
                if (field.FieldType == typeof(FsmOwnerDefault)) {
                    found.Target ??= field;
                } else if (field.FieldType.IsEnum) {
                    found.Trigger ??= field;
                } else if (field.FieldType == typeof(FsmString)) {
                    found.Tag ??= field;
                } else if (field.FieldType == typeof(FsmEvent)) {
                    found.Event ??= field;
                }
            }

            if (found.Target != null && found.Trigger != null && found.Event != null) {
                range = found;
            } else {
                Log.Warn($"{type.Name} sin objeto, contacto o evento reconocibles: un jefe que espera a que alguien entre puede no empezar");
            }
        }

        RangeActions[type] = range;
        return range;
    }
}
