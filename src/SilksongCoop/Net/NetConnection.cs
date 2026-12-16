using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using SilksongCoop.Net.Channels;
using SilksongCoop.Net.Crypto;

namespace SilksongCoop.Net;

/// <summary>Estado de una conexión.</summary>
public enum ConnectionState : byte {
    /// <summary>Saludo en curso (claves intercambiadas, esperando la petición o la aceptación).</summary>
    Handshaking,
    Connected,
    Disconnected
}

/// <summary>
/// Una conexión con el otro extremo: cifrado, secuencias y acuses, 4 canales fiables independientes
/// (<see cref="ReliableChannel"/>), canal no fiable y datos grandes. No crea objetos por paquete: todos los búferes
/// son reservados o de reserva. En modo hilo dedicado, el hilo principal solo escribe en la cola de salida y lee
/// estadísticas atómicas; el hilo de red gestiona cifrado, canales, acuses y envío.
/// </summary>
public sealed class NetConnection : ReliableReceiver.ISink {
    /// <summary>
    /// Mensajes no fiables pendientes de enviar en este tick como mucho, y los bytes que caben (ver _unreliableData). El
    /// host reenvía a cada invitado lo de todos los demás: con 4 jugadores, el triple que con 2, y si el juego se paraba
    /// un momento (cargar una sala) lo de varios ticks llegaba junto y lo que no cabía se perdía sin avisar. Ahora cabe
    /// el triple que antes (24 KB, de sobra para los 56 paquetes de un tick) y se avisa si aun así se pierde algo.
    /// </summary>
    private const int MaxUnreliablePerTick = 768;

    private int _droppedUnreliable;

    /// <summary>
    /// Transferencia grande más grande que se acepta (protege la memoria). 128 MB desde la 0.20.0: una Hornet completa de
    /// Patchwork, con las armas de los blasones, pasa de los 60 MB y con 64 no cabía.
    /// </summary>
    public const int MaxLargeTransfer = 128 * 1024 * 1024;

    /// <summary>
    /// Tope de lo que se acepta recibir según el tipo de transferencia (el byte <c>kind</c> que usa el juego): solo las
    /// skins (4) necesitan el grande. Los demás van comprimidos en gzip y su texto ya tiene un tope propio al
    /// descomprimir (mundo 64 M de caracteres, personaje y campo 1 M, datos de nivel 256 K), así que estos topes dejan
    /// mucho margen sobre lo que pesan las partidas largas y solo frenan lo absurdo. Un tipo desconocido se corta a 1 MB.
    /// </summary>
    public static int MaxLargeFor(byte kind) {
        switch (kind) {
            case 1: return 32 * 1024 * 1024; // mundo
            case 2: return 8 * 1024 * 1024; // personaje
            case 3: return 8 * 1024 * 1024; // campo de progreso compartido
            case 4: return MaxLargeTransfer; // skin
            case 5: return 4 * 1024 * 1024; // datos de nivel del anfitrión
            default: return 1024 * 1024;
        }
    }

    /// <summary>Bytes de datos por trozo de una transferencia grande.</summary>
    private const int LargeChunkData = NetConstants.MaxMessageSize - 16;

    /// <summary>Paquetes enviados que se recuerdan para atribuir sus acuses (compartido entre los 4 canales fiables).</summary>
    private const int PacketHistory = 4096;

    private const int MaxMessagesPerPacket = ReliableSender.MaxMessagesPerPacket;

    private readonly NetPeer _peer;
    private readonly BufferPool _messagePool;
    private readonly ReliableSender[] _reliableSenders = new ReliableSender[ReliableChannels.Count];
    private readonly ReliableReceiver[] _reliableReceivers = new ReliableReceiver[ReliableChannels.Count];

    // Qué mensajes fiables (canal + id) llevaba cada paquete enviado, indexado por secuencia % PacketHistory
    private readonly uint[] _packetSequence = new uint[PacketHistory];
    private readonly byte[] _packetRecordChannel = new byte[PacketHistory * MaxMessagesPerPacket];
    private readonly ushort[] _packetRecordId = new ushort[PacketHistory * MaxMessagesPerPacket];
    private readonly int[] _packetRecordCount = new int[PacketHistory];

    private PacketCipher _sendCipher;
    private PacketCipher _receiveCipher;

    // Secuencias: la primera de datos es 1 (la 0 la usa la prueba del saludo)
    private uint _localSequence = 1;
    private uint _remoteSequence;
    private ulong _remoteAckBits;
    private bool _receivedAny;

    // Momento de envío de cada paquete, para medir la latencia
    private readonly double[] _sentTime = new double[1024];
    private readonly uint[] _sentSequence = new uint[1024];
    private readonly int[] _sentBytes = new int[1024];

    // Mensajes no fiables del tick actual (solo hilo de red)
    private readonly byte[] _unreliableData = new byte[NetConstants.MaxMessageSize * 24];
    private readonly int[] _unreliableOffset = new int[MaxUnreliablePerTick];
    private readonly int[] _unreliableLength = new int[MaxUnreliablePerTick];
    private int _unreliableCount;
    private int _unreliableUsed;

    // Escritura de un mensaje en curso desde el hilo principal (BeginReliable/BeginUnreliable)
    private readonly PacketWriter _messageWriter = new();
    private byte[] _writingBuffer;
    private int _writing; // 0 = nada, 1 = fiable, 2 = no fiable
    private ReliableChannel _writingChannel = ReliableChannel.World;

    // Escritor propio del hilo de red para trozos de datos grandes (nunca comparte estado con _messageWriter)
    private readonly PacketWriter _chunkWriter = new();

    // Cola de salida del hilo principal hacia el hilo de red (doble cola intercambiada bajo bloqueo corto)
    private readonly object _outboundLock = new();
    private Queue<OutboundCommand> _outbound = new();
    private Queue<OutboundCommand> _outboundWork = new();
    private bool _outboundClosed;

    /// <summary>
    /// Ritmo de envío con el que empieza cada conexión. Después se adapta a la conexión como las descargas de fondo de
    /// Windows o BitTorrent (LEDBAT): sube mientras la latencia no crece sobre la más baja reciente y baja en cuanto los
    /// paquetes hacen cola (en el router, la VPN o Steam). Rige todo lo fiable (eventos, ráfagas de un cambio de sala,
    /// reenvíos) y las transferencias grandes (el mundo al unirse, las skins); el primer paquete de cada tick sale siempre,
    /// con el estado de los jugadores y lo más urgente. Así la cola se queda en este PC, donde los golpes y los eventos
    /// pasan delante, y no en el router, donde esperan detrás de todo. Antes las transferencias de fondo iban a 2 MB/s fijos
    /// (por red local, 80 MB tardaban 40 s) y las ráfagas y el mundo salían sin ritmo: por un enlace estrecho llenaban la
    /// cola, se perdían paquetes y el estado del compañero llegaba con medio segundo de retraso.
    /// </summary>
    public const int StartBytesPerSecond = 1024 * 1024;

    /// <summary>Ritmo más alto (red local o fibra).</summary>
    public const int MaxBulkBytesPerSecond = 8 * 1024 * 1024;

    /// <summary>Ritmo más bajo: con la red saturada lo fiable sigue avanzando.</summary>
    public const int MinBytesPerSecond = 128 * 1024;

    /// <summary>
    /// Retraso por cola que se tolera sobre la latencia más baja reciente: por debajo el ritmo sube; por encima del doble
    /// baja. 25 ms no se notan al jugar y bastan para distinguir una cola de la variación normal de la red.
    /// </summary>
    private const double QueueDelayTarget = 0.025;

    /// <summary>La latencia más baja se busca en ventanas de este tiempo (si la ruta cambia, la vieja deja de contar).</summary>
    private const double BaseRttWindow = 30;

    // Transferencias grandes salientes y entrantes (solo hilo de red; las de baja prioridad, en su propia cola)
    private readonly Queue<LargeOutgoing> _largeOut = new();
    private readonly Queue<LargeOutgoing> _largeLow = new();

    // Control del ritmo de envío (solo hilo de red; el ritmo se lee también desde el registro)
    private double _sendRate = StartBytesPerSecond;
    private double _sendBudget;
    private double _sendBudgetAt = -1;
    private bool _slowStart = true;
    private double _controlAt = -1;
    private double _intervalMinRtt = double.MaxValue;
    private long _intervalSent;
    private long _intervalAcked;
    private int _intervalPackets;
    private long _intervalResendsAt;
    private double _baseRttNow = double.MaxValue;
    private double _baseRttPrevious = double.MaxValue;
    private double _baseRttSince = -1;
    private ushort _nextLargeId;
    private readonly Dictionary<ushort, LargeIncoming> _largeIn = new();

    // Estadísticas compartidas de forma atómica entre el hilo de red y el hilo principal (HUD / registro)
    private int _state = (int) ConnectionState.Handshaking;
    private double _lastReceive;
    private double _smoothedRtt = 0.1;
    private double _minRtt = double.MaxValue;
    private int _reliablePending;
    private long _reliableResends;
    private int _largePendingBytes;
    // Paquetes aceptados y números de secuencia que avanzó el otro extremo: la diferencia son los que se perdieron por el
    // camino (los que llegan tarde pero dentro de la ventana cuentan como recibidos)
    private long _packetsAccepted;
    private long _packetsExpected;

    /// <summary>Dirección del otro extremo.</summary>
    public IPEndPoint EndPoint { get; }

    public ConnectionState State {
        get => (ConnectionState) Volatile.Read(ref _state);
        internal set => Volatile.Write(ref _state, (int) value);
    }

    /// <summary>Id del jugador asignado por el servidor (0 hasta que se acepta).</summary>
    public ushort Id { get; internal set; }

    /// <summary>Nombre del jugador (lo envía el cliente al conectarse).</summary>
    public string Name { get; internal set; } = string.Empty;

    /// <summary>Versión del mod del otro extremo.</summary>
    public string RemoteVersion { get; internal set; } = string.Empty;

    /// <summary>Latencia de ida y vuelta suavizada, en segundos.</summary>
    public double Rtt => Volatile.Read(ref _smoothedRtt);

    /// <summary>Datos libres para las capas superiores.</summary>
    public object UserData { get; set; }

    /// <summary>Por qué se cerró (si está cerrada).</summary>
    public DisconnectReason DisconnectReason { get; internal set; }

    // Saludo (solo hilo de red)
    internal KeyExchange KeyExchange;
    internal byte[] RemotePublicKey;
    internal byte[] RemoteRandom;
    internal byte[] ChallengeDatagram;
    internal int ChallengeLength;

    internal NetConnection(NetPeer peer, IPEndPoint endPoint, BufferPool messagePool, double now) {
        _peer = peer;
        EndPoint = endPoint;
        _messagePool = messagePool;
        for (var i = 0; i < ReliableChannels.Count; i++) {
            _reliableSenders[i] = new ReliableSender(messagePool);
            _reliableReceivers[i] = new ReliableReceiver(messagePool);
        }

        Volatile.Write(ref _lastReceive, now);
    }

    internal void SetCiphers(PacketCipher send, PacketCipher receive) {
        _sendCipher = send;
        _receiveCipher = receive;
    }

    internal double LastReceive => Volatile.Read(ref _lastReceive);

    /// <summary>Segundos desde el último paquete auténtico del otro extremo (para el aviso de conexión inestable).</summary>
    public double SilentSeconds => NetPeer.Now - Volatile.Read(ref _lastReceive);

    /// <summary>Mensajes fiables pendientes de confirmar entre todos los canales.</summary>
    public int ReliablePending => Volatile.Read(ref _reliablePending);

    /// <summary>Mensajes fiables reenviados en total entre todos los canales (registro y pruebas).</summary>
    public long ReliableResends => Volatile.Read(ref _reliableResends);

    /// <summary>Paquetes auténticos recibidos y aceptados (para la pérdida del registro).</summary>
    public long PacketsAccepted => Interlocked.Read(ref _packetsAccepted);

    /// <summary>Paquetes que el otro extremo numeró desde el primero que llegó: los no aceptados se perdieron.</summary>
    public long PacketsExpected => Interlocked.Read(ref _packetsExpected);

    /// <summary>Si ya se avisó en el registro de que no llega nada (para avisar también cuando vuelva a llegar).</summary>
    internal bool SilenceReported;

    /// <summary>
    /// Estado de la conexión para el registro: con él, un corte o un silencio se puede diagnosticar con solo el
    /// SilksongCoop.log (red saturada, el otro dejó de enviar o el juego se paró).
    /// </summary>
    internal string DescribeStats(double now) {
        var smoothed = Volatile.Read(ref _smoothedRtt);
        var minRtt = Volatile.Read(ref _minRtt);
        var min = minRtt == double.MaxValue ? 0 : minRtt;
        return $"latencia {smoothed * 1000:0} ms (mínima {min * 1000:0} ms), sin recibir desde hace " +
               $"{now - Volatile.Read(ref _lastReceive):0.0} s, fiables sin confirmar {ReliablePending}, datos grandes pendientes " +
               $"{LargeBytesPending / 1024} KB, ritmo {SendRate / 1048576:0.00} MB/s, reenvíos {ReliableResends}, " +
               $"enviado {_bytesSent / 1024} KB, recibido {_bytesReceived / 1024} KB";
    }

    /// <summary>Ritmo de envío actual, en bytes por segundo (registro y pruebas).</summary>
    public double SendRate => Volatile.Read(ref _sendRate);

    /// <summary>Si ya llegó algún paquete auténtico (cifrado con las claves del código).</summary>
    internal bool ReceivedAny => _receivedAny;

    private void UpdateSenderStats() {
        var pending = 0;
        long resends = 0;
        for (var i = 0; i < ReliableChannels.Count; i++) {
            pending += _reliableSenders[i].InFlight;
            resends += _reliableSenders[i].Resends;
        }

        Volatile.Write(ref _reliablePending, pending);
        Volatile.Write(ref _reliableResends, resends);
    }

    // =====================================================================================================
    // Envío desde las capas superiores (hilo principal)
    // =====================================================================================================

    /// <summary>
    /// Empieza un mensaje fiable en el canal por defecto (<see cref="ReliableChannel.World"/>): se escribe en el
    /// escritor devuelto (el primer byte, el tipo de mensaje) y se termina con <see cref="EndMessage"/>.
    /// </summary>
    /// <param name="reserve">Bytes que se dejan libres al final (el host añade quién lo envía al reenviarlo).</param>
    public PacketWriter BeginReliable(int reserve = 0) => Begin(1, ReliableChannel.World, reserve);

    /// <summary>
    /// Empieza un mensaje fiable en el canal indicado (<see cref="ReliableChannel"/>). Llegará una vez y en orden
    /// dentro de ese canal, sin quedar retenido por paquetes perdidos de otros canales.
    /// </summary>
    /// <param name="channel">Canal fiable independiente por el que viajará el mensaje.</param>
    /// <param name="reserve">Bytes que se dejan libres al final (el host añade quién lo envía al reenviarlo).</param>
    public PacketWriter BeginReliable(ReliableChannel channel, int reserve = 0) => Begin(1, channel, reserve);

    /// <summary>
    /// Empieza un mensaje no fiable (estado continuo): se envía en el siguiente tick y no se reenvía si se pierde.
    /// </summary>
    public PacketWriter BeginUnreliable(int reserve = 0) => Begin(2, ReliableChannel.World, reserve);

    /// <summary>Mensajes empezados que se descartaron porque quien los escribía falló a medias.</summary>
    public int AbandonedMessages { get; private set; }

    private PacketWriter Begin(int kind, ReliableChannel channel, int reserve) {
        // Uno a medio escribir es de alguien que falló entre Begin y EndMessage: se descarta y se devuelve su búfer.
        // Antes se lanzaba una excepción y todo lo siguiente a esa conexión fallaba para siempre
        if (_writing != 0) {
            AbandonedMessages++;
            if (_writingBuffer != null) {
                _messagePool.Return(_writingBuffer);
                _writingBuffer = null;
            }
        }

        var buffer = _messagePool.Rent();
        _writing = kind;
        _writingChannel = channel;
        _writingBuffer = buffer;
        _messageWriter.Reset(buffer, 0, buffer.Length - Math.Max(0, reserve));
        return _messageWriter;
    }

    /// <summary>Descarta el mensaje empezado sin enviarlo (quien lo escribía falló a medias).</summary>
    public void CancelMessage() {
        _writing = 0;
        if (_writingBuffer != null) {
            _messagePool.Return(_writingBuffer);
            _writingBuffer = null;
        }
    }

    /// <summary>Termina el mensaje empezado con <see cref="BeginReliable"/> o <see cref="BeginUnreliable"/>.</summary>
    public void EndMessage() {
        var kind = _writing;
        var channel = _writingChannel;
        var buffer = _writingBuffer;
        _writing = 0;
        _writingBuffer = null;
        if (buffer == null) {
            return;
        }

        var length = _messageWriter.Length;
        if (length == 0 || State == ConnectionState.Disconnected) {
            _messagePool.Return(buffer);
            return;
        }

        if (_peer.IsThreaded) {
            bool queued;
            lock (_outboundLock) {
                if (_outboundClosed) {
                    queued = false;
                } else {
                    _outbound.Enqueue(new OutboundCommand {
                        Kind = kind == 1 ? OutboundKind.Reliable : OutboundKind.Unreliable,
                        Channel = channel,
                        Buffer = buffer,
                        Length = length
                    });
                    queued = true;
                }
            }

            if (!queued) {
                _messagePool.Return(buffer);
            } else {
                _peer.Wake();
            }

            return;
        }

        if (kind == 1) {
            _reliableSenders[(int) channel].Enqueue(buffer, length);
            UpdateSenderStats();
        } else {
            EnqueueUnreliableOwned(buffer, length);
        }
    }

    /// <summary>Envía un mensaje de control fiable desde el propio hilo de red (saludo).</summary>
    internal void EnqueueControlReliable(byte[] data, int length, ReliableChannel channel = ReliableChannel.World) {
        var buffer = _messagePool.Rent();
        System.Buffer.BlockCopy(data, 0, buffer, 0, length);
        _reliableSenders[(int) channel].Enqueue(buffer, length);
        UpdateSenderStats();
    }

    /// <summary>Envía un mensaje de control no fiable desde el propio hilo de red (aviso de cierre).</summary>
    internal void EnqueueControlUnreliable(byte[] data, int length) {
        AppendUnreliable(data, 0, length);
    }

    private void EnqueueUnreliableOwned(byte[] buffer, int length) {
        try {
            AppendUnreliable(buffer, 0, length);
        } finally {
            _messagePool.Return(buffer);
        }
    }

    private void AppendUnreliable(byte[] data, int offset, int length) {
        if (_unreliableCount < MaxUnreliablePerTick && _unreliableUsed + length <= _unreliableData.Length) {
            System.Buffer.BlockCopy(data, offset, _unreliableData, _unreliableUsed, length);
            _unreliableOffset[_unreliableCount] = _unreliableUsed;
            _unreliableLength[_unreliableCount] = length;
            _unreliableCount++;
            _unreliableUsed += length;
        } else if (++_droppedUnreliable == 1 || _droppedUnreliable % 500 == 0) {
            _peer.LogWarning($"No cabe en el tick un mensaje no fiable para {PeerLabel.Of(EndPoint)}: se descarta (van {_droppedUnreliable})");
        }
    }

    /// <summary>
    /// Envía datos grandes (partida al unirse, skins...) troceados por el canal <see cref="ReliableChannel.Bulk"/>.
    /// El receptor los recibe enteros en <see cref="INetListener.OnLargeMessage"/> con el mismo
    /// <paramref name="kind"/>. Se copian: el array es del llamador.
    /// </summary>
    public void SendLarge(byte kind, byte[] data, int length) => SendLarge(kind, data, length, false);

    /// <summary>
    /// Como <see cref="SendLarge(byte, byte[], int)"/>; con <paramref name="lowPriority"/> va en segundo plano: solo
    /// cuando no hay otra transferencia grande pendiente. Las dos van al ritmo que deja la conexión (ver
    /// <see cref="StartBytesPerSecond"/>).
    /// </summary>
    /// <param name="shared">
    /// El array no cambia nunca (el paquete de una skin): se envía tal cual, sin copiarlo. Copiar una parte de 64 MB costaba
    /// unos 16 ms del hilo del juego por cada jugador que la pedía, y otra copia entera en memoria.
    /// </param>
    public void SendLarge(byte kind, byte[] data, int length, bool lowPriority, bool shared = false) {
        if (length > MaxLargeTransfer) {
            throw new ArgumentException("Transferencia demasiado grande");
        }

        if (State == ConnectionState.Disconnected) {
            return;
        }

        var copy = data;
        if (!shared || length != data.Length) {
            copy = new byte[length];
            System.Buffer.BlockCopy(data, 0, copy, 0, length);
        }

        QueueLarge(kind, copy, length, lowPriority, null, null);
    }

    /// <summary>
    /// Como <see cref="SendLarge(byte, byte[], int, bool, bool)"/> con un búfer de <see cref="LargeBuffers"/>: esta
    /// conexión se queda con uno de sus dueños (quien llama ya lo apartó con <see cref="SharedBuffer.Share"/>) y lo suelta
    /// al encolar el último trozo o si la conexión se cierra antes. <paramref name="onDone"/> se llama entonces (en el hilo
    /// de red), una sola vez, se haya enviado o no.
    /// </summary>
    public void SendLarge(byte kind, SharedBuffer buffer, bool lowPriority, Action onDone) {
        if (buffer.Length > MaxLargeTransfer || State == ConnectionState.Disconnected) {
            buffer.Release();
            onDone?.Invoke();
            return;
        }

        QueueLarge(kind, buffer.Data, buffer.Length, lowPriority, buffer, onDone);
    }

    private void QueueLarge(byte kind, byte[] copy, int length, bool lowPriority, SharedBuffer shared, Action onDone) {
        if (_peer.IsThreaded) {
            lock (_outboundLock) {
                if (_outboundClosed) {
                    shared?.Release();
                    onDone?.Invoke();
                    return;
                }

                _outbound.Enqueue(new OutboundCommand {
                    Kind = OutboundKind.Large,
                    LargeKind = kind,
                    Buffer = copy,
                    Length = length,
                    LowPriority = lowPriority,
                    Shared = shared,
                    OnDone = onDone
                });
                Interlocked.Add(ref _largePendingBytes, length);
            }

            _peer.Wake();
            return;
        }

        Interlocked.Add(ref _largePendingBytes, length);
        (lowPriority ? _largeLow : _largeOut).Enqueue(new LargeOutgoing {
            Id = _nextLargeId++, Kind = kind, Data = copy, Length = length, Shared = shared, OnDone = onDone
        });
    }

    /// <summary>Bytes de transferencias grandes que faltan por enviar (para mostrar progreso).</summary>
    public int LargeBytesPending => Math.Max(0, Volatile.Read(ref _largePendingBytes));

    /// <summary>Cierra la conexión avisando al otro extremo.</summary>
    public void Disconnect() => Disconnect(DisconnectReason.Closed);

    /// <summary>Cierra la conexión avisando al otro extremo de por qué.</summary>
    public void Disconnect(DisconnectReason reason) {
        if (_peer.IsThreaded) {
            lock (_outboundLock) {
                if (_outboundClosed) {
                    return;
                }

                _outbound.Enqueue(new OutboundCommand {
                    Kind = OutboundKind.Disconnect,
                    DisconnectReason = reason
                });
            }

            _peer.Wake();
            return;
        }

        _peer.CloseConnection(this, reason, true);
    }

    /// <summary>
    /// Drena en el hilo de red los comandos encolados por el hilo principal (mensajes, datos grandes y cierres).
    /// Devuelve false si la conexión se cerró durante el drenado.
    /// </summary>
    internal bool DrainOutbound() {
        Queue<OutboundCommand> batch;
        lock (_outboundLock) {
            if (_outbound.Count == 0) {
                return State != ConnectionState.Disconnected;
            }

            batch = _outbound;
            _outbound = _outboundWork;
            _outboundWork = batch;
        }

        var touchedReliable = false;
        while (batch.Count > 0) {
            var cmd = batch.Dequeue();
            if (State == ConnectionState.Disconnected) {
                ReturnOutboundBuffer(cmd);
                continue;
            }

            switch (cmd.Kind) {
                case OutboundKind.Reliable:
                    _reliableSenders[(int) cmd.Channel].Enqueue(cmd.Buffer, cmd.Length);
                    touchedReliable = true;
                    break;
                case OutboundKind.Unreliable:
                    EnqueueUnreliableOwned(cmd.Buffer, cmd.Length);
                    break;
                case OutboundKind.Large:
                    (cmd.LowPriority ? _largeLow : _largeOut).Enqueue(new LargeOutgoing {
                        Id = _nextLargeId++,
                        Kind = cmd.LargeKind,
                        Data = cmd.Buffer,
                        Length = cmd.Length,
                        Shared = cmd.Shared,
                        OnDone = cmd.OnDone
                    });
                    break;
                case OutboundKind.Disconnect:
                    _peer.CloseConnection(this, cmd.DisconnectReason, true);
                    break;
            }
        }

        if (touchedReliable) {
            UpdateSenderStats();
        }

        return State != ConnectionState.Disconnected;
    }

    private void ReturnOutboundBuffer(OutboundCommand cmd) {
        if ((cmd.Kind == OutboundKind.Reliable || cmd.Kind == OutboundKind.Unreliable) && cmd.Buffer != null) {
            _messagePool.Return(cmd.Buffer);
        } else if (cmd.Kind == OutboundKind.Large) {
            Interlocked.Add(ref _largePendingBytes, -cmd.Length);
            FinishOutgoing(cmd.Shared, cmd.OnDone);
        }
    }

    /// <summary>Suelta el búfer de un envío grande y avisa de que acabó (enviado o descartado).</summary>
    private void FinishOutgoing(SharedBuffer shared, Action onDone) {
        shared?.Release();
        if (onDone == null) {
            return;
        }

        try {
            onDone();
        } catch (Exception e) {
            _peer.LogWarning($"Fallo al acabar una transferencia grande: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Descarta las transferencias grandes por enviar (la conexión se cierra) soltando sus búferes.</summary>
    private void DropOutgoing(Queue<LargeOutgoing> queue) {
        while (queue.Count > 0) {
            var transfer = queue.Dequeue();
            FinishOutgoing(transfer.Shared, transfer.OnDone);
        }
    }

    // =====================================================================================================
    // Construcción de paquetes (llamado por el peer en cada tick, en el hilo de red)
    // =====================================================================================================

    /// <summary>Sin recibir nada durante este tiempo, los reenvíos se espacian (ver <see cref="ResendDelay"/>).</summary>
    private const double ResendBackoffAfter = 1.0;

    /// <summary>Reenvío más espaciado durante un corte: cada mensaje pendiente, una vez por segundo como mucho.</summary>
    private const double MaxResendDelay = 1.0;

    /// <summary>
    /// Retraso de reenvío de los mensajes fiables según la latencia. Durante un corte (no llega nada del otro lado) se
    /// espacia con el silencio hasta <see cref="MaxResendDelay"/>: en cuanto llega algo, vuelve al ritmo normal y lo
    /// pendiente sale en el siguiente tick.
    /// </summary>
    private double ResendDelay(double now) {
        var delay = System.Math.Max(0.05, _smoothedRtt * 1.5);
        var silent = now - _lastReceive;
        if (silent <= ResendBackoffAfter) {
            return delay;
        }

        return System.Math.Max(delay, System.Math.Min(MaxResendDelay, silent * 0.25));
    }

    /// <summary>
    /// Encola trozos de transferencias grandes en el canal <see cref="ReliableChannel.Bulk"/> sin dejar sin confirmar más de
    /// lo que sale en latencia y media al ritmo actual. Qué paquetes salen lo decide después el ritmo de envío
    /// (<see cref="SendTick"/>), con Bulk siempre el último de cada paquete. Las de baja prioridad, solo sin otras pendientes.
    /// </summary>
    private void FeedLargeTransfers(double now) {
        if (_largeOut.Count == 0 && _largeLow.Count == 0) {
            return;
        }

        var baseRtt = BaseRtt;
        var rtt = baseRtt == double.MaxValue ? _smoothedRtt : baseRtt;
        var maxInFlight = (int) System.Math.Min(NetConstants.ReliableWindow - 64,
            System.Math.Max(48, _sendRate * System.Math.Max(rtt, 0.02) * 1.5 / LargeChunkData + 16));
        var bulk = _reliableSenders[(int) ReliableChannel.Bulk];
        var enqueued = false;
        while (bulk.Unacked < maxInFlight && bulk.FreeSlots > 64) {
            var queue = _largeOut.Count > 0 ? _largeOut : _largeLow;
            if (queue.Count == 0) {
                break;
            }

            EnqueueChunk(queue, bulk, now);
            enqueued = true;
        }

        if (enqueued) {
            UpdateSenderStats();
        }
    }

    private double BaseRtt => System.Math.Min(_baseRttNow, _baseRttPrevious);

    /// <summary>
    /// Ajusta el ritmo de envío una vez por latencia sin cola (entre 50 y 500 ms). Compara la latencia más baja de ese rato
    /// con la más baja reciente: lo que sobra es lo que esperan los paquetes en una cola. Hasta la primera cola sube un 25 %
    /// cada vez (por red local llega al tope en menos de un segundo); después, en proporción a lo que falta o sobra para el
    /// objetivo, y con más del doble baja un 30 %. Solo sube si de verdad se usó el ritmo y solo baja si este PC estaba
    /// enviando (con poco que enviar la latencia no dice nada del enlace ni la cola es suya). Una pérdida grande (más del
    /// 15 % reenviado) también lo baja un poco; la pérdida suelta del wifi no, porque no es cola.
    /// </summary>
    private void UpdateSendRate(double now) {
        if (_controlAt < 0) {
            StartControlInterval(now);
            return;
        }

        var baseRtt = BaseRtt;
        var interval = System.Math.Max(0.05, System.Math.Min(0.5, baseRtt == double.MaxValue ? _smoothedRtt : baseRtt));
        var elapsed = now - _controlAt;
        if (elapsed < interval) {
            return;
        }

        var rate = _sendRate;
        var usage = _intervalSent / elapsed / rate;
        var resends = ReliableResendsNow() - _intervalResendsAt;
        var lost = _intervalPackets >= 20 && resends > _intervalPackets * 0.15;
        if (_intervalMinRtt != double.MaxValue && baseRtt != double.MaxValue) {
            var queueDelay = _intervalMinRtt - baseRtt;
            if (queueDelay > QueueDelayTarget * 2 && usage > 0.25) {
                // Con cola, de una vez a lo que el otro lado confirmó recibir en este rato (lo que da el enlace), sin
                // subir: si el ritmo empezó muy por encima, en una sola latencia queda cerca y no en varias de un 30 %
                var delivered = _intervalAcked / elapsed;
                rate = System.Math.Min(rate * 0.7, System.Math.Max(MinBytesPerSecond, delivered * 0.9));
                _slowStart = false;
            } else if (_slowStart) {
                if (queueDelay < QueueDelayTarget / 2 && usage > 0.5) {
                    rate *= 1.25;
                } else if (queueDelay >= QueueDelayTarget / 2 && usage > 0.25) {
                    _slowStart = false;
                }
            } else if (usage > 0.5 || queueDelay > QueueDelayTarget && usage > 0.25) {
                var off = (QueueDelayTarget - queueDelay) / QueueDelayTarget;
                rate *= 1 + 0.08 * System.Math.Max(-1, System.Math.Min(1, off));
            }
        }

        if (lost && usage > 0.25) {
            rate *= 0.85;
            _slowStart = false;
        }

        Volatile.Write(ref _sendRate, System.Math.Max(MinBytesPerSecond, System.Math.Min(MaxBulkBytesPerSecond, rate)));
        StartControlInterval(now);
    }

    private void StartControlInterval(double now) {
        _controlAt = now;
        _intervalMinRtt = double.MaxValue;
        _intervalSent = 0;
        _intervalAcked = 0;
        _intervalPackets = 0;
        _intervalResendsAt = ReliableResendsNow();
    }

    private long ReliableResendsNow() {
        long resends = 0;
        for (var i = 0; i < ReliableChannels.Count; i++) {
            resends += _reliableSenders[i].Resends;
        }

        return resends;
    }

    /// <summary>Una medida de latencia: para la más baja del rato (control del ritmo) y la más baja reciente.</summary>
    private void SampleRtt(double sample, double now) {
        if (sample < _intervalMinRtt) {
            _intervalMinRtt = sample;
        }

        if (_baseRttSince < 0 || now - _baseRttSince > BaseRttWindow) {
            _baseRttPrevious = _baseRttNow;
            _baseRttNow = double.MaxValue;
            _baseRttSince = now;
        }

        if (sample < _baseRttNow) {
            _baseRttNow = sample;
        }
    }

    /// <summary>Encola el siguiente trozo de la primera transferencia de la cola en Bulk. Devuelve los bytes de datos.</summary>
    private int EnqueueChunk(Queue<LargeOutgoing> queue, ReliableSender bulk, double now) {
        var transfer = queue.Peek();
        if (transfer.Offset == 0) {
            transfer.StartedAt = now;
        }

        var chunk = System.Math.Min(LargeChunkData, transfer.Length - transfer.Offset);
        var buffer = _messagePool.Rent();
        _chunkWriter.Reset(buffer, 0, buffer.Length);
        _chunkWriter.WriteByte(ControlMessage.LargeChunk);
        _chunkWriter.WriteUShort(transfer.Id);
        _chunkWriter.WriteByte(transfer.Kind);
        _chunkWriter.WriteUInt((uint) transfer.Length);
        _chunkWriter.WriteUInt((uint) transfer.Offset);
        _chunkWriter.WriteBytes(transfer.Data, transfer.Offset, chunk);
        bulk.Enqueue(buffer, _chunkWriter.Length);
        transfer.Offset += chunk;
        Interlocked.Add(ref _largePendingBytes, -chunk);
        if (transfer.Offset >= transfer.Length) {
            queue.Dequeue();
            // Lo que tardó en salir y a qué ritmo, para diagnosticar con el registro una skin o un mundo lento
            if (transfer.Length >= 1024 * 1024) {
                var seconds = System.Math.Max(0.001, now - transfer.StartedAt);
                _peer.LogWarning($"Transferencia grande de tipo {transfer.Kind} enviada {_peer.DescribeTo(this)}: " +
                                 $"{transfer.Length / 1048576.0:0.0} MB en {seconds:0.0} s " +
                                 $"({transfer.Length / 1048576.0 / seconds:0.0} MB/s, ritmo final {_sendRate / 1048576:0.0} MB/s)");
            }

            // Cada trozo ya está copiado en su mensaje: el búfer ya no hace falta
            FinishOutgoing(transfer.Shared, transfer.OnDone);
        }

        return chunk;
    }

    /// <summary>
    /// Envía los paquetes de este tick si hay algo que mandar: mensajes, un reenvío que ya toca, acuses de mensajes fiables
    /// recibidos o el latido (como mucho <see cref="KeepAliveSeconds"/> sin enviar). Antes salía un paquete en cada tick
    /// aunque fuera vacío: con los dos jugadores quietos eran unos 2 KB/s solo de cabeceras, cifrado y acuses.
    /// </summary>
    internal void SendTick(double now, byte[] plain, byte[] datagram, PacketWriter writer) {
        if (_sendCipher == null) {
            return;
        }

        FeedLargeTransfers(now);
        UpdateSendRate(now);
        // Presupuesto de bytes del ritmo, acumulado como mucho para dos ticks (tras una pausa no sale una ráfaga)
        if (_sendBudgetAt >= 0) {
            _sendBudget = System.Math.Min(_sendBudget + (now - _sendBudgetAt) * _sendRate,
                System.Math.Max(_sendRate * 2 / NetConstants.TickRate, 2 * NetConstants.MaxDatagramSize));
        }

        _sendBudgetAt = now;
        var nextUnreliable = 0;
        var resendDelay = ResendDelay(now);
        if (!MustSend(now, resendDelay)) {
            return;
        }

        _ackOwed = false;
        _lastDatagramAt = now;
        for (var packet = 0; packet < NetConstants.MaxBulkPacketsPerTick; packet++) {
            // El primer paquete sale siempre (estado y lo más urgente); los demás, mientras quede presupuesto del ritmo
            if (packet > 0 && _sendBudget <= 0) {
                break;
            }

            // Pasados los paquetes normales de un tick, solo siguen los trozos de las transferencias grandes: una ráfaga
            // de eventos (cambio de sala) por red rápida sale como antes, en paquetes de 56 por tick como mucho
            if (packet >= NetConstants.MaxPacketsPerTick && !OnlyBulkLeft(nextUnreliable, now, resendDelay)) {
                break;
            }

            var sequence = _localSequence++;
            writer.Reset(plain, 0, NetConstants.MaxDatagramSize - NetConstants.DataHeaderSize - NetConstants.TagSize);
            writer.WriteUInt(_receivedAny ? _remoteSequence : 0);
            writer.WriteULong(_remoteAckBits);

            // Primero lo no fiable del tick (estado más reciente)
            while (nextUnreliable < _unreliableCount) {
                var length = _unreliableLength[nextUnreliable];
                if (1 + 2 + length > writer.Remaining) {
                    break;
                }

                writer.WriteByte((byte) RecordKind.Unreliable);
                writer.WriteVarUInt((uint) length);
                writer.WriteBytes(_unreliableData, _unreliableOffset[nextUnreliable], length);
                nextUnreliable++;
            }

            // Después los 4 canales fiables en orden de prioridad: Combat → World → Social → Bulk
            var record = (int) (sequence % PacketHistory);
            var recordBase = record * MaxMessagesPerPacket;
            var recordCount = 0;
            _packetSequence[record] = sequence;

            var reliableLeft = false;
            for (var c = 0; c < ReliableChannels.Count; c++) {
                if (_reliableSenders[c].WriteMessages(writer, (byte) c, _packetRecordChannel, _packetRecordId,
                        recordBase, ref recordCount, MaxMessagesPerPacket, now, resendDelay)) {
                    reliableLeft = true;
                }
            }

            _packetRecordCount[record] = recordCount;
            SendData(sequence, plain, writer.Length, datagram, now);

            var unreliableLeft = nextUnreliable < _unreliableCount;
            if (!unreliableLeft && !reliableLeft) {
                break;
            }

            FeedLargeTransfers(now);
        }

        _unreliableCount = 0;
        _unreliableUsed = 0;
        UpdateSenderStats();
    }

    /// <summary>Si lo que queda por enviar en este tick es solo del canal de las transferencias grandes.</summary>
    private bool OnlyBulkLeft(int nextUnreliable, double now, double resendDelay) {
        if (nextUnreliable < _unreliableCount) {
            return false;
        }

        for (var c = 0; c < ReliableChannels.Count; c++) {
            if (c != (int) ReliableChannel.Bulk && _reliableSenders[c].HasDue(now, resendDelay)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Paquetes recibidos sin enviar nada de vuelta a partir de los que se acusan enseguida, sin esperar al tick. El campo de
    /// acuses cubre 64 paquetes: con una transferencia grande rápida llegan más de 64 por tick y los que quedaban fuera se
    /// reenviaban sin hacer falta.
    /// </summary>
    private const int EarlyAckPackets = 32;

    private int _receivedSinceSend;

    /// <summary>Si toca acusar ya lo recibido (ver <see cref="EarlyAckPackets"/>).</summary>
    internal bool OwesEarlyAck => _receivedSinceSend >= EarlyAckPackets && _sendCipher != null;

    /// <summary>Envía un paquete solo con los acuses, fuera del tick (hilo de red).</summary>
    internal void SendAck(double now, byte[] plain, byte[] datagram, PacketWriter writer) {
        if (_sendCipher == null || State == ConnectionState.Disconnected) {
            return;
        }

        var sequence = _localSequence++;
        writer.Reset(plain, 0, NetConstants.MaxDatagramSize - NetConstants.DataHeaderSize - NetConstants.TagSize);
        writer.WriteUInt(_receivedAny ? _remoteSequence : 0);
        writer.WriteULong(_remoteAckBits);
        var record = (int) (sequence % PacketHistory);
        _packetSequence[record] = sequence;
        _packetRecordCount[record] = 0;
        _ackOwed = false;
        SendData(sequence, plain, writer.Length, datagram, now);
    }

    /// <summary>Lo más que se pasa sin enviar nada (latido: acuses para la latencia y que el otro sepa que seguimos).</summary>
    internal const double KeepAliveSeconds = 0.1;

    /// <summary>Llegó un mensaje fiable desde el último paquete enviado: se acusa en el tick siguiente.</summary>
    private bool _ackOwed;

    private double _lastDatagramAt = double.MinValue;

    private bool MustSend(double now, double resendDelay) {
        if (_unreliableCount > 0 || _ackOwed || now - _lastDatagramAt >= KeepAliveSeconds) {
            return true;
        }

        for (var c = 0; c < ReliableChannels.Count; c++) {
            if (_reliableSenders[c].HasDue(now, resendDelay)) {
                return true;
            }
        }

        return false;
    }

    private void SendData(uint sequence, byte[] plain, int plainLength, byte[] datagram, double now) {
        // Cabecera en claro: firma, tipo y secuencia (también datos asociados del cifrado)
        WriteHeader(datagram, sequence);
        var cipherLength = _sendCipher.Encrypt(sequence, datagram, 0, NetConstants.DataHeaderSize,
            plain, 0, plainLength, datagram, NetConstants.DataHeaderSize);
        _sentTime[sequence % 1024] = now;
        _sentSequence[sequence % 1024] = sequence;
        _sentBytes[sequence % 1024] = NetConstants.DataHeaderSize + cipherLength;
        _receivedSinceSend = 0;
        _sendBudget -= NetConstants.DataHeaderSize + cipherLength;
        _intervalSent += NetConstants.DataHeaderSize + cipherLength;
        _intervalPackets++;
        _peer.Transport.Send(datagram, 0, NetConstants.DataHeaderSize + cipherLength, EndPoint);
        LastDatagramLength = NetConstants.DataHeaderSize + cipherLength;
        _bytesSent += NetConstants.DataHeaderSize + cipherLength;
        _peer.CountSent(NetConstants.DataHeaderSize + cipherLength);
    }

    /// <summary>Largo del último datagrama de datos enviado (0 si aún no salió ninguno); sirve para repetir el aviso de cierre.</summary>
    internal int LastDatagramLength;

    // Bytes de datos enviados y recibidos en total (para el registro)
    private long _bytesSent;
    private long _bytesReceived;

    private static void WriteHeader(byte[] datagram, uint sequence) {
        var magic = NetConstants.Magic;
        datagram[0] = (byte) magic;
        datagram[1] = (byte) (magic >> 8);
        datagram[2] = (byte) (magic >> 16);
        datagram[3] = (byte) (magic >> 24);
        datagram[4] = (byte) DatagramType.Data;
        datagram[5] = (byte) sequence;
        datagram[6] = (byte) (sequence >> 8);
        datagram[7] = (byte) (sequence >> 16);
        datagram[8] = (byte) (sequence >> 24);
    }

    // =====================================================================================================
    // Recepción (hilo de red)
    // =====================================================================================================

    /// <summary>
    /// Procesa un datagrama de datos: lo descifra, descarta repetidos, aplica los acuses y entrega los mensajes.
    /// </summary>
    /// <returns>false si no se pudo descifrar (código incorrecto o datos alterados).</returns>
    internal bool ReceiveData(byte[] datagram, int length, byte[] plain, PacketReader reader, double now) {
        if (_receiveCipher == null || length < NetConstants.DataHeaderSize + NetConstants.TagSize) {
            return false;
        }

        var sequence = (uint) (datagram[5] | datagram[6] << 8 | datagram[7] << 16 | datagram[8] << 24);
        var plainLength = _receiveCipher.Decrypt(sequence, datagram, 0, NetConstants.DataHeaderSize,
            datagram, NetConstants.DataHeaderSize, length - NetConstants.DataHeaderSize, plain, 0);
        if (plainLength < 12) {
            return false;
        }

        // Solo tras comprobar que es auténtico se mira si es repetido (un atacante no puede mover la ventana)
        if (!AcceptSequence(sequence)) {
            return true;
        }

        if (SilenceReported) {
            SilenceReported = false;
            // Sin cortar la conexión: lo fiable que quedó pendiente en los dos lados se reenvía ahora, en orden
            _peer.LogWarning($"Vuelve a llegar la red {_peer.DescribeFrom(this)} tras {now - _lastReceive:0.0} s sin nada; " +
                             $"se ponen al día {ReliablePending} mensajes fiables pendientes");
        }

        Volatile.Write(ref _lastReceive, now);
        _receivedSinceSend++;
        _bytesReceived += length;
        _peer.CountReceived(length);
        reader.Reset(plain, 0, plainLength);
        try {
            var ack = reader.ReadUInt();
            var ackBits = reader.ReadULong();
            ProcessAcks(ack, ackBits, now);

            while (reader.Remaining > 0) {
                var kindByte = reader.ReadByte();
                if (kindByte == (byte) RecordKind.Unreliable) {
                    var messageLength = (int) reader.ReadVarUInt();
                    var offset = reader.Position;
                    reader.Skip(messageLength);
                    Deliver(plain, offset, messageLength);
                } else if (kindByte >= (byte) RecordKind.ReliableBase &&
                           kindByte < (byte) RecordKind.ReliableBase + ReliableChannels.Count) {
                    var channel = kindByte - (byte) RecordKind.ReliableBase;
                    var id = reader.ReadUShort();
                    var messageLength = (int) reader.ReadVarUInt();
                    var offset = reader.Position;
                    reader.Skip(messageLength);
                    _reliableReceivers[channel].Receive(id, plain, offset, messageLength, this);
                    _ackOwed = true;
                } else {
                    throw new PacketException("Registro desconocido");
                }

                if (State == ConnectionState.Disconnected) {
                    break;
                }
            }
        } catch (PacketException e) {
            _peer.LogWarning($"Paquete mal formado de {PeerLabel.Of(EndPoint)}: {e.Message}");
        }

        return true;
    }

    /// <summary>
    /// Paquetes hacia atrás que se aceptan (si no llegaron ya). Con 64, que es lo que cubre el campo de acuses, a 6-8 MB/s
    /// (unos 7000 paquetes por segundo) bastaban 10 ms de desorden en la red para descartar un paquete bueno, y su evento
    /// esperaba al reenvío (unos 200 ms). Lo que llega más de 64 por detrás se acepta igual; solo no se acusa, y el otro lo
    /// reenvía sin hacer falta (el canal fiable descarta el repetido).
    /// </summary>
    private const int ReplayWindow = 1024;

    /// <summary>Secuencias ya aceptadas en la ventana, un bit por secuencia (índice: secuencia % ReplayWindow).</summary>
    private readonly ulong[] _seenSequences = new ulong[ReplayWindow / 64];

    private bool Seen(uint sequence) => (_seenSequences[(sequence % ReplayWindow) >> 6] & (1UL << (int) (sequence & 63))) != 0;

    private void MarkSeen(uint sequence, bool seen) {
        var index = (sequence % ReplayWindow) >> 6;
        var bit = 1UL << (int) (sequence & 63);
        _seenSequences[index] = seen ? _seenSequences[index] | bit : _seenSequences[index] & ~bit;
    }

    /// <summary>Ventana anti-repetición: acepta cada secuencia una sola vez y nada más viejo de <see cref="ReplayWindow"/> paquetes.</summary>
    private bool AcceptSequence(uint sequence) {
        if (!_receivedAny) {
            _receivedAny = true;
            _remoteSequence = sequence;
            _remoteAckBits = 0;
            Array.Clear(_seenSequences, 0, _seenSequences.Length);
            MarkSeen(sequence, true);
            Interlocked.Increment(ref _packetsAccepted);
            Interlocked.Increment(ref _packetsExpected);
            return true;
        }

        if (sequence > _remoteSequence) {
            var shift = sequence - _remoteSequence;
            _remoteAckBits = shift >= 64 ? 0 : (_remoteAckBits << (int) shift) | (1UL << (int) (shift - 1));
            // Las secuencias que se saltan quedan como no recibidas (su sitio en la ventana era de unas mucho más viejas)
            if (shift >= ReplayWindow) {
                Array.Clear(_seenSequences, 0, _seenSequences.Length);
            } else {
                for (var skipped = _remoteSequence + 1; skipped != sequence; skipped++) {
                    MarkSeen(skipped, false);
                }
            }

            MarkSeen(sequence, true);
            _remoteSequence = sequence;
            Interlocked.Increment(ref _packetsAccepted);
            Interlocked.Add(ref _packetsExpected, shift);
            return true;
        }

        if (sequence == _remoteSequence) {
            return false;
        }

        var back = _remoteSequence - sequence - 1;
        if (back >= ReplayWindow - 1 || Seen(sequence)) {
            return false;
        }

        MarkSeen(sequence, true);
        if (back < 64) {
            _remoteAckBits |= 1UL << (int) back;
        }

        Interlocked.Increment(ref _packetsAccepted);
        return true;
    }

    private void ProcessAcks(uint ack, ulong ackBits, double now) {
        if (ack == 0) {
            return;
        }

        var touchedChannels = 0;
        Acknowledge(ack, now, ref touchedChannels);
        for (var i = 0; i < 64; i++) {
            if ((ackBits & (1UL << i)) != 0 && ack > (uint) i + 1) {
                Acknowledge(ack - (uint) i - 1, now, ref touchedChannels);
            }
        }

        if (touchedChannels != 0) {
            for (var c = 0; c < ReliableChannels.Count; c++) {
                if ((touchedChannels & (1 << c)) != 0) {
                    _reliableSenders[c].AdvanceWindow();
                }
            }

            UpdateSenderStats();
        }
    }

    private void Acknowledge(uint sequence, double now, ref int touchedChannels) {
        var slot = sequence % 1024;
        if (_sentSequence[slot] == sequence) {
            _sentSequence[slot] = 0;
            _intervalAcked += _sentBytes[slot];
            var sample = now - _sentTime[slot];
            if (sample >= 0 && sample < 5) {
                var smoothed = _smoothedRtt + (sample - _smoothedRtt) * 0.125;
                Volatile.Write(ref _smoothedRtt, smoothed);
                if (sample < _minRtt) {
                    Volatile.Write(ref _minRtt, sample);
                }

                SampleRtt(sample, now);
            }
        }

        var record = (int) (sequence % PacketHistory);
        if (_packetSequence[record] != sequence) {
            return;
        }

        var count = _packetRecordCount[record];
        var recordBase = record * MaxMessagesPerPacket;
        for (var i = 0; i < count; i++) {
            var channel = _packetRecordChannel[recordBase + i];
            _reliableSenders[channel].AckMessage(_packetRecordId[recordBase + i]);
            touchedChannels |= 1 << channel;
        }

        _packetRecordCount[record] = 0;
        _packetSequence[record] = 0;
    }

    /// <summary>Entrega un mensaje (ya ordenado si es fiable) desde un búfer temporal.</summary>
    void ReliableReceiver.ISink.Deliver(byte[] buffer, int offset, int length) => Deliver(buffer, offset, length);

    /// <summary>Entrega un mensaje guardado en un búfer prestado de <see cref="BufferPool"/> sin volver a copiarlo.</summary>
    void ReliableReceiver.ISink.DeliverOwned(byte[] pooledBuffer, int length) {
        if (length <= 0 || State == ConnectionState.Disconnected) {
            _messagePool.Return(pooledBuffer);
            return;
        }

        // El búfer se devuelve a la reserva una sola vez: devolverlo dos (en un finally interno y otra vez en el catch)
        // lo dejaba repetido en la reserva, y dos mensajes posteriores compartían memoria
        var owned = true;
        try {
            var type = pooledBuffer[0];
            if (type == ControlMessage.LargeChunk) {
                ReceiveLargeChunk(pooledBuffer, 0, length);
                return;
            }

            if (type < ControlMessage.FirstUserType) {
                _peer.DeliverControl(this, pooledBuffer, 0, length);
                return;
            }

            if (_peer.IsThreaded) {
                // En modo hilo dedicado el evento toma la propiedad del búfer y el hilo principal lo devuelve al terminar
                _peer.EnqueueUserMessage(this, pooledBuffer, length);
                owned = false;
                return;
            }

            _peer.DeliverUserMessage(this, pooledBuffer, 0, length);
        } catch (Exception e) {
            ReportDeliverError(e);
        } finally {
            if (owned) {
                _messagePool.Return(pooledBuffer);
            }
        }
    }

    private void Deliver(byte[] buffer, int offset, int length) {
        if (length <= 0 || State == ConnectionState.Disconnected) {
            return;
        }

        // Un fallo al procesar un mensaje se queda en ese mensaje. Antes salía hasta ReceiveData: se perdían los registros
        // fiables que iban detrás en el mismo paquete (ya confirmado, nunca se reenvían) y el receptor los esperaba para
        // siempre; o, en el canal fiable, los guardados desordenados no se entregaban
        try {
            var type = buffer[offset];
            if (type == ControlMessage.LargeChunk) {
                ReceiveLargeChunk(buffer, offset, length);
                return;
            }

            if (type < ControlMessage.FirstUserType) {
                _peer.DeliverControl(this, buffer, offset, length);
                return;
            }

            if (_peer.IsThreaded) {
                // Un registro más largo que el búfer de la reserva se descarta antes de alquilar nada
                if (length > NetConstants.MaxMessageSize) {
                    ReportDeliverError(new InvalidOperationException(
                        $"Mensaje de {length} bytes mayor que el máximo ({NetConstants.MaxMessageSize}); se descarta"));
                    return;
                }

                var copy = _messagePool.Rent();
                try {
                    System.Buffer.BlockCopy(buffer, offset, copy, 0, length);
                } catch {
                    _messagePool.Return(copy);
                    throw;
                }

                _peer.EnqueueUserMessage(this, copy, length);
                return;
            }

            _peer.DeliverUserMessage(this, buffer, offset, length);
        } catch (Exception e) {
            ReportDeliverError(e);
        }
    }

    private void ReportDeliverError(Exception e) {
        if (++_deliverErrors <= 20 || _deliverErrors % 500 == 0) {
            _peer.LogWarning($"Fallo al procesar un mensaje de {PeerLabel.Of(EndPoint)} (van {_deliverErrors}): {e}");
        }
    }

    private int _deliverErrors;

    /// <summary>Transferencias grandes a medio recibir a la vez, como mucho (cada una reserva su tamaño entero).</summary>
    private const int MaxLargeIncoming = 2;

    /// <summary>Una transferencia grande sin trozos nuevos en este tiempo se abandona.</summary>
    private const double LargeIncomingTimeout = 30;

    private void ReceiveLargeChunk(byte[] buffer, int offset, int length) {
        var reader = _peer.ScratchReader;
        reader.Reset(buffer, offset + 1, offset + length);
        var id = reader.ReadUShort();
        var kind = reader.ReadByte();
        var total = reader.ReadUInt();
        var position = reader.ReadUInt();
        var chunk = reader.Remaining;
        if (total > MaxLargeTransfer || position + (ulong) chunk > total) {
            _peer.LogWarning($"Transferencia grande no válida de {PeerLabel.Of(EndPoint)}");
            return;
        }

        if (total > (uint) MaxLargeFor(kind)) {
            // Una sola línea por transferencia: los trozos siguientes del mismo id se ignoran sin repetirla
            if (_largeRejected.Add(id)) {
                _peer.LogWarning($"Transferencia grande de tipo {kind} de {PeerLabel.Of(EndPoint)} pasa su tope " +
                                 $"({total / 1024} KB > {MaxLargeFor(kind) / 1024} KB): se descarta");
            }

            return;
        }

        // Los trozos salen todos del mismo tamaño y alineados, salvo el último: cualquier otra forma es falsa
        if (position % LargeChunkData != 0 || chunk != System.Math.Min((uint) LargeChunkData, total - position) ||
            (position == total && total != 0)) {
            _peer.LogWarning($"Trozo de transferencia grande con forma no válida de {PeerLabel.Of(EndPoint)}");
            return;
        }

        var now = NetPeer.Now;
        if (!_largeIn.TryGetValue(id, out var transfer)) {
            // Cada transferencia reserva su tamaño entero con el primer trozo: sin límite, unos pocos paquetes de 1 KB con
            // ids distintos agotaban la memoria (hasta 128 MB cada uno). Las abandonadas caducan, pero solo cuando hace falta
            // el sitio: una skin (baja prioridad) se queda en pausa mientras sale una transferencia normal, y si esta tardaba
            // más de LargeIncomingTimeout (un mundo o un personaje por una conexión lenta), la siguiente transferencia nueva
            // tiraba la skin a medias; sus trozos ya confirmados no se reenvían y la skin no llegaba nunca. El emisor tiene
            // como mucho una de cada cola a medias, así que con sitio para 2 una pausada nunca estorba
            if (_largeIn.Count >= MaxLargeIncoming) {
                PruneLargeIncoming(now);
            }

            if (_largeIn.Count >= MaxLargeIncoming) {
                _peer.LogWarning($"Demasiadas transferencias grandes a la vez de {PeerLabel.Of(EndPoint)}: se ignora una más");
                return;
            }

            var chunkCount = total == 0 ? 1 : (int) ((total + LargeChunkData - 1) / LargeChunkData);
            var pooled = Volatile.Read(ref PooledKinds[kind]);
            transfer = new LargeIncoming {
                Kind = kind,
                Data = pooled ? LargeBuffers.Rent((int) total) : new byte[total],
                Total = (int) total,
                Pooled = pooled,
                Seen = new bool[chunkCount],
                Missing = chunkCount
            };
            _largeIn[id] = transfer;
        } else if (transfer.Total != (int) total || transfer.Kind != kind) {
            // El mismo id con otro tamaño: el trozo no cabría donde dice
            _peer.LogWarning($"Transferencia grande incoherente de {PeerLabel.Of(EndPoint)}: se abandona");
            ReturnIncoming(transfer);
            _largeIn.Remove(id);
            return;
        }

        transfer.LastChunk = now;
        var index = (int) (position / LargeChunkData);
        if (transfer.Seen[index]) {
            // Trozo repetido (reenvío o suplantación): no cuenta dos veces
            return;
        }

        reader.ReadBytes(transfer.Data, (int) position, chunk);
        transfer.Seen[index] = true;
        if (--transfer.Missing == 0) {
            _largeIn.Remove(id);
            if (transfer.Pooled) {
                _peer.DeliverLargeShared(this, transfer.Kind, new SharedBuffer(transfer.Data, transfer.Total));
            } else {
                _peer.DeliverLarge(this, transfer.Kind, transfer.Data);
            }
        }
    }

    /// <summary>Ids de transferencias grandes ya descartadas por tope (para avisar una sola vez cada una).</summary>
    private readonly HashSet<ushort> _largeRejected = new();

    /// <summary>Si hay algo pendiente de enviar fuera del tick normal.</summary>
    internal bool HasPendingReliable(double now) {
        var delay = ResendDelay(now);
        for (var c = 0; c < ReliableChannels.Count; c++) {
            if (_reliableSenders[c].HasDue(now, delay)) {
                return true;
            }
        }

        return _largeOut.Count > 0 || _largeLow.Count > 0;
    }

    internal void Release() {
        lock (_outboundLock) {
            _outboundClosed = true;
            while (_outbound.Count > 0) {
                ReturnOutboundBuffer(_outbound.Dequeue());
            }
        }

        for (var i = 0; i < ReliableChannels.Count; i++) {
            _reliableSenders[i].Clear();
            _reliableReceivers[i].Clear();
        }

        DropOutgoing(_largeOut);
        DropOutgoing(_largeLow);
        foreach (var incoming in _largeIn.Values) {
            ReturnIncoming(incoming);
        }

        _largeIn.Clear();
        _largeRejected.Clear();
        Volatile.Write(ref _reliablePending, 0);
        Interlocked.Exchange(ref _largePendingBytes, 0);
    }

    private enum OutboundKind : byte {
        Reliable,
        Unreliable,
        Large,
        Disconnect
    }

    private struct OutboundCommand {
        public OutboundKind Kind;
        public ReliableChannel Channel;
        public byte LargeKind;
        public bool LowPriority;
        public DisconnectReason DisconnectReason;
        public byte[] Buffer;
        public int Length;
        public SharedBuffer Shared;
        public Action OnDone;
    }

    private sealed class LargeOutgoing {
        public ushort Id;
        public byte Kind;
        public byte[] Data;

        /// <summary>Bytes a enviar (con un búfer de <see cref="LargeBuffers"/> el array puede ser más largo).</summary>
        public int Length;

        public int Offset;
        public double StartedAt;
        public SharedBuffer Shared;
        public Action OnDone;
    }

    private sealed class LargeIncoming {
        public byte Kind;
        public byte[] Data;

        /// <summary>Tamaño anunciado (con un array de <see cref="LargeBuffers"/>, más corto que el array).</summary>
        public int Total;

        /// <summary>Si <see cref="Data"/> es de <see cref="LargeBuffers"/>.</summary>
        public bool Pooled;
        /// <summary>Qué trozos (por índice) ya llegaron.</summary>
        public bool[] Seen;
        public int Missing;
        public double LastChunk;
    }

    private readonly List<ushort> _staleLarge = new();

    private void PruneLargeIncoming(double now) {
        _staleLarge.Clear();
        foreach (var pair in _largeIn) {
            if (now - pair.Value.LastChunk > LargeIncomingTimeout) {
                _staleLarge.Add(pair.Key);
            }
        }

        foreach (var id in _staleLarge) {
            ReturnIncoming(_largeIn[id]);
            _largeIn.Remove(id);
        }
    }

    /// <summary>Devuelve al grupo el array de una transferencia recibida que se abandona.</summary>
    private static void ReturnIncoming(LargeIncoming transfer) {
        if (transfer.Pooled) {
            LargeBuffers.Return(transfer.Data);
        }

        transfer.Data = null;
    }

    private static readonly bool[] PooledKinds = new bool[256];

    /// <summary>
    /// Las transferencias recibidas de este tipo se juntan en un array de <see cref="LargeBuffers"/> y se entregan con
    /// <see cref="INetListener.OnLargeShared"/>: quien las recibe suelta el búfer al acabar. Para las partes de skin, que
    /// llegan seguidas y de decenas de MB cada una.
    /// </summary>
    public static void PoolLargeKind(byte kind, bool pooled = true) => Volatile.Write(ref PooledKinds[kind], pooled);
}

/// <summary>Mensajes internos del transporte (primer byte del mensaje). Los de las capas superiores van de 16 en adelante.</summary>
public static class ControlMessage {
    /// <summary>Cliente → servidor (fiable): nombre y versión del mod.</summary>
    public const byte ConnectRequest = 1;

    /// <summary>Servidor → cliente (fiable): aceptado, con el id asignado.</summary>
    public const byte ConnectAccept = 2;

    /// <summary>Cualquiera (no fiable, se repite): cierra la conexión con el motivo (también para rechazar).</summary>
    public const byte Disconnect = 4;

    /// <summary>Trozo de una transferencia grande.</summary>
    public const byte LargeChunk = 5;

    /// <summary>Primer tipo libre para las capas superiores.</summary>
    public const byte FirstUserType = 16;
}
