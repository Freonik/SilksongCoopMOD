using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SilksongCoop.Net.Transport;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Steam;

/// <summary>Cómo acabó el intento de entrar en una sala de Steam.</summary>
public enum LobbyJoinResult {
    Ok,

    /// <summary>La sala ya no existe (el host cerró la partida).</summary>
    Gone,

    /// <summary>Es privada y no hay invitación a la sala («Solo invitados»).</summary>
    NotAllowed,

    Full,
    Failed
}

/// <summary>Un amigo de Steam con una partida abierta (en una sala de Steam).</summary>
public sealed class SteamFriendGame {
    /// <summary>Su nombre en Steam. Solo se enseña en pantalla: no va al registro ni a la red.</summary>
    public string Name;

    public ulong Lobby;
}

/// <summary>
/// Lo que el mod usa de Steam: mensajes entre cuentas (para la conexión), salas solo para amigos (para encontrar la
/// partida y unirse) e invitaciones. Hay una implementación con el Steamworks del juego y el plugin de prueba puede
/// inyectar otra local (<see cref="SteamLink.UsePlatform"/>). Steam solo transporta: los mensajes del mod van cifrados
/// con el código de la partida igual que por UDP.
/// </summary>
public interface ISteamPlatform : IPeerNetwork, IDisposable {
    /// <summary>La cuenta de este jugador (su SteamID).</summary>
    ulong LocalId { get; }

    /// <summary>La sala de Steam en la que está (0: ninguna).</summary>
    ulong Lobby { get; }

    /// <summary>
    /// Crea una sala de hasta 4: solo para amigos (la ven y entran con «Unirse») o privada (solo entra quien recibe una
    /// invitación). <paramref name="done"/> recibe su id (0 si falló).
    /// </summary>
    void CreateLobby(bool friendsCanJoin, Action<ulong> done);

    /// <summary>Entra en esa sala. <paramref name="done"/> dice si se pudo, y si no, por qué.</summary>
    void JoinLobby(ulong lobby, Action<LobbyJoinResult> done);

    void LeaveLobby();

    /// <summary>Guarda un dato en la sala (solo su dueño). Los que entran lo leen con <see cref="GetLobbyData"/>.</summary>
    void SetLobbyData(string key, string value);

    /// <summary>
    /// La presencia que ven los amigos: un texto (<c>status</c>, en la ficha del juego) y el grupo de la partida
    /// (<c>steam_player_group</c> y su tamaño, que juntan en la lista a los que juegan juntos). Null o vacío la quita.
    /// </summary>
    void SetPresence(string status, string group, int groupSize);

    /// <summary>Un dato de la sala en la que está (vacío si no lo tiene).</summary>
    string GetLobbyData(string key);

    /// <summary>Abre el panel de Steam para invitar a amigos a la sala.</summary>
    void OpenInviteDialog();

    /// <summary>Amigos que juegan a Silksong con una sala abierta.</summary>
    List<SteamFriendGame> FriendGames();

    /// <summary>Acepta los mensajes de esa cuenta aunque no sea amiga ni esté en la sala (el host al que se une).</summary>
    void Expect(ulong peer);

    /// <summary>El jugador aceptó una invitación o pulsó «Unirse» en Steam: id de la sala.</summary>
    event Action<ulong> JoinRequested;

    /// <summary>Una vez por frame.</summary>
    void Update();
}

/// <summary>
/// Acceso a Steam. Con el juego de Steam se usa el Steamworks.NET que trae el juego (ya iniciado por él); en la versión
/// de GOG, o sin el cliente de Steam abierto, no hay Steam y todo sigue por dirección y código. Steam es una opción más,
/// nunca un requisito.
/// </summary>
public static class SteamLink {
    /// <summary>Intentos de abrir Steam antes de darlo por no disponible (el juego lo inicia unos instantes después de cargar el mod).</summary>
    private const int MaxAttempts = 12;

    private const float RetrySeconds = 5f;

    private static ISteamPlatform _platform;
    private static bool _decided;
    private static int _attempts;
    private static float _nextTry;

    /// <summary>La conexión con Steam, o null si no hay.</summary>
    public static ISteamPlatform Platform {
        get {
            Resolve();
            return _platform;
        }
    }

    public static bool Available => Platform != null;

    /// <summary>La plataforma ya abierta, sin intentar abrirla (para limpiar al salir: no hay por qué buscar Steam entonces).</summary>
    public static ISteamPlatform Current => _platform;

    /// <summary>
    /// Punto de inyección para las pruebas: usa esta plataforma en vez de la de Steam (la cierra si ya había otra). El plugin
    /// de prueba le pasa una local, sin Steam. Con null se vuelve a buscar la real.
    /// </summary>
    public static void UsePlatform(ISteamPlatform platform) {
        var old = _platform;
        _platform = platform;
        _decided = platform != null;
        _attempts = 0;
        _nextTry = 0f;
        try {
            old?.Dispose();
        } catch (Exception e) {
            Log.Warn($"No se pudo cerrar la plataforma de Steam anterior: {e.Message}");
        }

        if (platform != null) {
            Log.Info($"Steam: plataforma inyectada ({platform.GetType().Name})");
        }
    }

    /// <summary>Si Steam ya se resolvió (hay plataforma o se descartó): el registro de arranque no se repite.</summary>
    private static void Resolve() {
        if (_decided) {
            return;
        }

        var now = Time.unscaledTime;
        if (now < _nextTry) {
            return;
        }

        _attempts++;
        var platform = TryReal(out var retry);
        if (platform != null) {
            _platform = platform;
            _decided = true;
            // Sin nombres ni ID de Steam: solo si hay y cuál se usa
            Log.Info("Steam disponible: plataforma Steamworks del juego (salas e invitaciones activas)");
        } else if (!retry || _attempts >= MaxAttempts) {
            _decided = true;
            Log.Info("Steam no disponible: la partida es solo por dirección y código");
        } else {
            _nextTry = now + RetrySeconds;
        }
    }

    private static ISteamPlatform TryReal(out bool retry) {
        retry = false;
        try {
            return CreateReal(out retry);
        } catch (Exception e) {
            // Sin el ensamblado o la librería nativa de Steamworks (versión de GOG) falla aquí, al compilar CreateReal
            Log.Info($"Steam no disponible ({e.GetType().Name}): solo conexión por dirección y código");
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ISteamPlatform CreateReal(out bool retry) => SteamworksPlatform.TryCreate(out retry);
}
