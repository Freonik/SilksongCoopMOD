using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Diario del cazador y deseos de cazar: la muerte de un enemigo cuenta para todos los jugadores de la sala, cada uno en
/// su diario. El juego solo suma la muerte si el golpe que la marcó vino de la Hornet de ese PC
/// (<c>HealthManager.WillAwardJournalKill</c>, que pone <c>TakeDamage</c> con un golpe del héroe). En coop eso fallaba de
/// dos maneras: en la marioneta nunca recibe ese golpe, y en el dueño tampoco si lo mató el compañero (su golpe llega por
/// la red). Ni el diario ni los deseos de cazar, que cuentan con el mismo aviso, subían.
/// <para>
/// Al morir un enemigo de la sincronía con compañeros en la sala, se marca como muerte que cuenta justo antes de que el
/// juego la apunte (<c>EnemyDeathEffects.RecordKillForJournal</c>): cada PC la apunta una vez, con su aviso de entrada
/// nueva o completa como en una partida de un jugador.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    private static MethodInfo _awardJournalKill;
    private static int _journalShared;

    private static void InstallJournal(Harmony harmony) {
        var record = AccessTools.Method(typeof(EnemyDeathEffects), "RecordKillForJournal");
        _awardJournalKill = AccessTools.PropertySetter(typeof(HealthManager), "WillAwardJournalKill");
        if (record == null || _awardJournalKill == null) {
            Log.Warn("Diario del cazador: no se encontró RecordKillForJournal o WillAwardJournalKill; solo contará la muerte quien dé el golpe en su PC");
            return;
        }

        harmony.Patch(record, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RecordKillForJournalPrefix)));
    }

    private static void RecordKillForJournalPrefix(EnemyDeathEffects __instance) {
        var sync = _current;
        if (sync == null || __instance == null || sync._session == null || !sync.PartnersHere()) {
            return;
        }

        var health = __instance.GetComponent<HealthManager>();
        if (health == null || health.WillAwardJournalKill || !sync._byHealth.ContainsKey(health)) {
            return;
        }

        try {
            _awardJournalKill.Invoke(health, new object[] { true });
            _journalShared++;
            if (_journalShared <= 20) {
                Log.Info($"Diario del cazador: la muerte de {health.name} cuenta aquí también");
            }
        } catch (System.Exception e) {
            Log.Warn($"Diario del cazador: no se pudo contar la muerte de {health.name} ({e.Message})");
        }
    }
}
