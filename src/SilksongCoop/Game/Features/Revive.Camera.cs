using System;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Cámara de la caída: pasado un momento en el suelo, mira al compañero en pie de su sala (como en HK), para seguir la
/// pelea mientras espera. El cuerpo no se mueve; solo la cámara, que se congela y se lleva suave hacia el compañero
/// dentro de los límites de la sala. Si el compañero se va de la sala o cae, vuelve al cuerpo.
/// </summary>
internal sealed partial class Revive {
    /// <summary>Lo que se mira el propio cuerpo antes de pasar al compañero.</summary>
    private const float SpectateDelay = 2.5f;

    /// <summary>Rapidez con la que la cámara alcanza al compañero (más alto, más pegada).</summary>
    private const float SpectateFollow = 5f;

    /// <summary>A quién mira la cámara (0: a nadie, la cámara es la del juego).</summary>
    private static ushort _spectating;

    /// <summary>Modo de la cámara del juego antes de congelarla, para devolverlo igual (seguir o fija en una zona).</summary>
    private static CameraController.CameraMode _savedCameraMode;

    /// <summary>
    /// Punto que se mira, suavizado y sin recortar a la sala. La luz de Hornet y su viñeta (hijos de la Hornet local: fuera
    /// de su círculo la sala se ve casi negra) se llevan ahí mientras se mira al compañero, o se le vería a oscuras.
    /// </summary>
    private static Vector3 _spectatePoint;

    /// <summary>Hijos de Hornet que dan la luz alrededor de ella, con su posición local para devolverlos.</summary>
    private static readonly string[] LightChildren = { "HeroLight", "Vignette" };

    private static readonly Transform[] MovedLights = new Transform[2];
    private static readonly Vector3[] SavedLightPositions = new Vector3[2];

    private void UpdateSpectator(HeroController hero, GameManager gm, string scene) {
        var controller = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (controller == null || Time.unscaledTime - _fellAt < SpectateDelay || gm.isPaused || gm.IsInSceneTransition ||
            gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        // El de antes mientras siga en pie y en la sala; si no, el primero que lo esté
        var target = Watchable(_spectating, scene, out var position) ? _spectating : (ushort) 0;
        if (target == 0) {
            foreach (var player in _session.Players) {
                if (player.Id != _session.LocalId && Watchable(player.Id, scene, out position)) {
                    target = player.Id;
                    break;
                }
            }
        }

        if (target == 0) {
            if (_spectating != 0) {
                Log.Info("Cámara de la caída: no queda nadie en pie en la sala, vuelve al cuerpo");
                ReleaseCamera();
            }

            return;
        }

        if (_spectating == 0) {
            // Solo si la cámara está siguiendo a Hornet o fija en una zona (no en una transición o cinemática)
            if (controller.mode != CameraController.CameraMode.FOLLOWING &&
                controller.mode != CameraController.CameraMode.LOCKED) {
                return;
            }

            _savedCameraMode = controller.mode;
            controller.FreezeInPlace(true);
            _spectatePoint = hero.transform.position;
            for (var i = 0; i < LightChildren.Length; i++) {
                MovedLights[i] = hero.transform.Find(LightChildren[i]);
                if (MovedLights[i] != null) {
                    SavedLightPositions[i] = MovedLights[i].localPosition;
                }
            }

            Log.Info($"Cámara de la caída: mira a {target}");
        } else if (_spectating != target) {
            Log.Info($"Cámara de la caída: pasa a {target}");
        }

        _spectating = target;
        var step = 1f - Mathf.Exp(-SpectateFollow * Time.deltaTime);
        _spectatePoint = Vector3.Lerp(_spectatePoint, new Vector3(position.x, position.y, _spectatePoint.z), step);
        var view = controller.KeepWithinSceneBounds(new Vector3(_spectatePoint.x, _spectatePoint.y,
            controller.transform.position.z));
        controller.SnapTo(view.x, view.y);
        foreach (var light in MovedLights) {
            if (light != null) {
                light.position = new Vector3(_spectatePoint.x, _spectatePoint.y, light.position.z);
            }
        }
    }

    /// <summary>Si se puede mirar a ese jugador: en esta sala, dibujado y en pie.</summary>
    private bool Watchable(ushort id, string scene, out Vector3 position) {
        position = default;
        if (id == 0 || !_session.TryGetPlayer(id, out var player) || player.Scene != scene) {
            return false;
        }

        if (_vitals?.Get(id) is { Dead: true }) {
            return false;
        }

        return _players != null && _players.TryGetAvatarPosition(id, out position);
    }

    /// <summary>Devuelve la cámara al juego (al levantarse, al morir de verdad, al cancelar la caída o sin nadie a quien mirar).</summary>
    /// <param name="restoreMode">Con false solo vuelven la luz y la viñeta (murió de verdad: la cámara es del juego).</param>
    private static void ReleaseCamera(bool restoreMode = true) {
        if (_spectating == 0) {
            return;
        }

        _spectating = 0;
        try {
            // La luz y la viñeta vuelven a Hornet
            for (var i = 0; i < MovedLights.Length; i++) {
                if (MovedLights[i] != null) {
                    MovedLights[i].localPosition = SavedLightPositions[i];
                    MovedLights[i] = null;
                }
            }

            var controller = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
            if (controller == null || !restoreMode) {
                return;
            }

            // Solo si sigue congelada por la caída: si el juego la cambió (transición, cinemática), es suya
            if (controller.mode == CameraController.CameraMode.FROZEN) {
                controller.SetMode(_savedCameraMode);
            }

            controller.camTarget.EndFreeMode();
        } catch (Exception e) {
            Log.Warn($"Al devolver la cámara tras la caída: {e.Message}");
        }
    }
}
