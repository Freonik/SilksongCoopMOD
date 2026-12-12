using UnityEngine;

namespace SilksongCoop.Util;

/// <summary>
/// Las búsquedas grandes de una sala (recorren todos sus objetos, también los apagados) van de una en una por frame. Al
/// entrar en una sala coincidían varias, medio segundo después de cargarla (enemigos, charlas, cerraduras, escenas), y
/// juntas eran 40-65 ms de tirón; repartidas, cada frame lleva una.
/// </summary>
internal static class RoomWork {
    private static int _claimedFrame = -1;

    /// <summary>
    /// true si en este frame todavía no corrió otra búsqueda grande (y la apunta); con false se intenta en el siguiente.
    /// </summary>
    public static bool TryClaim() {
        var frame = Time.frameCount;
        if (frame == _claimedFrame) {
            return false;
        }

        _claimedFrame = frame;
        return true;
    }
}
