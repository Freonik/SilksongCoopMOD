using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Arenas (<see cref="BattleScene"/>). El juego las arranca en cada PC solo cuando su Hornet toca el disparador, y hasta
/// entonces sus enemigos duermen con las FSM apagadas. En coop:
/// <list type="bullet">
/// <item>cuando una arena arranca en un PC, arranca en todos los de la sala (se cierran las puertas para todos y cada
/// uno vive las oleadas; las muertes ya llegan compartidas y cada PC las cuenta en su arena);</item>
/// <item>al empezar una oleada el juego enciende todas las FSM de sus enemigos (<c>BattleSceneEnemy.SetActive</c>): en
/// una marioneta se vuelven a apagar, porque su IA corre en el PC que la mueve.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Una arena empezó en un PC.</summary>
    public const MessageType BattleEvent = (MessageType) 71;

    internal static readonly AccessTools.FieldRef<BattleScene, bool> BattleStarted =
        AccessTools.FieldRefAccess<BattleScene, bool>("started");

    internal static readonly AccessTools.FieldRef<BattleScene, bool> BattleCompleted =
        AccessTools.FieldRefAccess<BattleScene, bool>("completed");

    private readonly Dictionary<uint, BattleScene> _battles = new();
    private readonly Dictionary<BattleScene, uint> _battleIds = new();

    /// <summary>Se está arrancando la arena que empezó en otro PC: no se vuelve a avisar.</summary>
    private static bool _startingRemoteBattle;

    /// <summary>La arena que arranca ahora viene de otro PC (no se retiene ni se vuelve a avisar).</summary>
    internal static bool StartingRemoteBattle => _startingRemoteBattle;

    /// <summary>Si ese enemigo es un jefe de la sala (ver <see cref="ClassifyBoss"/>).</summary>
    internal static bool IsBoss(HealthManager health) =>
        health != null && _current != null && _current._byHealth.TryGetValue(health, out var enemy) &&
        enemy.CalmStates != null;

    private int _battlesStarted;
    private int _battlesJoined;

    private static void InstallBattles(Harmony harmony) {
        var start = AccessTools.Method(typeof(BattleScene), nameof(BattleScene.StartBattle));
        Patch(harmony, start, nameof(StartBattlePrefix), nameof(StartBattlePostfix), "BattleScene.StartBattle (arenas para todos)");
        var wake = AccessTools.Method(typeof(BattleSceneEnemy), nameof(BattleSceneEnemy.SetActive));
        Patch(harmony, wake, null, nameof(BattleEnemyPostfix), "BattleSceneEnemy.SetActive (oleadas con marionetas)");
    }

    /// <summary>Las arenas de la sala, con la misma huella en todos los PC (sala + ruta en la jerarquía).</summary>
    private void ScanBattles() {
        _battles.Clear();
        _battleIds.Clear();
        foreach (var battle in Object.FindObjectsByType<BattleScene>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (battle == null || !InRoom(battle.gameObject.scene)) {
                continue;
            }

            var id = EnemyFrame.Hash("battle:" + PathOf(battle.transform));
            if (_battles.ContainsKey(id)) {
                Log.Warn($"Dos arenas con la misma ruta en {_scene}: {battle.name} no se comparte");
                continue;
            }

            _battles[id] = battle;
            _battleIds[battle] = id;
        }

        if (_battles.Count > 0) {
            Log.Info($"Arenas de {_scene}: {_battles.Count}");
        }
    }

    private static void StartBattlePostfix(BattleScene __instance) {
        var sync = _current;
        // Retenida hasta que lleguen todos (el postfijo corre aunque el prefijo no la deje empezar)
        if (sync == null || _startingRemoteBattle || Features.SharedScenes.IsHeld(__instance) ||
            !sync._battleIds.TryGetValue(__instance, out var id)) {
            return;
        }

        try {
            sync.SendBattleStart(id, __instance);
        } catch (Exception e) {
            Log.Warn($"Avisar de que empezó la arena {__instance.name}: {e.Message}");
        }
    }

    private void SendBattleStart(uint id, BattleScene battle) {
        _battlesStarted++;
        Log.Info($"Empieza la arena {battle.name} de {_scene}: se avisa a la sala");
        if (_session == null || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(BattleEvent);
        writer.WriteUShort(_sceneHash);
        writer.WriteUInt(id);
        _session.End();
    }

    private void OnBattle(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var id = reader.ReadUInt();
        if (!InMyScene(from, sceneHash) || !_battles.TryGetValue(id, out var battle) || battle == null) {
            return;
        }

        if (BattleStarted(battle) || BattleCompleted(battle) || battle.currentWave != 0) {
            return;
        }

        _startingRemoteBattle = true;
        try {
            battle.StartBattle();
            _battlesJoined++;
            Log.Info($"La arena {battle.name} empezó en el PC de {from.Id}: empieza aquí también");
        } catch (Exception e) {
            Log.Error($"Arrancar la arena {battle.name}", e);
        } finally {
            _startingRemoteBattle = false;
        }
    }

    /// <summary>Una oleada encendió las FSM de sus enemigos: en las marionetas se apagan otra vez.</summary>
    private static void BattleEnemyPostfix(BattleSceneEnemy __instance, bool value) {
        var sync = _current;
        if (!value || sync == null) {
            return;
        }

        try {
            var health = __instance.GetComponent<HealthManager>();
            if (health != null && sync._byHealth.TryGetValue(health, out var enemy) && enemy.Puppet) {
                sync.PauseFsms(enemy);
            }
        } catch (Exception e) {
            Log.Warn($"Oleada con la marioneta {__instance.name}: {e.Message}");
        }
    }
}
