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

/// <summary>
/// Ajustes de la partida que decide el anfitrión y valen para todos: si la pausa para el juego, si se pueden regalar
/// rosarios y si se puede ir con un compañero. Se guardan en el mundo del anfitrión (<see cref="CoopWorldInfo.HostOptions"/>),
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

    public static readonly HostOption AllowPartnerTravel = new("allowPartnerTravel", "Ir con un compañero",
        "Go to a partner", YesNoEs, YesNoEn, 0);

    public static readonly HostOption[] Options = { PauseStopsGame, AllowRosaryGifts, AllowPartnerTravel };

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

    public static bool PartnerTravel => Values[IndexOf(AllowPartnerTravel)] == 0;

    public static int Get(HostOption option) => Values[IndexOf(option)];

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

        var world = CoopSaves.IsHostWorld ? CoopSaves.ActiveWorld : null;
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
        var world = CoopSaves.IsHostWorld ? CoopSaves.ActiveWorld : null;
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

        if (HostOptionCodec.Read(reader, Values, Choices, Defaults)) {
            Log.Info($"Ajustes de la partida (del host): {Describe()}");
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

            text.Append(Options[i].Key).Append('=').Append(Values[i] == 0 ? "sí" : "no");
        }

        return text.ToString();
    }
}
