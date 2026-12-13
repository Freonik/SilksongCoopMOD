using System.Collections.Generic;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Si la Hornet local está sentada de verdad en un banco. <c>PlayerData.atBench</c> solo no basta: el juego lo deja
/// puesto al cargar la partida, al viajar y en la secuencia de la maldición, y «atBench y sin mando» tampoco, porque una
/// charla, un agarre o nadar también quitan el mando (al nadar, el reparto del banco la clavaba en el agua). Sentada es
/// además que un banco de la sala la tenga sentada: todas las FSM «Bench Control» marcan su <c>RestBenchHelper</c> al
/// sentarse, al cargar sentada y al descansar, y lo desmarcan al levantarse.
/// </summary>
internal static class BenchSeat {
    private static readonly HarmonyLib.AccessTools.FieldRef<RestBenchHelper, bool> HeroOnBench =
        HarmonyLib.AccessTools.FieldRefAccess<RestBenchHelper, bool>("heroOnBench");

    private static readonly List<RestBenchHelper> Benches = new();

    static BenchSeat() {
        RoomIndex.Track<RestBenchHelper>();
    }

    /// <summary>Cada cuánto se vuelven a buscar los bancos de la sala (el componente se añade al usarlos).</summary>
    private const float RefreshSeconds = 1f;

    private static float _nextRefresh;

    /// <summary>Sentada de verdad: atBench, sin mando y con un banco de la sala que la tiene sentada.</summary>
    public static bool LocalSitting() {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        return pd != null && pd.atBench && hero != null && hero.controlReqlinquished && SomeBenchHoldsHero();
    }

    private static bool SomeBenchHoldsHero() {
        if (Time.unscaledTime >= _nextRefresh || Benches.Exists(b => b == null)) {
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            Benches.Clear();
            RoomIndex.Active(Benches);
        }

        foreach (var bench in Benches) {
            if (bench != null && HeroOnBench(bench)) {
                return true;
            }
        }

        return false;
    }
}
