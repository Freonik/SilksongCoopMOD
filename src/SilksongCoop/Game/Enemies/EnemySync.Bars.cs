using System.Collections.Generic;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que necesitan las barras de vida de la pantalla (<c>BossBar</c> y <c>EnemyBars</c>): qué enemigos de la sala son
/// jefes y cuáles no, con su vida real (en una marioneta es la del dueño, que llega sincronizada).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Un enemigo de la sala para dibujarle una barra.</summary>
    internal readonly struct BarTarget {
        public readonly HealthManager Health;
        public readonly Renderer Renderer;
        /// <summary>Vida con la que se registró el enemigo: la máxima aunque quien llega tarde lo vea ya herido.</summary>
        public readonly int InitialHp;

        public BarTarget(HealthManager health, Renderer renderer, int initialHp) {
            Health = health;
            Renderer = renderer;
            InitialHp = initialHp;
        }
    }

    /// <summary>
    /// Añade a <paramref name="into"/> los enemigos vivos de la sala: los jefes (los que tienen estados de calma, ver
    /// <see cref="ClassifyBoss"/>) o todos los demás. Sin partida no añade nada. Barato, pero no hace falta cada frame.
    /// </summary>
    internal static void CollectBarTargets(List<BarTarget> into, bool bosses) {
        var sync = _current;
        if (sync == null) {
            return;
        }

        foreach (var enemy in sync._enemies.Values) {
            if (enemy.Dead || enemy.Health == null || (enemy.CalmStates != null) != bosses) {
                continue;
            }

            into.Add(new BarTarget(enemy.Health, enemy.Renderer, enemy.InitialHp));
        }
    }
}
