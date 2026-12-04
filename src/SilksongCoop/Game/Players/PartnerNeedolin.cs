using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Needolin a dúo: los NPC, mecanismos y enemigos de la sala reaccionan también al Needolin de un compañero que toca cerca
/// de ellos, no solo al de la Hornet local.
/// <para>El juego tiene una sola región de quien toca (<c>HeroPerformanceRegion</c>, en Hornet) y todo lo que escucha le
/// pregunta por tres métodos estáticos: <c>GetAffectedState</c>, <c>GetAffectedStateWithRadius</c> e
/// <c>IsPlayingInRange</c>. Si la respuesta local es «nadie», se repite la pregunta con la región puesta un instante donde
/// está cada compañero que toca (mismo tamaño, también con el amuleto del músico) y vale la más fuerte. La región vuelve a
/// su sitio en la misma llamada.</para>
/// <para>No se toca <c>IsPerforming</c> ni sus eventos: mueven el sonido, la cámara y las memorias de la Hornet local, y el
/// compañero no debe cambiarlos. Lo que el Needolin cambia en el mundo lo hace el PC de quien toca y llega como cualquier
/// otro cambio del mundo.</para>
/// </summary>
internal static class PartnerNeedolin {
    private static readonly FieldInfo InstanceField = AccessTools.Field(typeof(HeroPerformanceRegion), "_instance");
    private static readonly FieldInfo PerformingField = AccessTools.Field(typeof(HeroPerformanceRegion), "isPerforming");

    /// <summary>Dónde está cada compañero de la sala que toca ahora (posición de su Hornet). Lo rellena <see cref="PlayerSync"/>.</summary>
    private static readonly List<Vector2> Sources = new();

    /// <summary>Repitiendo la pregunta con la región movida: las llamadas de dentro no se vuelven a ampliar.</summary>
    private static bool _inside;

    private static bool _failed;

    public static void Install(Harmony harmony) {
        if (InstanceField == null || PerformingField == null) {
            Log.Warn("Needolin a dúo: no se encontró la región de quien toca; solo cuenta el Needolin propio");
            return;
        }

        var type = typeof(HeroPerformanceRegion);
        Patch(harmony, AccessTools.Method(type, "GetAffectedState", new[] { typeof(Transform), typeof(bool) }), nameof(AffectedPostfix));
        Patch(harmony, AccessTools.Method(type, "GetAffectedStateWithRadius", new[] { typeof(Transform), typeof(float) }),
            nameof(AffectedRadiusPostfix));
        Patch(harmony, AccessTools.Method(type, "IsPlayingInRange", new[] { typeof(Vector2), typeof(float) }), nameof(InRangePostfix));
    }

    private static void Patch(Harmony harmony, MethodInfo method, string postfix) {
        if (method == null) {
            Log.Warn($"Needolin a dúo: no se encontró HeroPerformanceRegion.{postfix.Replace("Postfix", string.Empty)}");
            return;
        }

        harmony.Patch(method, postfix: new HarmonyMethod(typeof(PartnerNeedolin), postfix));
    }

    /// <summary>Cada frame, desde <see cref="PlayerSync.UpdateAvatars"/>: vacía la lista antes de añadir a los que tocan.</summary>
    public static void BeginFrame() => Sources.Clear();

    public static void AddSource(Vector2 heroPosition) => Sources.Add(heroPosition);

    public static int Count => Sources.Count;

    // =====================================================================================================
    // Parches
    // =====================================================================================================

    private static void AffectedPostfix(Transform transform, bool ignoreRange, ref HeroPerformanceRegion.AffectedState __result) {
        if (_inside || Sources.Count == 0 || __result == HeroPerformanceRegion.AffectedState.ActiveInner) {
            return;
        }

        foreach (var source in Sources) {
            __result = Strongest(__result, AtSource(source, () => HeroPerformanceRegion.GetAffectedState(transform, ignoreRange),
                HeroPerformanceRegion.AffectedState.None));
        }
    }

    private static void AffectedRadiusPostfix(Transform transform, float radius, ref HeroPerformanceRegion.AffectedState __result) {
        if (_inside || Sources.Count == 0 || __result == HeroPerformanceRegion.AffectedState.ActiveInner) {
            return;
        }

        foreach (var source in Sources) {
            __result = Strongest(__result, AtSource(source,
                () => HeroPerformanceRegion.GetAffectedStateWithRadius(transform, radius), HeroPerformanceRegion.AffectedState.None));
        }
    }

    private static void InRangePostfix(Vector2 position, float radius, ref bool __result) {
        if (_inside || Sources.Count == 0 || __result) {
            return;
        }

        foreach (var source in Sources) {
            if (AtSource(source, () => HeroPerformanceRegion.IsPlayingInRange(position, radius), false)) {
                __result = true;
                return;
            }
        }
    }

    /// <summary>Dentro (<c>ActiveInner</c>) pesa más que cerca (<c>ActiveOuter</c>), y cerca más que nada.</summary>
    private static HeroPerformanceRegion.AffectedState Strongest(HeroPerformanceRegion.AffectedState a,
        HeroPerformanceRegion.AffectedState b) => Rank(b) > Rank(a) ? b : a;

    private static int Rank(HeroPerformanceRegion.AffectedState state) => state switch {
        HeroPerformanceRegion.AffectedState.ActiveInner => 2,
        HeroPerformanceRegion.AffectedState.ActiveOuter => 1,
        _ => 0
    };

    /// <summary>
    /// La pregunta del juego con la región donde está el compañero (desplazada igual que respecto a la Hornet local) y
    /// marcada como «tocando», sin pasar por <c>IsPerforming</c> (que avisaría a todo lo que escucha). Todo vuelve a su
    /// sitio antes de salir.
    /// </summary>
    private static T AtSource<T>(Vector2 heroPosition, Func<T> ask, T fallback) {
        if (_failed) {
            return fallback;
        }

        var region = InstanceField.GetValue(null) as HeroPerformanceRegion;
        var hero = HeroController.instance;
        if (region == null || hero == null) {
            return fallback;
        }

        var regionTransform = region.transform;
        var saved = regionTransform.position;
        var wasPerforming = (bool) PerformingField.GetValue(region);
        var offset = saved - hero.transform.position;
        _inside = true;
        try {
            regionTransform.position = new Vector3(heroPosition.x + offset.x, heroPosition.y + offset.y, saved.z);
            PerformingField.SetValue(region, true);
            return ask();
        } catch (Exception e) {
            _failed = true;
            Log.Warn($"Needolin a dúo: no se pudo comprobar el Needolin del compañero ({e.GetType().Name}: {e.Message}); " +
                     "solo cuenta el propio");
            return fallback;
        } finally {
            PerformingField.SetValue(region, wasPerforming);
            regionTransform.position = saved;
            _inside = false;
        }
    }
}
