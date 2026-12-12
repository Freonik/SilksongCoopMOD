using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// El componente <c>ActivateRandomChild</c> enciende al azar uno de sus hijos al encenderse (con el azar de Unity, sin
/// semilla común). Casi siempre es decoración, pero en Coral_38 elige entre «Pattern A» y «Pattern B», dos grupos de
/// Conch Drillers: cada PC encendía uno y los enemigos que movía el otro PC quedaban en el grupo apagado. Si alguno de
/// sus hijos lleva enemigos, va por las elecciones de la sala (<see cref="ApplyRoomChoice"/>): manda la del dueño, y
/// aquí solo se cambia qué hijo está encendido. Lo mismo con la decoración que cambia mucho la vista, como el tiempo
/// de la pesca del insecto del bote (lluvia, viento o mar en calma, con rocas o sin ellas): ver
/// <see cref="SharedRandomScenery"/>.
/// </summary>
internal sealed partial class EnemySync {
    private static AccessTools.FieldRef<ActivateRandomChild, Transform[]> _arcChildren;
    private static AccessTools.FieldRef<ActivateRandomChild, bool> _arcGetChildren;
    private static AccessTools.FieldRef<ActivateRandomChild, bool> _arcDisableOthers;

    /// <summary>
    /// Decoración elegida al azar que se ve distinta en cada PC si cada uno tira sus dados: va como los grupos con
    /// enemigos, con la elección del dueño de la sala.
    /// </summary>
    private static readonly HashSet<string> SharedRandomScenery = new(StringComparer.Ordinal) {
        "Catching Game weather sets"
    };

    private static void InstallRandomChild(Harmony harmony) {
        var method = AccessTools.Method(typeof(ActivateRandomChild), nameof(ActivateRandomChild.DoActivateRandomChildren));
        try {
            _arcChildren = AccessTools.FieldRefAccess<ActivateRandomChild, Transform[]>("children");
            _arcGetChildren = AccessTools.FieldRefAccess<ActivateRandomChild, bool>("getChildren");
            _arcDisableOthers = AccessTools.FieldRefAccess<ActivateRandomChild, bool>("disableOthers");
        } catch (Exception e) {
            method = null;
            Log.Warn($"ActivateRandomChild cambió ({e.Message})");
        }

        if (method == null) {
            Log.Warn("No se pudo enganchar ActivateRandomChild: los grupos de enemigos que una sala enciende al azar pueden salir distintos en cada PC");
            return;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(ActivateChildPrefix)),
            postfix: new HarmonyMethod(typeof(EnemySync), nameof(ActivateChildPostfix)));
    }

    /// <summary>Entre quiénes elige: los hijos (si los toma al elegir) o su lista.</summary>
    private static Transform[] RandomChildCandidates(ActivateRandomChild component) {
        if (!_arcGetChildren(component)) {
            return _arcChildren(component);
        }

        var transform = component.transform;
        var children = new Transform[transform.childCount];
        for (var i = 0; i < children.Length; i++) {
            children[i] = transform.GetChild(i);
        }

        return children;
    }

    /// <summary>Si elige entre grupos con enemigos (y no es parte de un enemigo): la clave del grupo, igual en todos los PC.</summary>
    private bool IsRandomChildChoice(ActivateRandomChild component, Transform[] candidates, out uint key) {
        key = 0;
        if (candidates == null || candidates.Length < 2 || component.GetComponentInParent<HealthManager>(true) != null) {
            return false;
        }

        var enemies = false;
        foreach (var candidate in candidates) {
            if (candidate != null && candidate.GetComponentInChildren<HealthManager>(true) != null) {
                enemies = true;
                break;
            }
        }

        if (!enemies && !SharedRandomScenery.Contains(component.name)) {
            return false;
        }

        key = EnemyFrame.Hash(PathOf(component.transform) + "/" + nameof(ActivateRandomChild));
        return true;
    }

    /// <summary>Si ya llegó la elección del dueño de la sala, se enciende esa en vez de tirar los dados.</summary>
    private static bool ActivateChildPrefix(ActivateRandomChild __instance, out bool[] __state) {
        __state = null;
        var sync = _current;
        if (sync == null) {
            return true;
        }

        try {
            var candidates = RandomChildCandidates(__instance);
            if (!sync.IsRandomChildChoice(__instance, candidates, out var groupKey)) {
                return true;
            }

            __state = new bool[candidates.Length];
            for (var i = 0; i < candidates.Length; i++) {
                __state[i] = candidates[i] != null && candidates[i].gameObject.activeSelf;
            }

            if (sync._pendingChoices.Count == 0) {
                return true;
            }

            var group = sync.GroupOf(groupKey, __instance.gameObject, candidates, true);
            var key = ChoiceKey(groupKey, group.Count);
            if (!sync._pendingChoices.TryGetValue(key, out var pending)) {
                return true;
            }

            sync._pendingChoices.Remove(key);
            var chosen = Time.unscaledTime - pending.At <= PendingChoiceSeconds ? Array.FindIndex(candidates, c => c != null && c.name == pending.Name) : -1;
            if (chosen < 0) {
                return true;
            }

            // Lo mismo que haría el componente con ese hijo
            if (_arcGetChildren(__instance)) {
                _arcChildren(__instance) = candidates;
            }

            if (_arcDisableOthers(__instance)) {
                for (var i = 0; i < candidates.Length; i++) {
                    if (candidates[i] != null) {
                        candidates[i].gameObject.SetActive(i == chosen);
                    }
                }
            } else {
                candidates[chosen].gameObject.SetActive(true);
            }

            sync._choicesApplied++;
            Log.Info($"{__instance.name}: sale {pending.Name}, como en el PC del dueño de la sala");
            return false;
        } catch (Exception e) {
            Log.Warn($"Elección al azar de {__instance.name}: {e.Message}");
            return true;
        }
    }

    /// <summary>Apunta qué hijo salió (el que quedó encendido, o el que se encendió ahora).</summary>
    private static void ActivateChildPostfix(ActivateRandomChild __instance, bool[] __state) {
        var sync = _current;
        if (sync == null || __state == null) {
            return;
        }

        try {
            var candidates = RandomChildCandidates(__instance);
            if (candidates.Length != __state.Length || !sync.IsRandomChildChoice(__instance, candidates, out var groupKey)) {
                return;
            }

            var disableOthers = _arcDisableOthers(__instance);
            var chosen = -1;
            for (var i = 0; i < candidates.Length; i++) {
                if (candidates[i] != null && candidates[i].gameObject.activeSelf && (disableOthers || !__state[i])) {
                    chosen = i;
                    break;
                }
            }

            if (chosen < 0) {
                return;
            }

            if (sync._roomChoices.Count >= MaxRoomChoices) {
                sync.PruneRoomChoices();
                if (sync._roomChoices.Count >= MaxRoomChoices) {
                    return;
                }
            }

            var group = sync.GroupOf(groupKey, __instance.gameObject, candidates, true);
            sync._roomChoices[ChoiceKey(groupKey, group.Count)] = new RoomChoice {
                Scene = __instance.gameObject.scene.name, Group = groupKey, Index = group.Count,
                Chosen = candidates[chosen].gameObject, WasActive = __state[chosen], At = Time.unscaledTime
            };
            group.Count++;
        } catch (Exception e) {
            Log.Warn($"Apuntar la elección al azar de {__instance.name}: {e.Message}");
        }
    }
}
