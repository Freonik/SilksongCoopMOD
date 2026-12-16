using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using SilksongCoop.Net;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Endurecimiento del saludo y del registro: lo que llega falso, retrasado o repetido no tumba lo bueno.</summary>
public static partial class Program {
    private static void RunNetHardeningTests() {
        Run("Saludo: un Challenge falsificado se ignora y la conexión sigue", ForgedChallengeIgnored);
        Run("Saludo: un Challenge de un intento anterior, también con la versión cambiada, no tumba el intento nuevo",
            StaleChallengeIgnored);
        Run("Saludo: otra versión con el código correcto se avisa enseguida", AuthenticOtherVersion);
        Run("Saludo: solo Challenges de otra versión sin prueba válida → versión distinta al agotar el tiempo",
            UnverifiableOtherVersion);
        Run("Registro: el mismo error repetido no escribe su traza cada vez", LogGroupsRepeatedErrors);
    }

    private static void ForgedChallengeIgnored() {
        var pair = new Pair();
        pair.Connect();
        // Un Challenge con basura desde la dirección del servidor, antes del verdadero: antes cortaba con «código incorrecto»
        var forged = new byte[5 + 2 + KeyExchange.PublicKeySize + KeyExchange.RandomSize + 40];
        var magic = NetConstants.Magic;
        forged[0] = (byte) magic;
        forged[1] = (byte) (magic >> 8);
        forged[2] = (byte) (magic >> 16);
        forged[3] = (byte) (magic >> 24);
        forged[4] = (byte) DatagramType.Challenge;
        forged[5] = unchecked((byte) NetConstants.ProtocolVersion);
        forged[6] = unchecked((byte) (NetConstants.ProtocolVersion >> 8));
        for (var i = 7; i < forged.Length; i++) {
            forged[i] = (byte) (i * 31 + 5);
        }

        pair.Network.Inject(forged, 2000, pair.ServerTransport.EndPoint);
        Assert(pair.Pump(() => pair.Client.IsConnected && pair.ServerListener.Connected.Count == 1, 10),
            $"no se conectó tras el Challenge falso (cortes: {string.Join(",", pair.ClientListener.Disconnects)})");
        Assert(pair.ClientListener.Disconnects.Count == 0, "el Challenge falso provocó un corte");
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
        // Y una copia con la versión cambiada (deja de pasar la prueba: la versión va en los datos asociados). Antes
        // cortaba al momento con VersionMismatch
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

    private static void LogGroupsRepeatedErrors() {
        var dir = Path.Combine(AppContext.BaseDirectory, "log-test-" + Guid.NewGuid().ToString("N"));
        try {
            Log.Init(dir, null);
            for (var i = 0; i < 200; i++) {
                Log.Error("Fallo repetido de prueba", new InvalidOperationException("mismo error"));
            }

            Log.Error("Otro error distinto", new InvalidOperationException("otro"));
            var path = Log.FilePath;
            Log.Close();
            var text = File.ReadAllText(path);
            var repeated = text.Split(new[] { "Fallo repetido de prueba" }, StringSplitOptions.None).Length - 1;
            Assert(repeated == 3, $"el error repetido salió {repeated} veces (se esperaban 3 completas)");
            Assert(text.Contains("Otro error distinto"), "un error distinto no se escribió");
        } finally {
            Log.Close();
            if (Directory.Exists(dir)) {
                Directory.Delete(dir, true);
            }
        }
    }
}
