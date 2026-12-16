using System;
using System.IO;
using System.Linq;
using SilksongCoop.Net;
using SilksongCoop.Net.Crypto;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Endurecimiento del saludo y del registro: lo que llega falso, retrasado o repetido no tumba lo bueno.</summary>
public static partial class Program {
    private static void RunNetHardeningTests() {
        Run("Saludo: un Challenge falsificado se ignora y la conexión sigue", ForgedChallengeIgnored);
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
        forged[5] = (byte) NetConstants.ProtocolVersion;
        forged[6] = (byte) (NetConstants.ProtocolVersion >> 8);
        for (var i = 7; i < forged.Length; i++) {
            forged[i] = (byte) (i * 31 + 5);
        }

        pair.Network.Inject(forged, 2000, pair.ServerTransport.EndPoint);
        Assert(pair.Pump(() => pair.Client.IsConnected && pair.ServerListener.Connected.Count == 1, 10),
            $"no se conectó tras el Challenge falso (cortes: {string.Join(",", pair.ClientListener.Disconnects)})");
        Assert(pair.ClientListener.Disconnects.Count == 0, "el Challenge falso provocó un corte");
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
