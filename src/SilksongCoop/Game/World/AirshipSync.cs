using System;
using System.Collections;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los dirigibles de la expansión (<c>AirshipControl</c>: los barcos voladores de Bay_Armada y los aros de Bay_Fort_07) que
/// suben y bajan en bucle, en el mismo punto en todas las pantallas. Cada PC llevaba su propio contador y lo paraba cuando
/// el barco salía de su cámara o mientras su Hornet se agarraba a un borde: el compañero quedaba de pie en un barco que en
/// esta pantalla estaba más arriba o más abajo.
/// <list type="bullet">
/// <item>En una partida, el punto del bucle sale de la hora común (<see cref="Coop.SessionMs"/>), así que es igual en
/// todos los PC sin mandar nada por la red, y sigue avanzando aunque no se vea.</item>
/// <item>Mientras Hornet se agarra a un borde el barco se para como en el juego y después recupera el retraso poco a
/// poco (va un poco más rápido), sin saltos.</item>
/// <item>Los que no van en bucle (un viaje de una sola vez), solo o fuera de una partida, nada cambia.</item>
/// </list>
/// </summary>
internal static class AirshipSync {
    /// <summary>Lo que se recupera por segundo tras una pausa (el barco va a 1,5 de su velocidad).</summary>
    private const float CatchUpRate = 0.5f;

    private static AccessTools.FieldRef<AirshipControl, Vector2> _movementTarget;
    private static AccessTools.FieldRef<AirshipControl, AnimationCurve> _moveCurve;
    private static AccessTools.FieldRef<AirshipControl, float> _moveDuration;
    private static AccessTools.FieldRef<AirshipControl, bool> _isMovementPaused;
    private static int _shared;
    private static int _kept;

    public static void Install(Harmony harmony) {
        var type = typeof(AirshipControl);
        var moveRoutine = AccessTools.Method(type, "MoveRoutine");
        try {
            _movementTarget = AccessTools.FieldRefAccess<AirshipControl, Vector2>("movementTarget");
            _moveCurve = AccessTools.FieldRefAccess<AirshipControl, AnimationCurve>("moveCurve");
            _moveDuration = AccessTools.FieldRefAccess<AirshipControl, float>("moveDuration");
            _isMovementPaused = AccessTools.FieldRefAccess<AirshipControl, bool>("isMovementPaused");
        } catch (Exception e) {
            Log.Warn($"Dirigibles: AirshipControl no es como se esperaba ({e.Message}); cada PC los moverá a su ritmo");
            return;
        }

        if (moveRoutine == null) {
            Log.Warn("Dirigibles: no está AirshipControl.MoveRoutine; cada PC los moverá a su ritmo");
            return;
        }

        harmony.Patch(moveRoutine, prefix: new HarmonyMethod(typeof(AirshipSync), nameof(MoveRoutinePrefix)));
        Log.Info("Dirigibles en bucle al mismo punto en todas las pantallas");
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() {
        var decks = 0;
        foreach (var ship in Ships) {
            foreach (var deck in ship.Decks ?? Array.Empty<Collider2D>()) {
                decks += deck != null ? 1 : 0;
            }
        }

        return $"dirigibles: con la hora común={_shared} a su ritmo={_kept} en la sala={Ships.Count} cubiertas={decks} " +
               $"cuadros con un compañero encima={_rideFrames}";
    }

    private static bool MoveRoutinePrefix(AirshipControl __instance, ref IEnumerator __result) {
        try {
            if (Coop.SessionMs == null) {
                return true;
            }

            var curve = _moveCurve(__instance);
            var duration = _moveDuration(__instance);
            if (curve == null || curve.length < 2 || duration <= 0f || !Loops(curve)) {
                _kept++;
                Log.Info($"Dirigible {__instance.name}: su movimiento no va en bucle, cada PC lo lleva como el juego");
                return true;
            }

            _shared++;
            __result = SharedMove(__instance, curve, duration);
            return false;
        } catch (Exception e) {
            Log.Error($"Dirigibles: al empezar a mover {__instance?.name}", e);
            return true;
        }
    }

    private static bool Loops(AnimationCurve curve) =>
        curve.postWrapMode is WrapMode.Loop or WrapMode.PingPong;

    /// <summary>Un dirigible que se mueve con la hora común: lo que hace falta para saber dónde estaba en otro momento.</summary>
    private sealed class Ship {
        public AirshipControl Control;
        public Vector2 Start;
        public Vector2 Target;
        public AnimationCurve Curve;
        public float Duration;
        public float First;
        public float Period;

        /// <summary>Retraso por las pausas de este PC (Hornet agarrada a un borde), en segundos.</summary>
        public double Lag;

        /// <summary>Las superficies a las que se pega Hornet (<c>HeroPlatformStick</c>): ahí se sube el compañero.</summary>
        public Collider2D[] Decks;

        public Vector2 At(double clockSeconds) =>
            Vector2.Lerp(Start, Target, Curve.Evaluate(CurveTime((clockSeconds - Lag) / Duration, First, Period)));
    }

    private static readonly System.Collections.Generic.List<Ship> Ships = new();

    /// <summary>Cómo va cada compañero respecto a los barcos.</summary>
    private sealed class Rider {
        /// <summary>Cuánto se pega al barco (0 a 1, para subir y bajar sin saltos).</summary>
        public float Weight;

        /// <summary>Dónde está respecto al barco, suavizado (su estado llega a pasos que no coinciden con los del barco).</summary>
        public Vector2 Relative;

        public bool HasRelative;

        /// <summary>Última vez que se dibujó (hora sin escala): el que salió de la partida o de la sala deja de llegar aquí.</summary>
        public float LastSeen;
    }

    private static readonly System.Collections.Generic.Dictionary<ushort, Rider> Riders = new();

    /// <summary>Tiempo con el que se suaviza la posición sobre el barco, en segundos.</summary>
    private const float RelativeSmoothing = 0.05f;

    /// <summary>Un cambio mayor sobre el barco (un salto de verdad) se toma de golpe.</summary>
    private const float RelativeSnap = 1f;

    private static int _rideFrames;

    /// <summary>Un compañero que no se dibuja en este tiempo (salió, cambió de sala) se olvida: al volver empieza de cero.</summary>
    private const float RiderForgetSeconds = 2f;

    private static float _nextRiderPrune;

    /// <summary>
    /// Quita los barcos muertos: destruidos, o apagados (su corrutina murió con el objeto sin llegar a quitarlo; si se
    /// vuelve a encender, MoveRoutine lo apunta de nuevo).
    /// </summary>
    private static void PruneShips() =>
        Ships.RemoveAll(ship => ship.Control == null || !ship.Control.gameObject.activeInHierarchy);

    private static void PruneRiders() {
        var now = Time.unscaledTime;
        if (now < _nextRiderPrune || Riders.Count == 0) {
            return;
        }

        _nextRiderPrune = now + RiderForgetSeconds;
        System.Collections.Generic.List<ushort> stale = null;
        foreach (var pair in Riders) {
            if (now - pair.Value.LastSeen > RiderForgetSeconds) {
                (stale ??= new System.Collections.Generic.List<ushort>()).Add(pair.Key);
            }
        }

        if (stale != null) {
            foreach (var id in stale) {
                Riders.Remove(id);
            }
        }
    }

    /// <summary>Lo que se pasa por segundo de no ir en el barco a ir en él, o al revés.</summary>
    private const float RideBlendRate = 6f;

    /// <summary>Altura sobre la cubierta hasta la que el compañero cuenta como de pie en ella (su punto está en el cuerpo).</summary>
    private const float DeckReach = 3f;

    /// <summary>
    /// Dónde dibujar al compañero si está de pie en un dirigible. Su estado llega con retraso y en coordenadas del mundo:
    /// sin esto, la marioneta temblaba sobre el barco (este se mueve a pasos de física, ella suave) y quedaba algo por
    /// encima o por debajo de la cubierta. Con la hora común se sabe dónde estaba el barco en el momento de su estado; se
    /// dibuja a la misma altura sobre el barco que tiene ahora.
    /// </summary>
    public static bool TryRide(ushort playerId, Vector2 world, double lagSeconds, float deltaTime, out Vector2 result) {
        result = world;
        var clockMs = Coop.SessionMs;
        PruneRiders();
        if (!Riders.TryGetValue(playerId, out var rider)) {
            if (Ships.Count == 0) {
                return false;
            }

            Riders[playerId] = rider = new Rider();
        }

        rider.LastSeen = Time.unscaledTime;
        Ship riding = null;
        if (clockMs.HasValue && Ships.Count > 0) {
            PruneShips();
            foreach (var ship in Ships) {
                if (OnDeck(ship, world)) {
                    riding = ship;
                    break;
                }
            }
        }

        rider.Weight = Mathf.MoveTowards(rider.Weight, riding != null ? 1f : 0f, RideBlendRate * deltaTime);
        if (riding == null) {
            // Se bajó (o aún no subió): sin barco al que pegarlo, se dibuja donde dice su estado
            rider.HasRelative = false;
            if (rider.Weight <= 0f) {
                Riders.Remove(playerId);
            }

            return false;
        }

        var now = clockMs.Value / 1000.0;
        var raw = world - riding.At(now - lagSeconds);
        if (!rider.HasRelative || (raw - rider.Relative).sqrMagnitude > RelativeSnap * RelativeSnap) {
            rider.Relative = raw;
            rider.HasRelative = true;
        } else {
            rider.Relative = Vector2.Lerp(rider.Relative, raw, 1f - Mathf.Exp(-deltaTime / RelativeSmoothing));
        }

        _rideFrames++;
        result = Vector2.Lerp(world, (Vector2) riding.Control.transform.position + rider.Relative, rider.Weight);
        return true;
    }

    private static bool OnDeck(Ship ship, Vector2 point) {
        if (ship.Decks == null) {
            return false;
        }

        foreach (var deck in ship.Decks) {
            if (deck == null || !deck.enabled || !deck.gameObject.activeInHierarchy) {
                continue;
            }

            var bounds = deck.bounds;
            if (point.x >= bounds.min.x - 0.3f && point.x <= bounds.max.x + 0.3f && point.y >= bounds.max.y - 0.5f &&
                point.y <= bounds.max.y + DeckReach) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Como el bucle del juego, pero con el punto sacado de la hora común.</summary>
    private static IEnumerator SharedMove(AirshipControl control, AnimationCurve curve, float duration) {
        var first = curve[0].time;
        var span = curve[curve.length - 1].time - first;
        var ship = new Ship {
            Control = control, Start = control.transform.position, Curve = curve, Duration = duration, First = first,
            Period = curve.postWrapMode == WrapMode.PingPong ? span * 2f : span,
            Decks = Array.ConvertAll(control.GetComponentsInChildren<HeroPlatformStick>(true), stick => stick.GetComponent<Collider2D>())
        };
        ship.Target = ship.Start + _movementTarget(control);
        // Si el barco se apagó y vuelve a empezar, el de antes sigue en la lista: uno por barco
        Ships.RemoveAll(other => other.Control == control);
        PruneShips();
        Ships.Add(ship);
        var wait = new WaitForFixedUpdate();
        var elapsed = 0.0;
        while (control != null) {
            var step = Time.fixedDeltaTime;
            if (_isMovementPaused(control)) {
                // Hornet se agarra a un borde del barco: se para como en el juego y se apunta el retraso
                ship.Lag += step;
                yield return wait;
                continue;
            }

            ship.Lag = Math.Max(0.0, ship.Lag - CatchUpRate * step);
            var clockMs = Coop.SessionMs;
            if (clockMs.HasValue) {
                elapsed = clockMs.Value / 1000.0;
                control.transform.SetPosition2D(ship.At(elapsed));
            } else {
                // Se acabó la partida: sigue a su ritmo desde donde está
                elapsed += step;
                control.transform.SetPosition2D(Vector2.Lerp(ship.Start, ship.Target,
                    curve.Evaluate(CurveTime(elapsed / duration, first, ship.Period))));
            }

            yield return wait;
        }

        Ships.Remove(ship);
    }

    /// <summary>El tiempo de la curva dentro de su primera vuelta (con la hora de la partida un float perdería precisión).</summary>
    private static float CurveTime(double t, float first, float period) {
        if (period <= 0f) {
            return first;
        }

        var offset = (t - first) % period;
        if (offset < 0) {
            offset += period;
        }

        return (float) (first + offset);
    }
}
