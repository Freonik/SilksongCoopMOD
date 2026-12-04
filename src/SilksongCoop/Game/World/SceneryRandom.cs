using System;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Azar del escenario igual en todos los PC: la hierba eléctrica (<see cref="ZapGrassCluster"/>) elige su tamaño y su
/// animación al azar, los escombros que se empujan (<see cref="PushableRubble"/>) su giro al aparecer y la fuerza del empuje,
/// los nenúfares (<see cref="LilyPad"/>) la velocidad con la que se deslizan y las plataformas polvorientas
/// (<see cref="DustyPlatform"/>) si sueltan rocas. Cada PC sorteaba lo suyo y en cada pantalla se veía distinto.
/// <para>
/// Lo que se sortea al cargar la sala (tamaño, animación, giro inicial) se siembra solo con la ruta del objeto: sale igual
/// aunque cada PC venga de otra sala. Lo que pasa al tocarlo se siembra con <see cref="LootSeeds.Begin"/> (sala, ruta y
/// número de toque): el primer empujón de un escombro sale igual en el PC de quien lo toca y en el de quien ve a su
/// marioneta tocarlo (<see cref="Players.PartnerGrass"/>).
/// </para>
/// Sin sesión, <see cref="LootSeeds"/> no siembra y el juego sortea como siempre.
/// </summary>
internal static class SceneryRandom {
    private static int _seeded;

    /// <summary>Sorteos del escenario sembrados desde que arrancó el juego.</summary>
    public static int Seeded => _seeded;

    public static void Install(Harmony harmony) {
        var patched = 0;
        patched += Patch(harmony, typeof(ZapGrassCluster), "Start", nameof(LoadPrefix));
        patched += Patch(harmony, typeof(ZapGrassCluster), "StopZapping", nameof(TouchPrefix));
        patched += Patch(harmony, typeof(PushableRubble), "OnEnable", nameof(LoadPrefix));
        patched += Patch(harmony, typeof(PushableRubble), "Push", nameof(TouchPrefix));
        patched += Patch(harmony, typeof(LilyPad), "OnTriggerEnter2D", nameof(TouchPrefix));
        patched += Patch(harmony, typeof(DustyPlatform), "OnCollisionEnter2D", nameof(TouchPrefix));
        Log.Info($"Azar del escenario igual en todos los PC: {patched} de 6 puntos");
    }

    private static int Patch(Harmony harmony, Type type, string name, string prefix) {
        var method = AccessTools.Method(type, name);
        if (method == null) {
            Log.Warn($"Azar del escenario: no está {type.Name}.{name} (en ese objeto cada PC sorteará el suyo)");
            return 0;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(SceneryRandom), prefix)),
            finalizer: new HarmonyMethod(AccessTools.Method(typeof(SceneryRandom), nameof(ScopeFinalizer))));
        return 1;
    }

    /// <summary>Al cargar: semilla fija por tipo y ruta (la sala del objeto, no la de juego, que aún puede ser la anterior).</summary>
    private static void LoadPrefix(Component __instance, MethodBase __originalMethod, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (__instance == null || Coop.IsMirrorCopy(__instance.transform)) {
                return;
            }

            var label = $"prop|{__instance.gameObject.scene.name}|{__instance.GetType().Name}|{__originalMethod.Name}|" +
                        LootSeeds.RoomPath(__instance.transform);
            __state = LootSeeds.Exact(LootSeeds.Fnv(label));
            if (__state.Active) {
                _seeded++;
            }
        } catch (Exception e) {
            Log.Warn($"Azar del escenario: no se pudo sembrar ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Al tocarlo: sala, ruta y número de toque de ese objeto.</summary>
    private static void TouchPrefix(Component __instance, MethodBase __originalMethod, out LootSeeds.Scope __state) {
        __state = default;
        try {
            if (__instance == null || Coop.IsMirrorCopy(__instance.transform)) {
                return;
            }

            __state = LootSeeds.Begin($"prop|{__instance.GetType().Name}|{__originalMethod.Name}|" +
                                      LootSeeds.RoomPath(__instance.transform));
            if (__state.Active) {
                _seeded++;
            }
        } catch (Exception e) {
            Log.Warn($"Azar del escenario: no se pudo sembrar ({e.GetType().Name}: {e.Message})");
        }
    }

    private static Exception ScopeFinalizer(Exception __exception, LootSeeds.Scope __state) {
        __state.Dispose();
        return __exception;
    }
}
