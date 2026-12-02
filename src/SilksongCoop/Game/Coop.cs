namespace SilksongCoop.Game;

/// <summary>
/// Lo que otros componentes pueden pedirle al mod: abrir una partida, unirse, salir y ver cómo va. Lo usa el menú; todo
/// pasa por <see cref="CoopRunner"/>.
/// </summary>
public static class Coop {
    /// <summary>Si el mod está activo y listo para abrir partidas.</summary>
    public static bool Ready => CoopRunner.Instance != null;

    /// <summary>Hostea en el puerto dado (por defecto el del mod). Devuelve el código de la partida, o null si no se pudo.</summary>
    public static string Host(string name, int port = CoopRunner.DefaultPort, string roomCode = null) {
        var runner = CoopRunner.Instance;
        return runner != null && runner.Host(name, port, roomCode) ? runner.Session.RoomCode : null;
    }

    /// <summary>Se une a la partida de esa dirección con su código.</summary>
    public static bool Join(string address, int port, string roomCode, string name) =>
        CoopRunner.Instance != null && CoopRunner.Instance.Join(address, port, roomCode, name);

    public static void Leave() => CoopRunner.Instance?.Leave();

    /// <summary>Resumen de la partida: estado, jugadores y en qué sala está cada uno, y lo que se dibuja.</summary>
    public static string Describe() {
        var runner = CoopRunner.Instance;
        if (runner == null) {
            return "mod inactivo";
        }

        var session = runner.Session;
        if (session == null) {
            return runner.Status;
        }

        var players = new System.Text.StringBuilder();
        foreach (var player in session.Players) {
            players.Append($" [{player.Id}{(player.IsLocal ? " local" : string.Empty)} {(player.Scene.Length > 0 ? player.Scene : "-")}" +
                           $"{(player.IsLocal ? string.Empty : $" {player.Ping} ms")}]");
        }

        return $"{runner.Status}; {(session.IsHost ? "host" : "invitado")}; jugadores:{players}; " +
               $"dibujados={runner.Players.VisibleCount} enviados={runner.Players.Sent} recibidos={runner.Players.Received}";
    }

    /// <summary>Posición de la marioneta del jugador remoto <paramref name="id"/> en la sala, si se dibuja.</summary>
    public static bool TryGetPartnerPosition(ushort id, out UnityEngine.Vector3 position) {
        position = default;
        return CoopRunner.Instance != null && CoopRunner.Instance.Players.TryGetAvatarPosition(id, out position);
    }
}
