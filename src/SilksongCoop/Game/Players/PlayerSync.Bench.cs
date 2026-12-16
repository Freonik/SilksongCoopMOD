using System.Collections.Generic;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Sentadas en el mismo banco, cada Hornet ocupa su sitio y no quedan una encima de la otra: se reparten alrededor del
/// centro por número de jugador (el menor a la izquierda), así todos los PCs las ven igual. Cada una se desliza hasta su
/// sitio (y de vuelta al centro al quedarse sola) con un movimiento suavizado, y a las compañeras se las dibuja
/// deslizándose igual: nada salta de golpe. La que está sentada deja sitio en cuanto otra se acerca al banco, así la
/// que llega se sienta en el hueco.
/// </summary>
internal sealed partial class PlayerSync {
    /// <summary>Distancia entre dos Hornet sentadas en el mismo banco.</summary>
    private const float BenchGap = 1.1f;

    /// <summary>Hasta dónde del centro del banco una compañera sentada cuenta como sentada en este mismo banco.</summary>
    private const float BenchReach = 2.5f;

    /// <summary>Lo que se espera tras sentarse para tomar el centro del banco: antes el juego aún está colocando a Hornet.</summary>
    private const float SeatSettle = 0.6f;

    /// <summary>Tiempo aproximado del deslizamiento hasta el sitio (suavizado: arranca y frena sin saltos).</summary>
    private const float SeatSlideTime = 0.3f;

    /// <summary>Velocidad máxima al deslizarse (unidades por segundo): se acomoda en el banco, no sale disparada.</summary>
    private const float SeatSlideSpeed = 3f;

    /// <summary>Hueco que se deja entre la Hornet de un extremo del banco y la pared.</summary>
    private const float BenchWallMargin = 0.45f;

    /// <summary>Lo más juntas que se sientan si no caben (antes de eso se pisan un poco).</summary>
    private const float MinBenchGap = 0.4f;

    /// <summary>Centro del banco donde el juego sentó a esta Hornet, o null si no está sentada.</summary>
    private Vector2? _seat;

    /// <summary>Desde cuándo está sentada.</summary>
    private float _seatedAt;

    /// <summary>Velocidad del deslizamiento de esta Hornet (estado del suavizado).</summary>
    private float _seatVelocity;

    private readonly List<ushort> _seatedIds = new();

    /// <summary>De <see cref="_seatedIds"/>, las que aún están de pie junto al banco.</summary>
    private readonly HashSet<ushort> _approachingIds = new();

    /// <summary>
    /// A qué distancia del centro del banco una compañera de pie hace que la sentada le deje sitio (antes de que se
    /// siente, y no después: pedido del usuario el 02/12/2026). Si se aleja sin sentarse, la sentada vuelve al centro.
    /// </summary>
    private const float ApproachReach = 1.6f;

    /// <summary>
    /// Reparte el banco entre las que están sentadas en él. Mueve a la Hornet local hacia su sitio y cambia la X de las
    /// compañeras sentadas en <paramref name="sampled"/> por la de su sitio, alcanzada también deslizándose.
    /// </summary>
    private void ShareBench(List<(Remote Remote, PlayerSnapshot State)> sampled, float deltaTime) {
        if (_session == null || !SittingOnBench()) {
            _seat = null;
            _seatVelocity = 0f;
            ReleaseSeats(sampled);
            return;
        }

        var position = _hero.transform.position;
        if (_seat == null) {
            _seatedAt = Time.unscaledTime;
        }

        // Recién sentada: el centro sigue a Hornet hasta que el juego la deja quieta en el banco
        if (Time.unscaledTime - _seatedAt < SeatSettle) {
            _seat = new Vector2(position.x, position.y);
            ReleaseSeats(sampled);
            return;
        }

        var seat = _seat.Value;
        _seatedIds.Clear();
        _approachingIds.Clear();
        _seatedIds.Add(_session.LocalId);
        foreach (var (remote, state) in sampled) {
            if (Mathf.Abs(state.Y - seat.y) > 1.5f) {
                continue;
            }

            var distance = Mathf.Abs(state.X - seat.x);
            if (state.AtBench && distance <= BenchReach) {
                _seatedIds.Add(remote.Player.Id);
            } else if (!state.AtBench && distance <= ApproachReach) {
                // Viene a sentarse (o está al lado): se le hace sitio antes, como haría cualquiera
                _seatedIds.Add(remote.Player.Id);
                _approachingIds.Add(remote.Player.Id);
            }
        }

        // Sola: su sitio es el centro (si estaba corrida, vuelve deslizándose)
        var start = seat.x;
        var gap = 0f;
        if (_seatedIds.Count > 1) {
            _seatedIds.Sort();
            (start, gap) = BenchSpread(seat, _seatedIds.Count);
        }

        var target = start + _seatedIds.IndexOf(_session.LocalId) * gap;
        if (Mathf.Abs(position.x - target) > 0.002f) {
            var x = Mathf.SmoothDamp(position.x, target, ref _seatVelocity, SeatSlideTime, SeatSlideSpeed, deltaTime);
            _hero.transform.position = new Vector3(x, position.y, position.z);
        } else {
            _seatVelocity = 0f;
        }

        for (var i = 0; i < sampled.Count; i++) {
            var (remote, state) = sampled[i];
            var index = _seatedIds.Count > 1 ? _seatedIds.IndexOf(remote.Player.Id) : -1;
            // La que se acerca de pie va a su aire: solo se coloca en su sitio una vez sentada
            if (index < 0 || _approachingIds.Contains(remote.Player.Id)) {
                remote.BenchX = null;
                continue;
            }

            // Desde donde se la veía: se desliza hasta su sitio igual que lo hace ella en su PC
            var shown = remote.BenchX ?? state.X;
            shown = Mathf.SmoothDamp(shown, start + index * gap, ref remote.BenchVelocity, SeatSlideTime, SeatSlideSpeed,
                deltaTime);
            remote.BenchX = shown;
            state.X = shown;
            sampled[i] = (remote, state);
        }
    }

    private static void ReleaseSeats(List<(Remote Remote, PlayerSnapshot State)> sampled) {
        foreach (var (remote, _) in sampled) {
            remote.BenchX = null;
            remote.BenchVelocity = 0f;
        }
    }

    /// <summary>Capa «Terrain» (sin crear un array por frame con GetMask); -1 hasta la primera vez.</summary>
    private static int _terrainMask = -1;

    /// <summary>
    /// Dónde se sienta la primera (la de número menor) y cuánto separa a cada una, sin meter a nadie en la pared (hay bancos
    /// en rincones). Si no caben con la separación normal, se juntan; si el banco está pegado a una pared, se corren hacia
    /// el otro lado.
    /// </summary>
    private static (float Start, float Gap) BenchSpread(Vector2 seat, int count) {
        if (_terrainMask == -1) {
            _terrainMask = LayerMask.GetMask("Terrain");
            if (_terrainMask == 0) {
                _terrainMask = 1 << 8;
            }
        }

        var mask = _terrainMask;
        var reach = (count - 1) * BenchGap + 1f;
        var left = Physics2D.Raycast(seat, Vector2.left, reach, mask);
        var right = Physics2D.Raycast(seat, Vector2.right, reach, mask);
        // Un rayo que empieza dentro de un collider (distancia 0) no es una pared al lado
        var minX = (left.collider != null && left.distance > 0.05f ? left.point.x : seat.x - reach) + BenchWallMargin;
        var maxX = (right.collider != null && right.distance > 0.05f ? right.point.x : seat.x + reach) - BenchWallMargin;
        var gap = BenchGap;
        if (count > 1 && maxX - minX < (count - 1) * gap) {
            gap = Mathf.Max(MinBenchGap, (maxX - minX) / (count - 1));
        }

        var span = (count - 1) * gap;
        var start = seat.x - span * 0.5f;
        // Corridas hacia el lado libre si un extremo toca la pared (si no caben ni juntas, centradas)
        if (span <= maxX - minX) {
            start = Mathf.Clamp(start, minX, maxX - span);
        }

        return (start, gap);
    }

    /// <summary>
    /// Si esta Hornet está sentada en un banco: <c>atBench</c> y sin control. <c>atBench</c> solo no basta: el juego puede
    /// dejarlo puesto al salir de la sala sin levantarse, y Hornet se quedaría clavada.
    /// </summary>
    private bool SittingOnBench() => _hero != null && World.BenchSeat.LocalSitting();
}
