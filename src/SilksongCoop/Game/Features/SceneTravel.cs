using System;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Viaje de Hornet a una sala y un punto concretos, sin puerta de entrada: lo usan «Ir con un compañero» y «Recargar la
/// sala». Se entra como el juego entra por la «dreamGate» (<c>EnterSceneDreamGate</c>: Hornet aparece quieta donde ya
/// está, sin caminar desde una puerta), y el punto lo pone el mod en <c>PositionHeroAtSceneEntrance</c>. Sin eso, el juego
/// colocaba a Hornet en la primera puerta de la sala (<c>FindTransitionPoint</c> con «cualquiera») y podía salir por ella
/// a otra sala antes de colocarla. Al llegar se termina la entrada como al cruzar una puerta y se muestra la sala.
/// </summary>
internal static class SceneTravel {
    /// <summary>Nombre de entrada con el que el juego entra sin caminar desde una puerta.</summary>
    private const string EntryName = "dreamGate";

    /// <summary>Si el viaje no termina en este tiempo (el juego no cargó la sala), se abandona.</summary>
    private const float Timeout = 30f;

    private static readonly MethodInfo SendHeroInPosition =
        AccessTools.Method(typeof(HeroController), "SendHeroInPosition", new[] { typeof(bool) });

    private static string _target;
    private static Vector2 _position;
    private static float _startedAt;

    /// <summary>Al llegar (la sala ya cargada): dónde colocar a Hornet a partir del punto pedido.</summary>
    private static Func<Vector2, Vector2> _onArrival;

    /// <summary>La sala de la que se sale: al recargar la misma, la llegada es cuando ya es otra carga (otro identificador).</summary>
    private static int _fromHandle;
    private static bool _installed;

    /// <summary>Si hay un viaje en curso.</summary>
    public static bool Active => _target != null;

    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        var position = AccessTools.Method(typeof(GameManager), "PositionHeroAtSceneEntrance");
        if (position == null) {
            Log.Error("No se encontró GameManager.PositionHeroAtSceneEntrance: «Ir con un compañero» no podrá cambiar de sala");
            return;
        }

        harmony.Patch(position, prefix: new HarmonyMethod(typeof(SceneTravel), nameof(PositionPrefix)));
    }

    /// <summary>Empieza el viaje. False si ahora no se puede (sin juego, o ya cambiando de sala).</summary>
    public static bool Begin(string scene, Vector2 position, Func<Vector2, Vector2> onArrival = null) {
        var gm = GameManager.instance;
        if (gm == null || string.IsNullOrEmpty(scene) || gm.IsInSceneTransition || !_installed) {
            return false;
        }

        Log.Info($"Viaje a {scene} ({position.x:0.0}, {position.y:0.0})");
        _target = scene;
        _position = position;
        _onArrival = onArrival;
        _startedAt = Time.unscaledTime;
        _fromHandle = UnitySceneManager.GetActiveScene().handle;
        gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
            SceneName = scene,
            EntryGateName = EntryName,
            EntryDelay = 0f,
            Visualization = GameManager.SceneLoadVisualizations.Default,
            WaitForSceneTransitionCameraFade = true,
            AlwaysUnloadUnusedAssets = true
        });
        return true;
    }

    /// <summary>El juego coloca a Hornet al entrar: en un viaje del mod, en el punto pedido.</summary>
    private static bool PositionPrefix(GameManager __instance) {
        try {
            var active = UnitySceneManager.GetActiveScene();
            if (_target == null || __instance.entryGateName != EntryName || active.name != _target ||
                active.handle == _fromHandle) {
                return true;
            }

            var hero = HeroController.instance;
            if (hero == null) {
                return true;
            }

            hero.transform.SetPosition2D(Final());
            return false;
        } catch (Exception e) {
            Log.Error("Colocar a Hornet al llegar", e);
            return true;
        }
    }

    /// <summary>El punto final: el pedido, o el que diga quien pidió el viaje con la sala ya cargada.</summary>
    private static Vector2 Final() {
        if (_onArrival == null) {
            return _position;
        }

        try {
            _position = _onArrival(_position);
        } catch (Exception e) {
            Log.Warn($"Al llegar: {e.Message}");
        }

        _onArrival = null;
        return _position;
    }

    /// <summary>Llamar cada frame: al llegar, termina la entrada y devuelve el control.</summary>
    public static void Update() {
        if (_target == null) {
            return;
        }

        var gm = GameManager.instance;
        var hero = HeroController.instance;
        var scene = UnitySceneManager.GetActiveScene();
        if (gm == null || hero == null || gm.IsInSceneTransition || scene.name != _target || scene.handle == _fromHandle) {
            if (gm == null || !gm.IsInSceneTransition && Time.unscaledTime - _startedAt > Timeout) {
                Log.Warn($"El viaje a {_target} no terminó");
                _target = null;
            }

            return;
        }

        var position = Final();
        _target = null;
        _onArrival = null;
        Arrive(gm, hero, position);
    }

    private static void Arrive(GameManager gm, HeroController hero, Vector2 position) {
        hero.transform.SetPosition2D(position);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.position = position;
            body.linearVelocity = Vector2.zero;
        }

        try {
            SendHeroInPosition?.Invoke(hero, new object[] { true });
        } catch (Exception e) {
            Log.Warn($"SendHeroInPosition falló: {e.Message}");
        }

        var cameras = GameCameras.instance;
        if (cameras != null && cameras.cameraController != null) {
            cameras.cameraController.PositionToHeroInstant(true);
        }

        if (gm.GameState != GlobalEnums.GameState.PLAYING && gm.GameState != GlobalEnums.GameState.CUTSCENE) {
            gm.FinishedEnteringScene();
        }

        gm.FadeSceneIn();
        hero.RegainControl();
        hero.SetHazardRespawn(position, hero.cState.facingRight);
        Log.Info($"Llegada a {gm.sceneName} ({position.x:0.0}, {position.y:0.0})");
    }

    /// <summary>Coloca a Hornet en un punto de la sala en la que está (sin viaje).</summary>
    public static void PlaceHere(HeroController hero, Vector2 position) {
        hero.transform.SetPosition2D(position);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.position = position;
            body.linearVelocity = Vector2.zero;
        }

        hero.SetHazardRespawn(position, hero.cState.facingRight);
        var cameras = GameCameras.instance;
        if (cameras != null && cameras.cameraController != null) {
            cameras.cameraController.PositionToHeroInstant(true);
        }
    }
}
