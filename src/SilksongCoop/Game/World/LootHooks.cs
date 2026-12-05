using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Enemies;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los puntos donde el botín siembra el azar (<see cref="LootSeeds"/>) y donde avisa de lo que pasa en este PC
/// (<see cref="LootSync"/>). Cada parche de siembra abre el punto en el prefijo y lo cierra en el finalizador, que corre
/// aunque el original lance una excepción: el azar del resto del juego queda como estaba. Prefijo y finalizador van en esta
/// clase porque Harmony guarda el estado (<c>__state</c>) por clase que parchea.
/// <list type="bullet">
/// <item><c>HealthManager.Die</c>: antes de sortear el multiplicador de fragmentos; cada PC ejecuta su <c>Die</c> con la
/// ruta estable del enemigo (<see cref="EnemySync.LootOrigin"/>).</item>
/// <item><c>EnemyDeathEffects.ReceiveDeathEvent</c>: el delegado (<c>Action&lt;Transform&gt;</c>) que lanza el botín cuando sale el cadáver se envuelve para sembrar con la
/// semilla de la muerte cuando corra. Si el juego no lo llama así, <c>SpawnCurrency</c>, <c>SpawnQueuedItemDrop</c> y
/// <c>SpawnItemDrop</c> de <c>HealthManager</c> abren su propio punto, con un contador por enemigo.</item>
/// <item><c>Breakable.Break</c>: con los ángulos y la semilla que mandó otro PC, o con los propios si lo rompe este.</item>
/// <item><c>RosaryCache.Hit</c>: el lanzamiento (<c>DoFling</c>, una función local de <c>Hit</c>) corre dentro; la semilla
/// sale del estado que tenía el depósito antes del golpe.</item>
/// <item>Las acciones de PlayMaker que lanzan objetos (<c>FlingObjectsFromGlobalPool*</c>, <c>SpawnRandomObjects*</c>): en su
/// <c>OnEnter</c>, con la FSM, el estado y el puesto de la acción; y, las que reparten el lanzamiento en varios frames, en
/// su <c>OnUpdate</c> con la misma semilla más el número de frame. En la roca de rosarios («Geo Rock») el número de suceso
/// son sus golpes restantes (<c>Hits</c>), que es el mismo en todos los PC aunque uno llegara tarde.</item>
/// <item><c>CollectableItemPickup.FlingSelf</c>: cada objeto recogible que sale despedido.</item>
/// </list>
/// <c>BreakablePole</c>, <c>BreakableHolder</c> y <c>BreakableObject</c> se siembran en <see cref="SceneryBreaks"/>.
/// </summary>
internal static class LootHooks {
    private static readonly string[] ActionPrefixes = { "FlingObjectsFromGlobalPool", "SpawnRandomObjects" };
    /// <summary>Puesto del delegado <c>Action&lt;Transform&gt;</c> (onCorpseBegin) en la sobrecarga larga de <c>ReceiveDeathEvent</c>.</summary>
    private const int DeathCallbackIndex = 6;

    private static readonly string[] EnemySpawnMethods = { "SpawnCurrency", "SpawnQueuedItemDrop", "SpawnItemDrop" };
    private const string RockFsm = "Geo Rock";
    private const string RockHitsVariable = "Hits";

    /// <summary>Más allá de estos frames una acción repartida ya no vuelve a sembrar (el estado sigue vivo, pero ya soltó todo).</summary>
    private const int MaxSpreadFrames = 600;

    private sealed class Spread {
        public int Seed;
        public int Frame;
    }

    private static readonly ConditionalWeakTable<FsmStateAction, Spread> Spreads = new();
    private static readonly HashSet<Type> WithUpdate = new();

    public static void Install(Harmony harmony) {
        Part(InstallDie, harmony, "muertes de enemigos");
        Part(InstallDeathDelegate, harmony, "botín diferido de los enemigos");
        Part(InstallBreakable, harmony, "rompibles");
        Part(InstallRosary, harmony, "depósitos de rosarios");
        Part(InstallActions, harmony, "acciones de lanzar de las FSM");
        Part(InstallPickups, harmony, "objetos recogibles");
        Part(InstallStates, harmony, "golpes a rocas y cofres");
    }

    private static void Part(Action<Harmony> install, Harmony harmony, string what) {
        try {
            install(harmony);
        } catch (Exception e) {
            Log.Error($"Botín: no se pudo instalar «{what}» (esa parte seguirá sorteando como siempre)", e);
        }
    }

    private static HarmonyMethod Own(string name) => new(typeof(LootHooks), name);

    /// <summary>Parchea con siembra: prefijo propio y el finalizador común. Avisa si el método no existe.</summary>
    private static bool PatchScoped(Harmony harmony, MethodBase method, string prefix, string what) {
        if (method == null) {
            Log.Warn($"Botín: no se encontró {what}; ese botín seguirá sorteando como siempre en cada PC");
            return false;
        }

        harmony.Patch(method, prefix: Own(prefix), finalizer: Own(nameof(ScopeFinalizer)));
        return true;
    }

    private static void ScopeFinalizer(LootSeeds.Scope __state) => __state.Dispose();

    // =====================================================================================================
    // Enemigos
    // =====================================================================================================

    private static void InstallDie(Harmony harmony) {
        var die = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Die), new[] {
            typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject), typeof(bool), typeof(float),
            typeof(bool), typeof(bool)
        });
        PatchScoped(harmony, die, nameof(DiePrefix), "HealthManager.Die");
    }

    /// <summary>
    /// Solo la muerte de verdad: una muerte especial (su FSM decide) vuelve a llamar a <c>Die</c> después, y la marioneta no
    /// muere por su cuenta; contar esas llamadas desfasaría el contador entre los PC.
    /// </summary>
    private static void DiePrefix(HealthManager __instance, bool overrideSpecialDeath, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (!LootSeeds.Enabled || __instance == null || __instance.isDead || __instance.hasSpecialDeath && !overrideSpecialDeath ||
                !EnemySync.DieRuns(__instance)) {
                return;
            }

            __state = LootSeeds.Begin("die|" + OriginOf(__instance));
        } catch (Exception e) {
            Log.Error("Botín: sembrar la muerte de un enemigo", e);
        }
    }

    private static string OriginOf(HealthManager health) =>
        EnemySync.LootOrigin(health) ?? health.gameObject.scene.name + "/" + LootSeeds.RoomPath(health.transform);

    private static void InstallDeathDelegate(Harmony harmony) {
        var effects = AccessTools.TypeByName("EnemyDeathEffects");
        var methods = effects == null
            ? new List<MethodInfo>()
            : AccessTools.GetDeclaredMethods(effects).Where(m => m.Name == "ReceiveDeathEvent").ToList();
        var wrapped = 0;
        foreach (var method in methods) {
            var parameters = method.GetParameters();
            if (parameters.Length <= DeathCallbackIndex || parameters[DeathCallbackIndex].ParameterType != typeof(Action<Transform>)) {
                // Las sobrecargas cortas solo llaman a la larga sin delegado
                continue;
            }

            try {
                harmony.Patch(method, prefix: Own(nameof(DeathEventPrefix)));
                wrapped++;
            } catch (Exception e) {
                Log.Error("Botín: no se pudo envolver el delegado de la muerte (siguen los respaldos de HealthManager)", e);
            }
        }

        if (wrapped == 0) {
            Log.Info("Botín: sin envoltorio del delegado de muerte; se siembran SpawnCurrency, SpawnQueuedItemDrop y SpawnItemDrop");
        }

        // Respaldo (y lo que el delegado llame por dentro): cada uno con su punto, anidado si ya hay semilla
        var patched = new List<string>();
        foreach (var name in EnemySpawnMethods) {
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(HealthManager)).Where(m => m.Name == name)) {
                harmony.Patch(method, prefix: Own(method.IsStatic ? nameof(SpawnStaticPrefix) : nameof(SpawnPrefix)),
                    finalizer: Own(nameof(ScopeFinalizer)));
                patched.Add(name);
            }
        }

        Log.Info($"Botín: delegado de muerte envuelto en {wrapped} método(s); sembrados en HealthManager: {(patched.Count > 0 ? string.Join(", ", patched) : "ninguno")}");
    }

    /// <summary>El <c>Action&lt;Transform&gt;</c> que el enemigo guarda para soltar el botín al acabar su efecto de muerte siembra con la semilla de su muerte.</summary>
    /// <remarks>
    /// Con el parámetro por su puesto (<c>__6</c>, comprobado al instalar) y no con <c>__args</c>: la sobrecarga lleva
    /// parámetros <c>out</c> y Harmony genera un IL inválido con <c>__args</c>.
    /// </remarks>
    private static void DeathEventPrefix(ref Action<Transform> __6) {
        try {
            if (!LootSeeds.Enabled || !LootSeeds.InScope || __6 == null) {
                return;
            }

            var inner = __6;
            var seed = LootSeeds.CurrentSeed;
            __6 = spawnPoint => {
                // Si corre dentro de Die (sin cadáver), el punto de la muerte sigue abierto y esto va anidado igual
                using (LootSeeds.Resume(seed, "late")) {
                    inner(spawnPoint);
                }
            };
        } catch (Exception e) {
            Log.Error("Botín: envolver el delegado de la muerte", e);
        }
    }

    private static void SpawnPrefix(HealthManager __instance, MethodBase __originalMethod, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (LootSeeds.Enabled && __instance != null) {
                __state = LootSeeds.Begin("loot|" + OriginOf(__instance) + "|" + __originalMethod.Name);
            }
        } catch (Exception e) {
            Log.Error("Botín: sembrar el botín de un enemigo", e);
        }
    }

    private static void SpawnStaticPrefix(MethodBase __originalMethod, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (LootSeeds.Enabled) {
                __state = LootSeeds.Begin("loot|" + __originalMethod.Name);
            }
        } catch (Exception e) {
            Log.Error("Botín: sembrar el botín de un enemigo", e);
        }
    }

    // =====================================================================================================
    // Rompibles
    // =====================================================================================================

    private static void InstallBreakable(Harmony harmony) {
        if (LootSync.BreakMethod == null) {
            Log.Warn("Botín: no se encontró Breakable.Break(float, float, float); los rompibles no se repetirán en los otros PC");
            return;
        }

        PatchScoped(harmony, LootSync.BreakMethod, nameof(BreakPrefix), "Breakable.Break");
    }

    /// <summary>Siembra el botín y, si lo rompe este PC por su golpe, lo avisa (los ángulos y la fuerza van en los argumentos).</summary>
    private static void BreakPrefix(Breakable __instance, object[] __args, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (!LootSeeds.Enabled || __instance == null || LootSync.IsBroken(__instance) || Coop.IsMirrorCopy(__instance.transform)) {
                return;
            }

            if (LootSync.RemoteSeed is { } seed) {
                __state = LootSeeds.Exact(seed);
                return;
            }

            __state = LootSeeds.Begin("break|" + LootSeeds.RoomPath(__instance.transform));
            if (__args is { Length: >= 3 } && __args[0] is float min && __args[1] is float max && __args[2] is float multiplier) {
                LootSync.OnLocalBreak(__instance, __state, min, max, multiplier);
            }
        } catch (Exception e) {
            Log.Error("Botín: sembrar o avisar la rotura de un rompible", e);
        }
    }

    // =====================================================================================================
    // Depósitos de rosarios
    // =====================================================================================================

    /// <summary>Lo que el golpe a un depósito se lleva del prefijo al finalizador.</summary>
    private struct RosaryHit {
        public LootSeeds.Scope Scope;
        public int Before;
    }

    private static void InstallRosary(Harmony harmony) {
        // DoFling es una función local de Hit (no se puede parchear sola) y las subclases no reescriben Hit
        var hit = AccessTools.Method(typeof(RosaryCache), nameof(RosaryCache.Hit));
        if (hit == null) {
            Log.Warn("Botín: no se encontró RosaryCache.Hit; los depósitos de rosarios no se repetirán en los otros PC");
            return;
        }

        harmony.Patch(hit, prefix: Own(nameof(RosaryHitPrefix)), finalizer: Own(nameof(RosaryHitFinalizer)));
        Log.Info("Botín: depósitos de rosarios vigilados (RosaryCache.Hit)");
    }

    /// <summary>
    /// Siembra todo el golpe: lo que lanza cada estado nuevo (también el de los hilos de rosarios, que sortea dentro de
    /// <c>OnActivated</c>). El número de suceso es el estado de antes del golpe, el mismo en todos los PC.
    /// </summary>
    private static void RosaryHitPrefix(RosaryCache __instance, out RosaryHit __state) {
        __state = default;
        try {
            if (!LootSeeds.Enabled || __instance == null || Coop.IsMirrorCopy(__instance.transform)) {
                return;
            }

            var before = LootSync.GetState(__instance);
            __state = new RosaryHit {
                Scope = LootSeeds.Begin("rosary|" + LootSeeds.RoomPath(__instance.transform), before),
                Before = before
            };
        } catch (Exception e) {
            Log.Error("Botín: sembrar un golpe a un depósito de rosarios", e);
        }
    }

    /// <summary>Devuelve el azar y, si el golpe de aquí cambió el estado, lo avisa a los demás.</summary>
    private static void RosaryHitFinalizer(RosaryCache __instance, RosaryHit __state) {
        if (!__state.Scope.Active) {
            return;
        }

        __state.Scope.Dispose();
        try {
            if (__instance != null && LootSync.GetState(__instance) != __state.Before) {
                LootSync.OnLocalRosary(__instance, __state.Before);
            }
        } catch (Exception e) {
            Log.Error("Botín: avisar un depósito de rosarios", e);
        }
    }

    // =====================================================================================================
    // Acciones de PlayMaker que lanzan objetos
    // =====================================================================================================

    private static void InstallActions(Harmony harmony) {
        var found = new List<string>();
        var enters = 0;
        var updates = 0;
        foreach (var type in AccessTools.AllTypes()) {
            if (type == null || type.IsAbstract || type.Namespace != "HutongGames.PlayMaker.Actions" ||
                !typeof(FsmStateAction).IsAssignableFrom(type) || !ActionPrefixes.Any(p => type.Name.StartsWith(p, StringComparison.Ordinal))) {
                continue;
            }

            var enter = AccessTools.DeclaredMethod(type, "OnEnter");
            if (enter == null || enter.GetMethodBody() == null) {
                Log.Warn($"Botín: la acción {type.Name} no declara OnEnter; no se siembra (hereda el de otra)");
                continue;
            }

            harmony.Patch(enter, prefix: Own(nameof(ActionEnterPrefix)), finalizer: Own(nameof(ScopeFinalizer)));
            enters++;
            found.Add(type.Name);
            // Las que reparten el lanzamiento en varios frames lo siguen en OnUpdate: misma semilla más el número de frame
            var update = AccessTools.DeclaredMethod(type, "OnUpdate");
            if (update != null && update.GetMethodBody() != null) {
                harmony.Patch(update, prefix: Own(nameof(ActionUpdatePrefix)), finalizer: Own(nameof(ScopeFinalizer)));
                WithUpdate.Add(type);
                updates++;
            }
        }

        Log.Info($"Botín: {enters} acciones de lanzar sembradas ({updates} con OnUpdate): {string.Join(", ", found)}");
        if (enters == 0) {
            Log.Warn("Botín: no se encontró ninguna acción de lanzar de PlayMaker; las rocas y los cofres sortearán como siempre");
        }
    }

    private static void ActionEnterPrefix(FsmStateAction __instance, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (!LootSeeds.Enabled) {
                return;
            }

            var fsm = __instance.Fsm;
            var go = fsm?.GameObject;
            if (go == null || Coop.IsMirrorCopy(go.transform)) {
                return;
            }

            var state = __instance.State;
            var position = state?.Actions != null ? Array.IndexOf(state.Actions, __instance) : -1;
            var label = $"fsm|{LootSeeds.RoomPath(go.transform)}|{fsm.Name}|{state?.Name}|{position}|{__instance.GetType().Name}";
            int? index = null;
            if (fsm.Name == RockFsm) {
                // Los golpes que le quedan son los mismos en todos los PC, también en el que llegó tarde a la sala
                var hits = fsm.Variables.FindFsmInt(RockHitsVariable);
                if (hits != null) {
                    index = hits.Value;
                }
            }

            __state = LootSeeds.Begin(label, index);
            if (__state.Active && WithUpdate.Contains(__instance.GetType())) {
                Spreads.Remove(__instance);
                Spreads.Add(__instance, new Spread { Seed = __state.Seed });
            }
        } catch (Exception e) {
            Log.Error("Botín: sembrar una acción de lanzar", e);
        }
    }

    private static void ActionUpdatePrefix(FsmStateAction __instance, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (!LootSeeds.Enabled || !Spreads.TryGetValue(__instance, out var spread) || spread.Frame >= MaxSpreadFrames) {
                return;
            }

            spread.Frame++;
            __state = LootSeeds.Resume(spread.Seed, "frame" + spread.Frame);
        } catch (Exception e) {
            Log.Error("Botín: sembrar un frame de una acción repartida", e);
        }
    }

    // =====================================================================================================
    // Objetos recogibles
    // =====================================================================================================

    private static void InstallPickups(Harmony harmony) {
        var fling = AccessTools.Method(typeof(CollectableItemPickup), "FlingSelf");
        PatchScoped(harmony, fling, nameof(PickupPrefix), "CollectableItemPickup.FlingSelf");
    }

    private static void PickupPrefix(CollectableItemPickup __instance, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (LootSeeds.Enabled && __instance != null) {
                __state = LootSeeds.Begin("pickup|" + LootSeeds.RoomPath(__instance.transform));
            }
        } catch (Exception e) {
            Log.Error("Botín: sembrar un objeto recogible", e);
        }
    }

    // =====================================================================================================
    // Golpes a rocas y cofres
    // =====================================================================================================

    private static void InstallStates(Harmony harmony) {
        var enter = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enter == null) {
            Log.Warn("Botín: no se encontró Fsm.EnterState; los golpes a rocas y los cofres abiertos no se repetirán en los otros PC");
            return;
        }

        // Postfijo sin estado: Fsm.EnterState ya lo parchean otras partes del mod
        harmony.Patch(enter, postfix: Own(nameof(EnterStatePostfix)));
    }

    /// <summary>El estado entrado es el primer argumento (<c>__0</c>): sin reservar un array de argumentos en cada estado de cada FSM.</summary>
    private static void EnterStatePostfix(Fsm __instance, FsmState __0) {
        try {
            if (!LootSeeds.Enabled) {
                return;
            }

            var name = __instance.Name;
            if (name == RockFsm || name == "Chest Control") {
                LootSync.OnStateEntered(__instance, __0);
            } else if (SceneryBreaks.WatchesFsm(name)) {
                SceneryBreaks.OnStateEntered(__instance, __0);
            }
        } catch (Exception e) {
            Log.Error("Botín: avisar un golpe a una roca o un cofre abierto", e);
        }
    }
}
