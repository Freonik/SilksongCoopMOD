using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using SilksongCoop.Net;
using SilksongCoop.Net.Transport;

namespace SilksongCoop.Session;

/// <summary>Un jugador de la partida.</summary>
public sealed class SessionPlayer {
    public ushort Id { get; internal set; }
    public string Name { get; internal set; } = string.Empty;

    /// <summary>
    /// El nombre que el jugador pidió al entrar (el host le pone un número si ya había otro igual: «Hornet 2»). Es el que se
    /// guarda al expulsarlo, porque al volver a entrar pedirá ese mismo nombre y no el numerado.
    /// </summary>
    internal string RequestedName = string.Empty;

    /// <summary>Sala en la que está (vacía si aún no se sabe).</summary>
    public string Scene { get; internal set; } = string.Empty;

    /// <summary>Si es el jugador de este PC.</summary>
    public bool IsLocal { get; internal set; }

    /// <summary>Conexión (solo en el servidor y para jugadores remotos).</summary>
    internal NetConnection Connection;

    /// <summary>Latencia con el host en milisegundos (0 para el host).</summary>
    public int Ping { get; internal set; }

    /// <summary>Mensajes de este jugador en el segundo en curso y desde cuándo (límite del host, ver GameSession).</summary>
    internal double FloodWindowStart;

    internal int FloodWindowCount;

    /// <summary>Fichas del límite de cambios de sala del host (ver GameSession) y cuándo se calcularon por última vez.</summary>
    internal double SceneTokens;

    internal double SceneTokensAt;
    internal bool SceneLimitLogged;

    /// <summary>
    /// Última sala que pidió por encima del límite (null si ninguna): el host la aplica en cuanto recupera una ficha. El
    /// invitado no repite el cambio, así que tirarlo dejaba al host creyéndolo en otra sala para siempre.
    /// </summary>
    internal string DeferredScene;
    internal double FloodLoggedAt = double.MinValue;

    /// <summary>Mensajes de este jugador que el host tiró por pasarse del límite.</summary>
    public int FloodDropped { get; internal set; }

    /// <summary>Datos libres de las capas de juego (p. ej. su avatar).</summary>
    public object UserData { get; set; }

    public override string ToString() => $"{Name} ({Id})";
}

/// <summary>Procesa un mensaje de juego. El lector apunta a los datos (tras el tipo) y solo vale durante la llamada.</summary>
public delegate void MessageHandler(SessionPlayer from, PacketReader reader);

/// <summary>
/// La partida en curso, igual para el host que para quien se une. El host ejecuta el servidor en su proceso: su jugador
/// (id 1) le habla directamente, sin red. El servidor sabe en qué sala está cada jugador, quién manda en cada sala (el
/// primero que entró) y reenvía cada mensaje según su ruta (<see cref="MessageRoutes"/>), copiando los bytes sin crear
/// memoria.
/// <para>Formato: cliente → servidor <c>[tipo][datos]</c>; servidor → cliente <c>[tipo][remitente][datos]</c> para los de
/// juego y <c>[tipo][datos]</c> para los de sesión.</para>
/// </summary>
public sealed class GameSession : INetListener, IDisposable {
    /// <summary>Id del jugador del host.</summary>
    public const ushort HostPlayerId = 1;

    private readonly NetServer _server;
    private readonly NetClient _client;
    private readonly Dictionary<ushort, SessionPlayer> _players = new();
    private readonly Dictionary<string, List<ushort>> _sceneMembers = new();
    private readonly MessageHandler[] _handlers = new MessageHandler[256];
    // Mensaje del jugador del host en curso (se reparte al terminar)
    private readonly byte[] _localScratch = new byte[NetConstants.MaxMessageSize];
    private readonly PacketWriter _localWriter = new();
    private byte _localType;
    private bool _writingLocal;

    // Un manejador puede enviar otro mensaje mientras se reparte el suyo (p. ej. un golpe que provoca el aviso de sus
    // efectos): cada nivel de anidamiento tiene su lista de destinatarios, su lector y su copia del mensaje
    private readonly List<List<SessionPlayer>> _targetsByDepth = new();
    private readonly List<PacketReader> _readersByDepth = new();
    private readonly List<byte[]> _scratchByDepth = new();
    private int _depth;

    private readonly Action<string> _log;
    private int _relayErrors;

    public bool IsHost => _server != null;

    /// <summary>Conectado y con id asignado (el host lo está desde que arranca).</summary>
    public bool IsActive { get; private set; }

    public ushort LocalId { get; private set; }

    public SessionPlayer LocalPlayer => _players.TryGetValue(LocalId, out var player) ? player : null;

    /// <summary>
    /// Todos los jugadores, incluido el local. Con el tipo de la colección (no IEnumerable): su enumerador es un struct y
    /// recorrerla no crea memoria (se recorre por enemigo y frame).
    /// </summary>
    public Dictionary<ushort, SessionPlayer>.ValueCollection Players => _players.Values;

    /// <summary>El jugador con ese número, si está.</summary>
    public bool TryGetPlayer(ushort id, out SessionPlayer player) => _players.TryGetValue(id, out player);

    /// <summary>Código de la partida (solo el host).</summary>
    public string RoomCode { get; }

    /// <summary>
    /// Identificador al azar que agrupa a los jugadores de la partida en la presencia de Steam (hex, 16 caracteres). Lo crea
    /// el host al abrir y lo reparte en la bienvenida; no se deriva del código de la partida, que así no se puede
    /// recuperar a partir de él. Vacío en el invitado hasta recibir la bienvenida (o si el host es de una versión anterior).
    /// </summary>
    public string PresenceGroup { get; private set; } = string.Empty;

    /// <summary>Puerto en el que escucha el host.</summary>
    public int Port => _server?.LocalPort ?? 0;

    /// <summary>Bytes enviados en total en esta partida (para el registro y las mediciones).</summary>
    public long BytesSent => (_server as Net.NetPeer ?? _client)?.TotalBytesSent ?? 0;

    /// <summary>Bytes recibidos en total en esta partida.</summary>
    public long BytesReceived => (_server as Net.NetPeer ?? _client)?.TotalBytesReceived ?? 0;

    /// <summary>Latencia con el host en segundos (0 en el host).</summary>
    public double Rtt => _client?.Connection?.Rtt ?? 0;

    /// <summary>
    /// El enlace que peor va, para el aviso de conexión de la pantalla. En el invitado, el del host (todo le llega por él;
    /// <paramref name="player"/> es null si el host aún no está en la lista). En el host, el del invitado que lleva más
    /// tiempo sin enviar nada o, si ninguno calla, el de más latencia. False si no hay ninguno (solo o aún sin conectar).
    /// </summary>
    public bool TryGetWorstLink(out SessionPlayer player, out double silentSeconds, out int pingMs) {
        player = null;
        silentSeconds = 0;
        pingMs = 0;
        if (!IsActive) {
            return false;
        }

        if (_client != null) {
            var connection = _client.Connection;
            if (connection == null || connection.State != ConnectionState.Connected) {
                return false;
            }

            _players.TryGetValue(HostPlayerId, out player);
            silentSeconds = connection.SilentSeconds;
            pingMs = (int) (connection.Rtt * 1000);
            return true;
        }

        // Un silencio de medio segundo o más pesa más que cualquier latencia
        var worst = double.MinValue;
        foreach (var candidate in _players.Values) {
            var connection = candidate.Connection;
            if (connection == null || connection.State != ConnectionState.Connected) {
                continue;
            }

            var silent = connection.SilentSeconds;
            var ping = (int) (connection.Rtt * 1000);
            var score = silent >= 0.5 ? 1e6 + silent : ping;
            if (score > worst) {
                worst = score;
                player = candidate;
                silentSeconds = silent;
                pingMs = ping;
            }
        }

        return player != null;
    }

    /// <summary>
    /// Totales de todos los enlaces de esta copia (en el invitado, el del host): mensajes fiables reenviados y paquetes
    /// recibidos y esperados. El registro de cada minuto saca de ellos los reenvíos y la pérdida al recibir.
    /// </summary>
    public void GetLinkTotals(out long resends, out long packetsAccepted, out long packetsExpected) {
        resends = 0;
        packetsAccepted = 0;
        packetsExpected = 0;
        if (_client != null) {
            var connection = _client.Connection;
            if (connection != null) {
                resends = connection.ReliableResends;
                packetsAccepted = connection.PacketsAccepted;
                packetsExpected = connection.PacketsExpected;
            }

            return;
        }

        foreach (var player in _players.Values) {
            var connection = player.Connection;
            if (connection == null) {
                continue;
            }

            resends += connection.ReliableResends;
            packetsAccepted += connection.PacketsAccepted;
            packetsExpected += connection.PacketsExpected;
        }
    }

    public event Action Connected;
    public event Action<DisconnectReason> Disconnected;
    public event Action<SessionPlayer> PlayerJoined;
    public event Action<SessionPlayer> PlayerLeft;
    public event Action<SessionPlayer> PlayerSceneChanged;

    /// <summary>Cambió quién manda en una sala (sala, id del nuevo dueño o 0 si quedó vacía).</summary>
    public event Action<string, ushort> SceneOwnerChanged;

    /// <summary>Quién manda en cada sala, según el servidor.</summary>
    private readonly Dictionary<string, ushort> _sceneOwners = new();

    /// <summary>Nombre del jugador local.</summary>
    private readonly string _localName;

    // Host: crea el servidor con la sesión como receptora de sus eventos
    private GameSession(ITransport transport, string roomCode, string localName, string scene, string version,
        Action<string> log, int maxPlayers, bool threaded) {
        RoomCode = roomCode;
        _localName = localName;
        _version = version;
        _log = log;
        MaxPlayers = maxPlayers;
        _server = new NetServer(transport, this, roomCode, maxPlayers - 1, firstId: HostPlayerId + 1) {
            Approve = ApproveConnection
        };
        if (threaded) {
            _server.StartNetworkThread();
        }

        var groupBytes = new byte[PresenceGroupBytes];
        new Org.BouncyCastle.Security.SecureRandom().NextBytes(groupBytes);
        PresenceGroup = ToHex(groupBytes);
        IsActive = true;
        LocalId = HostPlayerId;
        var local = new SessionPlayer { Id = HostPlayerId, Name = localName, IsLocal = true };
        _players[HostPlayerId] = local;
        MoveToScene(local, scene ?? string.Empty);
    }

    /// <summary>Bytes del identificador de presencia que va al final de la bienvenida.</summary>
    private const int PresenceGroupBytes = 8;

    private static string ToHex(byte[] bytes) {
        var builder = new System.Text.StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) {
            builder.Append(b.ToString("x2"));
        }

        return builder.ToString();
    }

    // Cliente: crea el cliente con la sesión como receptora y empieza a conectarse
    private GameSession(ITransport transport, IPEndPoint host, string roomCode, string name, string version,
        Action<string> log, bool threaded) {
        RoomCode = roomCode;
        _localName = name;
        _version = version;
        _log = log;
        _client = new NetClient(transport, this);
        _client.Connect(host, roomCode, name, version);
        if (threaded) {
            _client.StartNetworkThread();
        }
    }

    /// <summary>Hostea: el servidor escucha en el transporte dado y el jugador local (id 1) queda dentro.</summary>
    public static GameSession Host(ITransport transport, string roomCode, string localName, string scene,
        string version, Action<string> log, int maxPlayers = 4, bool threaded = false) =>
        new(transport, roomCode, localName, scene, version, log, maxPlayers, threaded);

    /// <summary>Se une a una partida. El resultado llega por <see cref="Connected"/> o <see cref="Disconnected"/>.</summary>
    public static GameSession Join(ITransport transport, IPEndPoint host, string roomCode, string name, string version,
        Action<string> log, bool threaded = false) =>
        new(transport, host, roomCode, name, version, log, threaded);

    /// <summary>Versión del mod: el host solo acepta la misma.</summary>
    private readonly string _version;

    /// <summary>Los que el host expulsó: no vuelven a entrar mientras dure esta partida (qué se bloquea, en <see cref="KickList"/>).</summary>
    private readonly KickList _kicked = new();

    /// <summary>Dirección remota de la conexión como texto, o null si es de bucle local o no se conoce.</summary>
    private static string RemoteAddressKey(NetConnection connection) => KickList.AddressKey(connection?.EndPoint?.Address);

    private DisconnectReason? ApproveConnection(NetConnection connection) {
        if (connection.RemoteVersion != _version) {
            // Lo que manda el otro va al registro sin saltos de línea ni caracteres de control
            var remote = new string(Array.FindAll((connection.RemoteVersion ?? string.Empty).ToCharArray(),
                c => !char.IsControl(c)));
            _log?.Invoke($"Rechazado un jugador con otra versión: «{remote}» (la de aquí es «{_version}»)");
            return DisconnectReason.VersionMismatch;
        }

        return _kicked.IsKicked(connection.EndPoint?.Address, CleanName(connection.Name)) ? DisconnectReason.Kicked : null;
    }

    /// <summary>
    /// El host expulsa a un jugador: se cierra su conexión diciéndole por qué y no puede volver a entrar con ese nombre
    /// mientras dure esta partida. False si no se puede (no es el host, es él mismo o ya no está).
    /// </summary>
    public bool Kick(ushort playerId) {
        if (_server == null || playerId == LocalId || !_players.TryGetValue(playerId, out var player) ||
            player.Connection == null) {
            return false;
        }

        _kicked.Add(player.Connection.EndPoint?.Address,
            string.IsNullOrEmpty(player.RequestedName) ? player.Name : player.RequestedName);
        _log($"{player} expulsado por el host");
        player.Connection.Disconnect(DisconnectReason.Kicked);
        return true;
    }

    /// <summary>
    /// Suelta ya la conexión vieja de un jugador que volvió a entrar por otra (se reconectó antes de que la vieja se cortara
    /// por tiempo): sin esto, durante unos 30 s se le veía dos veces. No es una expulsión: puede seguir entrando.
    /// </summary>
    public bool DropReplaced(ushort playerId) {
        if (_server == null || playerId == LocalId || !_players.TryGetValue(playerId, out var player) ||
            player.Connection == null) {
            return false;
        }

        _log($"{player}: se suelta su conexión vieja (volvió a entrar)");
        player.Connection.Disconnect(DisconnectReason.Closed);
        return true;
    }

    /// <summary>
    /// Segundos desde lo último que llegó de un jugador remoto (en el host). Una conexión viva recibe varias veces por
    /// segundo (el latido de la red); infinito si no está conectada o no hay conexión.
    /// </summary>
    public double SilentSeconds(ushort playerId) {
        if (_server == null || playerId == LocalId || !_players.TryGetValue(playerId, out var player) ||
            player.Connection == null || player.Connection.State != ConnectionState.Connected) {
            return double.PositiveInfinity;
        }

        return NetPeer.Now - player.Connection.LastReceive;
    }

    /// <summary>
    /// El host no admite a un jugador ya conectado (no es una expulsión: no queda vetado). Se cierra su conexión diciéndole
    /// por qué. False si no se puede (no es el host, es él mismo o ya no está).
    /// </summary>
    public bool Refuse(ushort playerId, DisconnectReason reason) {
        if (_server == null || playerId == LocalId || !_players.TryGetValue(playerId, out var player) ||
            player.Connection == null) {
            return false;
        }

        _log($"{player}: no se le admite ({reason})");
        player.Connection.Disconnect(reason);
        return true;
    }

    /// <summary>Procesa la red. Llamar una vez por frame.</summary>
    public void Update() {
        var start = Stopwatch.GetTimestamp();
        if (_server != null) {
            _server.Update();
            ApplyDeferredScenes();
            var pingsStart = Stopwatch.GetTimestamp();
            BroadcastPings();
            _pingsTicks = Stopwatch.GetTimestamp() - pingsStart;
        } else {
            _client.Update();
            var local = LocalPlayer;
            // El hilo de red puede dejar la conexión en null en cualquier momento: se lee una vez
            var connection = _client.Connection;
            if (local != null && connection != null) {
                local.Ping = (int) (connection.Rtt * 1000);
            }
        }

        var ms = (Stopwatch.GetTimestamp() - start) * MsPerTick;
        if (ms >= SlowHandlerMs && SlowFrame != null) {
            SlowFrame(DescribeFrame(ms));
        }

        if (_typesTouched.Count == 0) {
            return;
        }

        foreach (var type in _typesTouched) {
            _frameTicks[type] = 0;
            _frameCounts[type] = 0;
        }

        _typesTouched.Clear();
    }

    // Lo que costó cada tipo de mensaje en este cuadro (256 = transferencias grandes), para explicar un cuadro de red lento
    private readonly long[] _frameTicks = new long[257];
    private readonly int[] _frameCounts = new int[257];
    private readonly List<int> _typesTouched = new();
    private long _pingsTicks;

    private void CountFrame(int type, long ticks) {
        if (_frameCounts[type] == 0) {
            _typesTouched.Add(type);
        }

        _frameCounts[type]++;
        _frameTicks[type] += ticks;
    }

    /// <summary>Un cuadro de red de <see cref="SlowHandlerMs"/> o más, con los tipos que más tardaron (para medir).</summary>
    public static Action<string> SlowFrame;

    private string DescribeFrame(double totalMs) {
        _typesTouched.Sort((a, b) => _frameTicks[b].CompareTo(_frameTicks[a]));
        var text = new System.Text.StringBuilder();
        double handled = 0;
        foreach (var type in _typesTouched) {
            handled += _frameTicks[type] * MsPerTick;
        }

        var peer = (NetPeer) _server ?? _client;
        text.Append($"red {totalMs:0.0} ms, manejadores {handled:0.0}, candado {peer.LastDrainWaitTicks * MsPerTick:0.0}, " +
                    $"eventos {peer.LastDrainCount}, pings {_pingsTicks * MsPerTick:0.0}:");
        for (var i = 0; i < _typesTouched.Count && i < 4; i++) {
            var type = _typesTouched[i];
            text.Append(type == 256 ? " grandes" : $" {type}").Append($" x{_frameCounts[type]} {_frameTicks[type] * MsPerTick:0.0}");
        }

        return text.ToString();
    }

    private const double PingInterval = 1.0;
    private double _nextPings;

    /// <summary>Cuándo empezó la partida en el reloj del host (su hora común cuenta desde ahí).</summary>
    private readonly double _startedAt = NetPeer.Now;

    /// <summary>
    /// Muestras de «hora del host − hora local» (ms) del invitado, una por cada reparto de pings. Un mensaje que se
    /// retrasa solo puede dar una muestra menor que la real, así que vale la mayor de las últimas.
    /// </summary>
    private const int ClockSamples = 8;

    private readonly double[] _clockOffsets = new double[ClockSamples];
    private int _clockCount;
    private int _clockNext;
    private double _clockOffset;

    /// <summary>
    /// Hora común de la partida en milisegundos (la del host desde que la abrió), igual en todos los PC con un error de
    /// pocos milisegundos. Null en el invitado hasta la primera muestra o fuera de una partida.
    /// </summary>
    public long? SessionMs {
        get {
            if (!IsActive) {
                return null;
            }

            if (_server != null) {
                return (long) ((NetPeer.Now - _startedAt) * 1000);
            }

            return _clockCount > 0 ? Math.Max(0, (long) (NetPeer.Now * 1000 + _clockOffset)) : null;
        }
    }

    /// <summary>El invitado recibió la hora del host: se apunta como muestra (contando la mitad de la latencia).</summary>
    private void SampleHostClock(uint hostMs) {
        var rtt = _client?.Connection?.Rtt ?? 0;
        _clockOffsets[_clockNext] = hostMs + rtt * 500 - NetPeer.Now * 1000;
        _clockNext = (_clockNext + 1) % ClockSamples;
        if (_clockCount < ClockSamples) {
            _clockCount++;
        }

        var best = double.MinValue;
        for (var i = 0; i < _clockCount; i++) {
            best = Math.Max(best, _clockOffsets[i]);
        }

        _clockOffset = best;
    }

    /// <summary>
    /// El host reparte cada segundo la latencia de cada jugador, para que todos la vean, y su hora común (ver
    /// <see cref="SessionMs"/>).
    /// </summary>
    private void BroadcastPings() {
        var now = NetPeer.Now;
        if (now < _nextPings) {
            return;
        }

        _nextPings = now + PingInterval;
        foreach (var player in _players.Values) {
            player.Ping = player.Connection != null ? (int) (player.Connection.Rtt * 1000) : 0;
        }

        foreach (var target in _players.Values) {
            if (target.Connection == null) {
                continue;
            }

            var writer = target.Connection.BeginReliable(ReliableChannel.Social);
            writer.WriteByte((byte) MessageType.Pings);
            writer.WriteByte((byte) _players.Count);
            foreach (var player in _players.Values) {
                writer.WriteUShort(player.Id);
                writer.WriteUShort((ushort) Math.Min(player.Ping, ushort.MaxValue));
            }

            writer.WriteUInt((uint) Math.Max(0, (NetPeer.Now - _startedAt) * 1000));
            target.Connection.EndMessage();
        }
    }

    /// <summary>Registra quién procesa un tipo de mensaje de juego.</summary>
    public void On(MessageType type, MessageHandler handler) => _handlers[(byte) type] = handler;

    /// <summary>Quién manda en una sala (0 si nadie).</summary>
    public ushort OwnerOf(string scene) => scene != null && _sceneOwners.TryGetValue(scene, out var owner) ? owner : (ushort) 0;

    /// <summary>Si el jugador local manda en la sala en la que está.</summary>
    public bool IsLocalSceneOwner => LocalPlayer != null && OwnerOf(LocalPlayer.Scene) == LocalId;

    // =====================================================================================================
    // Envío desde el jugador local
    // =====================================================================================================

    /// <summary>
    /// Empieza un mensaje de juego del jugador local; se escribe en el escritor devuelto (sin el tipo) y se termina con
    /// <see cref="End"/>. Se envía fiable o no y a quien diga su ruta.
    /// </summary>
    public PacketWriter Begin(MessageType type) {
        DiscardAbandoned();
        if (_server != null) {
            _writingLocal = true;
            _localType = (byte) type;
            // Host: se escribe aparte y al terminar se reparte a cada destinatario
            _localWriter.Reset(_localScratch, 0, _localScratch.Length - 3);
            _localStartWriter = _localWriter;
            _localStart = 0;
            return _localWriter;
        }

        // Sin conexión (el host acaba de cerrar y este PC guardaba): antes fallaba aquí con el mensaje ya marcado como
        // empezado, y cada mensaje siguiente volvía a fallar al descartarlo (visto en HKMultiplayer)
        var connection = _client?.Connection ?? throw new InvalidOperationException("Sin conexión con el host");
        _writingLocal = true;
        _localConnection = connection;
        _localType = (byte) type;
        // Se dejan 2 bytes: el host añade quién lo envía al reenviarlo. Sin ellos, uno de 998-999 bytes no cabía allí
        var writer = MessageRoutes.IsReliable(_localType)
            ? connection.BeginReliable(MessageRoutes.ChannelOf(_localType), 2)
            : connection.BeginUnreliable(2);
        writer.WriteByte(_localType);
        _localStartWriter = writer;
        _localStart = writer.Position;
        return writer;
    }

    private PacketWriter _localStartWriter;
    private int _localStart;

    /// <summary>
    /// Conexión en la que el invitado empezó el mensaje local. <c>_client.Connection</c> la pone en null el hilo de red al
    /// cerrarse: leerla otra vez en <see cref="End"/> daba un NullReferenceException y el búfer del mensaje no volvía.
    /// </summary>
    private NetConnection _localConnection;

    /// <summary>
    /// Bytes de cada tipo de mensaje que escribió el jugador local (sin cabeceras ni copias del reenvío): para medir qué
    /// gasta la red. Solo el hilo principal.
    /// </summary>
    public long[] LocalBytesByType { get; } = new long[256];

    private void CountLocal() {
        if (_localStartWriter != null) {
            LocalBytesByType[_localType] += _localStartWriter.Position - _localStart + 1;
            _localStartWriter = null;
        }
    }

    /// <summary>Mensajes empezados que se descartaron a medias (su escritor falló).</summary>
    public int AbandonedMessages { get; private set; }

    /// <summary>
    /// Quien escribía el último mensaje local falló a medias (su error ya se registró): se descarta ese mensaje en lugar
    /// de dejar la partida sin poder enviar nada más. En el invitado el mensaje se escribe directamente en la conexión,
    /// así que hay que hacerlo antes de cualquier otro mensaje suyo (también el de cambio de sala): si no, cada uno
    /// fallaba, no salía ningún paquete y el host lo echaba por tiempo.
    /// </summary>
    private void DiscardAbandoned() {
        if (!_writingLocal) {
            return;
        }

        _writingLocal = false;
        var connection = _localConnection;
        _localConnection = null;
        connection?.CancelMessage();
        AbandonedMessages++;
        _log("Se descartó un mensaje a medio escribir (su escritor falló)");
    }

    public void End() {
        if (!_writingLocal) {
            return;
        }

        _writingLocal = false;
        CountLocal();
        if (_server == null) {
            // La misma conexión del Begin (si se cerró entretanto, EndMessage devuelve el búfer sin enviar)
            var connection = _localConnection;
            _localConnection = null;
            connection?.EndMessage();
            return;
        }

        var local = _players[HostPlayerId];
        if (MessageRoutes.RouteOf(_localType) == Route.Server) {
            // Mensaje del host a su propio servidor: se procesa en el sitio, desde una copia (si su manejador envía algo,
            // el búfer del mensaje local se vuelve a usar)
            var depth = _depth++;
            try {
                var length = _localWriter.Length;
                var copy = ScratchAt(depth);
                Buffer.BlockCopy(_localScratch, 0, copy, 0, length);
                var reader = ReaderAt(depth);
                reader.Reset(copy, 0, length);
                Dispatch(_localType, local, reader);
            } catch (Exception e) when (e is not PacketException) {
                // Un fallo del manejador no debe cortar el envío del host
                if (++_relayErrors <= 20 || _relayErrors % 500 == 0) {
                    _log($"Error al procesar el mensaje {_localType} de {local.Name} (van {_relayErrors}): {e}");
                }
            } finally {
                _depth--;
            }

            return;
        }

        Relay(local, _localType, _localScratch, 0, _localWriter.Length);
    }

    private List<SessionPlayer> TargetsAt(int depth) {
        while (_targetsByDepth.Count <= depth) {
            _targetsByDepth.Add(new List<SessionPlayer>());
        }

        return _targetsByDepth[depth];
    }

    private PacketReader ReaderAt(int depth) {
        while (_readersByDepth.Count <= depth) {
            _readersByDepth.Add(new PacketReader());
        }

        return _readersByDepth[depth];
    }

    private byte[] ScratchAt(int depth) {
        while (_scratchByDepth.Count <= depth) {
            _scratchByDepth.Add(new byte[NetConstants.MaxMessageSize]);
        }

        return _scratchByDepth[depth];
    }

    /// <summary>Si se puede enviar ahora (conectado).</summary>
    public bool CanSend => IsActive && (_server != null || _client.IsConnected);

    /// <summary>
    /// Mensaje del servidor a un jugador concreto (solo en el host). Al cliente le llega con remitente el host.
    /// </summary>
    public PacketWriter BeginTo(SessionPlayer target, MessageType type) {
        if (_server == null || target.Connection == null) {
            throw new InvalidOperationException("Solo el host envía a un jugador concreto, y no a sí mismo");
        }

        var writer = MessageRoutes.IsReliable((byte) type)
            ? target.Connection.BeginReliable(MessageRoutes.ChannelOf((byte) type))
            : target.Connection.BeginUnreliable();
        writer.WriteByte((byte) type);
        writer.WriteUShort(HostPlayerId);
        _pendingTarget = target;
        return writer;
    }

    private SessionPlayer _pendingTarget;

    public void EndTo() {
        _pendingTarget?.Connection?.EndMessage();
        _pendingTarget = null;
    }

    /// <summary>El jugador local entró en otra sala.</summary>
    public void SetLocalScene(string scene) {
        var local = LocalPlayer;
        if (local == null) {
            // Aún sin bienvenida: se envía al recibirla
            _pendingScene = scene;
            return;
        }

        if (local.Scene == scene) {
            return;
        }

        if (_server != null) {
            MoveToScene(local, scene);
            return;
        }

        if (_client.Connection is { State: ConnectionState.Connected } connection) {
            DiscardAbandoned();
            var writer = connection.BeginReliable();
            writer.WriteByte((byte) MessageType.EnterScene);
            writer.WriteString(scene);
            connection.EndMessage();
        }

        // Se apunta ya en local (el servidor confirmará quién manda)
        local.Scene = scene;
    }

    // =====================================================================================================
    // Servidor: reparto y salas
    // =====================================================================================================

    /// <summary>Reenvía un mensaje de <paramref name="from"/> según su ruta (en el host).</summary>
    private void Relay(SessionPlayer from, byte type, byte[] buffer, int offset, int length) {
        var depth = _depth++;
        try {
            var targets = TargetsAt(depth);
            targets.Clear();
            var route = MessageRoutes.RouteOf(type);
            foreach (var player in _players.Values) {
                if (player == from) {
                    continue;
                }

                if (route == Route.Everyone ||
                    route == Route.SameScene && player.Scene == from.Scene && from.Scene.Length > 0 ||
                    route == Route.SceneOwner && player.Id == OwnerOf(from.Scene)) {
                    targets.Add(player);
                }
            }

            var reliable = MessageRoutes.IsReliable(type);
            var channel = MessageRoutes.ChannelOf(type);
            for (var i = 0; i < targets.Count; i++) {
                var target = targets[i];
                if (target.IsLocal) {
                    var reader = ReaderAt(depth);
                    reader.Reset(buffer, offset, offset + length);
                    try {
                        Dispatch(type, from, reader);
                    } catch (Exception e) {
                        // Un fallo del host al procesarlo no impide reenviarlo a los demás. También si no lo sabe leer
                        // (PacketException): si saliera de aquí, los que van después del host en la lista se quedarían sin
                        // él, y quien lo envió no se entera ni se le corta por eso (el mensaje ya se reenvía tal cual)
                        if (++_relayErrors <= 20 || _relayErrors % 500 == 0) {
                            _log(e is PacketException
                                ? $"Mensaje {type} de {from.Name} mal formado para el host (van {_relayErrors}): {e.Message}"
                                : $"Error al procesar el mensaje {type} de {from.Name} (van {_relayErrors}): {e}");
                        }
                    }

                    continue;
                }

                var connection = target.Connection;
                try {
                    var writer = reliable ? connection.BeginReliable(channel) : connection.BeginUnreliable();
                    writer.WriteByte(type);
                    writer.WriteUShort(from.Id);
                    writer.WriteBytes(buffer, offset, length);
                    connection.EndMessage();
                } catch (Exception e) when (e is not PacketException) {
                    // No cabe o falla al escribirlo: se descarta este, no se deja la conexión a medio escribir
                    connection.CancelMessage();
                    if (++_relayErrors <= 20 || _relayErrors % 500 == 0) {
                        _log($"No se pudo reenviar el mensaje {type} de {from.Name} a {target.Name} (van {_relayErrors}): {e.Message}");
                    }
                }
            }
        } finally {
            _depth--;
        }
    }

    private void MoveToScene(SessionPlayer player, string scene) {
        var oldScene = player.Scene;
        if (oldScene == scene) {
            return;
        }

        if (oldScene.Length > 0 && _sceneMembers.TryGetValue(oldScene, out var oldMembers)) {
            oldMembers.Remove(player.Id);
            UpdateOwner(oldScene, oldMembers);
            if (oldMembers.Count == 0) {
                // Sala vacía: sin la entrada la lista no crece con cada sala que se visita
                _sceneMembers.Remove(oldScene);
            }
        }

        // Sala vacía = fuera de una partida (menú, cargando): también se avisa
        player.Scene = scene;
        BroadcastSession(MessageType.PlayerScene, w => {
            w.WriteUShort(player.Id);
            w.WriteString(scene);
        });
        if (scene.Length > 0) {
            if (!_sceneMembers.TryGetValue(scene, out var members)) {
                members = new List<ushort>();
                _sceneMembers[scene] = members;
            }

            members.Add(player.Id);
            UpdateOwner(scene, members);
        }

        InvokeTimed(PlayerSceneChanged, player, "sala de otro");
    }

    /// <summary>Una llamada lenta con su nombre (de 2 ms o más), para la medición del mod.</summary>
    public static Action<string, double> SlowCall;

    /// <summary>Avisa a cada uno por separado y mide cuánto tarda (cada cambio de sala avisa a una decena de partes).</summary>
    private static void InvokeTimed(Action<SessionPlayer> handlers, SessionPlayer player, string what) {
        if (handlers == null) {
            return;
        }

        foreach (var handler in handlers.GetInvocationList()) {
            var start = Stopwatch.GetTimestamp();
            ((Action<SessionPlayer>) handler)(player);
            var ms = (Stopwatch.GetTimestamp() - start) * MsPerTick;
            if (ms >= 2.0) {
                SlowCall?.Invoke($"{what}: {handler.Method.DeclaringType?.Name}.{handler.Method.Name}", ms);
            }
        }
    }

    private void UpdateOwner(string scene, List<ushort> members) {
        var owner = members.Count > 0 ? members[0] : (ushort) 0;
        if (OwnerOf(scene) == owner) {
            return;
        }

        if (owner == 0) {
            _sceneOwners.Remove(scene);
        } else {
            _sceneOwners[scene] = owner;
        }

        BroadcastSession(MessageType.SceneOwner, w => {
            w.WriteString(scene);
            w.WriteUShort(owner);
        });
        SceneOwnerChanged?.Invoke(scene, owner);
    }

    /// <summary>Mensaje de sesión del servidor a todos los clientes remotos (los cambios de sala no son frecuentes).</summary>
    private void BroadcastSession(MessageType type, Action<PacketWriter> write) {
        if (_server == null) {
            return;
        }

        foreach (var player in _players.Values) {
            if (player.Connection == null) {
                continue;
            }

            var writer = player.Connection.BeginReliable();
            writer.WriteByte((byte) type);
            write(writer);
            player.Connection.EndMessage();
        }
    }

    // =====================================================================================================
    // Eventos de la red
    // =====================================================================================================

    /// <summary>
    /// Cuántos jugadores caben en la partida (el host la abrió con ese tope). El invitado lo sabe por la bienvenida; hasta que
    /// llega, 4 (el tope de siempre).
    /// </summary>
    public int MaxPlayers { get; private set; } = 4;

    /// <summary>Largo máximo de un nombre de jugador.</summary>
    public const int MaxNameLength = 24;

    /// <summary>
    /// Nombre de un jugador tal como se muestra a todos: sin caracteres de control (saltos de línea) ni '&lt;' y '&gt;'
    /// (los textos de Unity entienden etiquetas como &lt;size=300&gt;: un nombre así taparía la pantalla de los demás), y
    /// como mucho <see cref="MaxNameLength"/> caracteres. El host lo limpia antes de repartirlo; cada PC, al recibirlo.
    /// </summary>
    public static string CleanName(string name, int maxLength = MaxNameLength) {
        var clean = new System.Text.StringBuilder(maxLength);
        foreach (var c in name ?? string.Empty) {
            if (clean.Length == maxLength) {
                break;
            }

            if (!char.IsControl(c) && c != '<' && c != '>') {
                clean.Append(c);
            }
        }

        var result = clean.ToString().Trim();
        return result.Length > 0 ? result : "?";
    }

    /// <summary>
    /// Nombre que se le da a quien entra: el que pidió, o con un número («Hornet 2», «Hornet 3») si otro jugador ya lo lleva,
    /// para distinguirlos en la lista y en los avisos (por defecto todos se llaman igual). Cabe en <see cref="MaxNameLength"/>.
    /// <para>Una reconexión no cuenta como otro jugador: si la conexión vieja es de la misma dirección (no de bucle local) y
    /// pidió el mismo nombre, se ignora, y quien vuelve recupera su nombre en vez de salir como «Hornet 2» mientras la vieja
    /// se corta. Sale el mismo nombre un rato, como antes; sin esto se quedaba con el número toda la partida.</para>
    /// </summary>
    internal string UniqueName(string requested, NetConnection joining) {
        var address = RemoteAddressKey(joining);
        bool Taken(string name) {
            foreach (var other in _players.Values) {
                if (!string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }

                var sameReturning = address != null && other.Connection != null && RemoteAddressKey(other.Connection) == address &&
                                    string.Equals(other.RequestedName, requested, StringComparison.OrdinalIgnoreCase);
                if (!sameReturning) {
                    return true;
                }
            }

            return false;
        }

        if (!Taken(requested)) {
            return requested;
        }

        for (var n = 2; n < 100; n++) {
            var suffix = " " + n;
            var stem = requested.Length + suffix.Length > MaxNameLength
                ? requested.Substring(0, MaxNameLength - suffix.Length).TrimEnd()
                : requested;
            var candidate = stem + suffix;
            if (!Taken(candidate)) {
                return candidate;
            }
        }

        return requested;
    }

    void INetListener.OnConnected(NetConnection connection) {
        if (_server != null) {
            var requested = CleanName(connection.Name);
            var player = new SessionPlayer {
                Id = connection.Id, Name = UniqueName(requested, connection), RequestedName = requested, Connection = connection
            };
            connection.UserData = player;

            // Bienvenida: su id y quién está ya, con sus salas y dueños
            var welcome = connection.BeginReliable();
            welcome.WriteByte((byte) MessageType.Welcome);
            welcome.WriteUShort(player.Id);
            welcome.WriteByte((byte) _players.Count);
            foreach (var other in _players.Values) {
                welcome.WriteUShort(other.Id);
                welcome.WriteString(other.Name);
                welcome.WriteString(other.Scene);
            }

            // Al final, para que un invitado de formato anterior no lo necesite: el grupo de presencia de Steam
            for (var i = 0; i < PresenceGroupBytes; i++) {
                welcome.WriteByte(Convert.ToByte(PresenceGroup.Substring(i * 2, 2), 16));
            }

            // Y su nombre ya con el número, que no es el que pidió (el invitado de formato anterior no lo lee)
            welcome.WriteString(player.Name);
            welcome.WriteByte((byte) Math.Min(MaxPlayers, 255));
            connection.EndMessage();
            foreach (var pair in _sceneOwners) {
                var owner = connection.BeginReliable();
                owner.WriteByte((byte) MessageType.SceneOwner);
                owner.WriteString(pair.Key);
                owner.WriteUShort(pair.Value);
                connection.EndMessage();
            }

            BroadcastSession(MessageType.PlayerJoined, w => {
                w.WriteUShort(player.Id);
                w.WriteString(player.Name);
            });
            _players[player.Id] = player;
            _log($"{player} se unió");
            InvokeTimed(PlayerJoined, player, "entró");
            return;
        }

        // Cliente: falta la bienvenida para saber el id propio y quién está
    }

    void INetListener.OnDisconnected(NetConnection connection, DisconnectReason reason) {
        if (_server != null) {
            if (connection.UserData is not SessionPlayer player) {
                return;
            }

            _players.Remove(player.Id);
            if (player.Scene.Length > 0 && _sceneMembers.TryGetValue(player.Scene, out var members)) {
                members.Remove(player.Id);
                UpdateOwner(player.Scene, members);
                if (members.Count == 0) {
                    _sceneMembers.Remove(player.Scene);
                }
            }

            BroadcastSession(MessageType.PlayerLeft, w => w.WriteUShort(player.Id));
            _log($"{player} se fue ({reason})");
            PlayerLeft?.Invoke(player);
            return;
        }

        var wasActive = IsActive;
        IsActive = false;
        foreach (var player in _players.Values) {
            if (!player.IsLocal) {
                PlayerLeft?.Invoke(player);
            }
        }

        _players.Clear();
        _sceneOwners.Clear();
        _log(wasActive ? $"Desconectado del host ({reason})" : $"No se pudo conectar ({reason})");
        Disconnected?.Invoke(reason);
    }

    /// <summary>
    /// Mensajes por segundo que el host acepta de cada invitado. Jugando se mandan unos cientos (estado, espejo y sonidos
    /// a 60 por segundo); más de esto es un PC que inunda la partida: lo de más se tira y se avisa en el registro.
    /// </summary>
    public const int MaxMessagesPerSecond = 4000;

    /// <summary>Cuenta un mensaje de un invitado. False si se pasa del límite de este segundo (se tira).</summary>
    private bool AcceptFrom(SessionPlayer from) {
        var now = NetPeer.Now;
        if (now - from.FloodWindowStart >= 1.0) {
            from.FloodWindowStart = now;
            from.FloodWindowCount = 0;
        }

        if (++from.FloodWindowCount <= MaxMessagesPerSecond) {
            return true;
        }

        from.FloodDropped++;
        if (now - from.FloodLoggedAt >= 10) {
            from.FloodLoggedAt = now;
            _log($"{from} manda más de {MaxMessagesPerSecond} mensajes por segundo: se tiran los de más " +
                 $"({from.FloodDropped} en total)");
        }

        return false;
    }

    /// <summary>Largo máximo del nombre de una sala.</summary>
    private const int MaxSceneNameLength = 128;

    /// <summary>Cambios de sala seguidos que se admiten de un jugador (ráfaga) y los que recupera por segundo.</summary>
    private const double SceneChangeBurst = 10;

    private const double SceneChangesPerSecond = 2;

    /// <summary>
    /// Sala válida: vacía (fuera de una partida: menú, cargando), de hasta <see cref="MaxSceneNameLength"/> caracteres y sin
    /// caracteres de control. Lo que manda un invitado se valida antes de guardarlo y repartirlo a los demás.
    /// </summary>
    internal static bool IsValidSceneName(string scene) {
        if (scene == null || scene.Length > MaxSceneNameLength) {
            return false;
        }

        foreach (var c in scene) {
            if (char.IsControl(c)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Cubo de fichas por jugador: ráfaga de <see cref="SceneChangeBurst"/> y <see cref="SceneChangesPerSecond"/> por
    /// segundo. Un cambio de sala real ocurre cada pocos segundos; los de más no se aplican uno a uno (solo el último, en
    /// <see cref="ApplyDeferredScenes"/>) y se avisa una vez por ráfaga.
    /// </summary>
    private bool AcceptSceneChange(SessionPlayer from) {
        if (TakeSceneToken(from)) {
            from.SceneLimitLogged = false;
            return true;
        }

        if (!from.SceneLimitLogged) {
            from.SceneLimitLogged = true;
            _log($"{from} cambia de sala demasiado seguido: se aplica solo el último cuando se pueda");
        }

        return false;
    }

    private static bool TakeSceneToken(SessionPlayer from) {
        var now = NetPeer.Now;
        if (from.SceneTokensAt == 0) {
            from.SceneTokens = SceneChangeBurst;
        } else {
            from.SceneTokens = Math.Min(SceneChangeBurst, from.SceneTokens + (now - from.SceneTokensAt) * SceneChangesPerSecond);
        }

        from.SceneTokensAt = now;
        if (from.SceneTokens < 1) {
            return false;
        }

        from.SceneTokens -= 1;
        return true;
    }

    /// <summary>
    /// En el host, cada frame: los cambios de sala que se pasaron del límite se aplican (solo el último de cada jugador)
    /// en cuanto vuelve a haber ficha.
    /// </summary>
    private void ApplyDeferredScenes() {
        if (_deferredScenes == 0) {
            return;
        }

        // Se apartan primero: quien escucha el cambio de sala podría tocar la lista de jugadores
        _deferredBatch.Clear();
        foreach (var player in _players.Values) {
            if (player.DeferredScene != null) {
                _deferredBatch.Add(player);
            }
        }

        var left = 0;
        foreach (var player in _deferredBatch) {
            if (!_players.TryGetValue(player.Id, out var current) || current != player) {
                // Se fue entretanto
                player.DeferredScene = null;
                continue;
            }

            if (!TakeSceneToken(player)) {
                left++;
                continue;
            }

            var scene = player.DeferredScene;
            player.DeferredScene = null;
            player.SceneLimitLogged = false;
            MoveToScene(player, scene);
        }

        _deferredBatch.Clear();
        _deferredScenes = left;
    }

    private readonly List<SessionPlayer> _deferredBatch = new();

    /// <summary>Jugadores con un cambio de sala aplazado (para no recorrerlos a todos en cada frame si no hay ninguno).</summary>
    private int _deferredScenes;

    void INetListener.OnMessage(NetConnection connection, PacketReader reader) {
        var type = reader.ReadByte();
        if (_server != null) {
            if (connection.UserData is not SessionPlayer from || !AcceptFrom(from)) {
                return;
            }

            if (type == (byte) MessageType.EnterScene) {
                var scene = reader.ReadString(MaxSceneNameLength);
                if (!IsValidSceneName(scene)) {
                    _log($"{from} mandó un nombre de sala no válido; se ignora");
                } else if (AcceptSceneChange(from)) {
                    // Uno aplazado de antes ya no vale: este es más nuevo
                    from.DeferredScene = null;
                    var moveStart = Stopwatch.GetTimestamp();
                    MoveToScene(from, scene);
                    CountFrame(type, Stopwatch.GetTimestamp() - moveStart);
                } else {
                    if (from.DeferredScene == null) {
                        _deferredScenes++;
                    }

                    from.DeferredScene = scene;
                }

                return;
            }

            if (type < (byte) MessageType.PlayerState) {
                LogUnhandled(type);
                return;
            }

            if (MessageRoutes.RouteOf(type) == Route.Server) {
                Dispatch(type, from, reader);
                return;
            }

            var relayStart = Stopwatch.GetTimestamp();
            Relay(from, type, reader.Buffer, reader.Position, reader.Remaining);
            CountFrame(type, Stopwatch.GetTimestamp() - relayStart);
            return;
        }

        if (type < (byte) MessageType.PlayerState) {
            var sessionStart = Stopwatch.GetTimestamp();
            HandleSessionMessage((MessageType) type, reader);
            CountFrame(type, Stopwatch.GetTimestamp() - sessionStart);
            return;
        }

        var fromId = reader.ReadUShort();
        if (_players.TryGetValue(fromId, out var sender)) {
            Dispatch(type, sender, reader);
        }
    }

    /// <summary>Entrega un mensaje a su manejador; sin manejador se ignora y se avisa una vez por tipo.</summary>
    private void Dispatch(byte type, SessionPlayer from, PacketReader reader) {
        var handler = _handlers[type];
        if (handler == null) {
            LogUnhandled(type);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        handler(from, reader);
        var elapsed = Stopwatch.GetTimestamp() - start;
        CountFrame(type, elapsed);
        var ms = elapsed * MsPerTick;
        if (ms >= SlowHandlerMs) {
            LogSlowHandler(type, ms);
            SlowHandler?.Invoke(type, ms);
        }
    }

    /// <summary>Cada mensaje que tardó <see cref="SlowHandlerMs"/> o más, sin el límite del registro (para medir).</summary>
    public static Action<byte, double> SlowHandler;

    /// <summary>Un manejador que tarda esto o más en un mensaje queda en el registro (los tirones de «red»).</summary>
    private const double SlowHandlerMs = 5.0;

    /// <summary>Cada tipo de mensaje lento se dice como mucho cada 2 min.</summary>
    private const double SlowHandlerEveryMs = 120_000.0;

    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
    private readonly Dictionary<byte, long> _nextSlowHandler = new();

    private void LogSlowHandler(byte type, double ms) {
        var now = Stopwatch.GetTimestamp();
        if (_nextSlowHandler.TryGetValue(type, out var next) && now < next) {
            return;
        }

        _nextSlowHandler[type] = now + (long) (SlowHandlerEveryMs / MsPerTick);
        _log($"Lento: el mensaje {type} ({(MessageType) type}) tardó {ms:0.0} ms en atenderse");
    }

    private readonly HashSet<byte> _unhandledLogged = new();

    private void LogUnhandled(byte type) {
        if (_unhandledLogged.Add(type)) {
            _log($"Mensaje de tipo {type} sin manejador; se ignora");
        }
    }

    private void HandleSessionMessage(MessageType type, PacketReader reader) {
        switch (type) {
            case MessageType.Welcome: {
                LocalId = reader.ReadUShort();
                var count = reader.ReadByte();
                var localScene = _pendingScene;
                _players.Clear();
                _players[LocalId] = new SessionPlayer {
                    Id = LocalId, Name = _localName, IsLocal = true, Scene = string.Empty
                };
                for (var i = 0; i < count; i++) {
                    var player = new SessionPlayer {
                        Id = reader.ReadUShort(), Name = CleanName(reader.ReadString(128)), Scene = reader.ReadString(128)
                    };
                    _players[player.Id] = player;
                }

                if (reader.Remaining >= PresenceGroupBytes) {
                    var groupBytes = new byte[PresenceGroupBytes];
                    reader.ReadBytes(groupBytes, 0, PresenceGroupBytes);
                    PresenceGroup = ToHex(groupBytes);
                    // Mi nombre tal como lo puso el host (con número si había otro igual)
                    if (reader.Remaining > 0) {
                        _players[LocalId].Name = CleanName(reader.ReadString(128));
                    }

                    if (reader.Remaining > 0) {
                        var max = reader.ReadByte();
                        if (max >= 2) {
                            MaxPlayers = max;
                        }
                    }
                }

                IsActive = true;
                Connected?.Invoke();
                foreach (var player in _players.Values) {
                    if (!player.IsLocal) {
                        InvokeTimed(PlayerJoined, player, "entró");
                    }
                }

                // La sala en la que ya estaba el jugador local
                if (!string.IsNullOrEmpty(localScene)) {
                    SetLocalScene(localScene);
                }

                break;
            }
            case MessageType.PlayerJoined: {
                var player = new SessionPlayer { Id = reader.ReadUShort(), Name = CleanName(reader.ReadString(128)) };
                _players[player.Id] = player;
                InvokeTimed(PlayerJoined, player, "entró");
                break;
            }
            case MessageType.PlayerLeft: {
                var id = reader.ReadUShort();
                if (_players.TryGetValue(id, out var player)) {
                    _players.Remove(id);
                    PlayerLeft?.Invoke(player);
                }

                break;
            }
            case MessageType.PlayerScene: {
                var id = reader.ReadUShort();
                var scene = reader.ReadString(128);
                if (_players.TryGetValue(id, out var player) && !player.IsLocal) {
                    player.Scene = scene;
                    InvokeTimed(PlayerSceneChanged, player, "sala de otro");
                }

                break;
            }
            case MessageType.Pings: {
                var count = reader.ReadByte();
                for (var i = 0; i < count; i++) {
                    var id = reader.ReadUShort();
                    var ping = reader.ReadUShort();
                    if (_players.TryGetValue(id, out var player) && !player.IsLocal) {
                        player.Ping = ping;
                    }
                }

                if (_client != null && reader.Remaining >= 4) {
                    SampleHostClock(reader.ReadUInt());
                }

                break;
            }
            case MessageType.SceneOwner: {
                var scene = reader.ReadString(128);
                var owner = reader.ReadUShort();
                if (owner == 0) {
                    _sceneOwners.Remove(scene);
                } else {
                    _sceneOwners[scene] = owner;
                }

                SceneOwnerChanged?.Invoke(scene, owner);
                break;
            }
            default:
                LogUnhandled((byte) type);
                break;
        }
    }

    /// <summary>Sala del jugador local antes de recibir la bienvenida (se envía al recibirla).</summary>
    private string _pendingScene;

    void INetListener.OnLargeMessage(NetConnection connection, byte kind, byte[] data) {
        var start = Stopwatch.GetTimestamp();
        LargeMessage?.Invoke(connection.UserData as SessionPlayer, kind, data);
        CountFrame(256, Stopwatch.GetTimestamp() - start);
    }

    void INetListener.OnLargeShared(NetConnection connection, byte kind, SharedBuffer data) {
        var handler = LargeShared;
        if (handler == null) {
            data.Release();
            return;
        }

        var start = Stopwatch.GetTimestamp();
        handler(connection.UserData as SessionPlayer, kind, data);
        CountFrame(256, Stopwatch.GetTimestamp() - start);
    }

    /// <summary>
    /// Transferencia grande de un tipo de <see cref="NetConnection.PoolLargeKind"/> (remitente como en
    /// <see cref="LargeMessage"/>). Quien la atiende suelta el búfer con <see cref="SharedBuffer.Release"/>.
    /// </summary>
    public event Action<SessionPlayer, byte, SharedBuffer> LargeShared;

    /// <summary>
    /// Envía un búfer compartido al host (solo en el cliente): la conexión se queda con un dueño (ya apartado por quien
    /// llama) y llama a <paramref name="onDone"/> al acabar. Sin conexión lo suelta enseguida.
    /// </summary>
    public void SendLargeToHost(byte kind, SharedBuffer buffer, bool lowPriority, Action onDone) {
        if (_client?.Connection is { State: ConnectionState.Connected } connection) {
            connection.SendLarge(kind, buffer, lowPriority, onDone);
            return;
        }

        buffer.Release();
        onDone?.Invoke();
    }

    /// <summary>Como <see cref="SendLargeToHost(byte, SharedBuffer, bool, Action)"/>, a un jugador remoto (en el host).</summary>
    public void SendLargeTo(SessionPlayer target, byte kind, SharedBuffer buffer, bool lowPriority, Action onDone) {
        if (target.Connection is { State: ConnectionState.Connected } connection) {
            connection.SendLarge(kind, buffer, lowPriority, onDone);
            return;
        }

        buffer.Release();
        onDone?.Invoke();
    }

    /// <summary>
    /// Envía datos grandes al host (troceados por el canal fiable). Solo en el cliente. Con
    /// <paramref name="lowPriority"/>, en segundo plano, detrás de las demás (skins). Con <paramref name="shared"/>, el array
    /// no cambia nunca y se envía sin copiarlo.
    /// </summary>
    public bool SendLargeToHost(byte kind, byte[] data, bool lowPriority = false, bool shared = false) {
        if (_client?.Connection is { State: ConnectionState.Connected } connection) {
            connection.SendLarge(kind, data, data.Length, lowPriority, shared);
            return true;
        }

        return false;
    }

    /// <summary>Envía datos grandes a un jugador remoto. Solo en el host. Con <paramref name="shared"/>, sin copiarlos.</summary>
    public void SendLargeTo(SessionPlayer target, byte kind, byte[] data, bool lowPriority = false, bool shared = false) {
        if (target.Connection is { State: ConnectionState.Connected } connection) {
            connection.SendLarge(kind, data, data.Length, lowPriority, shared);
        }
    }

    /// <summary>Transferencia grande recibida (remitente en el servidor; null en el cliente: viene del host).</summary>
    public event Action<SessionPlayer, byte, byte[]> LargeMessage;

    void INetListener.Log(string message) => _log(message);

    public void Dispose() {
        if (_server != null) {
            _server.Dispose();
        } else {
            _client.Dispose();
        }

        IsActive = false;
    }
}
