using System.Linq;
using System.Net;
using System.Threading;
using SilksongCoop.Net;
using SilksongCoop.Net.Crypto;

namespace SilksongCoop.Tests;

/// <summary>Saludo entre cliente y servidor: Challenges viejos o falsos, versiones y tiempos de espera.</summary>
public static partial class Program {
    private static void RunHandshakeTests() {
        Run("Saludo: un Challenge de un intento anterior no tumba el intento nuevo", StaleChallengeIgnored);
        Run("Saludo: otra versión con el código correcto se avisa enseguida", AuthenticOtherVersion);
        Run("Saludo: solo Challenges de otra versión sin prueba válida → versión distinta al agotar el tiempo",
            UnverifiableOtherVersion);
        Run("Saludo: un Hello retrasado no sustituye un saludo a medias que ya recibió datos auténticos",
            DelayedHelloKeepsAuthenticHandshake);
        Run("Saludo: sin respuesta del host tras el Challenge, el intento acaba por tiempo (no a los 60 s)",
            NoAcceptTimesOut);
        Run("Saludo: el motivo del rechazo llega aunque se pierdan sus primeras copias", RejectionSurvivesBurstLoss);
    }

    /// <summary>Datagramas capturados del tipo indicado enviados a ese puerto.</summary>
    private static byte[] CapturedOf(SimulatedNetwork network, DatagramType type, int toPort) {
        return network.Captured.FirstOrDefault(c => c.To == toPort && c.Data[4] == (byte) type).Data;
    }

    private static void StaleChallengeIgnored() {
        // Challenge auténtico, pero de otro intento (otras claves): como el que llega por Steam encolado tras reconectar
        var old = new Pair();
        old.Network.Capture = true;
        old.ConnectOrFail();
        var stale = CapturedOf(old.Network, DatagramType.Challenge, 2000);
        Assert(stale != null, "no se capturó el Challenge");
        // Y una copia con la versión cambiada (deja de pasar la prueba: la versión va en los datos asociados)
        var staleOtherVersion = (byte[]) stale.Clone();
        staleOtherVersion[5] ^= 0x40;

        var pair = new Pair();
        pair.Connect();
        pair.Client.Update();
        pair.Network.Inject(stale, 2000, pair.ServerTransport.EndPoint);
        pair.Network.Inject(staleOtherVersion, 2000, pair.ServerTransport.EndPoint);
        Assert(pair.Pump(() => pair.Client.IsConnected && pair.ServerListener.Connected.Count == 1, 10),
            $"no se conectó (desconexiones: {string.Join(",", pair.ClientListener.Disconnects)})");
        Assert(pair.ClientListener.Disconnects.Count == 0,
            $"el intento se cerró con {string.Join(",", pair.ClientListener.Disconnects)}");
    }

    /// <summary>Un Challenge hecho a mano para el Hello capturado, con el código y la versión que se quieran.</summary>
    private static byte[] ForgeChallenge(byte[] hello, string code, ushort version) {
        var clientPublic = new byte[KeyExchange.PublicKeySize];
        System.Buffer.BlockCopy(hello, 7, clientPublic, 0, clientPublic.Length);
        var clientRandom = new byte[KeyExchange.RandomSize];
        System.Buffer.BlockCopy(hello, 7 + KeyExchange.PublicKeySize, clientRandom, 0, clientRandom.Length);
        var exchange = new KeyExchange();
        var keys = exchange.Derive(clientPublic, code, clientPublic, exchange.PublicKey, clientRandom, exchange.RandomBytes);
        var buffer = new byte[NetConstants.MaxDatagramSize];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteUInt(NetConstants.Magic);
        writer.WriteByte((byte) DatagramType.Challenge);
        writer.WriteUShort(version);
        writer.WriteBytes(exchange.PublicKey, 0, KeyExchange.PublicKeySize);
        writer.WriteBytes(exchange.RandomBytes, 0, KeyExchange.RandomSize);
        var header = writer.Length;
        var proof = NetServer.ChallengeProof;
        var length = new PacketCipher(keys.ServerToClient).Encrypt(0, buffer, 0, header, proof, 0, proof.Length, buffer, header);
        var result = new byte[header + length];
        System.Buffer.BlockCopy(buffer, 0, result, 0, result.Length);
        return result;
    }

    /// <summary>Un cliente solo, contra un «host» que no existe (lo que le llegue se inyecta a mano).</summary>
    private static (SimulatedNetwork Network, NetClient Client, Listener Listener, byte[] Hello) LoneClient(string code) {
        var network = new SimulatedNetwork { Capture = true };
        var listener = new Listener("cliente");
        var client = new NetClient(network.Create(2000), listener);
        client.Connect(new IPEndPoint(IPAddress.Loopback, 1000), code, "Probador", "1.0");
        byte[] hello = null;
        var end = NetPeer.Now + 5;
        while (hello == null && NetPeer.Now < end) {
            client.Update();
            hello = CapturedOf(network, DatagramType.Hello, 1000);
            Thread.Sleep(1);
        }

        Assert(hello != null, "no salió ningún Hello");
        return (network, client, listener, hello);
    }

    private static void AuthenticOtherVersion() {
        var (network, client, listener, hello) = LoneClient("ABCD-EFGH");
        var started = NetPeer.Now;
        network.Inject(ForgeChallenge(hello, "ABCD-EFGH", NetConstants.ProtocolVersion + 1), 2000,
            new IPEndPoint(IPAddress.Loopback, 1000));
        var end = NetPeer.Now + 3;
        while (listener.Disconnects.Count == 0 && NetPeer.Now < end) {
            client.Update();
            Thread.Sleep(1);
        }

        Assert(listener.Disconnects.SequenceEqual(new[] { DisconnectReason.VersionMismatch }),
            $"se esperaba VersionMismatch, llegó: {string.Join(",", listener.Disconnects)}");
        Assert(NetPeer.Now - started < 2, "no se avisó enseguida");
    }

    private static void UnverifiableOtherVersion() {
        var (network, client, listener, hello) = LoneClient("ABCD-EFGH");
        // Otra versión y otro código: no se puede comprobar, así que se espera por si llega uno bueno
        network.Inject(ForgeChallenge(hello, "ZZZZ-ZZZZ", NetConstants.ProtocolVersion + 1), 2000,
            new IPEndPoint(IPAddress.Loopback, 1000));
        var started = NetPeer.Now;
        var end = NetPeer.Now + 13;
        while (listener.Disconnects.Count == 0 && NetPeer.Now < end) {
            client.Update();
            Thread.Sleep(1);
        }

        Assert(listener.Disconnects.SequenceEqual(new[] { DisconnectReason.VersionMismatch }),
            $"se esperaba VersionMismatch, llegó: {string.Join(",", listener.Disconnects)}");
        Assert(NetPeer.Now - started > 8, "se dio por mala la versión antes de agotar el tiempo");
    }

    private static void DelayedHelloKeepsAuthenticHandshake() {
        var pair = new Pair();
        pair.Connect();
        // Se retiene en el servidor la petición de entrada (el paquete grande) y solo pasan los latidos cifrados: el saludo
        // queda a medias, pero ya con datos auténticos del cliente
        // (primero hasta que el cliente acepta el Challenge, que puede tardar lo que cuesta estirar el código; luego medio
        // segundo de latidos)
        double? end = null;
        var giveUp = NetPeer.Now + 10;
        while (NetPeer.Now < (end ?? giveUp)) {
            pair.Client.Update();
            lock (pair.ServerTransport.Inbox) {
                pair.ServerTransport.Inbox.RemoveAll(d => d.Data[4] == (byte) DatagramType.Data && d.Length > 45);
            }

            pair.Server.Update();
            if (end == null && pair.Client.Connection != null) {
                end = NetPeer.Now + 0.5;
            }

            Thread.Sleep(1);
        }

        Assert(pair.Client.IsConnecting && pair.ServerListener.Connected.Count == 0, "el saludo no quedó a medias");
        // Llega entonces un Hello de otro intento (otras claves) desde la misma dirección
        pair.Network.Inject(CaptureHello(), 1000, new IPEndPoint(IPAddress.Loopback, 2000));
        Assert(pair.Pump(() => pair.Client.IsConnected && pair.ServerListener.Connected.Count == 1, 5),
            $"no se conectó (desconexiones: {string.Join(",", pair.ClientListener.Disconnects)})");
    }

    private static void NoAcceptTimesOut() {
        var pair = new Pair();
        pair.Connect();
        Assert(pair.Pump(() => pair.Client.Connection != null, 10), "no llegó el Challenge");
        // A partir de aquí no llega nada del host (ni la aceptación ni el rechazo)
        pair.Network.LossRate = 1;
        var accepted = NetPeer.Now;
        Assert(pair.Pump(() => pair.ClientListener.Disconnects.Count > 0, 15), "el intento siguió abierto");
        Assert(pair.ClientListener.Disconnects.SequenceEqual(new[] { DisconnectReason.Timeout }),
            $"motivo {string.Join(",", pair.ClientListener.Disconnects)}");
        Assert(!pair.Client.IsConnecting && pair.Client.Connection == null, "el cliente sigue «conectando»");
        Assert(NetPeer.Now - accepted < 12, $"tardó {NetPeer.Now - accepted:0.0} s");
    }

    private static void RejectionSurvivesBurstLoss() {
        var pair = new Pair();
        double? rejectedAt = null;
        pair.Server.Approve = _ => {
            // Las copias que salen con el rechazo se pierden (racha de pérdida)
            rejectedAt = NetPeer.Now;
            pair.Network.LossRate = 1;
            return DisconnectReason.Full;
        };
        pair.Connect();
        Assert(pair.Pump(() => {
            if (rejectedAt != null && NetPeer.Now - rejectedAt > 0.05) {
                pair.Network.LossRate = 0;
            }

            return pair.ClientListener.Disconnects.Count > 0;
        }, 15), "el cliente no se enteró");
        Assert(pair.ClientListener.Disconnects.SequenceEqual(new[] { DisconnectReason.Full }),
            $"motivo {string.Join(",", pair.ClientListener.Disconnects)}");
        Assert(NetPeer.Now - rejectedAt < 2, "el motivo tardó demasiado");
        pair.Pump(() => false, 1);
        Assert(pair.ServerListener.Connected.Count == 0, "el servidor lo aceptó");
    }
}
