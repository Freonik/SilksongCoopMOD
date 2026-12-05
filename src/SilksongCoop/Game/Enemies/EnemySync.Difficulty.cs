using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Game.Features;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Vida extra con compañeros (ajustes del anfitrión «Vida de los jefes» y «Vida de los enemigos»). No se sube la vida (las
/// fases de los jefes dependen de ella): se divide el daño que reciben, solo en el PC que los mueve. En una marioneta el
/// golpe se mide sin dividir y lo divide el dueño al aplicarlo, así no se divide dos veces.
/// <list type="bullet">
/// <item>Golpes (<c>TakeDamage</c>) y daño sin golpe con <c>HitInstance</c> (veneno, descargas): después de
/// <c>ApplyDamageScaling</c>, que es donde el juego calcula el daño de la aguja o la herramienta.</item>
/// <item>Nubes que dañan (<c>ApplyExtraDamage(int)</c>): ese número.</item>
/// </list>
/// Lo que sobra del redondeo se guarda para el golpe siguiente de ese enemigo: así la vida extra es la elegida en la suma
/// de los golpes (dividiendo sin más, un golpe de 5 con 1,5× quita 3, que es 1,67×).
/// La opción es la vida con un compañero; cada compañero más suma lo mismo otra vez (1,5× con dos jugadores es 2× con tres
/// y 2,5× con cuatro).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Corre <c>TakeDamage</c> (el daño final es el del golpe por su multiplicador).</summary>
    private static int _inTakeDamage;

    /// <summary>Corre <c>ApplyExtraDamage(HitInstance)</c> (resta el daño del golpe tal cual, sin multiplicador).</summary>
    private static int _inExtraHit;

    private static readonly Dictionary<HealthManager, float> DamageCarry = new();

    /// <summary>Enemigos cuyo aturdir escalado ya salió en el registro (una línea por enemigo).</summary>
    private static readonly HashSet<int> StunLogged = new();
    private static readonly List<HealthManager> CarryScratch = new();

    private static void InstallDifficulty(Harmony harmony) {
        var take = AccessTools.Method(typeof(HealthManager), "TakeDamage", new[] { typeof(HitInstance) });
        if (take != null) {
            harmony.Patch(take, prefix: new HarmonyMethod(typeof(EnemySync), nameof(TakeDamagePrefix)),
                finalizer: new HarmonyMethod(typeof(EnemySync), nameof(TakeDamageFinalizer)));
        } else {
            Log.Error("No se encontró HealthManager.TakeDamage: sin vida extra con compañeros en los golpes");
        }

        var extraHit = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(HitInstance) });
        if (extraHit != null) {
            harmony.Patch(extraHit, prefix: new HarmonyMethod(typeof(EnemySync), nameof(ExtraHitScalePrefix)),
                finalizer: new HarmonyMethod(typeof(EnemySync), nameof(ExtraHitScaleFinalizer)));
        }

        var scaling = AccessTools.Method(typeof(HealthManager), "ApplyDamageScaling");
        if (scaling != null) {
            harmony.Patch(scaling, postfix: new HarmonyMethod(typeof(EnemySync), nameof(ScalingPostfix)));
        } else {
            Log.Error("No se encontró HealthManager.ApplyDamageScaling: sin vida extra con compañeros");
        }

        var extraInt = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(int) });
        if (extraInt != null) {
            harmony.Patch(extraInt, prefix: new HarmonyMethod(typeof(EnemySync), nameof(ExtraIntScalePrefix)));
        }

        // Aturdir: el único punto por el que pasa todo golpe que suma a la FSM «Stun Control» de un enemigo
        var stun = AccessTools.Method(typeof(HealthManager), "ApplyStunDamage", new[] { typeof(float) });
        if (stun != null) {
            harmony.Patch(stun, prefix: new HarmonyMethod(typeof(EnemySync), nameof(StunDamagePrefix)));
        } else {
            Log.Error("No se encontró HealthManager.ApplyStunDamage: con compañeros se aturdirá como en el juego");
        }
    }

    /// <summary>
    /// Divide lo que un golpe suma a la barra de aturdir (ver <see cref="HostSettings.StunScale"/>). La FSM suma números con
    /// decimales y compara el total con su «Stun Hit Max», así que dividir el golpe es lo mismo que subir el umbral, sin
    /// tocar cada FSM. Solo en el PC que mueve al enemigo: en una marioneta el golpe llega al dueño y lo divide él.
    /// </summary>
    private static void StunDamagePrefix(HealthManager __instance, ref float stunDamage) {
        try {
            if (stunDamage <= 0f || float.IsInfinity(stunDamage) || stunDamage >= float.MaxValue) {
                return;
            }

            var divisor = StunDivisor(__instance);
            if (divisor > 1.001f) {
                stunDamage /= divisor;
                if (StunLogged.Add(__instance.GetInstanceID())) {
                    Log.Info($"Aturdir a {__instance.name}: cada golpe suma {stunDamage:0.###} (÷{divisor:0.##} por los compañeros)");
                }
            }
        } catch (Exception e) {
            Log.Error("Al escalar el aturdir con compañeros (se aturde como en el juego)", e);
        }
    }

    /// <summary>Cuánto más cuesta aturdir a este enemigo aquí: 1 sin partida, en una marioneta o sin compañeros que cuenten.</summary>
    private static float StunDivisor(HealthManager health) {
        switch (HostSettings.StunScale) {
            case 0:
                return HealthMultiplier(health);
            case 1: {
                var sync = _current;
                if (sync == null || sync._session == null || health == null ||
                    sync._byHealth.TryGetValue(health, out var enemy) && enemy.Puppet) {
                    return 1f;
                }

                return 1f + sync.CountingPartners();
            }
            default:
                return 1f;
        }
    }

    private static void TakeDamagePrefix() => _inTakeDamage++;

    private static Exception TakeDamageFinalizer(Exception __exception) {
        _inTakeDamage = Math.Max(0, _inTakeDamage - 1);
        return __exception;
    }

    private static void ExtraHitScalePrefix() => _inExtraHit++;

    private static Exception ExtraHitScaleFinalizer(Exception __exception) {
        _inExtraHit = Math.Max(0, _inExtraHit - 1);
        return __exception;
    }

    /// <summary>El daño ya calculado por el juego, dividido por la vida extra (en un golpe, con su multiplicador).</summary>
    private static void ScalingPostfix(HealthManager __instance, ref HitInstance __result) {
        if (_inTakeDamage == 0 && _inExtraHit == 0 || __result.DamageDealt <= 0) {
            return;
        }

        var multiplier = HealthMultiplier(__instance);
        if (multiplier <= 1.001f) {
            return;
        }

        if (_inExtraHit > 0 && _inTakeDamage == 0) {
            __result.DamageDealt = Scaled(__instance, __result.DamageDealt, multiplier);
            return;
        }

        // TakeDamage resta RoundToInt(daño × multiplicador): con este multiplicador sale justo lo dividido
        // (un multiplicador 0 es un golpe que no quita vida)
        if (__result.Multiplier <= 0f) {
            return;
        }

        var whole = Scaled(__instance, __result.DamageDealt * __result.Multiplier, multiplier);
        __result.Multiplier = (float) whole / __result.DamageDealt;
    }

    private static void ExtraIntScalePrefix(HealthManager __instance, ref int damageAmount) {
        if (damageAmount <= 0) {
            return;
        }

        var multiplier = HealthMultiplier(__instance);
        if (multiplier > 1.001f) {
            damageAmount = Scaled(__instance, damageAmount, multiplier);
        }
    }

    /// <summary>El daño dividido, con lo que sobró del redondeo en los golpes anteriores a este enemigo.</summary>
    private static int Scaled(HealthManager health, float damage, float multiplier) {
        if (DamageCarry.Count > 256) {
            CarryScratch.Clear();
            foreach (var key in DamageCarry.Keys) {
                if (key == null) {
                    CarryScratch.Add(key);
                }
            }

            foreach (var key in CarryScratch) {
                DamageCarry.Remove(key);
            }
        }

        DamageCarry.TryGetValue(health, out var carry);
        var exact = damage / multiplier + carry;
        var whole = Mathf.FloorToInt(exact + 0.001f);
        DamageCarry[health] = Mathf.Max(0f, exact - whole);
        return whole;
    }

    /// <summary>
    /// Cuánta más vida tiene este enemigo aquí: 1 sin partida, en una marioneta (lo divide su dueño) o sin compañeros que
    /// cuenten.
    /// </summary>
    private static float HealthMultiplier(HealthManager health) {
        var sync = _current;
        if (sync == null || sync._session == null || health == null) {
            return 1f;
        }

        var registered = sync._byHealth.TryGetValue(health, out var enemy);
        if (registered && enemy.Puppet) {
            return 1f;
        }

        // Sin ningún otro jugador en la partida, como jugando solo
        if (!sync.HasOtherPlayers()) {
            return 1f;
        }

        // Con «toda la partida» en No y «solo con compañero en la sala» en Sí, sin nadie en la sala (los caídos cuentan) no
        // hay vida extra; sin esa opción, un jugador en la partida cuenta como mínimo uno (la vida de la opción tal cual)
        var partners = sync.CountingPartners();
        if (!HostSettings.WholeParty && HostSettings.PartnerInRoom && partners == 0) {
            return 1f;
        }

        partners = Math.Max(1, partners);
        var chosen = registered && enemy.CalmStates != null ? HostSettings.BossHealth : HostSettings.EnemyHealth;
        return 1f + (chosen - 1f) * partners;
    }

    /// <summary>Si hay algún otro jugador en la partida, esté donde esté.</summary>
    private bool HasOtherPlayers() {
        foreach (var player in _session.Players) {
            if (!player.IsLocal) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Compañeros que cuentan para la vida extra: todos los de la partida, o los de esta sala (caídos también).</summary>
    private int CountingPartners() {
        var whole = HostSettings.WholeParty;
        var count = 0;
        foreach (var player in _session.Players) {
            if (!player.IsLocal && (whole || player.Scene == _scene)) {
                count++;
            }
        }

        return count;
    }
}
