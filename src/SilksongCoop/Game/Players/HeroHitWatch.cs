using System;
using SilksongCoop.Game.Features;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Diagnóstico: avisa en el registro si Hornet se queda sin poder recibir golpes (capa cambiada, caja de golpes apagada,
/// <c>HeroBox.Inactive</c> o modo sin daño) un buen rato sin una razón conocida (caída, transición, pausa, sin control).
/// Un jugador contó que ni le pegaban ni pegaba y con la cámara muy abajo, y el registro no tenía nada con qué
/// explicarlo. No cambia nada: solo deja escrito el estado, una vez por cada estado raro distinto.
/// </summary>
internal static class HeroHitWatch {
    /// <summary>Capa normal de Hornet.</summary>
    private const int HeroLayer = 9;

    /// <summary>Lo que tiene que durar el estado raro para avisar (los golpes, dashes y bancos lo cambian un momento).</summary>
    private const float OddSeconds = 6f;

    private const float CheckSeconds = 1f;

    private static float _checkedAt = float.NegativeInfinity;
    private static float _oddSince = -1f;
    private static string _lastOdd;
    private static string _reported;

    public static void Update(string scene) {
        if (Time.unscaledTime - _checkedAt < CheckSeconds) {
            return;
        }

        _checkedAt = Time.unscaledTime;
        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || gm.isPaused || gm.IsInSceneTransition || gm.GameState != GlobalEnums.GameState.PLAYING ||
            !gm.IsGameplayScene() || Revive.LocalDowned || hero.cState.dead || hero.cState.transitioning ||
            hero.controlReqlinquished || !hero.acceptingInput) {
            _oddSince = -1f;
            return;
        }

        var heroBox = hero.heroBox != null ? hero.heroBox.GetComponent<Collider2D>() : null;
        var odd = string.Empty;
        if (hero.gameObject.layer != HeroLayer) {
            odd += $" capa={hero.gameObject.layer}";
        }

        if (heroBox == null || !heroBox.enabled || !heroBox.gameObject.activeInHierarchy) {
            odd += " caja de golpes apagada";
        }

        if (HeroBox.Inactive) {
            odd += " HeroBox.Inactive";
        }

        if (hero.damageMode != GlobalEnums.DamageMode.FULL_DAMAGE) {
            odd += $" modo={hero.damageMode}";
        }

        if (odd.Length == 0) {
            _oddSince = -1f;
            _reported = null;
            return;
        }

        if (odd != _lastOdd) {
            _lastOdd = odd;
            _oddSince = Time.unscaledTime;
            return;
        }

        if (_oddSince < 0f || Time.unscaledTime - _oddSince < OddSeconds || odd == _reported) {
            return;
        }

        _reported = odd;
        try {
            var camera = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
            var cam = camera != null
                ? $"{camera.mode} dy={camera.transform.position.y - hero.transform.position.y:0.0}"
                : "-";
            Log.Warn($"Hornet no puede recibir golpes desde hace {Time.unscaledTime - _oddSince:0} s en {scene}:{odd} " +
                     $"(en ({hero.transform.position.x:0.0}, {hero.transform.position.y:0.0}), cámara {cam}, " +
                     $"invuln={hero.cState.invulnerable}, cuerpo={hero.Body.bodyType})");
        } catch (Exception e) {
            Log.Warn($"Hornet no puede recibir golpes en {scene}:{odd} ({e.GetType().Name} al leer el resto)");
        }
    }
}
