using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Plugin;

/// <summary>
/// Al arrancar, cuenta los métodos del juego que el mod parchea con Harmony y los compara con los que se esperan en las
/// versiones comprobadas. Si falta alguno (una actualización del juego lo cambió de nombre o lo quitó), lo dice como error
/// con su nombre: lo que dependa de él no funcionará, y así se sabe qué. Los que se ponen más tarde, al hacer falta, no
/// cuentan aquí.
/// </summary>
internal static class PatchAudit {
    /// <summary>Métodos parcheados al arrancar en las versiones comprobadas del juego (tipo.método).</summary>
    private static readonly string[] Expected = {
        "ActivateChildrenOnContact.OnTriggerEnter2D",
        "ActivateRandomChild.DoActivateRandomChildren",
        "ActivatorPlatform.Hit",
        "BasicSpikes.Hit",
        "BattleScene.StartBattle",
        "BattleSceneEnemy.SetActive",
        "BlackThreadState.BecomeThreaded",
        "BlackThreadState.BecomeThreadedNoSing",
        "BlackThreadState.DoAttack",
        "BlackThreadState.StartAttackTest",
        "BounceBalloon.Hit",
        "BouncePod.Hit",
        "Breakable.Break",
        "Breakable.Hit",
        "BreakableHolder.Hit",
        "BreakableInfectedVine.OnTriggerEnter2D",
        "BreakableObject.OnTriggerEnter2D",
        "BreakablePole.Hit",
        "BreakablePoleSimple.Hit",
        "CatchingGameFish.Hit",
        "ChainAttackForce.Hit",
        "ChainInteraction.Hit",
        "CheckAlertRangeByName.Apply",
        "CollectableItemPickup.FlingSelf",
        "DamageEffectTicker.Update",
        "DamageHero.TryClashTinkCollider",
        "DeliveryQuestItem.BreakAllInternal",
        "DeliveryQuestItem.GetActiveItems",
        "DeliveryQuestItem.TakeHitForItem",
        "DialogueBox.EndConversation",
        "DialogueBox.StartConversation",
        "DustyPlatform.OnCollisionEnter2D",
        "EnemyDeathEffects.ReceiveDeathEvent",
        "EnemyDeathEffects.RecordKillForJournal",
        "EventRegister.SendEvent",
        "FastTravelMapBase`1[BaySubTravelLocations].ConfirmLocation",
        "FastTravelMapBase`1[FastTravelLocations].ConfirmLocation",
        "FastTravelMapBase`1[TubeTravelLocations].ConfirmLocation",
        "FireballProjectile.Break",
        "FireballProjectile.Hit",
        "CogCylinderPuzzleCog.HitMove",
        "FullQuestBase.TryEndQuest",
        "GameManager.ContinueGame",
        "GameManager.CreateRestorePoint",
        "GameManager.PositionHeroAtSceneEntrance",
        "GameManager.PauseGameToggle",
        "GameManager.ReadyForRespawn",
        "GameManager.ResetSemiPersistentItems",
        "GameManager.ReturnToMainMenu",
        "GameManager.SaveGame",
        "GameManager.SaveGameData",
        "GameManager.SetLoadedGameData",
        "GameManager.SetPausedState",
        "GameManager.SkipCutscene",
        "GameManager.StartNewGame",
        "GameMap.DisableMarkers",
        "GameMap.SetupMapMarkers",
        "Grass.Hit",
        "GrassCut.DoCut",
        "GrassSpriteBehaviour.OnTriggerEnter2D",
        "HarpoonRingChain.ApplyImpulse",
        "HarpoonRingSlideLock.Awake",
        "HarpoonRingSlider.HeroOffRing",
        "HarpoonRingSlider.HeroOnRing",
        "HealthCocoon.Hit",
        "HealthFlyer.Hit",
        "HealthManager.ApplyDamageScaling",
        "HealthManager.ApplyExtraDamage",
        "HealthManager.ApplyStunDamage",
        "HealthManager.ApplyTagDamage",
        "HealthManager.Die",
        "HealthManager.Hit",
        "HealthManager.SpawnCurrency",
        "HealthManager.SpawnItemDrop",
        "HealthManager.SpawnQueuedItemDrop",
        "HealthManager.TakeDamage",
        "HeroController.AddHealth",
        "HeroController.BindCompleted",
        "HeroController.Die",
        "HeroController.FixedUpdate",
        "HeroController.HazardRespawnReset",
        "HeroController.NailHitEnemy",
        "HeroController.RestoreTempStoredCurrency",
        "HeroController.SilkGain",
        "HeroController.TakeDamage",
        "HeroPerformanceRegion.GetAffectedState",
        "HeroPerformanceRegion.GetAffectedStateWithRadius",
        "HeroPerformanceRegion.IsPlayingInRange",
        "HeroSlabCapture.ApplyCaptured",
        "HitResponse.Hit",
        "HitRigidbody2D.Hit",
        "HitSlidePlatform.OnHit",
        "HutongGames.PlayMaker.Actions.ActivateGameObject.OnEnter",
        "HutongGames.PlayMaker.Actions.ActivateGameObject.OnExit",
        "HutongGames.PlayMaker.Actions.ActivateGameObjectDelay.OnEnter",
        "HutongGames.PlayMaker.Actions.ActivateGameObjectDelay.OnExit",
        "HutongGames.PlayMaker.Actions.ActivateAllChildren.OnEnter",
        "HutongGames.PlayMaker.Actions.AnimatorPlay.OnEnter",
        "HutongGames.PlayMaker.Actions.ApplyMusicCue.OnEnter",
        "HutongGames.PlayMaker.Actions.ArrayGetRandom.OnEnter",
        "HutongGames.PlayMaker.Actions.DisplayBossTitle.OnEnter",
        "HutongGames.PlayMaker.Actions.DisplayNPCTitle.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPool.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolTime.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolTime.OnUpdate",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolTimeActive.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolTimeActive.OnUpdate",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolV2.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolV3.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolV3.OnUpdate",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolVel.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolVelTime.OnEnter",
        "HutongGames.PlayMaker.Actions.FlingObjectsFromGlobalPoolVelTime.OnUpdate",
        "HutongGames.PlayMaker.Actions.GetRandomChild.OnEnter",
        "HutongGames.PlayMaker.Actions.PlayerDataVariableTest.OnEnter",
        "HutongGames.PlayMaker.Actions.RandomFloat.OnEnter",
        "HutongGames.PlayMaker.Actions.RandomFloatEither.OnEnter",
        "HutongGames.PlayMaker.Actions.RandomInt.OnEnter",
        "HutongGames.PlayMaker.Actions.RunDialogueBase.StartDialogue",
        "HutongGames.PlayMaker.Actions.SetDarknessLevel.OnEnter",
        "HutongGames.PlayMaker.Actions.SetPositionToObject2D.OnEnter",
        "HutongGames.PlayMaker.Actions.SetPlayerDataBool.OnEnter",
        "HutongGames.PlayMaker.Actions.SetRandomRotation.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjects.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsOverTime.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsOverTime.OnUpdate",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsOverTimeV2.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsOverTimeV2.OnUpdate",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsRadial.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsRadialRandom.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsRadialV2.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsV2.OnEnter",
        "HutongGames.PlayMaker.Actions.SpawnRandomObjectsVelocity.OnEnter",
        "HutongGames.PlayMaker.Actions.StartRoarEmitter.OnEnter",
        "HutongGames.PlayMaker.Actions.StartRoarEmitter.OnExit",
        "ActivateRandomChildrenTimer.OnEnable",
        "ActivateRandomChildrenTimer.Enable",
        "HutongGames.PlayMaker.Actions.StartRoarEmitterV2.OnEnter",
        "HutongGames.PlayMaker.Actions.StartRoarEmitterV2.OnExit",
        "HutongGames.PlayMaker.Actions.StopRoarEmitter.OnEnter",
        "HutongGames.PlayMaker.Actions.Tk2dPlayAnimationChildren.OnEnter",
        "HutongGames.PlayMaker.Actions.TransitionToAudioSnapshot.OnEnter",
        "HutongGames.PlayMaker.Fsm.EnterState",
        "HutongGames.PlayMaker.Fsm.Event",
        "HutongGames.PlayMaker.Fsm.ExitState",
        "HutongGames.PlayMaker.Fsm.FixedUpdateState",
        "HutongGames.PlayMaker.Fsm.LateUpdateState",
        "HutongGames.PlayMaker.Fsm.ProcessEvent",
        "HutongGames.PlayMaker.Fsm.UpdateState",
        "Lever.Hit",
        "Lever_tk2d.Hit",
        "LifebloodPustule.Hit",
        "LifebloodVinePustule.Hit",
        "LiftControl.MoveToStop",
        "ManualLift.StopMoving",
        "ManualLift.UpdateDirection",
        "CrankPlat.DoHit",
        "GameManager.SetNonlethalDeathRespawn",
        "EventRegister.ReceiveEvent",
        "LilyPad.OnTriggerEnter2D",
        "MazeController.LinkDoors",
        "NPCControlBase.NewLineStarted",
        "NpcDialogueTitle.Show",
        "ObjectPool.Spawn",
        "OpeningSequence.Start",
        "PersistentPressurePlate.Activate",
        "PlayerData.DecrementInt",
        "PlayerData.GetBool",
        "PlayerData.GetInt",
        "PlayerData.IncrementInt",
        "PlayerData.IntAdd",
        "PlayerData.SetInt",
        "PlayerData.TakeHealth",
        "PushableRubble.OnEnable",
        "PushableRubble.Push",
        "ReceivedDamageProxy.Hit",
        "Recoil.RecoilByDirection",
        "RosaryCache.Hit",
        "SceneData+PersistentItemDataCollection`2[Boolean,SerializableBoolData].SetValue",
        "SceneData+PersistentItemDataCollection`2[Int32,SerializableIntData].SetValue",
        "ScuttlerControl.Hit",
        "ShopMenuStock.CanBuy",
        "SilkcatcherPlant.Hit",
        "SimpleProjectile.Break",
        "SpikeSlashReaction.Hit",
        "SplineRunner.Awake",
        "SuspendedPlatformCut.Hit",
        "SuspendedSwayPlat.BreakDrop",
        "TagDamager.OnTriggerEnter2D",
        "TeamCherry.SharedUtils.VariableExtensions.GetVariable",
        "TeamCherry.SharedUtils.VariableExtensions.SetVariable",
        "TempPressurePlate.Activate",
        "ThreadSpinner.Hit",
        "TimedTicker.OnDisable",
        "TimedTicker.OnEnable",
        "TinkEffect.Hit",
        "ToolBoomerang.Hit",
        "ToolItem.Unlock",
        "TouchBreak.Hit",
        "TownGrass.OnTriggerEnter2D",
        "TrapBridge.Open",
        "TrapBridgeFlip.IsHeroOnLeft",
        "TrapPressurePlate.OnInsideStateChanged",
        "Trapdoor.OpenDoor",
        "UIManager.UIShowQuitGamePrompt",
        "UnityEngine.AudioSource.PlayOneShot",
        "UnityEngine.Object.Instantiate",
        "UnityEngine.UI.PauseMenuButton.OnSubmit",
        "VectorCurveAnimator.OnDisable",
        "VectorCurveAnimator.OnEnable",
        "VectorCurveAnimator.get_ShouldUpdate",
        "VibrationManager.PlayVibrationClipOneShot",
        "WorldRumbleManager.DoNewRumble",
        "ZapGrassCluster.Start",
        "ZapGrassCluster.StopZapping",
        "tk2dSprite.UpdateMaterial",
        // La pesca del bicho del barco, la nave voladora y las salas cuyo estado sale del personaje (isla del pirata)
        "AirshipControl.MoveRoutine",
        "CatchingGameCatcher.OnTriggerEntered",
        "TestGameObjectActivator.Evaluate",
    };

    /// <summary>Nombre corto del tipo: los genéricos con sus argumentos por nombre, sin ensamblado ni versión.</summary>
    private static string TypeName(Type type) {
        if (type == null) {
            return "?";
        }

        var name = type.IsNested
            ? TypeName(type.DeclaringType).Split('[')[0] + "+" + type.Name
            : (type.Namespace != null ? type.Namespace + "." : string.Empty) + type.Name;

        return type.IsGenericType
            ? $"{name}[{string.Join(",", type.GetGenericArguments().Select(arg => arg.Name))}]"
            : name;
    }

    public static void Report(Harmony harmony) {
        var patched = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var method in harmony.GetPatchedMethods()) {
            patched.Add($"{TypeName(method.DeclaringType)}.{method.Name}");
        }

        var missing = Expected.Where(name => !patched.Contains(name)).ToList();
        var extra = patched.Where(name => Array.IndexOf(Expected, name) < 0).ToList();
        Log.Info($"Parches de Harmony: {patched.Count} métodos ({Expected.Length} esperados)");
        if (missing.Count > 0) {
            Log.Error($"Faltan {missing.Count} parches de Harmony (esta versión del juego no tiene esos métodos): " +
                      string.Join(", ", missing));
        }

        if (extra.Count > 0) {
            Log.Info($"Parches fuera de la lista esperada: {string.Join(", ", extra)}");
        }
    }
}
