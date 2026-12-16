using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SilksongCoop.Net;
using SilksongCoop.Session;

namespace SilksongCoop.Tests;

/// <summary>Pruebas de la sesión: jugadores, salas, quién manda en cada sala y reenvío de mensajes según su ruta.</summary>
public static partial class Program {
    private const string Version = "1.0";

    /// <summary>Tipo de prueba que va al dueño de la sala de quien lo envía.</summary>
    private const MessageType ToOwnerType = (MessageType) 41;

    /// <summary>Tipo de prueba que va a todos.</summary>
    private const MessageType EveryoneType = (MessageType) 42;

    private static void RunSessionTests() {
        MessageRoutes.Register(ToOwnerType, Route.SceneOwner, reliable: true);
        MessageRoutes.Register(EveryoneType, Route.Everyone, reliable: true);

        Run("Sesión: bienvenida, jugadores y salas", SessionJoinAndScenes);
        Run("Sesión: el estado solo llega a quien está en la misma sala", SessionSameSceneRouting);
        Run("Sesión: dueño de la sala y traspaso al salir", SessionSceneOwner);
        Run("Sesión: mensajes al dueño y a todos", SessionOwnerAndEveryoneRouting);
        Run("Sesión: un mensaje que el host no sabe leer se reenvía igual a los demás", SessionRelayAfterHostPacketError);
        Run("Sesión: salida de un jugador avisada a todos", SessionPlayerLeft);
        Run("Sesión: versión distinta rechazada", SessionVersionMismatch);
        Run("Sesión: memoria del reenvío en régimen estable", SessionRelayAllocations);
        Run("Sesión: un mensaje del invitado del tamaño máximo se reenvía y la conexión sigue", SessionRelayMaxSize);
        Run("Sesión: nombre de 24 caracteres chinos", SessionLongUnicodeName);
        Run("Sesión: hora común del host en el invitado", SessionSharedClock);
        Run("Sesión: el host tira lo que pasa del límite de mensajes por segundo", SessionFloodLimit);
        Run("Sesión: cambios de sala en ráfaga limitados y salas vacías borradas", SessionSceneChangeLimit);
        Run("Sesión: grupo de presencia al azar repartido en la bienvenida", SessionPresenceGroup);
        Run("Sesión: tipo de mensaje sin manejador se avisa una sola vez", SessionUnhandledTypeLoggedOnce);
        Run("Sesión: el expulsado no vuelve con el mismo nombre", SessionKickedByName);
        Run("Sesión: rechazar por clave repetida dice el motivo y no veta", SessionRefuseDuplicateKey);
        Run("Expulsiones: por IP la pareja dirección + nombre, por Steam el jugador, en local el nombre", KickListScopes);
        Run("Sesión: la conexión cerrada entre Begin y End no tumba el End del invitado", SessionEndAfterConnectionClosed);
        Run("Sesión: nombres repetidos llevan número y caben en el largo máximo", SessionDuplicateNames);
    }

    /// <summary>Un host y varios clientes sobre la red simulada, con lo que recibe cada uno.</summary>
    private sealed class World {
        public readonly SimulatedNetwork Network = new();
        public readonly GameSession Host;
        public readonly List<GameSession> Clients = new();
        public readonly List<string> HostLog = new();
        public readonly Dictionary<GameSession, Received> Inbox = new();
        private readonly SimulatedTransport _hostTransport;

        public World(string hostScene = "Town") {
            _hostTransport = Network.Create(1000);
            Host = GameSession.Host(_hostTransport, "ABCD-EFGH", "Anfitrión", hostScene, Version, HostLog.Add);
            Watch(Host);
        }

        public GameSession Join(string name, string scene, string version = Version) {
            var client = GameSession.Join(Network.Create(2000 + Clients.Count), _hostTransport.EndPoint, "ABCD-EFGH",
                name, version, _ => { });
            client.SetLocalScene(scene);
            Clients.Add(client);
            Watch(client);
            return client;
        }

        public GameSession JoinOrFail(string name, string scene) {
            var client = Join(name, scene);
            Assert(Pump(() => client.IsActive && client.LocalPlayer.Scene == scene &&
                              Host.Players.Any(p => p.Id == client.LocalId && p.Scene == scene), 10),
                $"{name} no se unió");
            return client;
        }

        private void Watch(GameSession session) {
            var received = new Received();
            Inbox[session] = received;
            session.On(MessageType.PlayerState, (from, reader) => received.State.Add((from.Id, reader.ReadUInt())));
            session.On(ToOwnerType, (from, reader) => received.ToOwner.Add((from.Id, reader.ReadUInt())));
            session.On(EveryoneType, (from, reader) => received.Everyone.Add((from.Id, reader.ReadUInt())));
            session.PlayerLeft += player => received.Left.Add(player.Id);
            session.Disconnected += reason => received.Disconnects.Add(reason);
        }

        public bool Pump(Func<bool> until, double seconds) {
            var end = NetPeer.Now + seconds;
            while (NetPeer.Now < end) {
                Host.Update();
                foreach (var client in Clients) {
                    client.Update();
                }

                if (until()) {
                    return true;
                }

                Thread.Sleep(1);
            }

            return until();
        }

        public void Settle() => Pump(() => false, 0.3);
    }

    private sealed class Received {
        public readonly List<(ushort From, uint Value)> State = new();
        public readonly List<(ushort From, uint Value)> ToOwner = new();
        public readonly List<(ushort From, uint Value)> Everyone = new();
        public readonly List<ushort> Left = new();
        public readonly List<DisconnectReason> Disconnects = new();
    }

    private static void SessionRelayMaxSize() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Town");

        // Lo más grande que deja escribir el invitado: al reenviarlo el host añade el remitente y tiene que caber igual.
        // Antes uno de 998-999 bytes no cabía, el envío fallaba a medias y nada más llegaba a ese jugador
        var writer = a.Begin(EveryoneType);
        writer.WriteUInt(5);
        var filler = new byte[writer.Remaining];
        writer.WriteBytes(filler, 0, filler.Length);
        a.End();
        Assert(world.Pump(() => world.Inbox[b].Everyone.Any(m => m.From == a.LocalId && m.Value == 5), 5),
            "el mensaje grande no llegó a Beto");

        // Y lo que va después también llega
        Send(a, EveryoneType, 6);
        Send(world.Host, EveryoneType, 7);
        Assert(world.Pump(() => world.Inbox[b].Everyone.Any(m => m.Value == 6) && world.Inbox[b].Everyone.Any(m => m.Value == 7), 5),
            "después del mensaje grande la conexión dejó de entregar");
    }

    private static void SessionLongUnicodeName() {
        var world = new World();
        // 24 caracteres de 3 bytes en UTF-8 (72 bytes): antes el saludo se leía con 64 y fallaba sin explicación
        var name = new string('漢', 24);
        var client = world.JoinOrFail(name, "Town");
        Assert(world.Host.Players.Any(p => p.Id == client.LocalId && p.Name == name), "el host no ve el nombre entero");
    }

    private static void Send(GameSession session, MessageType type, uint value) {
        var writer = session.Begin(type);
        writer.WriteUInt(value);
        session.End();
    }

    // =====================================================================================================

    private static void SessionJoinAndScenes() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Crossroads_01");
        world.Settle();

        Assert(a.LocalId == 2 && b.LocalId == 3, $"ids inesperados: {a.LocalId}, {b.LocalId}");
        foreach (var session in new[] { world.Host, a, b }) {
            Assert(session.Players.Count() == 3, "no todos ven a los tres jugadores");
            var host = session.Players.Single(p => p.Id == GameSession.HostPlayerId);
            Assert(host.Name == "Anfitrión" && host.Scene == "Town", "el host no se ve bien");
            Assert(session.Players.Single(p => p.Id == b.LocalId).Scene == "Crossroads_01", "la sala de Beto no se ve");
        }

        b.SetLocalScene("Town");
        Assert(world.Pump(() => a.Players.Single(p => p.Id == b.LocalId).Scene == "Town", 3),
            "el cambio de sala no llegó");

        // Salir al menú (sala vacía) también se ve, y deja de contar para el dueño de la sala
        b.SetLocalScene(string.Empty);
        Assert(world.Pump(() => a.Players.Single(p => p.Id == b.LocalId).Scene.Length == 0, 3),
            "la salida al menú no llegó");
    }

    private static void SessionSameSceneRouting() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Crossroads_01");

        // Estado de Ana: solo el host (misma sala) lo recibe
        for (uint i = 0; i < 10; i++) {
            Send(a, MessageType.PlayerState, i);
            world.Pump(() => false, 1.0 / 60);
        }

        world.Settle();
        Assert(world.Inbox[world.Host].State.Count > 5 && world.Inbox[world.Host].State.All(s => s.From == a.LocalId),
            "el host no recibió el estado de Ana");
        Assert(world.Inbox[b].State.Count == 0, "a Beto le llegó el estado de otra sala");

        // Estado del host: le llega a Ana, no a Beto
        Send(world.Host, MessageType.PlayerState, 77);
        world.Settle();
        Assert(world.Inbox[a].State.Any(s => s.From == GameSession.HostPlayerId && s.Value == 77),
            "a Ana no le llegó el estado del host");
        Assert(world.Inbox[b].State.Count == 0, "a Beto le llegó el estado del host");

        // Beto entra en la sala: ahora sí
        b.SetLocalScene("Town");
        world.Settle();
        Send(a, MessageType.PlayerState, 99);
        Assert(world.Pump(() => world.Inbox[b].State.Any(s => s.From == a.LocalId && s.Value == 99), 3),
            "a Beto no le llegó el estado tras entrar en la sala");
    }

    private static void SessionSceneOwner() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        world.Settle();

        Assert(world.Host.IsLocalSceneOwner, "el host, primero en la sala, no manda en ella");
        Assert(!a.IsLocalSceneOwner && a.OwnerOf("Town") == GameSession.HostPlayerId, "Ana no sabe que manda el host");

        world.Host.SetLocalScene("Crossroads_01");
        Assert(world.Pump(() => a.IsLocalSceneOwner, 3), "al salir el host, Ana no pasó a mandar");
        Assert(world.Host.OwnerOf("Town") == a.LocalId && world.Host.IsLocalSceneOwner,
            "el host no ve el traspaso o no manda en su nueva sala");

        a.SetLocalScene("Crossroads_01");
        Assert(world.Pump(() => a.OwnerOf("Town") == 0 && a.OwnerOf("Crossroads_01") == GameSession.HostPlayerId, 3),
            "la sala vacía sigue con dueño o la nueva tiene otro dueño");
    }

    private static void SessionOwnerAndEveryoneRouting() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Town");
        var c = world.JoinOrFail("Caro", "Crossroads_01");

        // Al dueño de Town (el host): solo él lo recibe
        Send(b, ToOwnerType, 5);
        Assert(world.Pump(() => world.Inbox[world.Host].ToOwner.Count == 1, 3), "al dueño no le llegó");
        world.Settle();
        Assert(world.Inbox[a].ToOwner.Count == 0 && world.Inbox[c].ToOwner.Count == 0, "le llegó a quien no manda");

        // Caro manda en su sala: su mensaje al dueño no se le devuelve a ella misma
        Send(c, ToOwnerType, 6);
        world.Settle();
        Assert(world.Inbox[c].ToOwner.Count == 0, "el remitente recibió su propio mensaje");

        // A todos, desde un cliente
        Send(c, EveryoneType, 7);
        Assert(world.Pump(() => new[] { world.Host, a, b }.All(s => world.Inbox[s].Everyone.Any(e => e.From == c.LocalId)), 3),
            "no le llegó a todos");
        Assert(world.Inbox[c].Everyone.Count == 0, "el remitente recibió su propio mensaje");
    }

    private static void SessionRelayAfterHostPacketError() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Town");
        var c = world.JoinOrFail("Caro", "Crossroads_01");
        world.Settle();

        // El host va primero en la lista de jugadores: si su manejador lanza PacketException, el reenvío no debe cortarse
        world.Host.On(EveryoneType, (_, _) => throw new PacketException("prueba"));
        Send(c, EveryoneType, 8);
        Assert(world.Pump(() => new[] { a, b }.All(s => world.Inbox[s].Everyone.Any(e => e.From == c.LocalId && e.Value == 8)), 3),
            "los demás no recibieron el mensaje tras el fallo del host");
    }

    private static void SessionPlayerLeft() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Town");
        world.Settle();

        b.Dispose();
        world.Clients.Remove(b);
        Assert(world.Pump(() => world.Inbox[world.Host].Left.Contains(3) && world.Inbox[a].Left.Contains(3), 5),
            "la salida no se avisó");
        Assert(world.Host.Players.Count() == 2 && a.Players.Count() == 2, "Beto sigue en la lista");

        world.Host.Dispose();
        Assert(world.Pump(() => world.Inbox[a].Disconnects.Count == 1, 5), "Ana no se enteró de que el host cerró");
        Assert(!a.IsActive && world.Inbox[a].Left.Contains(GameSession.HostPlayerId), "Ana sigue activa o ve al host");
    }

    private static void SessionVersionMismatch() {
        var world = new World();
        var a = world.Join("Ana", "Town", version: "0.9");
        Assert(world.Pump(() => world.Inbox[a].Disconnects.Count == 1, 10), "no se rechazó");
        Assert(world.Inbox[a].Disconnects[0] == DisconnectReason.VersionMismatch,
            $"motivo inesperado: {world.Inbox[a].Disconnects[0]}");
        Assert(world.Host.Players.Count() == 1, "el host lo añadió igualmente");
    }

    private static void SessionRelayAllocations() {
        if (OnMono) {
            Console.Write("[sin medir en Mono] ");
            return;
        }

        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Beto", "Town");
        var counts = new int[3];
        world.Host.On(MessageType.PlayerState, (_, r) => {
            r.ReadUInt();
            counts[0]++;
        });
        a.On(MessageType.PlayerState, (_, r) => {
            r.ReadUInt();
            counts[1]++;
        });
        b.On(MessageType.PlayerState, (_, r) => {
            r.ReadUInt();
            counts[2]++;
        });

        void Tick(uint i) {
            Send(world.Host, MessageType.PlayerState, i);
            Send(a, MessageType.PlayerState, i);
            Send(b, MessageType.PlayerState, i);
            world.Pump(() => false, 1.0 / 60);
        }

        for (uint i = 0; i < 300; i++) {
            Tick(i);
        }

        GC.Collect();
        var before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        var receivedBefore = counts.Sum();
        const int ticks = 600;
        for (uint i = 0; i < ticks; i++) {
            Tick(1000 + i);
        }

        var allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before;
        var delivered = counts.Sum() - receivedBefore;
        var perTick = allocated / (double) ticks;
        Console.Write($"[{perTick:0} bytes por tick con 3 jugadores en la misma sala, {delivered} estados entregados] ");
        Assert(delivered > ticks * 6 * 0.9, $"se perdieron estados: {delivered}");
        Assert(perTick < 2048, $"demasiada memoria por tick: {perTick:0} bytes");
    }

    private static void SessionSharedClock() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        Assert(world.Pump(() => a.SessionMs.HasValue, 3), "el invitado no recibió la hora del host");
        world.Settle();
        var host = world.Host.SessionMs.Value;
        var guest = a.SessionMs.Value;
        Console.Write($"[host {host} ms, invitado {guest} ms] ");
        Assert(Math.Abs(host - guest) < 50, $"las horas no coinciden: host {host}, invitado {guest}");
    }

    private static void SessionFloodLimit() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var received = 0;
        world.Host.On(MessageType.PlayerState, (_, r) => {
            r.ReadUInt();
            received++;
        });

        // Muchos más de los que caben en un segundo, todos de golpe
        for (var frame = 0; frame < 20; frame++) {
            for (uint i = 0; i < 1000; i++) {
                Send(a, MessageType.PlayerState, i);
            }

            world.Pump(() => false, 0.01);
        }

        world.Settle();
        var ana = world.Host.Players.First(p => p.Name == "Ana");
        Console.Write($"[{received} recibidos, {ana.FloodDropped} tirados] ");
        Assert(ana.FloodDropped > 0, "no se tiró nada");
        Assert(received <= GameSession.MaxMessagesPerSecond * 2, $"pasaron demasiados: {received}");
        Assert(a.IsActive, "el invitado quedó fuera");
    }

    private static void SessionSceneChangeLimit() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        // Cambios de sala reales: dos seguidos (memoria y banco) pasan sin problema
        a.SetLocalScene("Bench_01");
        a.SetLocalScene("Town");
        world.Settle();
        Assert(world.Host.Players.First(p => p.Name == "Ana").Scene == "Town", "dos cambios seguidos no pasaron");
        Assert(!world.HostLog.Any(l => l.Contains("demasiado seguido")), "limitó un uso normal");

        // Una ráfaga de 40 de golpe: pasa la ráfaga permitida y se avisa una sola vez. Los de más no se aplican uno a uno,
        // pero el último sí, en cuanto hay ficha (el invitado no lo repite: antes el host se quedaba en otra sala)
        var moves = new List<string>();
        world.Host.PlayerSceneChanged += p => {
            if (p.Name == "Ana") {
                moves.Add(p.Scene);
            }
        };
        for (var i = 0; i < 40; i++) {
            a.SetLocalScene("S" + i);
        }

        Assert(world.Pump(() => world.Host.Players.First(p => p.Name == "Ana").Scene == "S39", 5),
            $"el host no llegó a la última sala (está en {world.Host.Players.First(p => p.Name == "Ana").Scene})");
        world.Settle();
        Assert(world.HostLog.Count(l => l.Contains("demasiado seguido")) == 1, "no se avisó una sola vez");
        Assert(moves.Count < 40 && moves.Last() == "S39", $"cambios aplicados: {string.Join(",", moves)}");
        Assert(world.Host.Players.First(p => p.Name == "Ana").Scene == "S39", "el host volvió a otra sala");
        Assert(a.IsActive, "el invitado quedó fuera");

        // Una sala con caracteres de control o demasiado larga se ignora
        a.SetLocalScene("Mala\nSala");
        a.SetLocalScene(new string('x', 100));
        world.Settle();
        var scene = world.Host.Players.First(p => p.Name == "Ana").Scene;
        Assert(scene != "Mala\nSala", "aceptó una sala con caracteres de control");
        Assert(GameSession.IsValidSceneName(string.Empty) && !GameSession.IsValidSceneName("a\u0007b") &&
               !GameSession.IsValidSceneName(new string('y', 129)), "validación de nombre de sala");
    }

    private static void SessionPresenceGroup() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        world.Settle();
        Assert(world.Host.PresenceGroup.Length == 16, "el host no tiene grupo de presencia");
        Assert(a.PresenceGroup == world.Host.PresenceGroup, "el invitado no recibió el mismo grupo");
        Assert(!world.Host.PresenceGroup.Contains("ABCD") && System.Text.RegularExpressions.Regex.IsMatch(world.Host.PresenceGroup, "^[0-9a-f]{16}$"),
            "el grupo no es hex al azar");
        var other = new World();
        Assert(other.Host.PresenceGroup != world.Host.PresenceGroup, "dos partidas con el mismo grupo");
    }

    private static void SessionUnhandledTypeLoggedOnce() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var unhandled = (MessageType) 200;
        MessageRoutes.Register(unhandled, Route.Server, reliable: true);
        for (uint i = 0; i < 5; i++) {
            Send(a, unhandled, i);
        }

        world.Settle();
        Assert(world.HostLog.Count(l => l.Contains("tipo 200 sin manejador")) == 1, "no se avisó una sola vez");
        Assert(a.IsActive, "el invitado quedó fuera");
    }

    private static void SessionKickedByName() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        Assert(world.Host.Kick(a.LocalId), "no se pudo expulsar");
        Assert(world.Pump(() => world.Inbox[a].Disconnects.Contains(DisconnectReason.Kicked), 5), "no se expulsó");
        var again = world.Join("Ana", "Town");
        Assert(world.Pump(() => world.Inbox[again].Disconnects.Contains(DisconnectReason.Kicked), 5),
            "el expulsado volvió a entrar");
        // Sin distinguir mayúsculas
        var lower = world.Join("ANA", "Town");
        Assert(world.Pump(() => world.Inbox[lower].Disconnects.Contains(DisconnectReason.Kicked), 5),
            "el expulsado volvió a entrar con el nombre en mayúsculas");
        var other = world.JoinOrFail("Bea", "Town");
        Assert(other.IsActive, "se bloqueó a otro jugador");
    }

    private static void KickListScopes() {
        var list = new KickList();
        var home = System.Net.IPAddress.Parse("203.0.113.7");
        var elsewhere = System.Net.IPAddress.Parse("198.51.100.2");
        list.Add(home, "Hornet");
        Assert(list.IsKicked(home, "Hornet") && list.IsKicked(home, "hornet"), "el expulsado por IP vuelve");
        Assert(list.IsKicked(System.Net.IPAddress.Parse("203.0.113.7").MapToIPv6(), "Hornet"),
            "la misma IP escrita como IPv6 no cuenta");
        Assert(!list.IsKicked(elsewhere, "Hornet"), "se bloqueó a todos los «Hornet»");
        Assert(!list.IsKicked(home, "Lace"), "se bloqueó a toda la casa (mismo router)");
        Assert(!list.IsKicked(System.Net.IPAddress.Loopback, "Hornet"), "un nombre expulsado por IP bloquea en local");

        // Por Steam la dirección inventada es una persona: no vuelve ni con otro nombre
        var steam = System.Net.IPAddress.Parse("fd48:4b4d:5053:544d::1");
        var otherSteam = System.Net.IPAddress.Parse("fd48:4b4d:5053:544d::2");
        list.Add(steam, "Hornet");
        Assert(list.IsKicked(steam, "Otro"), "el expulsado por Steam vuelve con otro nombre");
        Assert(!list.IsKicked(otherSteam, "Hornet"), "se bloqueó a otro jugador de Steam");

        // En local (127.0.0.1 compartida) solo el nombre, y solo para las de bucle local
        list.Add(System.Net.IPAddress.Loopback, "Ana");
        Assert(list.IsKicked(System.Net.IPAddress.Loopback, "ANA"), "el expulsado en local vuelve");
        Assert(!list.IsKicked(System.Net.IPAddress.Loopback, "Bea"), "se bloqueó a otra copia local");
        Assert(!list.IsKicked(elsewhere, "Ana"), "un nombre expulsado en local bloquea por IP");
        Assert(!list.IsKicked(otherSteam, "Ana"), "un nombre expulsado en local bloquea por Steam");
    }

    private static void SessionRefuseDuplicateKey() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        world.Settle();
        var silent = world.Host.SilentSeconds(a.LocalId);
        Assert(silent >= 0 && silent < 3, $"una conexión viva lleva {silent:0.00} s sin recibir");
        Assert(double.IsPositiveInfinity(world.Host.SilentSeconds(world.Host.LocalId)), "el host no cuenta como conexión remota");
        Assert(double.IsPositiveInfinity(a.SilentSeconds(a.LocalId)), "un invitado no sabe de las conexiones del host");

        Assert(world.Host.Refuse(a.LocalId, DisconnectReason.DuplicateKey), "no se pudo rechazar");
        Assert(world.Pump(() => world.Inbox[a].Disconnects.Contains(DisconnectReason.DuplicateKey), 5), "no llegó el motivo");
        Assert(double.IsPositiveInfinity(world.Host.SilentSeconds(a.LocalId)), "la conexión rechazada sigue contando como viva");
        world.JoinOrFail("Ana", "Town");
    }

    private static void SessionDuplicateNames() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        var b = world.JoinOrFail("Ana", "Town");
        var d = world.JoinOrFail("ana", "Town");
        world.Settle();

        // El host reparte el nombre ya numerado y cada invitado se entera del suyo
        foreach (var session in new[] { world.Host, a, b, d }) {
            Assert(session.Players.Single(p => p.Id == a.LocalId).Name == "Ana", "el primero cambió de nombre");
            Assert(session.Players.Single(p => p.Id == b.LocalId).Name == "Ana 2", "el segundo «Ana» no quedó como «Ana 2»");
            Assert(session.Players.Single(p => p.Id == d.LocalId).Name == "ana 3", "«ana» (otra caja) no quedó como «ana 3»");
        }

        // El nombre del host también cuenta
        var other = new World();
        var sameAsHost = other.JoinOrFail("Anfitrión", "Town");
        other.Settle();
        Assert(sameAsHost.LocalPlayer.Name == "Anfitrión 2", $"el nombre del host no se distinguió: «{sameAsHost.LocalPlayer.Name}»");

        // Con el nombre en el largo máximo, el número no lo pasa
        var longName = new string('x', GameSession.MaxNameLength);
        var longWorld = new World();
        longWorld.JoinOrFail(longName, "Town");
        var second = longWorld.JoinOrFail(longName, "Town");
        longWorld.Settle();
        var shown = longWorld.Host.Players.Single(p => p.Id == second.LocalId).Name;
        Assert(shown.Length == GameSession.MaxNameLength && shown.EndsWith(" 2"), $"nombre largo mal numerado: «{shown}»");

        // Expulsar al «Ana 2» bloquea el nombre que pedirá al volver, «Ana»
        Assert(world.Host.Kick(b.LocalId), "no se pudo expulsar");
        var again = world.Join("Ana", "Town");
        Assert(world.Pump(() => world.Inbox[again].Disconnects.Contains(DisconnectReason.Kicked), 5),
            "el expulsado volvió a entrar con el nombre que pidió");
    }

    private static void SessionEndAfterConnectionClosed() {
        var world = new World();
        var a = world.JoinOrFail("Ana", "Town");
        // El invitado empieza un mensaje y, antes de terminarlo, el hilo de red cierra la conexión (aquí, al procesar
        // la expulsión en su Update): antes End leía otra vez la conexión, ya null, y fallaba
        var writer = a.Begin(EveryoneType);
        writer.WriteUInt(7);
        Assert(world.Host.Kick(a.LocalId), "no se pudo expulsar");
        Assert(world.Pump(() => world.Inbox[a].Disconnects.Count > 0, 5), "no se cerró la conexión");
        a.End();
        a.SetLocalScene("Otra");
        a.Update();
    }
}
