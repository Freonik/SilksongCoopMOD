using SilksongCoop.Net;
using SilksongCoop.Session;

namespace SilksongCoop.Tests;

/// <summary>Cuándo el invitado reintenta la conexión solo y cuándo se rinde.</summary>
public static partial class Program {
    private static void RunReconnectTests() {
        Run("Reconexión: solo se empieza tras un corte por tiempo de quien ya estaba dentro", ReconnectStartsOnlyOnTimeout);
        Run("Reconexión: los intentos siguen con tiempo agotado o partida llena y paran con el resto o a los 12", ReconnectContinuesOnlyWhenFixable);
    }

    private static void ReconnectStartsOnlyOnTimeout() {
        Assert(ReconnectPolicy.ShouldStart(DisconnectReason.Timeout, true), "un corte por tiempo estando dentro debe reintentar");
        Assert(!ReconnectPolicy.ShouldStart(DisconnectReason.Timeout, false), "sin haber entrado nunca no se reintenta");
        foreach (var reason in new[] {
                     DisconnectReason.Closed, DisconnectReason.WrongCode, DisconnectReason.VersionMismatch,
                     DisconnectReason.Full, DisconnectReason.Rejected, DisconnectReason.Kicked
                 }) {
            Assert(!ReconnectPolicy.ShouldStart(reason, true), $"{reason} no debe reintentar");
        }
    }

    private static void ReconnectContinuesOnlyWhenFixable() {
        Assert(ReconnectPolicy.ShouldContinue(DisconnectReason.Timeout, 1), "tiempo agotado: otro intento");
        Assert(ReconnectPolicy.ShouldContinue(DisconnectReason.Full, 5), "llena (sitio viejo aún ocupado): otro intento");
        Assert(ReconnectPolicy.ShouldContinue(DisconnectReason.Timeout, ReconnectPolicy.MaxAttempts - 1), "el intento 12 aún se hace");
        Assert(!ReconnectPolicy.ShouldContinue(DisconnectReason.Timeout, ReconnectPolicy.MaxAttempts), "tras el 12 se rinde");
        foreach (var reason in new[] {
                     DisconnectReason.Closed, DisconnectReason.WrongCode, DisconnectReason.VersionMismatch,
                     DisconnectReason.Rejected, DisconnectReason.Kicked
                 }) {
            Assert(!ReconnectPolicy.ShouldContinue(reason, 1), $"{reason} no tiene arreglo esperando");
        }
    }
}
