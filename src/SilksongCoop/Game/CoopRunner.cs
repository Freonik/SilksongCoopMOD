using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Net.Transport;
using SilksongCoop.Plugin;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game;

/// <summary>
/// Lleva la partida en marcha: abre y cierra la sesión, sigue la sala local y, cada frame, envía el estado de Hornet,
/// actualiza la red y dibuja a los compañeros. Vive en un objeto que no se destruye al cambiar de sala.
/// </summary>
internal sealed class CoopRunner : MonoBehaviour {
    /// <summary>Puerto por defecto para hostear (distinto del de HKMultiplayer, para poder tener los dos).</summary>
    public const int DefaultPort = 26960;

    /// <summary>Un frame más largo que esto queda en el registro (carga lenta, ventana congelada).</summary>
    private const float LongFrameSeconds = 1.5f;

    public static CoopRunner Instance { get; private set; }

    public GameSession Session { get; private set; }

    public PlayerSync Players { get; } = new();

    /// <summary>Último estado legible de la conexión (para el menú y el registro).</summary>
    public string Status { get; private set; } = "Sin partida";

    /// <summary>Sesión que se cerró desde dentro de su propio Update: se libera al terminar el frame.</summary>
    private GameSession _closing;

    public static void Create() {
        if (Instance != null) {
            return;
        }

        var go = new GameObject("SilksongCoop");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<CoopRunner>();
    }

    // =====================================================================================================
    // Abrir y cerrar
    // =====================================================================================================

    /// <summary>Hostea en <paramref name="port"/>. Con <paramref name="roomCode"/> nulo se genera uno al azar.</summary>
    public bool Host(string name, int port, string roomCode = null) {
        Leave();
        UdpTransport udp;
        try {
            udp = new UdpTransport(port, new BufferPool(NetConstants.MaxDatagramSize));
        } catch (SocketException e) {
            SetStatus($"No se pudo abrir el puerto {port}: {e.Message}");
            return false;
        }

        udp.Error += message => Log.Warn($"Red: {message}");
        var code = roomCode != null ? RoomCode.Normalize(roomCode) : RoomCode.Generate();
        Session = GameSession.Host(udp, code, GameSession.CleanName(name), CurrentScene(), CoopPlugin.ModVersion, Log.Info,
            threaded: true);
        Wire(Session);
        // Sin el código: el registro lo adjunta el jugador a los issues
        SetStatus($"Partida abierta en el puerto {port}");
        return true;
    }

    /// <summary>Se une a la partida de <paramref name="address"/>.</summary>
    public bool Join(string address, int port, string roomCode, string name) {
        Leave();
        var code = RoomCode.Normalize(roomCode ?? string.Empty);
        if (!RoomCode.IsValid(code)) {
            SetStatus("El código no es válido: son 8 letras o números, como ABCD-EFGH");
            return false;
        }

        IPAddress ip;
        try {
            ip = IPAddress.TryParse(address.Trim(), out var parsed)
                ? parsed
                : Dns.GetHostAddresses(address.Trim()).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        } catch (SocketException) {
            ip = null;
        }

        if (ip == null) {
            SetStatus("No se encontró esa dirección");
            return false;
        }

        UdpTransport transport;
        try {
            transport = new UdpTransport(0);
        } catch (SocketException e) {
            SetStatus($"No se pudo abrir la red: {e.Message}");
            return false;
        }

        transport.Error += message => Log.Warn($"Red: {message}");
        Session = GameSession.Join(transport, new IPEndPoint(ip, port), code, GameSession.CleanName(name),
            CoopPlugin.ModVersion, Log.Info, threaded: true);
        Wire(Session);
        // Sin la IP: el estado va al registro
        SetStatus("Conectando con el host...");
        return true;
    }

    /// <summary>Sale de la partida (si hay una).</summary>
    public void Leave() {
        var session = Session;
        if (session == null) {
            return;
        }

        Session = null;
        Players.Detach();
        session.Dispose();
        SetStatus("Sin partida");
    }

    private void Wire(GameSession session) {
        Players.Attach(session);
        session.Connected += () => SetStatus($"Conectado como jugador {session.LocalId}");
        session.Disconnected += reason => {
            if (Session != session) {
                return;
            }

            // Llega desde dentro de session.Update(): se cierra al terminar el frame de red
            _closing = session;
            SetStatus(DescribeDisconnect(reason));
        };
        session.PlayerJoined += player => {
            if (!player.IsLocal) {
                Log.Info($"Entró el jugador {player.Id}");
            }
        };
        session.PlayerLeft += player => Log.Info($"Salió el jugador {player.Id}");
        session.PlayerSceneChanged += player => {
            if (!player.IsLocal) {
                Log.Info($"Jugador {player.Id} en {(player.Scene.Length > 0 ? player.Scene : "(cargando)")}");
            }
        };
    }

    private static string DescribeDisconnect(DisconnectReason reason) => reason switch {
        DisconnectReason.Timeout => "Se perdió la conexión con la partida",
        DisconnectReason.WrongCode => "El código no es el de la partida",
        DisconnectReason.VersionMismatch => "El host usa otra versión del mod",
        DisconnectReason.Full => "La partida está llena",
        DisconnectReason.Kicked => "El host te sacó de la partida",
        DisconnectReason.Rejected => "El host rechazó la conexión",
        _ => "La partida se cerró"
    };

    private void SetStatus(string status) {
        Status = status;
        Log.Info(status);
    }

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    /// <summary>Sala en la que se está jugando, o vacía (menú, cinemática, cargando).</summary>
    public static string CurrentScene() {
        var gm = GameManager.instance;
        if (gm == null || HeroController.instance == null || !gm.IsGameplayScene() || gm.IsInSceneTransition) {
            return string.Empty;
        }

        return gm.sceneName ?? string.Empty;
    }

    private void Update() {
        // El botón «Multijugador» del título: se añade en cuanto el menú principal existe (y se rehace si el juego lo recrea)
        try {
            UI.MultiplayerMenu.EnsureInstalled();
        } catch (Exception e) {
            Log.Error("El menú Multijugador", e);
        }
    }

    private void LateUpdate() {
        var session = Session;
        if (session == null) {
            return;
        }

        var scene = CurrentScene();
        if (Time.unscaledDeltaTime > LongFrameSeconds) {
            Log.Warn($"El juego estuvo parado {Time.unscaledDeltaTime:0.0} s (sala {(scene.Length > 0 ? scene : "cargando")})");
        }

        // En bloques: un fallo en una parte no salta las demás (sin red un frame, el otro extremo podría cortar)
        try {
            session.SetLocalScene(scene);
            Players.SetLocalScene(scene);
        } catch (Exception e) {
            Log.Error("La sala local", e);
        }

        try {
            Players.SendLocalState(Time.unscaledTimeAsDouble);
        } catch (Exception e) {
            Log.Error("El estado local", e);
        }

        try {
            session.Update();
        } catch (Exception e) {
            Log.Error("La red", e);
        }

        try {
            Players.UpdateAvatars();
        } catch (Exception e) {
            Log.Error("Los compañeros", e);
        }

        if (_closing != null && _closing == Session) {
            _closing = null;
            Leave();
        }
    }

    private void OnApplicationQuit() => Leave();

    private void OnDestroy() {
        Leave();
        if (Instance == this) {
            Instance = null;
        }
    }
}
