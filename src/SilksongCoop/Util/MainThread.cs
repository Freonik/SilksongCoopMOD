using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace SilksongCoop.Util;

/// <summary>
/// Trabajo pesado fuera del hilo del juego y su final de vuelta en él. Lo que solo es texto (JSON, comprimir) se hace en
/// otro hilo con <see cref="Run"/>; lo que toca Unity, la partida o la red se encola con <see cref="Post"/> y corre en el
/// siguiente cuadro (<see cref="Drain"/>, desde el Update del mod).
/// </summary>
internal static class MainThread {
    private static readonly ConcurrentQueue<Action> Queue = new();

    /// <summary>Lo que se hace como mucho por cuadro (el resto, en el siguiente).</summary>
    private const int MaxPerFrame = 16;

    /// <summary>Corre <paramref name="work"/> en otro hilo y después <paramref name="done"/> en el del juego con su resultado.</summary>
    public static void Run<T>(string what, Func<T> work, Action<T> done) {
        Task.Run(() => {
            T result;
            try {
                result = work();
            } catch (Exception e) {
                Post(() => Log.Warn($"{what}: falló en segundo plano ({e.GetType().Name}: {e.Message})"));
                return;
            }

            Post(() => done(result));
        });
    }

    public static void Post(Action action) {
        if (action != null) {
            Queue.Enqueue(action);
        }
    }

    /// <summary>Cada cuadro, en el hilo del juego.</summary>
    public static void Drain() {
        for (var i = 0; i < MaxPerFrame && Queue.TryDequeue(out var action); i++) {
            try {
                action();
            } catch (Exception e) {
                Log.Error("Un trabajo que volvía de segundo plano", e);
            }
        }
    }
}
