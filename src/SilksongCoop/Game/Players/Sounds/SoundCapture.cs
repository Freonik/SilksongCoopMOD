using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players.Sounds;

/// <summary>
/// Lo que suena de Hornet local, por los dos caminos del juego (ver plan de la fase 4, «Sonidos: diseño»):
/// <list type="bullet">
/// <item>los sonidos sueltos (<c>AudioSource.PlayOneShot</c>, por donde pasan también las tablas y los
/// <c>AudioEvent</c> del juego): un gancho los apunta si la fuente es de Hornet o suena con su código en marcha;</item>
/// <item>las fuentes que suenan con <c>Play()</c> (bucles, pasos): se leen cada tick en sus fuentes y en las de lo suyo.</item>
/// </list>
/// </summary>
internal static class SoundCapture {
    /// <summary>Sonidos sueltos de un tick como mucho (más, y se ignoran: nunca pasa jugando).</summary>
    private const int MaxPendingShots = 32;

    /// <summary>Un sonido suelto de Hornet.</summary>
    public struct Shot {
        public AudioSource Source;
        public AudioClip Clip;
        public float VolumeScale;

        /// <summary>Cómo se supo que era suyo: fuente de Hornet, fuente creada por ella o su código en marcha.</summary>
        public byte Way;
    }

    public const byte WayHero = 0;
    public const byte WayOwned = 1;
    public const byte WayContext = 2;

    /// <summary>Sonidos sueltos desde el último tick (los recoge quien envía).</summary>
    public static readonly List<Shot> Pending = new();

    private static bool _installed;

    /// <summary>Mientras suenan los sonidos de un compañero en este PC: no son de Hornet local.</summary>
    public static bool Suppressed;

    /// <summary>
    /// Mientras se repite aquí lo que hizo la marioneta de un compañero (el pasto que empuja): los sonidos sueltos no
    /// suenan, porque ya llegan por la red con los suyos.
    /// </summary>
    public static bool MuteLocal;

    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        var oneShot = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot),
            new[] { typeof(AudioClip), typeof(float) });
        if (oneShot == null) {
            Log.Error("No se encontró AudioSource.PlayOneShot: los sonidos sueltos de Hornet no se oirán en los otros PC");
            return;
        }

        harmony.Patch(oneShot, prefix: new HarmonyMethod(typeof(SoundCapture), nameof(OneShotPrefix)),
            postfix: new HarmonyMethod(typeof(SoundCapture), nameof(OneShotPostfix)));
    }

    private static bool OneShotPrefix() => !MuteLocal;

    private static void OneShotPostfix(AudioSource __instance, AudioClip clip, float volumeScale) {
        try {
            if (Suppressed || MuteLocal || clip == null || __instance == null || HeroOwnership.Hero == null ||
                Pending.Count >= MaxPendingShots) {
                return;
            }

            byte way;
            var t = __instance.transform;
            if (HeroOwnership.IsUnderHero(t)) {
                way = WayHero;
            } else if (HeroOwnership.IsOwned(t)) {
                way = WayOwned;
            } else if (HeroOwnership.Active) {
                // El escenario compartido (la hierba que corta esta Hornet…) ya suena en los demás al repetirse allí
                if (World.SceneryBreaks.IsSharedScenery(__instance.gameObject)) {
                    return;
                }

                way = WayContext;
            } else {
                return;
            }

            Pending.Add(new Shot { Source = __instance, Clip = clip, VolumeScale = volumeScale, Way = way });
        } catch (Exception e) {
            // Un fallo aquí no puede cortar el sonido del juego
            Log.Warn($"Sonido de Hornet: {e.Message}");
        }
    }

    /// <summary>Sin Hornet o al cambiar de sala: lo pendiente ya no vale.</summary>
    public static void Clear() => Pending.Clear();
}
