using System.Diagnostics;
using UnityEngine;

namespace SilksongCoop.Util;

/// <summary>
/// Lo que mira la sala entera (las listas de <see cref="RoomIndex"/>, que tienen todos sus objetos, también los
/// apagados) se reparte entre cuadros. Al entrar en una sala tocaba a la vez en unos 40 sistemas; juntos eran 40-65 ms de
/// tirón. En un cuadro entra otro mientras no haya pasado <see cref="ShareMs"/> desde el primero; los demás, en el
/// siguiente.
/// </summary>
internal static class RoomWork {
    /// <summary>Lo que pueden sumar en un cuadro (lo que tardan y lo que corre entre medias).</summary>
    private const double ShareMs = 1.0;

    private static int _claimedFrame = -1;
    private static long _firstClaim;

    /// <summary>
    /// true si en este frame todavía cabe otra búsqueda grande (y la apunta) y el índice ya tiene la sala actual; con
    /// false se intenta en el siguiente.
    /// </summary>
    public static bool TryClaim() {
        // Hasta que el índice tenga la sala nueva, mirarla daría la anterior (o nada): se espera, como antes al cargar
        RoomIndex.Touch();
        if (!RoomIndex.Ready) {
            return false;
        }

        var frame = Time.frameCount;
        var now = Stopwatch.GetTimestamp();
        if (frame == _claimedFrame) {
            return (now - _firstClaim) * 1000.0 / Stopwatch.Frequency < ShareMs;
        }

        _claimedFrame = frame;
        _firstClaim = now;
        return true;
    }
}
