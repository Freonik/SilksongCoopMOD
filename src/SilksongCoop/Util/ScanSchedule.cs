using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilksongCoop.Util;

/// <summary>
/// Cuándo volver a recorrer la sala buscando componentes: pronto al entrar y luego cada vez menos. Recorrer todos los
/// objetos de la escena (<c>FindObjectsByType</c> con los apagados) cuesta de 5 a 20 ms en salas grandes como Bay_01, y
/// varias búsquedas cada 2 s caían en el mismo frame: un tirón fijo cada 2 s.
/// <para>
/// Se vuelve a empezar solo si el dueño dejó de preguntar unos frames (una carga de sala, aunque sea la misma, o el juego
/// fuera de partida), si se cargó otra escena (las que se suman a la sala, como <c>Bay_01_boss</c>), o con
/// <see cref="Restart"/>. <c>offset</c> separa a cada usuario de los demás para que no busquen en
/// el mismo frame.
/// </para>
/// </summary>
internal sealed class ScanSchedule {
    /// <summary>Esperas tras entrar: la primera búsqueda y las siguientes, para lo que aparece al cargar del todo.</summary>
    private static readonly float[] Delays = { 0.5f, 1.5f, 3f, 5f };

    /// <summary>
    /// Después, una búsqueda de vez en cuando por lo que se crea más tarde. Lo buscado es de la sala y casi siempre ya
    /// está al cargar (también lo apagado), y una recarga vuelve a empezar: basta una por minuto.
    /// </summary>
    private const float SteadySeconds = 60f;

    private readonly float _offset;
    private int _step;
    private float _next;
    private int _lastFrame = -10;

    /// <summary>Escenas cargadas desde que se usa esto (también las que se suman a la sala).</summary>
    private static int _loads;

    private int _loadsSeen;

    static ScanSchedule() {
        SceneManager.sceneLoaded += (_, _) => _loads++;
    }

    public ScanSchedule(float offset) {
        _offset = offset;
    }

    /// <summary>Vuelve a empezar como al entrar en la sala.</summary>
    public void Restart() {
        _step = 0;
        _next = Time.unscaledTime + Delays[0] + _offset;
    }

    /// <summary>Que la próxima búsqueda sea ya (algo de lo encontrado desapareció).</summary>
    public void Soon() {
        _next = Mathf.Min(_next, Time.unscaledTime);
    }

    /// <summary>Llamar cada frame en que se podría buscar: true si toca buscar ahora.</summary>
    public bool Due() {
        var frame = Time.frameCount;
        if (frame - _lastFrame > 2 || _loads != _loadsSeen) {
            _loadsSeen = _loads;
            Restart();
        }

        _lastFrame = frame;
        var now = Time.unscaledTime;
        if (now < _next || !RoomWork.TryClaim()) {
            return false;
        }

        _step++;
        _next = now + (_step < Delays.Length ? Delays[_step] : SteadySeconds);
        return true;
    }
}
