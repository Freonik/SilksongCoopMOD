using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Los detectores de un enemigo (<c>AlertRange</c>) al pasar a este PC. Solo se enteran de Hornet cuando entra en su zona
/// (<c>OnTriggerEnter2D</c>; no miran quién sigue dentro). Si el enemigo pasa a este PC con la Hornet de aquí ya dentro, no
/// la ve nunca: caminaba a su lado sin atacarla y se iba (el usuario, en Dock_08, alejando a la otra Hornet). Un frame
/// después de tomarlo (con los colliders ya en su sitio) se llama a su <c>Refresh</c>, que vuelve a mirar quién está dentro
/// y avisa de la entrada como el juego.
/// </summary>
internal sealed partial class EnemySync {
    private static Type _alertRangeType;
    private static MethodInfo _alertRefresh;
    private static bool _alertLookedUp;

    private readonly List<KeyValuePair<Enemy, int>> _alertRefreshQueue = new();
    private int _alertsRefreshed;

    private void QueueAlertRefresh(Enemy enemy) {
        if (enemy?.Root != null && _alertRefreshQueue.Count < 64) {
            _alertRefreshQueue.Add(new KeyValuePair<Enemy, int>(enemy, Time.frameCount + 1));
        }
    }

    private static Type _proxyType;

    /// <summary>
    /// Las zonas con las que las FSM del enemigo notan a Hornet (<c>Trigger2dEvent</c>, por un <c>PlayMakerUnity2DProxy</c>
    /// en su collider) también avisan solo al entrar. Si la Hornet de aquí ya está dentro al tomarlo, el collider se apaga y
    /// se enciende: la física vuelve a avisar de la entrada en el paso siguiente, como si acabara de llegar.
    /// </summary>
    private void RetouchFsmZones(Enemy enemy) {
        var hero = HeroController.instance;
        var heroCollider = hero != null ? hero.GetComponent<Collider2D>() : null;
        if (heroCollider == null || !heroCollider.enabled) {
            return;
        }

        _proxyType ??= AccessTools.TypeByName("PlayMakerUnity2DProxy");
        if (_proxyType == null) {
            return;
        }

        foreach (var zone in enemy.Root.GetComponentsInChildren<Collider2D>(false)) {
            if (zone == null || !zone.enabled || !zone.isTrigger || zone.GetComponent(_proxyType) == null ||
                (_alertRangeType != null && zone.GetComponent(_alertRangeType) != null) || !zone.IsTouching(heroCollider)) {
                continue;
            }

            zone.enabled = false;
            zone.enabled = true;
            _alertsRefreshed++;
        }
    }

    private void RefreshAlerts() {
        if (_alertRefreshQueue.Count == 0) {
            return;
        }

        if (!_alertLookedUp) {
            _alertLookedUp = true;
            _alertRangeType = AccessTools.TypeByName("AlertRange");
            _alertRefresh = _alertRangeType != null ? AccessTools.Method(_alertRangeType, "Refresh", Type.EmptyTypes) : null;
            if (_alertRefresh == null) {
                Log.Warn("Detectores de enemigos: no se encontró AlertRange.Refresh; al pasar a este PC pueden no ver a Hornet");
            }
        }

        // Una sola sincronización de la física por cuadro, no una por enemigo
        var synced = false;
        for (var i = _alertRefreshQueue.Count - 1; i >= 0; i--) {
            var (enemy, frame) = (_alertRefreshQueue[i].Key, _alertRefreshQueue[i].Value);
            if (Time.frameCount < frame) {
                continue;
            }

            _alertRefreshQueue.RemoveAt(i);
            if (_alertRefresh == null || enemy.Root == null || enemy.Puppet) {
                continue;
            }

            try {
                if (!synced) {
                    synced = true;
                    Physics2D.SyncTransforms();
                }

                foreach (var range in enemy.Root.GetComponentsInChildren(_alertRangeType, false)) {
                    if (range is Behaviour behaviour && behaviour.isActiveAndEnabled) {
                        _alertRefresh.Invoke(range, null);
                        _alertsRefreshed++;
                    }
                }

                RetouchFsmZones(enemy);
            } catch (Exception e) {
                Log.Warn($"Detectores de {enemy.Root.name}: no se pudieron refrescar ({e.GetType().Name}: {e.Message})");
            }
        }
    }
}
