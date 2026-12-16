using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Junto a un caído, el bind es siempre el normal (como el foco de HK), sea cual sea el blasón: sin el látigo de la Bruja,
/// la rabia del Guerrero, la caída del Chamán, el modo del Segador ni el ataque del blasón Maldito. Con la Bruja el bind es
/// un latigazo de 0,2 s que solo cura al golpear enemigos, y con el Maldito se pierde la seda y no cura nunca: en los dos
/// casos no llegaba la curación que levanta al caído.
/// <list type="bullet">
/// <item>Al entrar en «Can Bind?» (cada pulsación) se mira si hay un caído al alcance. Si lo hay, la prueba del blasón
/// Maldito (<c>PlayerDataVariableTest</c> de <c>IsAnyCursed</c>, en «Can Bind?» y «Do Bind») sale como «no maldito».</item>
/// <item>Ese bind cuesta lo que diga «Seda para revivir» (3, 6, 9 o nada) en vez de 9; con el Maldito la seda no pasa de 3 y cuesta
/// como mucho lo que cabe en el carrete. El coste de la FSM se devuelve a lo de antes en el siguiente «Can Bind?» o al
/// terminar.</item>
/// <item>Con «Tiempo para revivir» fijo, al entrar en «Bind Start» (después de que «Set Normal», «Multi Bind» y «Quick Bind?»
/// hayan decidido el tiempo, y antes de que «Bind Ground» y «Bind Air» lo lean) la variable «Bind Time» pasa a ese tiempo. Se
/// recalcula en cada bind, así que el siguiente bind normal vuelve a su tiempo sin devolver nada.</item>
/// <item>El blasón se decide una sola vez, en «Can Bind?», y se guarda en tres sí/no que todo lo de después solo lee; al
/// entrar en «Do Bind» se ponen a no y el bind sigue por «Set Normal».</item>
/// <item><c>HeroController.BindCompleted</c> mira el blasón por su cuenta (rabia del Guerrero y modo del Segador): ese bind
/// no lo llama.</item>
/// </list>
/// </summary>
internal sealed partial class Revive {
    private const string BindFsm = "Bind";
    private const string CanBindState = "Can Bind?";
    private const string DoBindState = "Do Bind";
    private const string EndBindState = "End Bind";
    private const string BindStartState = "Bind Start";
    private const string BindTimeVariable = "Bind Time";
    private const string CursedVariable = "IsAnyCursed";

    /// <summary>Margen extra al curar si el bind empezó junto al caído (en el aire Hornet sube unos metros).</summary>
    private const float ReviveBindSlack = 2f;

    private static readonly string[] CrestBools = { "Is Witch Equipped", "Is Warrior Equipped", "Is Shaman Equipped" };
    private static readonly string[] SilkCostInts = { "Silk Cost", "Silk Cost Witch" };

    /// <summary>Esta pulsación de bind es junto a un caído (se decide en «Can Bind?»).</summary>
    private static bool _reviveCandidate;

    /// <summary>El bind en curso es para levantar a un caído (se le quitó el blasón).</summary>
    private static bool _reviveBind;

    /// <summary>
    /// Este bind de levantar se quedó sin caído al curar y ya devolvió su seda (ver <c>OnHeal</c>): si el bind cura más de
    /// una vez, la seda no vuelve otra vez.
    /// </summary>
    private static bool _reviveBindRefunded;

    /// <summary>Costes de seda de la FSM antes de cambiarlos para el bind que levanta (null si no se tocaron).</summary>
    private static int[] _savedSilkCosts;

    private static void InstallBind(Harmony harmony) {
        var enter = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enter == null) {
            Log.Warn("No se encontró Fsm.EnterState: junto a un caído, el bind seguirá con el blasón puesto");
        } else {
            harmony.Patch(enter, prefix: new HarmonyMethod(typeof(Revive), nameof(EnterStatePrefix)));
        }

        var cursedTest = AccessTools.Method(typeof(PlayerDataVariableTest), "OnEnter");
        if (cursedTest == null) {
            Log.Warn("No se encontró PlayerDataVariableTest.OnEnter: con el blasón Maldito no se podrá levantar con bind");
        } else {
            harmony.Patch(cursedTest, prefix: new HarmonyMethod(typeof(Revive), nameof(VariableTestPrefix)));
        }

        var completed = AccessTools.Method(typeof(HeroController), "BindCompleted");
        if (completed == null) {
            Log.Warn("No se encontró HeroController.BindCompleted: levantar con el Guerrero o el Segador activará su modo");
        } else {
            harmony.Patch(completed, prefix: new HarmonyMethod(typeof(Revive), nameof(BindCompletedPrefix)));
        }
    }

    /// <summary>Estados de la FSM «Bind» de Hornet local: decidir, quitar el blasón y devolver los costes.</summary>
    private static void EnterStatePrefix(Fsm __instance, FsmState __0) {
        try {
            if (_instance == null || __0 == null || __instance.Name != BindFsm) {
                return;
            }

            var state = __0.Name;
            // «Cancel All» no: el juego pasa por él justo antes de «Do Bind» en cada bind
            if (state != CanBindState && state != DoBindState && state != EndBindState && state != BindStartState) {
                return;
            }

            var hero = HeroController.instance;
            if (hero == null || __instance.GameObject != hero.gameObject) {
                return;
            }

            switch (state) {
                case CanBindState:
                    RestoreSilkCosts(__instance);
                    _reviveBind = false;
                    _reviveBindRefunded = false;
                    _reviveCandidate = _instance._session != null && !LocalDowned && HostSettings.ReviveEnabled &&
                                       _instance.FindNearestDowned(hero, HelpReach, out _, true) != 0;
                    if (_reviveCandidate) {
                        SetSilkCosts(__instance);
                    }

                    break;
                case BindStartState:
                    // Los jefes que castigan la curación y mueve otro PC se enteran también de esta
                    Enemies.PartnerBindAwareness.OnLocalBindStart();
                    if (_reviveCandidate && HostSettings.ReviveTime > 0f) {
                        var bindTime = __instance.Variables.FindFsmFloat(BindTimeVariable);
                        if (bindTime != null) {
                            bindTime.Value = HostSettings.ReviveTime;
                        }
                    }

                    break;
                case DoBindState:
                    if (_reviveCandidate) {
                        ClearCrest(__instance);
                    }

                    break;
                default:
                    // Terminó: el coste vuelve a lo de siempre (si se cortó, lo devuelve el siguiente «Can Bind?»)
                    _reviveCandidate = false;
                    RestoreSilkCosts(__instance);
                    break;
            }
        } catch (Exception e) {
            Log.Error("Al preparar el bind junto a un caído (sigue con el blasón)", e);
        }
    }

    private static void ClearCrest(Fsm fsm) {
        var cleared = new List<string>();
        foreach (var name in CrestBools) {
            var flag = fsm.Variables.FindFsmBool(name);
            if (flag is { Value: true }) {
                flag.Value = false;
                cleared.Add(name);
            }
        }

        _reviveBind = true;
        var cursed = PlayerData.instance is { IsAnyCursed: true };
        Log.Info(cleared.Count > 0 || cursed
            ? $"Bind junto a un caído: bind normal, sin el blasón ({string.Join(", ", cursed ? new List<string>(cleared) { "Maldito" } : cleared)})"
            : "Bind junto a un caído: bind normal");
    }

    /// <summary>
    /// Seda que cuesta el bind que levanta a un caído: la del ajuste del anfitrión y, con el blasón Maldito, como mucho lo
    /// que cabe en su carrete (3).
    /// </summary>
    private static int ReviveSilkCost() {
        var cost = HostSettings.ReviveSilk;
        var pd = PlayerData.instance;
        if (pd is { IsAnyCursed: true }) {
            cost = Math.Min(cost, Math.Max(1, pd.CurrentSilkMaxBasic));
        }

        return cost;
    }

    /// <summary>El bind que levanta a un caído cuesta <see cref="ReviveSilkCost"/> en vez de lo de la FSM (9).</summary>
    private static void SetSilkCosts(Fsm fsm) {
        var target = ReviveSilkCost();
        var saved = new int[SilkCostInts.Length];
        for (var i = 0; i < SilkCostInts.Length; i++) {
            var cost = fsm.Variables.FindFsmInt(SilkCostInts[i]);
            saved[i] = cost?.Value ?? -1;
            if (cost != null && cost.Value != target) {
                cost.Value = target;
            }
        }

        _savedSilkCosts = saved;
    }

    private static void RestoreSilkCosts(Fsm fsm) {
        if (_savedSilkCosts == null) {
            return;
        }

        for (var i = 0; i < SilkCostInts.Length; i++) {
            var cost = fsm.Variables.FindFsmInt(SilkCostInts[i]);
            if (cost != null && _savedSilkCosts[i] >= 0) {
                cost.Value = _savedSilkCosts[i];
            }
        }

        _savedSilkCosts = null;
    }

    /// <summary>
    /// La prueba del blasón Maldito de la FSM «Bind» sale como «no maldito» si el bind es junto a un caído: la acción
    /// termina sin mandar su evento (el de «no» está vacío en los dos estados) y el estado sigue por el camino normal.
    /// </summary>
    private static bool VariableTestPrefix(PlayerDataVariableTest __instance) {
        try {
            if (!_reviveCandidate || __instance.VariableName?.Value != CursedVariable) {
                return true;
            }

            var fsm = __instance.Fsm;
            var hero = HeroController.instance;
            if (fsm == null || fsm.Name != BindFsm || hero == null || fsm.GameObject != hero.gameObject) {
                return true;
            }

            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Error("Al saltar el blasón Maldito en el bind junto a un caído", e);
            return true;
        }
    }

    /// <summary>El bind que levanta a un caído no activa la rabia del Guerrero ni el modo del Segador.</summary>
    private static bool BindCompletedPrefix() {
        if (!_reviveBind) {
            return true;
        }

        _reviveBind = false;
        return false;
    }
}
