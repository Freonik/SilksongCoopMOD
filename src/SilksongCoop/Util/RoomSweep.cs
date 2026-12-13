using System;
using System.Diagnostics;
using UnityEngine;

namespace SilksongCoop.Util;

/// <summary>
/// Recorre una lista de <see cref="RoomIndex"/> a trozos, como mucho <c>budgetMs</c> por cuadro, para lo que mira cada
/// componente con calma (los estados y acciones de cada FSM, por ejemplo): en un solo cuadro eso eran 10–18 ms en salas
/// con muchas FSM. Si el índice publica otro recorrido a mitad, se sigue en la lista nueva desde el principio; quien la
/// usa debe saltarse lo que ya vio (como hacía al buscar otra vez).
/// </summary>
internal sealed class RoomSweep<T> where T : Component {
    private readonly Action<T> _visit;
    private readonly double _budgetMs;
    private int _cursor;
    private int _generation;
    private int _frames;
    private double _worstMs;

    public RoomSweep(Action<T> visit, double budgetMs = 1.5) {
        _visit = visit;
        _budgetMs = budgetMs;
    }

    /// <summary>Si hay un recorrido a medias.</summary>
    public bool Running { get; private set; }

    /// <summary>Cuadros que llevó el último recorrido y lo más que tardó en uno (para el registro).</summary>
    public string Cost => $"{_frames} cuadros, máx. {_worstMs:0.0} ms";

    /// <summary>Empieza desde el principio de la lista.</summary>
    public void Begin() {
        _cursor = 0;
        _generation = RoomIndex.Generation;
        _frames = 0;
        _worstMs = 0;
        Running = true;
    }

    /// <summary>Para el recorrido (también desde la visita, al encontrar lo buscado).</summary>
    public void Stop() => Running = false;

    /// <summary>Un trozo: visita componentes hasta gastar el presupuesto. true cuando termina la lista.</summary>
    public bool Step() {
        if (!Running) {
            return false;
        }

        var start = Stopwatch.GetTimestamp();
        var limit = start + (long) (_budgetMs * Stopwatch.Frequency / 1000.0);
        var all = RoomIndex.All<T>();
        if (RoomIndex.Generation != _generation) {
            _generation = RoomIndex.Generation;
            _cursor = 0;
        }

        var finished = true;
        while (_cursor < all.Count) {
            var item = all[_cursor++];
            if (item != null) {
                _visit(item);
            }

            // Quien visita puede parar al encontrar lo que buscaba
            if (!Running) {
                finished = false;
                break;
            }

            if (Stopwatch.GetTimestamp() > limit) {
                finished = _cursor >= all.Count;
                break;
            }
        }

        _frames++;
        _worstMs = Math.Max(_worstMs, (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
        if (finished) {
            Running = false;
        }

        return finished;
    }
}
