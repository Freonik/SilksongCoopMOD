using System;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Game.World;
using SilksongCoop.Util;

namespace SilksongCoop.Game;

/// <summary>
/// Lo que otros componentes pueden pedirle al mod: abrir una partida, unirse, salir, manejar los mundos coop y ver cómo va.
/// Lo usa el menú; todo pasa por <see cref="CoopRunner"/> y los mundos por <see cref="WorldStore"/> y <see cref="CoopSaves"/>.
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

    /// <summary>Cancela la reconexión automática del invitado, si está en marcha (al abrir el menú Multijugador).</summary>
    public static void CancelReconnect() => CoopRunner.Instance?.StopReconnecting();

    /// <summary>
    /// Quién entra por Steam en las partidas que este PC hostea: 0 amigos, 1 solo invitados, 2 nadie. Es el ajuste del menú
    /// Multijugador; vale para la próxima partida que se abra.
    /// </summary>
    public static void SetSteamAccess(int access) {
        Settings.Current.SteamAccess = access is >= Settings.SteamAccessFriends and <= Settings.SteamAccessNobody
            ? access
            : Settings.SteamAccessFriends;
        Settings.Save();
    }

    /// <summary>Se une por Steam a la partida de esa sala (la de un amigo). El resultado queda en el estado del mod.</summary>
    public static void JoinSteamLobby(ulong lobby, string name) => CoopRunner.Instance?.JoinSteamLobby(lobby, name);

    // =====================================================================================================
    // Mundos coop
    // =====================================================================================================

    /// <summary>Los mundos coop de este PC (los más recientes primero).</summary>
    public static List<CoopWorldInfo> Worlds() => WorldStore.List();

    /// <summary>Nombre del mundo en el que se juega ahora, o null si no hay ninguno.</summary>
    public static string ActiveWorldName => CoopSaves.ActiveWorld?.Name;

    /// <summary>Si se juega en un mundo coop (propio o del host).</summary>
    public static bool InWorld => CoopSaves.ActiveWorld != null;

    /// <summary>Si el mundo activo es de este PC. Con false, se juega el de otro y aquí no se guarda nada.</summary>
    public static bool IsWorldHost => CoopSaves.ActiveWorld != null && CoopSaves.IsHostWorld;

    /// <summary>
    /// Vuelve a abrir la partida del mundo propio en el que se juega, después de cerrarla desde la pausa: con el puerto y el
    /// código de siempre, sin salir al título. Devuelve el código, o null si no se pudo (el motivo queda en el estado).
    /// </summary>
    public static string ReopenWorld() {
        var runner = CoopRunner.Instance;
        var active = CoopSaves.ActiveWorld;
        if (runner == null || runner.Session != null || active == null || !CoopSaves.IsHostWorld) {
            return null;
        }

        var world = WorldStore.ReadInfo(active.Id) ?? active;
        if (!runner.Host(Settings.Current.PlayerName, Settings.Current.Port,
                string.IsNullOrEmpty(world.RoomCode) ? null : world.RoomCode)) {
            return null;
        }

        var session = runner.Session;
        if (world.RoomCode != session.RoomCode) {
            world.RoomCode = session.RoomCode;
            WorldStore.UpdateInfo(world);
        }

        Log.Info($"Partida abierta de nuevo en el mundo {world.Name}");
        return session.RoomCode;
    }

    /// <summary>Crea un mundo vacío (se empezará con partida nueva). Null si ya hay 4.</summary>
    public static CoopWorldInfo CreateWorld(string name, bool steelSoul) =>
        WorldStore.Create(name, steelSoul ? CoopWorldMode.SteelSoul : CoopWorldMode.Classic);

    /// <summary>
    /// Crea un mundo como copia de una de las partidas normales (ranuras 1 a 4); la original no se toca. Avisa con el
    /// mundo, o con null si la ranura está vacía, no se lee, ya hay 4 mundos o la partida de Acero está perdida.
    /// </summary>
    public static void CreateWorldFromSlot(string name, int slot, Action<CoopWorldInfo> done) {
        WorldStore.ReadSlot(slot, data => {
            if (data == null) {
                Log.Warn($"La ranura {slot} está vacía o no se pudo leer");
                done?.Invoke(null);
                return;
            }

            // Si la creación lanza, el menú no se puede quedar en «Creando el mundo…»: se registra, se avisa y se llama a done
            CoopWorldInfo created = null;
            try {
                created = WorldStore.CreateFromSave(name, data);
            } catch (Exception e) {
                Log.Error($"No se pudo crear el mundo desde la ranura {slot}", e);
                SilksongCoop.UI.Notice.Show(SilksongCoop.UI.Lang.T("No se pudo crear el mundo desde esa partida",
                    "The world could not be created from that save"));
            }

            done?.Invoke(created);
        });
    }

    /// <summary>Borra un mundo coop y sus copias. Las partidas normales no se tocan.</summary>
    public static bool DeleteWorld(string worldId) {
        if (CoopSaves.ActiveWorld != null && CoopSaves.ActiveWorld.Id == worldId) {
            Log.Warn("No se borra el mundo que está abierto");
            return false;
        }

        if (WorldStore.ReadInfo(worldId) == null) {
            return false;
        }

        WorldStore.Delete(worldId);
        return true;
    }

    /// <summary>
    /// Abre una partida (sesión en <paramref name="port"/>) y carga ese mundo. Con <paramref name="roomCode"/> nulo se usa
    /// el código del mundo (se crea la primera vez y se recuerda). Devuelve el código, o null si no se pudo (el motivo
    /// queda en el estado del mod).
    /// </summary>
    public static string HostWorld(string worldId, int port = CoopRunner.DefaultPort, string roomCode = null) =>
        OpenWorld(worldId, port, roomCode, waitingRoom: false);

    /// <summary>
    /// Abre la partida con ese mundo pero sin cargarlo: queda la sala de espera, donde entran los amigos y se ajustan las
    /// opciones hasta que el anfitrión pulsa «Empezar» (<see cref="StartRoom"/>). Devuelve el código, o null si no se pudo.
    /// </summary>
    public static string OpenRoom(string worldId, int port = CoopRunner.DefaultPort, string roomCode = null) =>
        OpenWorld(worldId, port, roomCode, waitingRoom: true);

    /// <summary>El anfitrión empieza la partida de la sala de espera. Devuelve el motivo si no se pudo, o null.</summary>
    public static string StartRoom() => CoopRunner.Instance != null
        ? CoopRunner.Instance.Room.Start()
        : "Mod inactivo";

    private static string OpenWorld(string worldId, int port, string roomCode, bool waitingRoom) {
        var runner = CoopRunner.Instance;
        if (runner == null) {
            return null;
        }

        var world = WorldStore.ReadInfo(worldId);
        if (world == null) {
            Log.Warn("Ese mundo no existe");
            return null;
        }

        if (world.Lost) {
            Log.Warn($"El mundo {world.Name} se perdió en el modo Acero: solo se puede borrar");
            return null;
        }

        if (world.NewerVersion) {
            Log.Warn($"El mundo {world.Name} se guardó con una versión más nueva del mod: no se abre hasta actualizarlo");
            return null;
        }

        if (!CoopSaves.CanStart) {
            Log.Warn("Los mundos coop se abren desde el menú principal");
            return null;
        }

        var code = string.IsNullOrEmpty(roomCode) ? (string.IsNullOrEmpty(world.RoomCode) ? null : world.RoomCode) : roomCode;
        if (!runner.Host(Settings.Current.PlayerName, port, code)) {
            return null;
        }

        var session = runner.Session;
        if (world.RoomCode != session.RoomCode) {
            // El código del mundo se recuerda para reutilizarlo (solo en este PC; nunca va al registro)
            world.RoomCode = session.RoomCode;
            WorldStore.UpdateInfo(world);
        }

        if (waitingRoom) {
            runner.Room.Open(world);
            return session.RoomCode;
        }

        if (!CoopSaves.Start(world)) {
            runner.Leave();
            return null;
        }

        return session.RoomCode;
    }

    /// <summary>Resumen de la partida: estado, jugadores y en qué sala está cada uno, y lo que se dibuja.</summary>
    public static string Describe() {
        var runner = CoopRunner.Instance;
        if (runner == null) {
            return "mod inactivo";
        }

        var session = runner.Session;
        if (session == null) {
            return $"{runner.Status}; mundo={WorldRole()}";
        }

        var players = new System.Text.StringBuilder();
        foreach (var player in session.Players) {
            players.Append($" [{player.Id}{(player.IsLocal ? " local" : string.Empty)} {(player.Scene.Length > 0 ? player.Scene : "-")}" +
                           $"{(player.IsLocal ? string.Empty : $" {player.Ping} ms")}]");
        }

        return $"{runner.Status}; {(session.IsHost ? "host" : "invitado")}; mundo={WorldRole()}; jugadores:{players}; " +
               $"dibujados={runner.Players.VisibleCount} enviados={runner.Players.Sent} recibidos={runner.Players.Received} " +
               runner.Players.DescribeSurroundings();
    }

    /// <summary>El mundo activo y el papel de este PC en él, para el registro de pruebas (sin código ni rutas).</summary>
    public static string WorldRole() =>
        CoopSaves.ActiveWorld == null ? "ninguno" : $"{CoopSaves.ActiveWorld.Name} ({(CoopSaves.IsHostWorld ? "host" : "invitado")})";

    /// <summary>Posición de la marioneta del jugador remoto <paramref name="id"/> en la sala, si se dibuja.</summary>
    public static bool TryGetPartnerPosition(ushort id, out UnityEngine.Vector3 position) {
        position = default;
        return CoopRunner.Instance != null && CoopRunner.Instance.Players.TryGetAvatarPosition(id, out position);
    }

    /// <summary>Los campos de PlayerData que se comparten como mundo, uno por línea con su tipo (diagnóstico).</summary>
    public static string WorldFields() => World.SharedProgress.ListFields();

    /// <summary>Qué datos del mundo vigila la sala actual y qué depende de cada uno (diagnóstico).</summary>
    public static string ConversationsDescribe() => CoopRunner.Instance?.Conversations.Describe() ?? "sin coop";

    public static string ScenesDescribe() => CoopRunner.Instance?.StoryScenes.Describe() ?? "sin coop";

    /// <summary>Lo de «Desatascar» que cierra charlas y sí/no y devuelve el mando, sin mover a Hornet (pruebas).</summary>
    public static bool ReleaseStuck(string why) => Features.StuckRescue.Release(why);

    public static string CatchingDescribe() => CoopRunner.Instance?.Catching.Describe() ?? "sin coop";

    public static string RoomRecheckDescribe() => CoopRunner.Instance?.Rooms.Describe() ?? "sin coop";

    /// <summary>El JSON de un dato con clase del mundo (diagnóstico).</summary>
    public static string WorldJson(string field) => World.SharedProgress.JsonOf(field);

    /// <summary>Pone el color de la capa de este PC (índice; lo guarda como el botón del menú).</summary>
    public static string SetCapeColor(int color) {
        if (color < 0 || color >= Features.CapeColor.Count) {
            return "color fuera de rango";
        }

        Util.Settings.Current.CapeColor = color;
        Util.Settings.Save();
        return Features.CapeColor.Name(color);
    }

    /// <summary>
    /// Diagnóstico del color de la capa: gira el tono (-1 a 1) del sprite de Hornet (0) o de la marioneta de ese jugador con
    /// la palabra clave <c>CAN_HUESHIFT</c> del propio sombreado del juego. NaN lo apaga.
    /// </summary>
    public static string TestHue(ushort id, float hue) {
        var sprite = id == 0
            ? HeroController.instance != null ? HeroController.instance.GetComponent<tk2dSprite>() : null
            : CoopRunner.Instance?.Players.AvatarSprite(id);
        if (sprite == null) {
            return "sin sprite";
        }

        if (float.IsNaN(hue)) {
            sprite.DisableKeyword("CAN_HUESHIFT");
            return "apagado";
        }

        sprite.EnableKeyword("CAN_HUESHIFT");
        sprite.SetFloat(UnityEngine.Shader.PropertyToID("_HueShift"), hue);
        return $"tono {hue} en {sprite.name}";
    }

    /// <summary>Si un renderer de este PC está en el espejo que ven los demás (Hornet o algo que ella creó).</summary>
    public static bool MirrorCovers(UnityEngine.Renderer renderer) =>
        CoopRunner.Instance != null && CoopRunner.Instance.Players.Visuals.Covers(renderer);

    /// <summary>Si un renderer de Hornet queda fuera del espejo a propósito (lo de la pantalla del jugador local).</summary>
    public static bool MirrorExcludes(UnityEngine.Renderer renderer) =>
        CoopRunner.Instance != null && CoopRunner.Instance.Players.Visuals.Excluded(renderer);

    /// <summary>Si un objeto es una copia del espejo de un compañero (para no confundirlo con lo propio).</summary>
    public static bool IsMirrorCopy(UnityEngine.Transform t) {
        for (var x = t; x != null; x = x.parent) {
            if (x.name.StartsWith("SilksongCoop", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Ajustes de la partida, cómo está cada jugador (vida, seda, rosarios, zona, pausa) y el estado de «Ir con», para el
    /// registro de pruebas.
    /// </summary>
    public static string DescribeParty() {
        var runner = CoopRunner.Instance;
        var session = runner?.Session;
        if (session == null) {
            return "sin coop";
        }

        var types = string.Join(" ", Enumerable.Range(0, 256).Where(t => session.LocalBytesByType[t] > 0)
            .OrderByDescending(t => session.LocalBytesByType[t]).Select(t => $"{t}:{session.LocalBytesByType[t]}"));
        var text = new System.Text.StringBuilder($"red[enviado={session.BytesSent} recibido={session.BytesReceived}] " +
                                                 $"tipos[{types}] ajustes[{Features.HostSettings.Describe()}]");
        foreach (var player in session.Players) {
            var entry = runner.Vitals.Get(player.Id);
            text.Append(entry == null
                ? $" [{player.Id} sin datos]"
                : $" [{player.Id} vida={entry.Health}/{entry.MaxHealth} seda={entry.Silk}/{entry.SilkMax} rosarios={entry.Rosaries} " +
                  $"zona={(GlobalEnums.MapZone) entry.Zone} pausa={entry.Paused} muerta={entry.Dead} ocupada={entry.Busy}]");
        }

        var gm = GameManager.instance;
        text.Append($" pausado={gm != null && gm.isPaused} escala={TimeManager.TimeScale:0.##} viaje[{runner.Travel.Describe()}] finales[{runner.Endings.Describe()}] " +
                    $"needolin[propio={HeroPerformanceRegion.IsPerforming} compañeros={SilksongCoop.Game.Players.PartnerNeedolin.Count}] {runner.Lava.Describe()} {runner.Summary.Describe()} {runner.Markers.Describe()} {runner.Duel.Describe()} {runner.Deliveries.Describe()} {runner.Skins.Describe()} {runner.FarLoot.Describe()} {CrankPlatSync.Describe()} {SilksongCoop.Game.World.RingSlideSync.Describe()} {SilksongCoop.Game.World.RingRideSync.Describe()} {runner.CurveLoops.Describe()} {runner.NonLethal.Describe()} {runner.BindAwareness.Describe()}");
        return text.ToString();
    }

    /// <summary>Lo que se capturó de los sonidos de Hornet local (para el diagnóstico).</summary>
    public static string DescribeSounds() =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Players.DescribeSounds() : "sin coop";

    /// <summary>
    /// Cambia una entrada solo en el resumen de desincronía de este PC (el juego no cambia), para ver que se detecta;
    /// «clear» lo deshace.
    /// </summary>
    public static string DesyncBreak(string key, string value) =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Desync.TestBreak(key, value) : "sin coop";

    /// <summary>Fuerza la comparación de desincronía y registra el resultado.</summary>
    public static string DesyncCompare() =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Desync.TestCompare() : "sin coop";

    /// <summary>Manda un mensaje rápido (0 aquí, 1 ayuda, 2 espera, 3 a por él) como si se eligiera con el stick.</summary>
    public static string QuickMessage(byte kind) =>
        CoopRunner.Instance?.Chat == null ? "sin coop" : CoopRunner.Instance.Chat.Send(kind) ? "enviado" : "no se pudo (espera o sin sesión)";

    /// <summary>Manda un mensaje de chat o abre y cierra el campo (órdenes de diagnóstico).</summary>
    public static string ChatCommand(string text) {
        var chat = CoopRunner.Instance?.Talk;
        if (chat == null) {
            return "sin coop";
        }

        switch (text) {
            case "open":
                chat.TestToggle(true);
                return chat.IsOpen ? "abierto" : "no se pudo abrir";
            case "close":
                chat.TestToggle(false);
                return "cerrado";
            case "keys":
                return Features.PartyChat.DescribeKeys();
            default:
                return chat.Send(text) ? "enviado" : "no se pudo (vacío o sin sesión)";
        }
    }

    /// <summary>
    /// El duelo sin el menú (para las órdenes de diagnóstico): <c>&lt;id&gt;</c> pulsa el botón del duelo de ese
    /// compañero (retar, aceptar o terminar), <c>decline</c> rechaza el reto pendiente y sin nada describe el estado.
    /// </summary>
    public static string DuelCommand(string arg) {
        var duel = CoopRunner.Instance?.Duel;
        if (duel == null) {
            return "sin coop";
        }

        if (arg == "decline") {
            return duel.DeclineInvite() ?? "rechazado";
        }

        return ushort.TryParse(arg, out var partner) ? duel.Press(partner) ?? "hecho " + duel.Describe() : duel.Describe();
    }

    /// <summary>
    /// El sonido de revivir sin un revivir de verdad (para las órdenes de diagnóstico): <c>start</c> (la carga), <c>stop</c>
    /// (se corta con desvanecimiento), <c>done</c> (se completa: la segunda parte), <c>volume &lt;n&gt;</c> (en %) e <c>info</c>.
    /// </summary>
    public static string ReviveSoundCommand(string arg) {
        arg = (arg ?? string.Empty).Trim();
        var parts = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        switch (parts.Length > 0 ? parts[0] : "info") {
            case "start":
                Features.ReviveAudio.Start();
                break;
            case "stop":
                Features.ReviveAudio.Stop(false);
                break;
            case "done":
                Features.ReviveAudio.Done();
                break;
            case "volume":
                if (parts.Length < 2 || !int.TryParse(parts[1], out var percent)) {
                    return "uso: volume <n> (en %)";
                }

                Features.ReviveAudio.SetVolume(percent);
                break;
            case "info":
                break;
            default:
                return "uso: start|stop|done|volume <n>|info";
        }

        return Features.ReviveAudio.Describe();
    }

    /// <summary>
    /// Las skins sin el menú (para las órdenes de diagnóstico): <c>list</c> (las encontradas), <c>&lt;nombre&gt;</c> (ponerse
    /// esa), <c>none</c>, <c>others on|off</c> e <c>info</c> (la skin de cada jugador, la huella y la transferencia).
    /// </summary>
    public static string SkinCommand(string arg) {
        var skins = CoopRunner.Instance?.Skins;
        if (skins == null) {
            return "sin coop";
        }

        arg = (arg ?? string.Empty).Trim();
        if (arg.Length == 0 || arg == "info") {
            return skins.Info();
        }

        if (arg == "list") {
            return Features.Skins.ListSkins();
        }

        if (arg == "measure" || arg == "measure reset") {
            return Features.Skins.Measures(arg == "measure reset");
        }

        if (arg == "watch on" || arg == "watch off") {
            return Features.Skins.Watch(arg == "watch on");
        }

        if (arg.StartsWith("budget", StringComparison.Ordinal) &&
            int.TryParse(arg.Substring("budget".Length).Trim(), out var budgetMb) && budgetMb >= 0) {
            return skins.SetVideoBudget(budgetMb);
        }

        if (arg == "none") {
            Features.Skins.SelectLocalSkin(string.Empty);
            return "sin skin";
        }

        if (arg.StartsWith("others", StringComparison.Ordinal)) {
            var value = arg.Substring("others".Length).Trim();
            if (value != "on" && value != "off") {
                return $"skins de los demás: {(Features.Skins.ShowOthers ? "on" : "off")} (others on|off)";
            }

            Features.Skins.SetShowOthers(value == "on");
            return $"skins de los demás: {value}";
        }

        Features.Skins.RefreshList();
        foreach (var name in Features.Skins.Available) {
            if (string.Equals(name, arg, StringComparison.OrdinalIgnoreCase)) {
                Features.Skins.SelectLocalSkin(name);
                return "skin " + name;
            }
        }

        return $"no hay una skin llamada {arg} (list las muestra)";
    }

    /// <summary>
    /// El botín en vivo (para las órdenes de diagnóstico): <c>info</c>, <c>seed</c>, <c>break|rock|chest &lt;ruta&gt;</c> y
    /// <c>near</c> (rompibles, rocas, depósitos y cofres de la sala con su estado).
    /// </summary>
    /// <summary>perf: el coste del mod por partes y sus llamadas lentas desde la última vez (y vuelve a empezar).</summary>
    public static string PerfCommand(string arg) => Util.FrameCost.DescribeAndReset();

    /// <summary>index [check]: lo que tiene el índice de sala; check lo compara con la búsqueda completa (lento).</summary>
    public static string IndexCommand(string arg) =>
        arg?.Trim() == "check" ? Util.RoomIndex.Verify() : $"generación {Util.RoomIndex.Generation}, lista={Util.RoomIndex.Ready}; {Util.RoomIndex.Describe()}";

    public static string LootCommand(string arg) =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Loot.Command(arg) : "sin coop";

    public static string SceneryCommand(string arg) =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Scenery.Command(arg) : "sin coop";

    /// <summary>Para quien maneja el mod desde fuera: «Ir a su lado» con ese compañero, como el botón del menú (null si se pidió).</summary>
    public static string GoToPartner(ushort id) => CoopRunner.Instance is { } runner ? runner.Travel.Request(id) : "sin partida";

    /// <summary>Para quien maneja el mod desde fuera: los dirigibles de la sala y si un compañero va pegado a alguno.</summary>
    public static string DescribeAirships() => World.AirshipSync.Describe();

    public static string DescribeRevive() =>
        CoopRunner.Instance != null && CoopRunner.Instance.Revive != null ? CoopRunner.Instance.Revive.Describe() : "sin coop";

    /// <summary>Resumen de los capullos compartidos (para el registro de pruebas).</summary>
    public static string DescribeCocoons() =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Cocoons.Describe() : "sin coop";

    /// <summary>Hora de partida (ms desde que el host la abrió, la misma en todos los PC), o null sin coop.</summary>
    public static long? SessionMs => Util.Log.SessionClock?.Invoke();

    /// <summary>Enemigos de la sala: quién mueve cada uno y en qué está su copia.</summary>
    public static string DescribeEnemies() =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Enemies.Describe() : "sin coop";

    public static string DescribeMirror() =>
        CoopRunner.Instance != null ? CoopRunner.Instance.Players.DescribeMirror() : "sin coop";
}
