using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilksongCoop.Util;

/// <summary>
/// Cuándo volver a mirar lo que hay en la sala: cada vez que <see cref="RoomIndex"/> termina un recorrido (pronto al
/// entrar y luego cada minuto). Antes cada sistema recorría la escena con <c>FindObjectsByType</c> por su cuenta, de 7 a
/// 10 ms cada vez; ahora lee las listas del índice, y los que tocan en el mismo recorrido se reparten en cuadros
/// distintos con <see cref="RoomWork"/>.
/// <para>
/// Se vuelve a empezar (y se mira enseguida lo que ya tenga el índice de esta sala) si el dueño dejó de preguntar unos
/// frames (una carga de sala, aunque sea la misma, o el juego fuera de partida), si se cargó otra escena (las que se suman
/// a la sala, como <c>Bay_01_boss</c>), o con <see cref="Restart"/>.
/// </para>
/// </summary>
internal sealed class ScanSchedule {
    private int _lastFrame = -10;

    /// <summary>La generación del índice que ya se miró; -1 para mirar la que haya.</summary>
    private int _seen = -1;

    /// <summary>Escenas cargadas desde que se usa esto (también las que se suman a la sala).</summary>
    private static int _loads;

    private int _loadsSeen;

    static ScanSchedule() {
        SceneManager.sceneLoaded += (_, _) => _loads++;
    }

    /// <param name="offset">Ya no se usa: el reparto entre cuadros lo hace <see cref="RoomWork"/>.</param>
    public ScanSchedule(float offset) {
    }

    /// <summary>Vuelve a empezar como al entrar en la sala.</summary>
    public void Restart() {
        _seen = -1;
    }

    /// <summary>Que el índice vuelva a recorrer la sala pronto (algo de lo encontrado desapareció o falta algo).</summary>
    public void Soon() {
        RoomIndex.Soon();
    }

    /// <summary>Llamar cada frame en que se podría buscar: true si hay un recorrido nuevo del índice que mirar.</summary>
    public bool Due() {
        var frame = Time.frameCount;
        if (frame - _lastFrame > 2 || _loads != _loadsSeen) {
            _loadsSeen = _loads;
            Restart();
        }

        _lastFrame = frame;
        RoomIndex.Touch();
        if (!RoomIndex.Ready || RoomIndex.Generation == _seen || !RoomWork.TryClaim()) {
            return false;
        }

        _seen = RoomIndex.Generation;
        return true;
    }
}
