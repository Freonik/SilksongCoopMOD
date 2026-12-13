using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace SilksongCoop.Net;

/// <summary>
/// Arrays grandes reutilizados (partes de skin recibidas, leídas de la caché o empaquetadas, y hojas ya decodificadas). Cada
/// array nuevo de decenas de MB empujaba al recolector de Unity a una limpieza entera de 100-150 ms que congelaba el juego;
/// devueltos aquí, la siguiente parte usa los mismos y no se crea basura. Lo que sobra se suelta tras un rato sin uso.
/// Seguro entre hilos.
/// </summary>
public static class LargeBuffers {
    /// <summary>Los tamaños se redondean a esto: una parte de 64,0 MB y otra de 64,1 MB usan el mismo array.</summary>
    private const int Granularity = 4 * 1024 * 1024;

    /// <summary>Lo más que se guarda sin usar (lo demás se suelta al devolverlo).</summary>
    private const long MaxIdleBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Sin pedir nada durante este rato, se suelta todo lo guardado (unos 200 MB tras cargar una skin). Con 30 s, volver a
    /// ponerse una skin al rato creaba otra vez unos 300 MB de arrays y el juego hacía una limpieza de memoria.
    /// </summary>
    private const double IdleSeconds = 300;

    private static readonly object Lock = new();
    private static readonly List<byte[]> Free = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static long _freeBytes;
    private static double _lastRent;
    private static long _allocated;
    private static long _reused;
    private static long _outstanding;
    private static long _peakOutstanding;

    /// <summary>Un array de al menos <paramref name="length"/> bytes (puede ser más largo: quien lo usa lleva su longitud).</summary>
    public static byte[] Rent(int length) {
        if (length < 0) {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        // Lo pequeño no merece guardarse (ni redondearse a 4 MB)
        if (length < Granularity) {
            return new byte[length];
        }

        lock (Lock) {
            _lastRent = Clock.Elapsed.TotalSeconds;
            _outstanding++;
            _peakOutstanding = Math.Max(_peakOutstanding, _outstanding);
            // El más pequeño que sirva, sin pasar del doble (un array de 128 MB no se gasta en una hoja de 16)
            var best = -1;
            for (var i = 0; i < Free.Count; i++) {
                var size = Free[i].Length;
                if (size >= length && size <= Math.Max((long) length * 2, Granularity) &&
                    (best < 0 || size < Free[best].Length)) {
                    best = i;
                }
            }

            if (best >= 0) {
                var found = Free[best];
                Free.RemoveAt(best);
                _freeBytes -= found.Length;
                _reused++;
                return found;
            }

            _allocated++;
        }

        var rounded = (long) (length + Granularity - 1) / Granularity * Granularity;
        return new byte[(int) Math.Min(int.MaxValue - 64, Math.Max(rounded, length))];
    }

    /// <summary>Devuelve un array pedido con <see cref="Rent"/>. Devolver el mismo dos veces no lo duplica.</summary>
    public static void Return(byte[] array) {
        if (array == null || array.Length < Granularity) {
            return;
        }

        lock (Lock) {
            foreach (var free in Free) {
                if (ReferenceEquals(free, array)) {
                    return;
                }
            }

            _outstanding--;
            if (_freeBytes + array.Length > MaxIdleBytes) {
                return;
            }

            Free.Add(array);
            _freeBytes += array.Length;
        }
    }

    /// <summary>Suelta lo guardado si hace rato que no se pide nada (se llama de vez en cuando desde el hilo principal).</summary>
    public static void TrimIdle() {
        lock (Lock) {
            if (Free.Count > 0 && Clock.Elapsed.TotalSeconds - _lastRent > IdleSeconds) {
                Free.Clear();
                _freeBytes = 0;
            }
        }
    }

    /// <summary>Para el diagnóstico: arrays creados, reutilizados y MB guardados ahora.</summary>
    public static string Describe() {
        lock (Lock) {
            return $"creados={_allocated} reutilizados={_reused} prestados={_outstanding} (máx. {_peakOutstanding}) " +
                   $"guardados={_freeBytes / 1048576} MB";
        }
    }
}

/// <summary>
/// Un array de <see cref="LargeBuffers"/> con varios dueños a la vez (quien la comprueba, quien la guarda en disco, cada
/// envío). Cada dueño llama a <see cref="Release"/> una vez al acabar; con el último, el array vuelve al grupo. Nadie lo
/// escribe después de entregarlo: solo se lee.
/// </summary>
public sealed class SharedBuffer {
    private int _owners = 1;

    public SharedBuffer(byte[] data, int length) {
        if (data == null || length < 0 || length > data.Length) {
            throw new ArgumentException("Búfer compartido no válido");
        }

        Data = data;
        Length = length;
    }

    public byte[] Data { get; }

    /// <summary>Bytes válidos (el array puede ser más largo).</summary>
    public int Length { get; }

    /// <summary>Un dueño más; ese dueño llamará a <see cref="Release"/>.</summary>
    public SharedBuffer Share() {
        Interlocked.Increment(ref _owners);
        return this;
    }

    /// <summary>Un dueño menos. Con un dueño de más que suelta dos veces, el array no vuelve al grupo (se pierde y ya).</summary>
    public void Release() {
        var left = Interlocked.Decrement(ref _owners);
        if (left == 0) {
            LargeBuffers.Return(Data);
        }
    }
}
