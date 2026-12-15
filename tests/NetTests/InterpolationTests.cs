using System;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Game.Players;

namespace SilksongCoop.Tests;

/// <summary>
/// Pruebas del búfer de interpolación con tiempo simulado (sin esperar de verdad): un jugador corre a velocidad
/// constante enviando su estado a 60 Hz y el otro lo dibuja a otra frecuencia de frames, con latencia, variación y
/// pérdida. Se mide si el movimiento en pantalla es continuo.
/// </summary>
public static partial class Program {
    private static void RunInterpolationTests() {
        Run("Interpolación: suave en LAN (144 fps, 2-8 ms de variación)", () => InterpolationSmooth(0.004, 0.006, 0, 144));
        Run("Interpolación: suave con 30 ms de variación y 5% de pérdida", () => InterpolationSmooth(0.04, 0.03, 0.05, 144));
        Run("Interpolación: suave a 60 fps con frames irregulares", () => InterpolationSmooth(0.01, 0.01, 0.02, 60, 0.4));
        Run("Interpolación: un salto (cambio de puerta) no se interpola", InterpolationTeleport);
        Run("Interpolación: un salto como último estado se aplica sin esperar a otro", InterpolationTeleportLast);
        Run("Interpolación: desordenados y repetidos", InterpolationOutOfOrder);
        Run("Interpolación: un enemigo quieto que vuelve a moverse no salta", InterpolationHoldGap);
        Run("Interpolación: un hueco en pleno movimiento no hace volver atrás", InterpolationMovingGap);
        Run("Interpolación: un enemigo que frena de golpe con estados tardíos no se pasa ni vuelve", InterpolationLateStop);
        Run("Interpolación: un enemigo con estados tardíos a menudo no avanza a escalones", InterpolationLateOften);
    }

    /// <summary>
    /// Estados de un enemigo en movimiento que llegan tarde a menudo: el dibujo espera una vez y gana margen, no se para a
    /// cada estado (la cabeza del Cuarto Coro iba a escalones: quieta dos o tres cuadros y un salto).
    /// </summary>
    private static void InterpolationLateOften() {
        var buffer = new SnapshotBuffer(3.5, waitForLate: true);
        var pending = new List<(double Time, PlayerSnapshot State)>();
        float? lastX = null;
        var stalls = 0;
        var lateStalls = 0;
        for (uint tick = 2; tick <= 600; tick += 2) {
            // A 0,5 por tick siempre; uno de cada cinco estados llega 5 ticks tarde
            var late = tick % 10 == 0 ? 5 / 60.0 : 0;
            pending.Add((tick / 60.0 + 0.005 + late, new PlayerSnapshot { Tick = tick, X = tick * 0.5f, Y = 0, Visible = true, SceneHash = 1 }));
            for (var frame = 0; frame < 4; frame++) {
                var now = tick / 60.0 + 0.005 + frame / 120.0;
                pending.Sort((l, r) => l.Time.CompareTo(r.Time));
                while (pending.Count > 0 && pending[0].Time <= now) {
                    buffer.Add(pending[0].State, pending[0].Time, holdGapTicks: 3);
                    pending.RemoveAt(0);
                }

                if (!buffer.Sample(now, out var drawn)) {
                    continue;
                }

                if (lastX is { } previous && Math.Abs(previous - drawn.X) < 0.0001) {
                    stalls++;
                    if (tick > 200) {
                        lateStalls++;
                    }
                }

                lastX = drawn.X;
            }
        }

        // Al principio puede esperar mientras gana margen; después, no
        Assert(lateStalls <= 2, $"se paró {lateStalls} cuadros después de ganar margen ({stalls} en total)");
    }

    /// <summary>
    /// Un enemigo que va rápido y frena en seco (un golpe), con estados que llegan tarde: el dibujo no pasa del sitio donde
    /// paró ni vuelve atrás. Siguiendo la velocidad, se pasaba y volvía (el tirón de la cabeza del Cuarto Coro).
    /// </summary>
    private static void InterpolationLateStop() {
        var buffer = new SnapshotBuffer(3.5, waitForLate: true);
        float? lastX = null;
        var backwards = 0.0;
        var beyond = 0.0;
        var at = string.Empty;
        var pending = new List<(double Time, PlayerSnapshot State)>();
        const float stopX = 94;
        for (uint tick = 2; tick <= 200; tick += 2) {
            // A 1 por tick hasta el tick 94 y quieto después; el remitente se traba justo al frenar: los dos estados
            // siguientes llegan 6 ticks tarde
            var x = Math.Min(tick, 94) * 1f;
            var late = tick is 96 or 98 ? 6 / 60.0 : 0;
            pending.Add((tick / 60.0 + 0.005 + late, new PlayerSnapshot { Tick = tick, X = x, Y = 0, Visible = true, SceneHash = 1 }));
            for (var frame = 0; frame < 4; frame++) {
                var now = tick / 60.0 + 0.005 + frame / 120.0;
                pending.Sort((l, r) => l.Time.CompareTo(r.Time));
                while (pending.Count > 0 && pending[0].Time <= now) {
                    buffer.Add(pending[0].State, pending[0].Time, holdGapTicks: 3);
                    pending.RemoveAt(0);
                }

                if (!buffer.Sample(now, out var drawn)) {
                    continue;
                }

                beyond = Math.Max(beyond, drawn.X - stopX);
                if (lastX is { } previous && previous - drawn.X > backwards) {
                    backwards = previous - drawn.X;
                    at = $"tick {tick} frame {frame}: {previous:0.00} → {drawn.X:0.00}";
                }

                lastX = drawn.X;
            }
        }

        Assert(beyond < 0.01, $"se pasó {beyond:0.00} del sitio donde paró");
        Assert(backwards < 0.01, $"volvió atrás {backwards:0.00} ({at})");
    }

    /// <summary>Un parón del remitente en pleno movimiento (sin estados unos ticks) no es quietud: no se vuelve atrás.</summary>
    private static void InterpolationMovingGap() {
        var buffer = new SnapshotBuffer(3.5);
        float? lastX = null;
        var backwards = 0.0;
        var backAt = string.Empty;
        for (uint tick = 2; tick <= 160; tick += 2) {
            if (tick < 80 || tick > 88) {
                buffer.Add(new PlayerSnapshot { Tick = tick, X = tick * 0.5f, Y = 0, Visible = true, SceneHash = 1 }, tick / 60.0 + 0.005,
                    holdGapTicks: 3);
            }

            for (var frame = 0; frame < 4; frame++) {
                if (buffer.Sample(tick / 60.0 + 0.005 + frame / 120.0, out var drawn)) {
                    if (lastX is { } previous && previous - drawn.X > backwards) {
                        backwards = previous - drawn.X;
                        backAt = $"tick {tick} frame {frame}: {previous:0.00} → {drawn.X:0.00}";
                    }

                    lastX = drawn.X;
                }
            }
        }

        Assert(backwards < 0.05, $"volvió atrás {backwards:0.00} ({backAt})");
    }

    /// <summary>
    /// Un enemigo quieto no manda estados; al moverse otra vez, el primer estado llega tras un hueco largo. Sin rellenar el
    /// hueco, el dibujo recorría casi todo el camino en un cuadro.
    /// </summary>
    private static void InterpolationHoldGap() {
        var buffer = new SnapshotBuffer(2.5);
        var time = 0.0;
        float? lastX = null;
        var worst = 0.0;
        var worstAt = string.Empty;
        // Quieto en x=0 hasta el tick 60 (los últimos estados salen en 58 y 60), luego a 0,5 por tick; a 30 estados por segundo
        for (uint tick = 2; tick <= 160; tick += 2) {
            if (tick > 60 && tick < 100) {
                // Quieto: no se manda nada
            }

            var x = tick <= 100 ? 0f : (tick - 100) * 0.5f;
            if (tick <= 60 || tick >= 102) {
                buffer.Add(new PlayerSnapshot { Tick = tick, X = x, Y = 0, Visible = true, SceneHash = 1 }, tick / 60.0 + 0.005,
                    holdGapTicks: 3);
            }

            // Cuatro frames de 120 fps por estado (cada uno cubre 2 ticks)
            for (var frame = 0; frame < 4; frame++) {
                time = tick / 60.0 + 0.005 + frame / 120.0;
                if (buffer.Sample(time, out var drawn)) {
                    if (lastX is { } previous && Math.Abs(drawn.X - previous) > worst) {
                        worst = Math.Abs(drawn.X - previous);
                        worstAt = $"tick {tick} frame {frame}: {previous:0.00} → {drawn.X:0.00}";
                    }

                    lastX = drawn.X;
                }
            }
        }

        // A 0,5 por tick y 120 fps son 0,25 por frame; un salto de varias unidades es el fallo
        Assert(worst < 0.6, $"salto de {worst:0.00} en un frame al volver a moverse ({worstAt})");
    }

    private sealed class Arrival {
        public double At;
        public PlayerSnapshot State;
    }

    private static void InterpolationSmooth(double latency, double jitter, double loss, double fps, double frameNoise = 0.2) {
        const double speed = 8.3; // velocidad de carrera del caballero, unidades por segundo
        var random = new Random(42);
        var buffer = new SnapshotBuffer();
        var arrivals = new List<Arrival>();
        const double duration = 20;

        // El remitente: un estado por tick; cada uno llega con su latencia (desordenados si la variación es grande)
        for (uint tick = 1; tick <= duration * 60; tick++) {
            if (random.NextDouble() < loss) {
                continue;
            }

            var sentAt = tick / 60.0;
            arrivals.Add(new Arrival {
                At = sentAt + latency + random.NextDouble() * jitter,
                State = new PlayerSnapshot { Tick = tick, X = (float) (speed * sentAt), Y = 10, Visible = true, SceneHash = 1 }
            });
        }

        arrivals.Sort((a, b) => a.At.CompareTo(b.At));

        // El receptor: frames de duración irregular; en cada uno recibe lo llegado y dibuja
        var next = 0;
        var time = 0.0;
        var steps = new List<double>();
        var lags = new List<double>();
        double? lastX = null;
        var backwards = 0;
        while (time < duration) {
            var frame = 1 / fps * (1 + (random.NextDouble() * 2 - 1) * frameNoise);
            time += frame;
            while (next < arrivals.Count && arrivals[next].At <= time) {
                buffer.Add(arrivals[next].State, arrivals[next].At);
                next++;
            }

            if (!buffer.Sample(time, out var state)) {
                continue;
            }

            if (time > 2 && lastX.HasValue) {
                var dx = state.X - lastX.Value;
                if (dx < -1e-4) {
                    backwards++;
                }

                // Error del paso frente al ideal (velocidad × duración de este frame)
                steps.Add((dx - speed * frame) / (speed / fps));
                lags.Add(time - state.X / speed);
            }

            lastX = state.X;
        }

        // Error cuadrático medio del paso, relativo al paso de un frame normal
        var relative = Math.Sqrt(steps.Average(s => s * s));
        var lag = lags.Average() * 1000;
        Console.Write($"[error del paso {relative * 100:0.0}%, atraso medio {lag:0} ms, retraso {buffer.Delay:0.0} ticks] ");
        Assert(backwards == 0, $"{backwards} pasos hacia atrás");
        Assert(relative < 0.05, $"movimiento irregular: {relative * 100:0}%");
        Assert(lag < (latency + jitter) * 1000 + 70, $"demasiado atraso: {lag:0} ms");
    }

    private static void InterpolationTeleport() {
        var buffer = new SnapshotBuffer();
        for (uint tick = 1; tick <= 120; tick++) {
            var x = tick <= 60 ? 0f : 50f;
            buffer.Add(new PlayerSnapshot { Tick = tick, X = x, Y = 0 }, tick / 60.0 + 0.01);
        }

        // Al dibujar alrededor del salto nunca debe salir una posición intermedia
        for (var time = 0.9; time < 1.3; time += 0.002) {
            if (buffer.Sample(time, out var state)) {
                Assert(state.X == 0f || state.X == 50f, $"posición intermedia en el salto: {state.X}");
            }
        }
    }

    /// <summary>
    /// Un enemigo que salta a su escondite y se oculta deja de enviar (no cambia): el salto es el último estado que llega.
    /// Pasado su momento hay que dibujarlo ya, no quedarse con el de antes del salto.
    /// </summary>
    private static void InterpolationTeleportLast() {
        var buffer = new SnapshotBuffer();
        for (uint tick = 1; tick <= 60; tick++) {
            buffer.Add(new PlayerSnapshot { Tick = tick, X = 0f, Y = 0f, Visible = true }, tick / 60.0 + 0.01);
        }

        buffer.Add(new PlayerSnapshot { Tick = 61, X = 50f, Y = 0f, Visible = false }, 61 / 60.0 + 0.01);
        PlayerSnapshot state = default;
        for (var time = 0.9; time < 2.5; time += 0.004) {
            buffer.Sample(time, out state);
        }

        Assert(state.X == 50f && !state.Visible, $"se quedó antes del salto: x={state.X} visible={state.Visible}");
    }

    private static void InterpolationOutOfOrder() {
        var buffer = new SnapshotBuffer();
        uint[] order = { 1, 3, 2, 2, 5, 4, 4, 6 };
        foreach (var tick in order) {
            buffer.Add(new PlayerSnapshot { Tick = tick, X = tick }, 0.1 + tick / 60.0);
        }

        Assert(buffer.Count == 6, $"esperados 6 estados distintos, hay {buffer.Count}");
        double last = -1;
        for (var time = 0.1; time < 0.3; time += 0.004) {
            if (buffer.Sample(time, out var state)) {
                Assert(state.X >= last - 1e-5, "retrocedió");
                last = state.X;
            }
        }
    }
}
