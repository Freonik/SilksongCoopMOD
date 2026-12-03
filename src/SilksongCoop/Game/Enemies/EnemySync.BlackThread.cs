using System;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Hilo negro (acto 3). Cada PC sortea al empezar la sala si un enemigo tiene hilo (<c>BlackThreadState.SetupThreaded</c>,
/// guardado en las bools de su sala) y lo transforma cuando Hornet se acerca o al primer golpe: se ve negro, tiene el doble
/// de vida y hace sus ataques de hilo. Sorteado en cada PC, un mismo enemigo podía ser negro en uno y normal en otro.
/// <para>
/// Ahora lo decide el PC que lo mueve: su estado lleva si se ve con hilo (<see cref="EnemyFrame.ThreadedBit"/>). La
/// marioneta no se transforma ni ataca por su cuenta: se transforma cuando lo hace el dueño, con el mismo fundido
/// (<c>BecomeThreadedNoSing</c>), y si ya se había transformado sola, lo deshace. La vida la manda el dueño y sus ataques
/// (un hijo del enemigo que se enciende) llegan como el resto de sus partes.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Veces que se intenta deshacer el hilo de una marioneta que el dueño no tiene (el juego puede volver a ponerlo).</summary>
    private const int MaxThreadResets = 3;

    /// <summary>Se está transformando una marioneta porque lo hizo su dueño.</summary>
    private static bool _applyingThread;

    private static System.Reflection.MethodInfo _startAttackTest;

    private int _threadsApplied;

    private static void InstallBlackThread(Harmony harmony) {
        var prefix = new HarmonyMethod(typeof(EnemySync), nameof(ThreadPrefix));
        var found = 0;
        foreach (var name in new[] { "BecomeThreaded", "BecomeThreadedNoSing", "StartAttackTest", "DoAttack" }) {
            var method = AccessTools.Method(typeof(BlackThreadState), name);
            if (method == null) {
                Log.Warn($"No se encontró BlackThreadState.{name}: el hilo negro de un enemigo de otro PC puede verse distinto");
                continue;
            }

            harmony.Patch(method, prefix: prefix);
            found++;
        }

        _startAttackTest = AccessTools.Method(typeof(BlackThreadState), "StartAttackTest");
        if (found == 0) {
            Log.Error("Sin BlackThreadState: el hilo negro de los enemigos no se sincroniza");
        }
    }

    /// <summary>En una marioneta, el hilo y sus ataques solo llegan del dueño.</summary>
    private static bool ThreadPrefix(BlackThreadState __instance) {
        var sync = _current;
        if (_applyingThread || sync == null || __instance == null) {
            return true;
        }

        var health = __instance.GetComponent<HealthManager>();
        return health == null || !sync._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet;
    }

    /// <summary>Marioneta: con hilo visible si lo tiene el dueño.</summary>
    private void SyncThread(Enemy enemy, bool threaded) {
        var thread = enemy.Thread;
        if (thread == null) {
            return;
        }

        if (!threaded && !thread.IsVisiblyThreaded) {
            ClearThreadVisual(enemy);
        }

        // Una vez por cambio del dueño: el fundido tarda y aún no se ve con hilo
        var asked = enemy.ThreadAsked;
        enemy.ThreadAsked = threaded;
        if (thread.IsVisiblyThreaded == threaded || threaded && asked) {
            return;
        }

        _applyingThread = true;
        try {
            if (threaded) {
                thread.BecomeThreadedNoSing();
                _threadsApplied++;
                Log.Info($"{enemy.Root.name} se cubre de hilo negro, como en el PC de {enemy.Controller}");
            } else if (enemy.ThreadResets < MaxThreadResets) {
                // Se transformó aquí antes de seguir al dueño: se deshace (y no se vuelve a transformar solo)
                enemy.ThreadResets++;
                thread.ResetThreaded();
                Log.Info($"{enemy.Root.name}: sin hilo negro, como en el PC de {enemy.Controller}");
            }
        } catch (Exception e) {
            Log.Warn($"Hilo negro de {enemy.Path}: {e.Message}");
        } finally {
            _applyingThread = false;
        }
    }

    private static readonly int BlackThreadAmount = Shader.PropertyToID("_BlackThreadAmount");

    /// <summary>
    /// El material de los enemigos trae el hilo negro puesto (<c>_BlackThreadAmount</c> = 1) y es su BlackThreadState el
    /// que lo pone a 0 al empezar. En una marioneta que se encendió tarde (los autómatas de la oleada de Cog_05) ese
    /// componente ya estaba apagado por el mod y nunca lo hizo: se veía negra, como con hilo, aunque no lo tuviera.
    /// </summary>
    private static void ClearThreadVisual(Enemy enemy) {
        var renderer = enemy.Renderer;
        if (enemy.ThreadVisualSet || renderer == null || renderer.sharedMaterial == null ||
            !renderer.sharedMaterial.HasProperty(BlackThreadAmount)) {
            return;
        }

        enemy.ThreadVisualSet = true;
        var block = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(block);
        if (block.HasFloat(BlackThreadAmount)) {
            return;
        }

        block.SetFloat(BlackThreadAmount, 0f);
        renderer.SetPropertyBlock(block);
        Log.Info($"{enemy.Root.name}: sin hilo negro en el material, como en el PC de {enemy.Controller} (aquí su BlackThreadState no llegó a empezar)");
    }

    /// <summary>Al pasar a moverlo aquí: si ya se ve con hilo, sus ataques de hilo empiezan aquí (en la marioneta no corrían).</summary>
    private static void ResumeThreadAttacks(Enemy enemy) {
        var thread = enemy.Thread;
        if (thread == null || !thread.IsVisiblyThreaded || _startAttackTest == null) {
            return;
        }

        try {
            _startAttackTest.Invoke(thread, null);
        } catch (Exception e) {
            Log.Warn($"Ataques de hilo de {enemy.Path}: {e.Message}");
        }
    }
}
