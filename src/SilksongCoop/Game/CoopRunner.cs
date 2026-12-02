using System;
using System.Collections;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using HarmonyLib;
using SilksongCoop.Game.Players;
using SilksongCoop.Game.World;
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

    /// <summary>Mundos coop: envío del mundo y los personajes entre el host y los demás, y guardado automático.</summary>
    public WorldSync World { get; } = new();

    /// <summary>Tiempo máximo que el host espera el personaje de cada invitado antes de cerrar.</summary>
    private const float CollectTimeout = 4f;

    /// <summary>Se acabó de recoger a los invitados: ya se puede cerrar el juego.</summary>
    private static bool _quitReady;

    /// <summary>Último estado legible de la conexión (para el menú y el registro).</summary>
    public string Status { get; private set; } = "Sin partida";

    /// <summary>Sesión que se cerró desde dentro de su propio Update: se libera al terminar el frame.</summary>
    private GameSession _closing;

    public static void Create(Harmony harmony) {
        if (Instance != null) {
            return;
        }

        var go = new GameObject("SilksongCoop");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<CoopRunner>();
        Instance.Install(harmony);
    }

    private void Install(Harmony harmony) {
        // Lo que crea Hornet fuera de su cuerpo, para el espejo
        try {
            global::SilksongCoop.Game.Players.Visuals.HeroOwnership.Install(harmony);
        } catch (Exception e) {
            Log.Error("La vigilancia de lo que crea Hornet (el espejo no mostrará proyectiles ni efectos sueltos)", e);
        }

        // El host vuelve al menú: antes recoge el personaje de cada invitado
        var returnToMenu = AccessTools.Method(typeof(GameManager), "ReturnToMainMenu");
        if (returnToMenu != null) {
            harmony.Patch(returnToMenu, postfix: new HarmonyMethod(typeof(CoopRunner), nameof(ReturnToMainMenuPostfix)));
        } else {
            Log.Error("No se encontró GameManager.ReturnToMainMenu: al salir, el host no recogerá el personaje de los invitados");
        }

        // Al volver al menú desde un mundo, la sesión termina (el invitado no sigue conectado ni el host abierto)
        CoopSaves.ExitedWorld += () => {
            if (Session != null) {
                Leave();
            }
        };
        World.WorldRejected += reason => {
            Log.Warn($"No se pudo entrar en el mundo del host: {reason}");
            SetStatus(reason);
            _closing = Session;
        };

        // Cerrar el juego siendo host con invitados: se recogen sus personajes, se guarda el mundo y entonces se cierra
        Application.wantsToQuit += () => {
            if (_quitReady || !World.HasGuestsToSave) {
                return true;
            }

            StartCoroutine(CollectGuestsAndQuit());
            return false;
        };
    }

    private static void ReturnToMainMenuPostfix(ref IEnumerator __result) {
        if (Instance != null) {
            __result = Instance.CollectGuestsThen(__result);
        }
    }

    private IEnumerator CollectGuestsThen(IEnumerator next) {
        if (World.HasGuestsToSave) {
            yield return World.CollectGuests(CollectTimeout);
        }

        yield return next;
    }

    private IEnumerator CollectGuestsAndQuit() {
        yield return World.CollectGuests(CollectTimeout);
        if (CoopSaves.IsHostWorld && HeroController.instance != null) {
            GameManager.instance.SaveGame(null);
        }

        _quitReady = true;
        Application.Quit();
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
        var code = roomCode != null ? RoomCode.Normalize(roomCode) : null;
        if (code == null || !RoomCode.IsValid(code)) {
            // Un código mal escrito (o uno viejo guardado en el mundo) dejaba una partida a la que nadie podía unirse
            if (roomCode != null) {
                Log.Warn("El código pedido no es válido: se genera uno nuevo");
            }

            code = RoomCode.Generate();
        }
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
        World.Detach();
        session.Dispose();
        SetStatus("Sin partida");
    }

    private void Wire(GameSession session) {
        Players.Attach(session);
        World.Attach(session);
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

        try {
            CoopSaves.Update();
        } catch (Exception e) {
            Log.Error("Los mundos coop", e);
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
            Players.UpdateOwnership();
        } catch (Exception e) {
            Log.Error("Lo que crea Hornet", e);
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

        try {
            World.Update();
        } catch (Exception e) {
            Log.Error("El guardado del mundo", e);
        }

        if (_closing != null && _closing == Session) {
            _closing = null;
            // Se conserva el motivo (desconexión, mundo rechazado) para que el menú lo muestre
            var reason = Status;
            Leave();
            SetStatus(reason);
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
