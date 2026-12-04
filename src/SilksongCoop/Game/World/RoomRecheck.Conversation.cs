using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Dos jugadores que hablan a la vez con el mismo personaje (cada uno con su copia) hacen la misma conversación. Sin esto,
/// el que acaba segundo leería a mitad de la suya el número que ya subió el otro y lo subiría otra vez: la misión
/// avanzaría dos pasos, o tomaría la rama de «después» y se quedaría sin la charla de ahora (como en HK).
/// <list type="bullet">
/// <item>Una conversación empieza cuando Hornet deja de responder a los controles (el personaje bloquea la entrada o
/// le quita el control) y acaba cuando vuelve.</item>
/// <item>Un dato que cambió en otro PC durante la conversación lo lee la FSM que habla como estaba al empezarla.</item>
/// <item>Si esa FSM lo cambia otra vez, no se hace: ya lo hizo la del otro jugador. Un cambio de otro PC de antes de la
/// conversación no cuenta: hablar otra vez con un personaje sigue avanzando.</item>
/// </list>
/// Pasa por las lecturas y escrituras por nombre de <c>PlayerData</c> (<c>GetInt</c>, <c>SetInt</c>, <c>IntAdd</c>…) y por
/// las genéricas (<c>VariableExtensions.GetVariable/SetVariable</c>), que escriben el campo sin pasar por las otras.
/// </summary>
internal sealed partial class RoomRecheck {
    private static RoomRecheck _active;

    /// <summary>Cuándo cambió cada dato en otro PC (tiempo sin escala).</summary>
    private readonly Dictionary<string, float> _remoteChangedAt = new();

    /// <summary>El valor que tenía cada dato antes de cambiar en otro PC durante esta conversación.</summary>
    private readonly Dictionary<string, int> _beforeRemote = new();

    private readonly HashSet<string> _skippedLogged = new();
    private readonly Dictionary<Fsm, HashSet<string>> _fsmReads = new();
    private float _conversationStart = -1f;

    public static void Install(Harmony harmony) {
        var data = typeof(PlayerData);
        var self = typeof(RoomRecheck);
        PatchPrefix(harmony, AccessTools.Method(data, "SetInt", new[] { typeof(string), typeof(int) }), nameof(SetIntPrefix));
        PatchPrefix(harmony, AccessTools.Method(data, "IntAdd", new[] { typeof(string), typeof(int) }), nameof(IntAddPrefix));
        PatchPrefix(harmony, AccessTools.Method(data, "IncrementInt", new[] { typeof(string) }), nameof(StepPrefix));
        PatchPrefix(harmony, AccessTools.Method(data, "DecrementInt", new[] { typeof(string) }), nameof(StepPrefix));
        var getInt = AccessTools.Method(data, "GetInt", new[] { typeof(string) });
        var getBool = AccessTools.Method(data, "GetBool", new[] { typeof(string) });
        if (getInt == null || getBool == null) {
            Log.Warn("Charlas: PlayerData no tiene GetInt/GetBool; la misma charla podría leer lo que avanzó otro jugador");
        } else {
            harmony.Patch(getInt, postfix: new HarmonyMethod(self, nameof(GetIntPostfix)));
            harmony.Patch(getBool, postfix: new HarmonyMethod(self, nameof(GetBoolPostfix)));
        }

        // Las genéricas (VariableExtensions sobre IIncludeVariableExtensions): las públicas que reciben el tipo, que son las
        // que usan las acciones de PlayMaker (SetPlayerDataVariable, PlayerDataVariableTest…)
        var candidates = Generic(AccessTools.AllTypes().Where(t => t.Name == "VariableExtensions"));

        if (candidates.Count == 0) {
            Log.Warn("Charlas: no se encontraron GetVariable/SetVariable(…, string, …, Type) de VariableExtensions; las " +
                     "acciones genéricas de PlayerData no se vigilarán");
            return;
        }

        foreach (var (method, isSet) in candidates) {
            harmony.Patch(method, isSet ? new HarmonyMethod(self, nameof(SetVariablePrefix)) : null,
                isSet ? null : new HarmonyMethod(self, nameof(GetVariablePostfix)));
        }
    }

    /// <summary>Los GetVariable/SetVariable no genéricos de esos tipos que reciben PlayerData, el nombre y el tipo.</summary>
    private static List<(MethodInfo Method, bool IsSet)> Generic(IEnumerable<Type> types) {
        var found = new List<(MethodInfo, bool)>();
        foreach (var type in types) {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)) {
                if (method.IsGenericMethodDefinition) {
                    continue;
                }

                var p = method.GetParameters().Select(x => x.ParameterType).ToArray();
                var holder = p.Length >= 3 && p[0].IsAssignableFrom(typeof(PlayerData)) && p[1] == typeof(string);
                if (method.Name == "SetVariable" && holder && p.Length == 4 && p[2] == typeof(object) && p[3] == typeof(Type)) {
                    found.Add((method, true));
                } else if (method.Name == "GetVariable" && holder && p.Length == 3 && p[2] == typeof(Type) &&
                           method.ReturnType == typeof(object)) {
                    found.Add((method, false));
                }
            }
        }

        return found;
    }

    private static void PatchPrefix(Harmony harmony, MethodInfo method, string prefix) {
        if (method == null) {
            Log.Warn($"Charlas: PlayerData no tiene el método para {prefix}; esa escritura no se vigilará");
            return;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(typeof(RoomRecheck), prefix));
    }

    /// <summary>Si Hornet está en una conversación o cinemática: sin control o con la entrada bloqueada.</summary>
    private static bool InConversation() {
        var hero = HeroController.instance;
        return hero != null && (hero.controlReqlinquished || hero.IsInputBlocked());
    }

    /// <summary>Cada frame: dónde empieza y acaba la conversación de este jugador.</summary>
    private void TrackConversation() {
        if (InConversation() && PlayerData.instance is { atBench: false }) {
            if (_conversationStart < 0f) {
                _conversationStart = Time.unscaledTime;
            }
        } else if (_conversationStart >= 0f) {
            _conversationStart = -1f;
            _beforeRemote.Clear();
            _skippedLogged.Clear();
        }
    }

    /// <summary>Un dato cambió en otro PC: se apunta cuándo y, en una conversación, cómo estaba al empezarla.</summary>
    private void NoteRemoteChange(string field, int before) {
        _remoteChangedAt[field] = Time.unscaledTime;
        if (_conversationStart >= 0f && !_beforeRemote.ContainsKey(field)) {
            _beforeRemote[field] = before;
        }
    }

    private void ClearConversation() {
        _remoteChangedAt.Clear();
        _beforeRemote.Clear();
        _skippedLogged.Clear();
        _fsmReads.Clear();
        _conversationStart = -1f;
    }

    // ---- Lecturas ----

    /// <summary>
    /// La FSM de esta conversación lee el dato como estaba al empezarla, antes del avance que hizo otro jugador mientras
    /// tanto: así le dice a este lo mismo que le dijo al otro.
    /// </summary>
    private bool StaleRead(string field, out int before) {
        before = 0;
        if (_beforeRemote.Count == 0 || field == null || !_beforeRemote.TryGetValue(field, out before)) {
            return false;
        }

        var fsm = FsmExecutionStack.ExecutingFsm;
        return InConversation() && fsm?.Owner != null && Concerns(fsm, field);
    }

    private static void GetIntPostfix(string intName, ref int __result) {
        if (_active != null && _active._beforeRemote.Count > 0 && _active.StaleRead(intName, out var before)) {
            __result = before;
        }
    }

    private static void GetBoolPostfix(string boolName, ref bool __result) {
        if (_active != null && _active._beforeRemote.Count > 0 && _active.StaleRead(boolName, out var before)) {
            __result = before != 0;
        }
    }

    private static void GetVariablePostfix(object __0, string __1, Type __2, ref object __result) {
        if (_active == null || _active._beforeRemote.Count == 0 || __0 is not PlayerData ||
            (__2 != typeof(int) && __2 != typeof(bool)) || !_active.StaleRead(__1, out var before)) {
            return;
        }

        __result = __2 == typeof(bool) ? before != 0 : before;
    }

    // ---- Escrituras ----

    /// <summary>
    /// Si un cambio de un número que hace ahora la FSM de un personaje ya lo hizo otro jugador: este está en una
    /// conversación, el número cambió en otro PC después de que empezara y lo mira la FSM que lo cambia (o una del mismo
    /// objeto al empezar).
    /// </summary>
    private bool AlreadyAdvanced(string field) {
        if (!ChangedDuringConversation(field)) {
            return false;
        }

        var fsm = FsmExecutionStack.ExecutingFsm;
        if (fsm?.Owner == null || !Concerns(fsm, field)) {
            return false;
        }

        if (_skippedLogged.Add(field)) {
            Log.Info($"Charlas: {fsm.GameObjectName}/{fsm.Name}: {field} ya lo avanzó otro jugador mientras este hablaba; " +
                     "no se avanza otra vez");
        }

        return true;
    }

    private bool ChangedDuringConversation(string field) =>
        _conversationStart >= 0f && field != null && _remoteChangedAt.TryGetValue(field, out var at) &&
        at >= _conversationStart && InConversation();

    private static bool SetIntPrefix(PlayerData __instance, string intName, int value) {
        var active = _active;
        if (active == null || active._conversationStart < 0f || !active.ChangedDuringConversation(intName)) {
            return true;
        }

        // Poner el mismo valor no avanza nada
        return CurrentInt(__instance, intName) == value || !active.AlreadyAdvanced(intName);
    }

    private static bool IntAddPrefix(string intName, int amount) =>
        _active == null || _active._conversationStart < 0f || amount == 0 || !_active.AlreadyAdvanced(intName);

    private static bool StepPrefix(string intName) =>
        _active == null || _active._conversationStart < 0f || !_active.AlreadyAdvanced(intName);

    private static bool SetVariablePrefix(object __0, string __1, object __2, Type __3) {
        var active = _active;
        if (active == null || active._conversationStart < 0f || __0 is not PlayerData data || __3 != typeof(int) ||
            __2 is not int value || !active.ChangedDuringConversation(__1)) {
            return true;
        }

        return CurrentInt(data, __1) == value || !active.AlreadyAdvanced(__1);
    }

    private static int? CurrentInt(PlayerData data, string field) {
        var info = AccessTools.Field(typeof(PlayerData), field);
        return info?.FieldType == typeof(int) ? (int)info.GetValue(data) : null;
    }

    /// <summary>Si la FSM lee el dato en algún estado, o lo mira al empezar otra FSM del mismo objeto.</summary>
    private bool Concerns(Fsm fsm, string field) {
        if (!_fsmReads.TryGetValue(fsm, out var reads)) {
            reads = new HashSet<string>();
            foreach (var state in fsm.States) {
                foreach (var action in state.Actions) {
                    if (action == null) {
                        continue;
                    }

                    foreach (var name in PlayerDataReads(action)) {
                        reads.Add(name);
                    }
                }
            }

            _fsmReads[fsm] = reads;
        }

        if (reads.Contains(field)) {
            return true;
        }

        if (!_startReaders.TryGetValue(field, out var fsms)) {
            return false;
        }

        var owner = fsm.GameObject;
        foreach (var reader in fsms) {
            if (reader != null && reader.gameObject == owner) {
                return true;
            }
        }

        return false;
    }
}
