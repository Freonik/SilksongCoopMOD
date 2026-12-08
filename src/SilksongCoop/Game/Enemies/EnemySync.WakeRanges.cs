using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Enemigos que esperan escondidos o dormidos a que Hornet entre en un detector suyo (<c>AlertRange</c>): el peregrino
/// enterrado de Bone_East_14 espera en «Ambush Ready» a que alguien pise su «Wake Range» y salta. El detector solo ve a la
/// Hornet del PC donde corre, y la FSM solo corre en el PC que mueve al enemigo; si el compañero entraba en la zona, el
/// enemigo seguía escondido hasta que el reparto se lo pasaba, y eso solo pasa si está claramente más cerca que el dueño
/// (con el dueño al otro lado del enemigo, nunca). Como los jefes de <see cref="CheckRangeStarts"/>: el dueño mira los
/// detectores que espera la FSM y, si un compañero está dentro (y lo ve, si el detector pide verlo), manda el evento que
/// habría mandado su propia Hornet. Solo para despertar: «WAKE» y «AMBUSH» siempre; cualquier otro, solo si el enemigo
/// está escondido (sin dibujo o sin caja), para no lanzar contra la Hornet del dueño a un enemigo que ya está a la vista.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Cada cuánto mira el dueño los detectores de los enemigos que esperan.</summary>
    private const float WakeRangeInterval = 0.2f;

    /// <summary>Eventos de detector que despiertan a un enemigo aunque se vea (dormido a la vista).</summary>
    private static readonly HashSet<string> WakeEvents = new(StringComparer.Ordinal) { "WAKE", "AMBUSH" };

    private static Type _wakeRangeType;
    private static FieldInfo _wakeLineOfSight;
    private static FieldInfo _byNameRange;
    private static FieldInfo _byNameEvent;
    private static FieldInfo _byNameTarget;
    private static FieldInfo _rangeObject;
    private static FieldInfo _rangeEvent;
    private static FieldInfo _rangeDelay;
    private static FieldInfo _rangeEveryFrame;
    private static bool _wakeLookedUp;
    private static bool _wakeUsable;

    private readonly List<Vector2> _wakePartners = new();
    private readonly List<Collider2D> _wakeColliders = new();
    private readonly List<PlayMakerFSM> _wakeFsms = new();

    /// <summary>Desde cuándo hay un compañero dentro del detector de cada acción con espera (InRangeDelay).</summary>
    private readonly Dictionary<FsmStateAction, float> _wakeInsideSince = new();

    private float _nextWakeCheck;
    private int _partnerWakes;

    private static void LookUpWakeRanges() {
        _wakeLookedUp = true;
        _wakeRangeType = AccessTools.TypeByName("AlertRange");
        var byName = AccessTools.TypeByName("CheckAlertRangeByName");
        var byObject = AccessTools.TypeByName("CheckAlertRange");
        if (_wakeRangeType == null || byName == null || byObject == null) {
            Log.Warn("Detectores de enemigos: no están AlertRange o sus acciones; un compañero no despertará a los que esperan escondidos");
            return;
        }

        _wakeLineOfSight = AccessTools.Field(_wakeRangeType, "lineOfSight");
        _byNameRange = AccessTools.Field(byName, "alertRangeName");
        _byNameEvent = AccessTools.Field(byName, "sendEvent");
        _byNameTarget = AccessTools.Field(byName, "eventTarget");
        _rangeObject = AccessTools.Field(byObject, "alertRange");
        _rangeEvent = AccessTools.Field(byObject, "InRangeEvent");
        _rangeDelay = AccessTools.Field(byObject, "InRangeDelay");
        _rangeEveryFrame = AccessTools.Field(byObject, "everyFrame");
        _wakeUsable = _byNameRange != null && _byNameEvent != null && _byNameTarget != null && _rangeObject != null &&
                      _rangeEvent != null && _rangeDelay != null && _rangeEveryFrame != null;
        if (!_wakeUsable) {
            Log.Warn("Detectores de enemigos: las acciones de AlertRange cambiaron; un compañero no despertará a los que esperan escondidos");
        }
    }

    private void CheckWakeRanges(float now) {
        if (now < _nextWakeCheck) {
            return;
        }

        _nextWakeCheck = now + WakeRangeInterval;
        if (!_wakeLookedUp) {
            LookUpWakeRanges();
        }

        if (!_wakeUsable) {
            return;
        }

        // Solo los compañeros: la Hornet de aquí ya la ve el propio detector
        _wakePartners.Clear();
        foreach (var player in _session.Players) {
            if (!player.IsLocal && player.Scene == _scene && _players.TryGetAvatarPosition(player.Id, out var position)) {
                _wakePartners.Add(position);
            }
        }

        // Lo de salas anteriores (acciones de FSM que ya no están) no se acumula
        if (_wakePartners.Count == 0 || _wakeInsideSince.Count > 64) {
            _wakeInsideSince.Clear();
        }

        if (_wakePartners.Count == 0) {
            return;
        }

        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Released || enemy.Root == null || !enemy.Root.activeInHierarchy ||
                enemy.Controller != _session.LocalId) {
                continue;
            }

            _wakeFsms.Clear();
            enemy.Root.GetComponents(_wakeFsms);
            foreach (var component in _wakeFsms) {
                if (component == null || !component.enabled || component.Fsm?.ActiveState?.Actions is not { } actions) {
                    continue;
                }

                foreach (var action in actions) {
                    if (action == null || !action.Enabled) {
                        continue;
                    }

                    try {
                        if (TryPartnerWake(enemy, component.Fsm, action, now)) {
                            // La FSM ya cambió de estado: el resto de sus acciones es del estado viejo
                            break;
                        }
                    } catch (Exception e) {
                        Log.Warn($"Detector de {enemy.Root.name} en {component.Fsm.ActiveStateName}: {e.Message}");
                    }
                }
            }
        }
    }

    /// <summary>Manda el evento del detector si un compañero está dentro. True si lo mandó.</summary>
    private bool TryPartnerWake(Enemy enemy, Fsm fsm, FsmStateAction action, float now) {
        var type = action.GetType();
        Behaviour range;
        string eventName;
        FsmEventTarget target = null;
        var delay = 0f;
        if (type.Name == "CheckAlertRangeByName") {
            eventName = (_byNameEvent.GetValue(action) as FsmString) is { IsNone: false } named ? named.Value : null;
            range = FindAlertRange(fsm.GameObject, _byNameRange.GetValue(action) as string);
            target = _byNameTarget.GetValue(action) as FsmEventTarget;
        } else if (type.Name == "CheckAlertRange") {
            // Sin «cada cuadro» mira una vez al entrar en el estado: no es una espera
            if (_rangeEveryFrame.GetValue(action) is not true) {
                return false;
            }

            eventName = (_rangeEvent.GetValue(action) as FsmEvent)?.Name;
            range = (_rangeObject.GetValue(action) as FsmObject)?.Value as Behaviour;
            delay = (_rangeDelay.GetValue(action) as FsmFloat)?.Value ?? 0f;
        } else {
            return false;
        }

        if (string.IsNullOrEmpty(eventName) || range == null || !range.isActiveAndEnabled) {
            return false;
        }

        var hidden = (enemy.Renderer != null && !enemy.Renderer.enabled) || (enemy.Collider != null && !enemy.Collider.enabled);
        if (!WakeEvents.Contains(eventName) && !hidden) {
            return false;
        }

        if (!PartnerInside(range)) {
            _wakeInsideSince.Remove(action);
            return false;
        }

        if (delay > 0f) {
            if (!_wakeInsideSince.TryGetValue(action, out var since)) {
                _wakeInsideSince[action] = now;
                return false;
            }

            if (now - since < delay) {
                return false;
            }
        }

        // Retenido hasta que lleguen todos (escenas y jefes juntos): no se insiste ni se anota cada vez
        if (Features.SharedScenes.IsHolding(fsm)) {
            return false;
        }

        _wakeInsideSince.Remove(action);
        _partnerWakes++;
        var stateName = fsm.ActiveStateName;
        Log.Info($"{enemy.Root.name} se despierta: un compañero entró en {range.name} ({stateName} → {eventName})");
        if (target != null) {
            fsm.Event(target, eventName);
        } else {
            fsm.Event(eventName);
        }

        return fsm.ActiveStateName != stateName;
    }

    /// <summary>El detector con ese nombre entre los hijos directos del dueño, como <c>AlertRange.Find</c>.</summary>
    private static Behaviour FindAlertRange(GameObject owner, string name) {
        if (owner == null) {
            return null;
        }

        var any = string.IsNullOrEmpty(name);
        var root = owner.transform;
        for (var i = 0; i < root.childCount; i++) {
            var child = root.GetChild(i);
            if ((any || child.name == name) && child.GetComponent(_wakeRangeType) is Behaviour range) {
                return range;
            }
        }

        return null;
    }

    /// <summary>Si algún compañero está dentro de la zona y, si el detector lo pide, a la vista (sin suelo ni pared en medio).</summary>
    private bool PartnerInside(Behaviour range) {
        if (!HeroCanTouch(range.gameObject.layer)) {
            return false;
        }

        _wakeColliders.Clear();
        range.GetComponents(_wakeColliders);
        var sight = _wakeLineOfSight?.GetValue(range)?.ToString() ?? "None";
        foreach (var collider in _wakeColliders) {
            if (collider == null || !collider.enabled) {
                continue;
            }

            foreach (var position in _wakePartners) {
                if (!collider.OverlapPoint(position)) {
                    continue;
                }

                if (sight == "None") {
                    return true;
                }

                // El mismo rayo que AlertRange: desde el detector o desde su padre, contra el escenario (capa 8)
                var from = sight == "Self" || range.transform.parent == null ? range.transform : range.transform.parent;
                if (Physics2D.Linecast(from.position, position, 256).collider == null) {
                    return true;
                }
            }
        }

        return false;
    }
}
