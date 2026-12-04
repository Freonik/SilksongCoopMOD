using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>Lo que necesitan los mensajes rápidos (<see cref="Features.QuickChat"/>) para marcar un enemigo.</summary>
internal sealed partial class EnemySync {
    /// <summary>El enemigo vivo y visible más cercano a <paramref name="point"/>, hasta <paramref name="reach"/>; 0 si no hay.</summary>
    public uint NearestEnemyId(Vector2 point, float reach) {
        var best = 0u;
        var bestDistance = reach * reach;
        foreach (var enemy in _enemies.Values) {
            if (!enemy.Alive || !enemy.Root.activeInHierarchy) {
                continue;
            }

            var distance = ((Vector2) enemy.Transform.position - point).sqrMagnitude;
            if (distance < bestDistance) {
                bestDistance = distance;
                best = enemy.Id;
            }
        }

        return best;
    }

    /// <summary>Lo alto de un enemigo vivo (para poner la marca encima). False si ya no está.</summary>
    public bool TryGetEnemyTop(uint id, out Vector2 top) {
        top = Vector2.zero;
        if (!_enemies.TryGetValue(id, out var enemy) || !enemy.Alive || !enemy.Root.activeInHierarchy) {
            return false;
        }

        var bounds = enemy.Renderer != null && enemy.Renderer.enabled ? enemy.Renderer.bounds : new Bounds(enemy.Transform.position, Vector3.one);
        top = new Vector2(bounds.center.x, bounds.max.y);
        return true;
    }
}
