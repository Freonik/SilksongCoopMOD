using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SilksongCoop.Util;

/// <summary>Tipos del juego que el mod busca en cada sala y que <see cref="LiveObjects"/> lleva apuntados.</summary>
internal enum LiveKind {
    /// <summary>Piezas que se mueven por curvas (<c>VectorCurveAnimator</c>): norias, engranajes, plataformas.</summary>
    CurveAnimator,

    /// <summary>Relojes de eventos (<c>TimedTicker</c>): el de los péndulos con tiempo propio.</summary>
    Ticker,

    /// <summary>El corredor de las carreras (<c>SplineRunner</c>).</summary>
    Runner,

    Count
}

/// <summary>
/// Componentes vivos de unos pocos tipos que el mod busca en cada sala, apuntados por el propio juego al activarse y
/// quitados al apagarse. Buscarlos con <c>FindObjectsByType</c> recorre todos los componentes cargados (de 2 a 10 ms en
/// una sala normal): con varias búsquedas cada 2 s en el mismo cuadro, el juego perdía un cuadro cada 2 s. Las FSM de
/// PlayMaker no hacen falta aquí: PlayMaker ya lleva la lista de las activas (<see cref="ActiveFsms"/>). Si un tipo
/// cambia con una actualización del juego, ese tipo se vuelve a buscar en la sala como antes.
/// </summary>
internal static class LiveObjects {
    private static readonly HashSet<Component>[] Sets = { new(), new(), new() };
    private static readonly Type[] Types = new Type[(int) LiveKind.Count];
    private static readonly bool[] Watched = new bool[(int) LiveKind.Count];
    private static readonly List<Component> Found = new(64);
    private static readonly List<PlayMakerFSM> Fsms = new(512);
    private static readonly Predicate<Component> IsDestroyed = component => component == null;

    public static void Install(Harmony harmony) {
        Watch(harmony, LiveKind.CurveAnimator, typeof(VectorCurveAnimator), "OnEnable", "OnDisable",
            nameof(AddCurveAnimator), nameof(RemoveCurveAnimator));
        Watch(harmony, LiveKind.Ticker, AccessTools.TypeByName("TimedTicker"), "OnEnable", "OnDisable",
            nameof(AddTicker), nameof(RemoveTicker));
        // El corredor no tiene OnEnable ni OnDisable: se apunta al despertar; los destruidos se quitan al pedirlos y los
        // que están en un objeto apagado no cuentan
        Watch(harmony, LiveKind.Runner, typeof(SplineRunner), "Awake", null, nameof(AddRunner), null);
    }

    private static void Watch(Harmony harmony, LiveKind kind, Type type, string add, string remove, string addPrefix,
        string removePrefix) {
        Types[(int) kind] = type;
        var addMethod = type != null ? AccessTools.DeclaredMethod(type, add) : null;
        var removeMethod = type != null && remove != null ? AccessTools.DeclaredMethod(type, remove) : null;
        if (addMethod == null || (remove != null && removeMethod == null)) {
            Log.Warn($"Objetos vivos: {type?.Name ?? kind.ToString()} no es como se esperaba; se buscarán en la sala");
            return;
        }

        // Prefijos: el objeto queda apuntado aunque su propio OnEnable falle
        harmony.Patch(addMethod, prefix: new HarmonyMethod(typeof(LiveObjects), addPrefix));
        if (removeMethod != null) {
            harmony.Patch(removeMethod, prefix: new HarmonyMethod(typeof(LiveObjects), removePrefix));
        }

        Watched[(int) kind] = true;
    }

    private static void AddCurveAnimator(Component __instance) => Sets[(int) LiveKind.CurveAnimator].Add(__instance);

    private static void RemoveCurveAnimator(Component __instance) => Sets[(int) LiveKind.CurveAnimator].Remove(__instance);

    private static void AddTicker(Component __instance) => Sets[(int) LiveKind.Ticker].Add(__instance);

    private static void RemoveTicker(Component __instance) => Sets[(int) LiveKind.Ticker].Remove(__instance);

    private static void AddRunner(Component __instance) => Sets[(int) LiveKind.Runner].Add(__instance);

    /// <summary>
    /// Las FSM activas (componente encendido en un objeto activo), de la lista que mantiene PlayMaker. Devuelve una copia
    /// que se reutiliza: vale hasta la siguiente llamada y no se guarda.
    /// </summary>
    public static IReadOnlyList<PlayMakerFSM> ActiveFsms() {
        Fsms.Clear();
        Fsms.AddRange(PlayMakerFSM.FsmList);
        return Fsms;
    }

    /// <summary>
    /// Los componentes de ese tipo en objetos activos, como <c>FindObjectsByType</c> sin los inactivos. Devuelve una lista
    /// que se reutiliza: vale hasta la siguiente llamada y no se guarda.
    /// </summary>
    public static IReadOnlyList<Component> Live(LiveKind kind) {
        Found.Clear();
        var type = Types[(int) kind];
        if (type == null) {
            return Found;
        }

        if (!Watched[(int) kind]) {
            foreach (var found in UnityEngine.Object.FindObjectsByType(type, FindObjectsInactive.Exclude, FindObjectsSortMode.None)) {
                if (found is Component component) {
                    Found.Add(component);
                }
            }

            return Found;
        }

        var set = Sets[(int) kind];
        set.RemoveWhere(IsDestroyed);
        foreach (var component in set) {
            if (component.gameObject.activeInHierarchy) {
                Found.Add(component);
            }
        }

        return Found;
    }

    /// <summary>Cuántos hay apuntados de cada tipo (para el registro y las pruebas).</summary>
    public static string Describe() =>
        $"piezas en curva {Sets[0].Count}{(Watched[0] ? string.Empty : " (buscadas)")}, relojes {Sets[1].Count}" +
        $"{(Watched[1] ? string.Empty : " (buscados)")}, corredores {Sets[2].Count}{(Watched[2] ? string.Empty : " (buscados)")}, " +
        $"FSM activas {PlayMakerFSM.FsmList.Count}";
}
