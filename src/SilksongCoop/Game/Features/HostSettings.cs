using System;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>Un ajuste de la partida: su clave (en el mundo guardado), su nombre y sus valores en los dos idiomas.</summary>
internal sealed class HostOption {
    public readonly string Key;
    private readonly string _spanish;
    private readonly string _english;
    private readonly string[] _spanishValues;
    private readonly string[] _englishValues;
    public readonly int Default;

    public HostOption(string key, string spanish, string english, string[] spanishValues, string[] englishValues,
        int defaultIndex) {
        Key = key;
        _spanish = spanish;
        _english = english;
        _spanishValues = spanishValues;
        _englishValues = englishValues;
        Default = defaultIndex;
    }

    public int Choices => _spanishValues.Length;

    public string Label => Lang.T(_spanish, _english);

    public string ValueLabel(int index) => Lang.T(_spanishValues[index], _englishValues[index]);
}

/// <summary>Un grupo de ajustes que se muestran juntos en los menús (la pausa y la sala de espera).</summary>
internal sealed class HostOptionGroup {
    public string Name;
    public string Title;
    public string TitleEn;
    public HostOption[] Options;
}

/// <summary>
/// Ajustes de la partida que decide el anfitrión y valen para todos: si la pausa para el juego, si se pueden regalar
/// rosarios, si se puede ir con un compañero, revivir, captura en grupo y la vida extra de jefes y enemigos. Se guardan en el mundo del anfitrión (<see cref="CoopWorldInfo.HostOptions"/>),
/// se envían a cada jugador al entrar y a todos al cambiarlos; los invitados solo los ven. Sin partida, los de por defecto.
/// </summary>
internal static class HostSettings {
    /// <summary>Los ajustes (anfitrión → todos, y a cada uno al entrar).</summary>
    public const MessageType Message = (MessageType) 44;

    private static readonly string[] YesNoEs = { "Sí", "No" };
    private static readonly string[] YesNoEn = { "Yes", "No" };

    /// <summary>
    /// Si abrir la pausa para el juego en ese PC. Por defecto no: con la pausa abierta el mundo sigue y Hornet puede
    /// recibir golpes (si parara, pausar en mitad de un combate dejaría a salvo y los demás verían a Hornet congelada).
    /// </summary>
    public static readonly HostOption PauseStopsGame = new("pauseStopsGame", "La pausa para el juego", "Pause stops the game",
        YesNoEs, YesNoEn, 1);

    public static readonly HostOption AllowRosaryGifts = new("allowRosaryGifts", "Regalar rosarios", "Rosary gifts",
        YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si un invitado puede ponerse al nivel del anfitrión desde un banco (ver <see cref="MatchHostLevel"/>). Por defecto
    /// sí: nadie pierde nada, y el que entra con un personaje nuevo a un mundo avanzado no empieza desde cero.
    /// </summary>
    public static readonly HostOption AllowMatchHostOption = new("allowMatchHost", "Ponerse al nivel del host",
        "Match the host's level", YesNoEs, YesNoEn, 0);

    public static readonly HostOption AllowPartnerTravel = new("allowPartnerTravel", "Ir con un compañero",
        "Go to a partner", YesNoEs, YesNoEn, 0);

    /// <summary>Si al quedarse a 0 de vida Hornet cae y un compañero puede levantarla (en vez de morir al momento).</summary>
    public static readonly HostOption ReviveFallen = new("revive", "Revivir a los caídos", "Revive fallen players",
        YesNoEs, YesNoEn, 0);

    /// <summary>Con cuántas máscaras se levanta un caído (la última opción es la vida completa).</summary>
    public static readonly HostOption ReviveHealth = new("reviveMasks", "Vida al levantarse", "Health on getting up",
        new[] { "1", "2", "3", "Todas" }, new[] { "1", "2", "3", "All" }, 0);

    /// <summary>Segundos de invulnerabilidad al levantarse.</summary>
    public static readonly HostOption ReviveInvulnerability = new("reviveInvulnerable", "Invulnerable al levantarse",
        "Invulnerable after getting up", new[] { "1 s", "2 s", "3 s", "5 s" }, new[] { "1 s", "2 s", "3 s", "5 s" }, 1);

    /// <summary>Si sentarse en un banco levanta con la vida completa a los caídos de esa sala.</summary>
    public static readonly HostOption ReviveBench = new("reviveAtBench", "El banco levanta a los caídos",
        "Benches revive fallen players", YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si al caer todos los invitados reaparecen en el banco del host en vez de cada uno en el suyo, para que el grupo no
    /// quede repartido por el mapa (ver <see cref="Revive"/>).
    /// </summary>
    public static readonly HostOption RespawnWithHostOption = new("respawnWithHost", "Reaparecer con el host",
        "Respawn with the host", YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si cuando la Mosca de Losa atrapa a uno, los que están en su sala van también a la jaula (ver
    /// <see cref="CaptureSync"/>), para que el grupo recorra la Losa junto.
    /// </summary>
    public static readonly HostOption GroupCaptureOption = new("groupCapture", "Captura en grupo", "Group capture",
        YesNoEs, YesNoEn, 0);

    private static readonly string[] BossHealthLabelsEs = { "1×", "1,25×", "1,5×", "2×", "2,5×", "3×", "4×" };
    private static readonly string[] BossHealthLabelsEn = { "1×", "1.25×", "1.5×", "2×", "2.5×", "3×", "4×" };
    private static readonly float[] BossHealthValues = { 1f, 1.25f, 1.5f, 2f, 2.5f, 3f, 4f };

    /// <summary>
    /// Cuánta vida tienen los jefes con un compañero (ver <see cref="Difficulty"/>): con más compañeros se suma lo mismo
    /// otra vez por cada uno. Por defecto 1,5×.
    /// </summary>
    public static readonly HostOption BossHealthOption = new("bossHealth", "Vida de los jefes", "Boss health",
        BossHealthLabelsEs, BossHealthLabelsEn, 2);

    private static readonly float[] EnemyHealthValues = { 1f, 1.25f, 1.5f, 2f };

    /// <summary>Lo mismo para los demás enemigos. Por defecto 1× (como jugando solo).</summary>
    public static readonly HostOption EnemyHealthOption = new("enemyHealth", "Vida de los enemigos", "Enemy health",
        new[] { "1×", "1,25×", "1,5×", "2×" }, new[] { "1×", "1.25×", "1.5×", "2×" }, 0);

    /// <summary>
    /// Si la vida extra cuenta a todos los de la partida (Sí, por defecto: no cambia a mitad de un combate aunque alguien
    /// se vaya o caiga) o solo a los compañeros de la sala (los caídos también).
    /// </summary>
    public static readonly HostOption WholePartyOption = new("wholeParty", "Vida extra igual para toda la partida",
        "Same extra health for the whole party", YesNoEs, YesNoEn, 0);

    /// <summary>Si cada compañero sale en el mapa de los demás (ver <see cref="PartnerMap"/>).</summary>
    public static readonly HostOption PartnersOnMapOption = new("partnersOnMap", "Ver a los compañeros en el mapa",
        "Show partners on the map", YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si se ven en el mapa aunque no lleven la brújula. Por defecto no: como la propia posición, la de un compañero la
    /// da su brújula.
    /// </summary>
    public static readonly HostOption PartnersOnMapWithoutCompassOption = new("partnersOnMapNoCompass",
        "Compañeros en el mapa sin brújula", "Partners on the map without a compass", YesNoEs, YesNoEn, 1);

    /// <summary>Si las marcas que pone cada uno en su mapa salen en el de los demás (ver <see cref="SharedMapMarkers"/>).</summary>
    public static readonly HostOption PartnerMarkersOption = new("partnerMarkers", "Ver las marcas de los compañeros",
        "Show partners' map markers", YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si la vida extra de jefes y enemigos solo cuenta con un compañero en la sala (Sí, por defecto) o desde que hay otro
    /// jugador en la partida, esté donde esté. Solo rige con «Vida extra igual para toda la partida» en No: con Sí, la vida
    /// no depende de dónde esté cada uno.
    /// </summary>
    public static readonly HostOption PartnerInRoomOption = new("partnerInRoom", "Más vida solo con compañero en la sala",
        "Extra health only with a partner in the room", YesNoEs, YesNoEn, 0);

    private static readonly float[] DamageTakenValues = { 0.5f, 1f, 1.5f, 2f };

    /// <summary>
    /// Cuánto daño recibe Hornet de los enemigos en esta partida. Lo que no llega a una máscara se acumula para el golpe
    /// siguiente, y los peligros del escenario (pinchos, ácido, lava) y el duelo amistoso no cambian. Por defecto 1×.
    /// </summary>
    public static readonly HostOption DamageTakenOption = new("damageTaken", "Daño recibido", "Damage taken",
        new[] { "0,5×", "1×", "1,5×", "2×" }, new[] { "0.5×", "1×", "1.5×", "2×" }, 1);

    private static readonly int[] ReviveSilkValues = { 3, 6, 9, 0 };

    /// <summary>
    /// Seda que cuesta el bind que levanta a un caído (el bind normal gasta 9). Con el blasón Maldito, como mucho lo que
    /// cabe en su carrete. Por defecto 6, menos que el bind (9), para que levantar a un compañero no deje sin seda.
    /// «Gratis» (pedido de los jugadores) va al final: el mundo guarda la posición elegida, y así los ya guardados siguen
    /// con lo mismo.
    /// </summary>
    public static readonly HostOption ReviveSilkOption = new("reviveSilk", "Seda para revivir", "Silk to revive",
        new[] { "3", "6", "9", "Gratis" }, new[] { "3", "6", "9", "Free" }, 1);

    private static readonly float[] ReviveTimeValues = { 0f, 2f, 3f, 5f };

    /// <summary>
    /// Cuánto dura el bind que levanta a un caído: el del juego (1,2 s, menos con Atadura rápida) o un tiempo fijo. Solo
    /// cuenta cuando ese bind levanta a alguien; el bind normal no cambia.
    /// </summary>
    public static readonly HostOption ReviveTimeOption = new("reviveTime", "Tiempo para revivir", "Time to revive",
        new[] { "Como Enlazar", "2 s", "3 s", "5 s" }, new[] { "Like the bind", "2 s", "3 s", "5 s" }, 0);

    /// <summary>
    /// Si quien viaja en la campana o por un tubo lleva consigo a los compañeros (ver <see cref="TravelInvite"/>). Con No,
    /// cada uno viaja solo, como sin el mod.
    /// </summary>
    public static readonly HostOption TravelTogetherOption = new("travelTogether", "Viajar juntos", "Travel together",
        YesNoEs, YesNoEn, 0);

    /// <summary>Si se ve el nombre de cada jugador sobre su Hornet.</summary>
    public static readonly HostOption ShowNamesOption = new("showNames", "Nombres", "Names", YesNoEs, YesNoEn, 0);

    /// <summary>Si se ve la vida de los compañeros (en su marco y sobre su cabeza, ver <see cref="PartnerHud"/>).</summary>
    public static readonly HostOption ShowPartnerHealthOption = new("showPartnerHealth", "Vida del compañero",
        "Partner health", YesNoEs, YesNoEn, 0);

    /// <summary>Si salen las flechas en el borde de la pantalla hacia los compañeros que no se ven.</summary>
    public static readonly HostOption ShowArrowsOption = new("showArrows", "Flechas hacia el compañero", "Arrows to partners",
        YesNoEs, YesNoEn, 0);

    /// <summary>
    /// Si salen los avisos informativos (quién entra o sale, quién cae...). Los importantes, como los errores de conexión o
    /// lo que pide una acción, salen siempre.
    /// </summary>
    public static readonly HostOption ShowNoticesOption = new("showNotices", "Avisos", "Notices", YesNoEs, YesNoEn, 0);

    /// <summary>Si sale la barra de vida del jefe al combatir (ver <see cref="BossBar"/>).</summary>
    public static readonly HostOption ShowBossBarOption = new("showBossBar", "Barra del jefe", "Boss bar", YesNoEs, YesNoEn, 0);

    /// <summary>Barra de vida pequeña sobre los enemigos heridos (no los jefes, que tienen la suya). Por defecto no.</summary>
    public static readonly HostOption ShowEnemyBarsOption = new("showEnemyBars", "Barras de enemigos", "Enemy bars",
        YesNoEs, YesNoEn, 1);

    /// <summary>
    /// Si las salas visitadas y dibujadas del mapa son del mundo (lo que explora uno sale en el mapa de todos) o de cada
    /// jugador (cada uno ve dónde estuvo él). Compartido por defecto, como antes. Al volver a compartirlo, los mapas de los
    /// conectados se juntan (ver <see cref="World.SharedProgress"/>). Los mapas comprados, las marcas y los alfileres son
    /// siempre de cada personaje.
    /// </summary>
    public static readonly HostOption SharedMapOption = new("sharedMap", "Mapa compartido", "Shared map", YesNoEs, YesNoEn, 0);

    public static readonly HostOption[] Options = {
        PauseStopsGame, AllowRosaryGifts, AllowMatchHostOption, AllowPartnerTravel, ReviveFallen, ReviveHealth, ReviveInvulnerability, ReviveBench,
        RespawnWithHostOption, GroupCaptureOption, BossHealthOption, EnemyHealthOption, WholePartyOption, PartnersOnMapOption,
        PartnersOnMapWithoutCompassOption, PartnerMarkersOption, PartnerInRoomOption, DamageTakenOption, ReviveSilkOption,
        ReviveTimeOption, TravelTogetherOption, ShowNamesOption, ShowPartnerHealthOption, ShowArrowsOption, ShowNoticesOption,
        ShowBossBarOption, ShowEnemyBarsOption, SharedMapOption
    };

    /// <summary>
    /// Grupos en el orden en que se ven: lo de más peso (vida) primero y, dentro de cada uno, también. Como mucho 6 por grupo:
    /// con más, la página no cabe hasta «Volver». Los usan la pausa y la sala de espera.
    /// </summary>
    public static readonly HostOptionGroup[] Groups = {
        new() {
            Name = "vida", Title = "Vida y dificultad", TitleEn = "Health and difficulty",
            Options = new[] { BossHealthOption, EnemyHealthOption, PartnerInRoomOption, WholePartyOption, DamageTakenOption }
        },
        new() {
            Name = "revivir", Title = "Caer y revivir", TitleEn = "Falling and reviving",
            Options = new[] { ReviveFallen, ReviveTimeOption, ReviveSilkOption, ReviveHealth, ReviveInvulnerability, ReviveBench }
        },
        new() {
            Name = "pantalla", Title = "Pantalla", TitleEn = "Screen",
            Options = new[] {
                ShowNamesOption, ShowPartnerHealthOption, ShowArrowsOption, ShowNoticesOption, ShowBossBarOption,
                ShowEnemyBarsOption
            }
        },
        new() {
            Name = "mapa", Title = "Mapa", TitleEn = "Map",
            Options = new[] { PartnersOnMapOption, PartnersOnMapWithoutCompassOption, PartnerMarkersOption, SharedMapOption }
        },
        new() {
            Name = "viajes", Title = "Viajes", TitleEn = "Travel",
            Options = new[] { AllowPartnerTravel, TravelTogetherOption, RespawnWithHostOption }
        },
        new() {
            Name = "partida", Title = "Partida", TitleEn = "Game",
            Options = new[] { PauseStopsGame, AllowRosaryGifts, AllowMatchHostOption, GroupCaptureOption }
        }
    };

    private static readonly int[] ReviveSeconds = { 1, 2, 3, 5 };

    private static readonly int[] Values = new int[Options.Length];
    private static readonly int[] Choices = new int[Options.Length];
    private static readonly int[] Defaults = new int[Options.Length];
    private static GameSession _session;
    private static string _loadedWorld;

    static HostSettings() {
        for (var i = 0; i < Options.Length; i++) {
            Choices[i] = Options[i].Choices;
            Defaults[i] = Options[i].Default;
        }

        ResetToDefaults();
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static bool PauseStops => Values[IndexOf(PauseStopsGame)] == 0;

    public static bool RosaryGifts => Values[IndexOf(AllowRosaryGifts)] == 0;

    public static bool AllowMatchHost => Values[IndexOf(AllowMatchHostOption)] == 0;

    public static bool PartnerTravel => Values[IndexOf(AllowPartnerTravel)] == 0;

    /// <summary>Si los caídos se pueden levantar (si no, a 0 de vida se muere como siempre).</summary>
    public static bool ReviveEnabled => Values[IndexOf(ReviveFallen)] == 0;

    /// <summary>Vida con la que se levanta un caído, o 0 para la completa.</summary>
    public static int ReviveMasks {
        get {
            var value = Values[IndexOf(ReviveHealth)];
            return value >= 3 ? 0 : value + 1;
        }
    }

    /// <summary>Segundos de invulnerabilidad al levantarse.</summary>
    public static float ReviveInvulnerableSeconds => ReviveSeconds[Math.Max(0, Math.Min(ReviveSeconds.Length - 1, Values[IndexOf(ReviveInvulnerability)]))];

    /// <summary>Si el banco levanta a los caídos de su sala.</summary>
    public static bool ReviveAtBench => Values[IndexOf(ReviveBench)] == 0;

    /// <summary>Si al caer todos los invitados vuelven al banco del host.</summary>
    public static bool RespawnWithHost => Values[IndexOf(RespawnWithHostOption)] == 0;

    /// <summary>Si al atrapar la Mosca de Losa a uno, los de su sala van también.</summary>
    public static bool GroupCapture => Values[IndexOf(GroupCaptureOption)] == 0;

    /// <summary>
    /// Las escenas de historia, los jefes y las arenas esperan a que estén todos y empiezan a la vez (ver
    /// <see cref="SharedScenes"/>). Ya no es un ajuste: va siempre activo.
    /// </summary>
    public static bool SharedScenes => true;

    /// <summary>Vida de los jefes con un compañero (1 = como solo).</summary>
    public static float BossHealth => BossHealthValues[Clamp(Values[IndexOf(BossHealthOption)], BossHealthValues.Length)];

    /// <summary>Vida de los demás enemigos con un compañero (1 = como solo).</summary>
    public static float EnemyHealth => EnemyHealthValues[Clamp(Values[IndexOf(EnemyHealthOption)], EnemyHealthValues.Length)];

    /// <summary>
    /// Cómo cuesta aturdir con compañeros: 0 como en solitario (hace falta tanto más como vida extra tiene el enemigo, así en
    /// el combate entero hay los mismos aturdimientos que jugando solo), 1 por jugadores, 2 como el juego. Ya no es un
    /// ajuste: vale siempre 0.
    /// </summary>
    public static int StunScale => 0;

    /// <summary>Si la vida extra cuenta a toda la partida (si no, a los compañeros de la sala).</summary>
    public static bool WholeParty => Values[IndexOf(WholePartyOption)] == 0;

    /// <summary>Si los compañeros salen en el mapa.</summary>
    public static bool PartnersOnMap => Values[IndexOf(PartnersOnMapOption)] == 0;

    /// <summary>Si salen en el mapa aunque no lleven la brújula.</summary>
    public static bool PartnersOnMapWithoutCompass => Values[IndexOf(PartnersOnMapWithoutCompassOption)] == 0;

    /// <summary>Si las marcas del mapa de los compañeros se ven en el propio.</summary>
    public static bool PartnerMarkers => Values[IndexOf(PartnerMarkersOption)] == 0;

    /// <summary>Si la vida extra solo cuenta con un compañero en la sala (con «toda la partida» en No).</summary>
    public static bool PartnerInRoom => Values[IndexOf(PartnerInRoomOption)] == 0;

    /// <summary>Cuánto daño recibe Hornet (1 = como solo).</summary>
    public static float DamageTaken => DamageTakenValues[Clamp(Values[IndexOf(DamageTakenOption)], DamageTakenValues.Length)];

    /// <summary>Seda que cuesta el bind que levanta a un caído.</summary>
    public static int ReviveSilk => ReviveSilkValues[Clamp(Values[IndexOf(ReviveSilkOption)], ReviveSilkValues.Length)];

    /// <summary>Segundos que dura el bind que levanta a un caído, o 0 para los del propio bind.</summary>
    public static float ReviveTime => ReviveTimeValues[Clamp(Values[IndexOf(ReviveTimeOption)], ReviveTimeValues.Length)];

    /// <summary>Si quien viaja en la campana o por un tubo lleva a los compañeros.</summary>
    public static bool TravelTogether => Values[IndexOf(TravelTogetherOption)] == 0;

    public static bool ShowNames => Values[IndexOf(ShowNamesOption)] == 0;

    public static bool ShowPartnerHealth => Values[IndexOf(ShowPartnerHealthOption)] == 0;

    public static bool ShowArrows => Values[IndexOf(ShowArrowsOption)] == 0;

    public static bool ShowNotices => Values[IndexOf(ShowNoticesOption)] == 0;

    public static bool ShowBossBar => Values[IndexOf(ShowBossBarOption)] == 0;

    public static bool ShowEnemyBars => Values[IndexOf(ShowEnemyBarsOption)] == 0;

    /// <summary>Si las salas visitadas y dibujadas del mapa son del mundo (si no, de cada personaje).</summary>
    public static bool SharedMap => Values[IndexOf(SharedMapOption)] == 0;

    private static int Clamp(int value, int length) => Math.Max(0, Math.Min(length - 1, value));

    public static int Get(HostOption option)=> Values[IndexOf(option)];

    private static int IndexOf(HostOption option) => Array.IndexOf(Options, option);

    public static void Attach(GameSession session) {
        _session = session;
        _loadedWorld = null;
        ResetToDefaults();
        session.On(Message, OnSettings);
        session.PlayerJoined += OnPlayerJoined;
    }

    public static void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerJoined -= OnPlayerJoined;
        }

        _session = null;
        _loadedWorld = null;
        ResetToDefaults();
    }

    /// <summary>Llamar cada frame: el anfitrión toma los ajustes del mundo en cuanto se abre (la sesión empieza antes).</summary>
    public static void Update() {
        if (_session == null || !_session.IsHost) {
            return;
        }

        var world = CurrentWorld();
        var id = world?.Id;
        if (id == _loadedWorld) {
            return;
        }

        _loadedWorld = id;
        ResetToDefaults();
        if (world?.HostOptions != null) {
            for (var i = 0; i < Options.Length; i++) {
                if (world.HostOptions.TryGetValue(Options[i].Key, out var value) && value >= 0 && value < Choices[i]) {
                    Values[i] = value;
                }
            }
        }

        Log.Info($"Ajustes de la partida: {Describe()}");
        Broadcast();
    }

    /// <summary>El anfitrión cambia un ajuste: vale al momento para todos y se guarda en el mundo.</summary>
    public static void Set(HostOption option, int value) {
        if (_session == null || !_session.IsHost) {
            return;
        }

        var index = IndexOf(option);
        if (index < 0 || value < 0 || value >= Choices[index] || Values[index] == value) {
            return;
        }

        Values[index] = value;
        var world = CurrentWorld();
        if (world != null && !string.IsNullOrEmpty(world.Id)) {
            world.HostOptions ??= new();
            world.HostOptions[option.Key] = value;
            try {
                WorldStore.UpdateInfo(world);
            } catch (Exception e) {
                Log.Warn($"No se pudieron guardar los ajustes en el mundo: {e.Message}");
            }
        }

        Log.Info($"Ajustes de la partida: {Describe()}");
        Broadcast();
    }

    /// <summary>
    /// El mundo cuyos ajustes se editan: el que se juega o, en la sala de espera, el que se va a jugar (así lo que se
    /// elige antes de empezar se guarda en el mundo y no se pierde al cargarlo).
    /// </summary>
    private static CoopWorldInfo CurrentWorld() =>
        CoopSaves.IsHostWorld ? CoopSaves.ActiveWorld : WaitingRoom.PendingWorld;

    private static void Broadcast() {
        if (_session == null || !_session.CanSend) {
            return;
        }

        HostOptionCodec.Write(_session.Begin(Message), Values);
        _session.End();
    }

    private static void OnPlayerJoined(SessionPlayer player) {
        if (_session == null || !_session.IsHost || player.IsLocal) {
            return;
        }

        HostOptionCodec.Write(_session.BeginTo(player, Message), Values);
        _session.EndTo();
    }

    private static void OnSettings(SessionPlayer from, PacketReader reader) {
        // Solo valen los del anfitrión
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        if (HostOptionCodec.Read(reader, Values, Choices, Defaults, out var version)) {
            Log.Info($"Ajustes de la partida (del host): {Describe()}");
        } else {
            Log.Warn($"Ajustes del host ignorados: formato versión {version} y este mod espera la {HostOptionCodec.FormatVersion}");
        }
    }

    private static void ResetToDefaults() {
        for (var i = 0; i < Options.Length; i++) {
            Values[i] = Defaults[i];
        }
    }

    /// <summary>Para el registro: clave=valor de cada ajuste.</summary>
    public static string Describe() {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < Options.Length; i++) {
            if (i > 0) {
                text.Append(' ');
            }

            // Los de sí/no con esas palabras; los de varios valores, con su número de opción
            text.Append(Options[i].Key).Append('=').Append(Options[i].Choices == 2 ? Values[i] == 0 ? "sí" : "no" : Values[i].ToString());
        }

        return text.ToString();
    }
}
