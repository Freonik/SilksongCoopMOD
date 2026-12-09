using SilksongCoop.Net;

namespace SilksongCoop.Session;

/// <summary>
/// Cuándo un invitado vuelve a conectarse solo con el host tras perder la conexión. Lógica pura, sin Unity, para probarla
/// fuera del juego. Solo se reintenta lo que puede arreglarse esperando (un corte de red); nunca lo que pide una decisión de
/// alguien: código incorrecto, versión distinta, expulsión o que el host cerrara la partida.
/// </summary>
public static class ReconnectPolicy {
    /// <summary>Intentos antes de rendirse.</summary>
    public const int MaxAttempts = 12;

    /// <summary>Segundos entre el comienzo de un intento y el del siguiente (como mínimo: un intento puede tardar más).</summary>
    public const float IntervalSeconds = 5f;

    /// <summary>Cuánto se espera, como mucho, a que el invitado esté en el título para el primer intento.</summary>
    public const float MenuWaitSeconds = 60f;

    /// <summary>
    /// Si se empieza a reintentar tras este corte: solo si el invitado ya estaba dentro de la partida y se cortó por tiempo
    /// (dejaron de llegar paquetes).
    /// </summary>
    public static bool ShouldStart(DisconnectReason reason, bool wasInside) =>
        wasInside && reason == DisconnectReason.Timeout;

    /// <summary>
    /// Si, tras un intento fallido con este motivo, se sigue con otro. El tiempo agotado es el host aún sin responder (o
    /// sin red). «Llena» también se reintenta: la conexión vieja del propio invitado sigue ocupando su sitio en el host hasta
    /// que este la da por muerta (<see cref="NetConstants.TimeoutSeconds"/>).
    /// </summary>
    public static bool ShouldContinue(DisconnectReason reason, int attemptsDone) =>
        attemptsDone < MaxAttempts && reason is DisconnectReason.Timeout or DisconnectReason.Full;
}
