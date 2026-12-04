using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Plataformas que se inclinan o se hunden bajo los compañeros, sin red: en cada PC, la plataforma donde está de pie la
/// marioneta de otro jugador hace lo mismo que con Hornet local encima.
/// <para>
/// <see cref="TiltPlat"/> se hunde al aterrizar y se inclina siguiendo la X de quien tiene encima (<c>heroTrans</c>); como
/// la marioneta no choca con nada, se le pone la marioneta como «quien está encima» y se arrancan sus mismas rutinas, y al
/// irse se levanta. Si ya tiene a alguien (Hornet local u otro compañero), manda ese: no se le quita.
/// </para>
/// <para>
/// La FSM <c>tilt_plat</c> (otra versión, que solo se hunde) recibe la colisión con la normal hacia abajo y su
/// <c>UNCOLLIDE</c> al irse, salvo que Hornet local siga encima.
/// </para>
/// </summary>
internal sealed class PartnerPlatforms {
    private const float CheckInterval = 0.05f;
    private const float ScanDelay = 0.5f;

    /// <summary>Distancia vertical entre los pies y la parte de arriba de la plataforma para contar como «encima».</summary>
    private const float FootTolerance = 0.35f;

    private const string TiltFsm = "tilt_plat";

    private static readonly FieldInfo HeroTrans = AccessTools.Field(typeof(TiltPlat), "heroTrans");
    private static readonly FieldInfo DropRoutine = AccessTools.Field(typeof(TiltPlat), "dropRoutine");
    private static readonly FieldInfo TiltRoutine = AccessTools.Field(typeof(TiltPlat), "tiltRoutine");
    private static readonly MethodInfo StopMoves = AccessTools.Method(typeof(TiltPlat), "StopMoveRoutines");
    private static readonly MethodInfo ArtDrop = AccessTools.Method(typeof(TiltPlat), "ArtDrop");
    private static readonly MethodInfo ArtRaise = AccessTools.Method(typeof(TiltPlat), "ArtRaise");
    private static readonly MethodInfo ArtTilt = AccessTools.Method(typeof(TiltPlat), "ArtTilt");

    private static bool Ready => HeroTrans != null && DropRoutine != null && TiltRoutine != null && StopMoves != null &&
                                 ArtDrop != null && ArtRaise != null && ArtTilt != null;

    private sealed class Plat {
        public TiltPlat Tilt;
        public PlayMakerFSM Fsm;
        public Collider2D Collider;

        /// <summary>Si la FSM se hundió por un compañero (solo esas se levantan desde aquí).</summary>
        public bool PushedFsm;
    }

    private readonly List<Plat> _plats = new();
    private readonly Dictionary<ushort, Plat> _on = new();
    private readonly Dictionary<ushort, float> _nextCheck = new();
    private string _scene = string.Empty;
    private float _scanAt = -1f;
    private Vector2 _size = new(0.5f, 1.3f);
    private Vector2 _offset;
    private bool _warned;

    public int Count => _plats.Count;

    public void SetScene(string scene) {
        if (scene == _scene) {
            return;
        }

        _scene = scene;
        _plats.Clear();
        _on.Clear();
        _scanAt = scene.Length > 0 ? Time.unscaledTime + ScanDelay : -1f;
    }

    /// <summary>La marioneta de un jugador está en <paramref name="root"/>: se mira si pisa o deja una plataforma.</summary>
    public void Touch(ushort playerId, Transform root) {
        var now = Time.unscaledTime;
        if (_scanAt >= 0f && now >= _scanAt) {
            Scan();
        }

        if (_plats.Count == 0 || root == null) {
            return;
        }

        if (_nextCheck.TryGetValue(playerId, out var next) && now < next) {
            return;
        }

        _nextCheck[playerId] = now + CheckInterval;
        var found = Under(root.position);
        _on.TryGetValue(playerId, out var previous);
        try {
            if (found == previous) {
                // Sigue encima: si quien la inclinaba se fue (Hornet local u otro), ahora la inclina este
                if (found?.Tilt != null && !(Object) (HeroTrans.GetValue(found.Tilt) as Transform)) {
                    Land(found, root);
                }

                return;
            }

            if (previous != null) {
                Leave(previous, root, playerId);
            }

            if (found != null) {
                Land(found, root);
            }
        } catch (System.Exception e) {
            if (!_warned) {
                _warned = true;
                Util.Log.Warn($"Plataformas del compañero: no se pudo mover una plataforma ({e.InnerException?.Message ?? e.Message})");
            }
        }

        if (found != null) {
            _on[playerId] = found;
        } else {
            _on.Remove(playerId);
        }
    }

    /// <summary>La marioneta de un jugador se va (dejó la sala o el juego): lo que pisaba se levanta.</summary>
    public void Forget(ushort playerId, Transform root) {
        if (_on.TryGetValue(playerId, out var plat)) {
            try {
                Leave(plat, root, playerId);
            } catch (System.Exception) {
                // La plataforma pudo destruirse con la sala
            }
        }

        _on.Remove(playerId);
        _nextCheck.Remove(playerId);
    }

    private Plat Under(Vector3 position) {
        var feet = (Vector2) position + _offset - new Vector2(0f, _size.y * 0.5f);
        foreach (var plat in _plats) {
            if (plat.Collider == null || !plat.Collider.enabled || !plat.Collider.gameObject.activeInHierarchy) {
                continue;
            }

            var bounds = plat.Collider.bounds;
            if (feet.x >= bounds.min.x - 0.1f && feet.x <= bounds.max.x + 0.1f && Mathf.Abs(feet.y - bounds.max.y) <= FootTolerance) {
                return plat;
            }
        }

        return null;
    }

    private void Land(Plat plat, Transform root) {
        if (plat.Tilt != null) {
            if (!plat.Tilt.isActiveAndEnabled || (Object) (HeroTrans.GetValue(plat.Tilt) as Transform)) {
                return;
            }

            HeroTrans.SetValue(plat.Tilt, root);
            StopMoves.Invoke(plat.Tilt, null);
            DropRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtDrop.Invoke(plat.Tilt, null)));
            if (TiltRoutine.GetValue(plat.Tilt) == null) {
                TiltRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtTilt.Invoke(plat.Tilt, null)));
            }

            return;
        }

        if (plat.Fsm != null && plat.Fsm.ActiveStateName == "Idle") {
            var normal = plat.Fsm.FsmVariables.FindFsmVector3("Normal");
            if (normal != null) {
                normal.Value = new Vector3(0f, -1f, 0f);
            }

            plat.PushedFsm = true;
            plat.Fsm.SendEvent("COLLIDE");
        }
    }

    private void Leave(Plat plat, Transform root, ushort playerId) {
        if (plat.Tilt != null) {
            if (HeroTrans.GetValue(plat.Tilt) as Transform != root || root == null) {
                return;
            }

            HeroTrans.SetValue(plat.Tilt, null);
            StopMoves.Invoke(plat.Tilt, null);
            if (plat.Tilt.isActiveAndEnabled) {
                DropRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtRaise.Invoke(plat.Tilt, null)));
            }

            return;
        }

        if (plat.Fsm == null || !plat.PushedFsm) {
            return;
        }

        // Si Hornet local sigue encima, la FSM ya la tiene: se queda abajo
        var hero = HeroController.instance;
        if (hero != null && Under(hero.transform.position) == plat) {
            return;
        }

        // Otro compañero sigue encima: se queda abajo
        foreach (var pair in _on) {
            if (pair.Key != playerId && pair.Value == plat) {
                return;
            }
        }

        plat.PushedFsm = false;
        if (plat.Fsm.ActiveStateName is "Down" or "Stay Down") {
            plat.Fsm.SendEvent("UNCOLLIDE");
        }
    }

    private void Scan() {
        _scanAt = -1f;
        _plats.Clear();
        var hero = HeroController.instance;
        var box = hero != null ? hero.GetComponent<BoxCollider2D>() : null;
        if (box != null) {
            _size = box.size;
            _offset = box.offset;
        }

        if (Ready) {
            foreach (var tilt in Object.FindObjectsByType<TiltPlat>(FindObjectsSortMode.None)) {
                var collider = tilt.GetComponent<Collider2D>();
                if (collider != null && !Coop.IsMirrorCopy(tilt.transform)) {
                    _plats.Add(new Plat { Tilt = tilt, Collider = collider });
                }
            }
        }

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            if (fsm.FsmName != TiltFsm || Coop.IsMirrorCopy(fsm.transform)) {
                continue;
            }

            var collider = fsm.GetComponent<Collider2D>();
            if (collider != null) {
                _plats.Add(new Plat { Fsm = fsm, Collider = collider });
            }
        }

        if (_plats.Count > 0) {
            Util.Log.Info($"Plataformas que se inclinan en la sala, para los compañeros: {_plats.Count}");
        }
    }
}
