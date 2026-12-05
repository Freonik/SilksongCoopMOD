using System;
using System.Globalization;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Viajar juntos en campana o en tubo, siempre aceptándolo (el anfitrión puede apagarlo con «Viajar juntos»: cada uno viaja solo). Quien llama a la bestia o al tubo elige el destino; a los que
/// están en su sala les sale un aviso y, en la pausa («Compañeros»), su botón pasa a «Viajar también»: si lo pulsan, van
/// al mismo destino y llegan por la misma puerta que el juego (<c>door_fastTravelExit</c> o <c>door_tubeEnter</c>). Los de
/// otra sala solo reciben un aviso. Nunca se viaja sin aceptarlo.
/// <para>El destino se sabe al confirmarlo en el mapa (<c>FastTravelMapBase.ConfirmLocation</c>); cancelar o elegir la
/// estación en la que se está no es un viaje. Lo que llega se comprueba: solo se viaja a una sala de destino del juego.</para>
/// </summary>
internal sealed class TravelInvite {
    /// <summary>Un jugador sale de viaje (jugador → anfitrión → los demás).</summary>
    public const MessageType Departed = (MessageType) 87;

    /// <summary>Cuánto vale la invitación.</summary>
    private const float InviteSeconds = 90f;

    private const byte Bell = 0;
    private const byte Tube = 1;
    private const string BellGate = "door_fastTravelExit";
    private const string TubeGate = "door_tubeEnter";

    private static TravelInvite _instance;

    private GameSession _session;
    private ushort _inviter;
    private byte _kind;
    private string _scene;
    private string _label;
    private float _until;
    private bool _accepted;

    static TravelInvite() {
        MessageRoutes.Register(Departed, Route.Server, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var bell = AccessTools.Method(typeof(FastTravelMapBase<FastTravelLocations>), "ConfirmLocation");
        var tube = AccessTools.Method(typeof(FastTravelMapBase<TubeTravelLocations>), "ConfirmLocation");
        if (bell == null || tube == null) {
            Log.Warn("Viajar juntos: no se encontró ConfirmLocation de los mapas de viaje; no habrá invitaciones");
            return;
        }

        harmony.Patch(bell, postfix: new HarmonyMethod(typeof(TravelInvite), nameof(BellConfirmed)));
        harmony.Patch(tube, postfix: new HarmonyMethod(typeof(TravelInvite), nameof(TubeConfirmed)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _instance = this;
        Clear();
        session.On(Departed, OnDeparted);
    }

    public void Detach() {
        if (_instance == this) {
            _instance = null;
        }

        _session = null;
        Clear();
    }

    private void Clear() {
        _inviter = 0;
        _scene = null;
        _accepted = false;
    }

    // =====================================================================================================
    // Quien viaja
    // =====================================================================================================

    private static void BellConfirmed(FastTravelMapBase<FastTravelLocations> __instance, FastTravelLocations location) {
        try {
            if (location != FastTravelLocations.None && location != __instance.AutoSelectLocation) {
                _instance?.LocalDeparted(Bell, FastTravelScenes.GetSceneName(location), LabelOf(__instance, location));
            }
        } catch (Exception e) {
            Log.Warn($"Viajar juntos: no se pudo avisar del viaje en campana ({e.GetType().Name}: {e.Message})");
        }
    }

    private static void TubeConfirmed(FastTravelMapBase<TubeTravelLocations> __instance, TubeTravelLocations location) {
        try {
            if (location != TubeTravelLocations.None && location != __instance.AutoSelectLocation) {
                _instance?.LocalDeparted(Tube, FastTravelScenes.GetSceneName(location), LabelOf(__instance, location));
            }
        } catch (Exception e) {
            Log.Warn($"Viajar juntos: no se pudo avisar del viaje en tubo ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>
    /// El nombre del destino tal como lo muestra el mapa a quien viaja (el texto de su botón), o el del destino si no se
    /// encuentra.
    /// </summary>
    private static string LabelOf<T>(Component map, T location) where T : struct, Enum {
        try {
            foreach (var button in map.GetComponentsInChildren<FastTravelMapButtonBase<T>>(true)) {
                if (!Equals(Traverse.Create(button).Field("targetLocation").GetValue(), location)) {
                    continue;
                }

                foreach (var component in button.GetComponentsInChildren<Component>(true)) {
                    if (component != null && component.GetType().Name.Contains("Text") &&
                        AccessTools.Property(component.GetType(), "text")?.GetValue(component) is string { Length: > 0 } text) {
                        return text.Trim();
                    }
                }
            }
        } catch (Exception) {
            // Sin botón con texto: el nombre del destino
        }

        return location.ToString();
    }

    private void LocalDeparted(byte kind, string scene, string label) {
        if (_session == null || !_session.CanSend || string.IsNullOrEmpty(scene)) {
            return;
        }

        if (!HostSettings.TravelTogether) {
            Log.Info($"Viajar juntos: desactivado por el host; este jugador viaja solo a {scene}");
            return;
        }

        var from = CoopRunner.CurrentScene();
        Log.Info($"Viajar juntos: este jugador viaja en {(kind == Bell ? "campana" : "tubo")} de {from} a {scene}");
        if (_session.IsHost) {
            Relay(_session.LocalId, kind, scene, label, from, null);
            return;
        }

        var writer = _session.Begin(Departed);
        Write(writer, _session.LocalId, kind, scene, label, from);
        _session.End();
    }

    private static void Write(PacketWriter writer, ushort origin, byte kind, string scene, string label, string from) {
        writer.WriteUShort(origin);
        writer.WriteByte(kind);
        writer.WriteString(Cut(scene, 64));
        writer.WriteString(Cut(label, 32));
        writer.WriteString(Cut(from, 128));
    }

    /// <summary>Lo que se lee al otro lado tiene un largo máximo (en bytes; 32 letras caben en 128): se corta antes de enviarlo.</summary>
    private static string Cut(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text.Substring(0, max);

    private void Relay(ushort origin, byte kind, string scene, string label, string from, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, Departed);
            Write(writer, origin, kind, scene, label, from);
            _session.EndTo();
        }
    }

    // =====================================================================================================
    // Los demás
    // =====================================================================================================

    private void OnDeparted(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null) {
            return;
        }

        var origin = reader.ReadUShort();
        var kind = reader.ReadByte();
        var scene = reader.ReadString(64);
        var label = reader.ReadString(128);
        var fromScene = reader.ReadString(128);
        if (_session.IsHost) {
            origin = from.Id;
            Relay(origin, kind, scene, label, fromScene, from);
        } else if (from.Id != GameSession.HostPlayerId) {
            return;
        }

        Receive(origin, kind, scene, label, fromScene);
    }

    private void Receive(ushort origin, byte kind, string scene, string label, string fromScene) {
        // Con «Viajar juntos» en No no hay invitaciones ni avisos de viaje
        if (!HostSettings.TravelTogether) {
            return;
        }

        if (origin == _session.LocalId || !_session.TryGetPlayer(origin, out var traveler) || !IsDestination(kind, scene)) {
            Log.Warn($"Viajar juntos: aviso de viaje no válido de {origin} ({kind}, {scene})");
            return;
        }

        // Un nombre del mapa ya va bien escrito; el del destino («CoralTower») se separa
        var place = label.IndexOf(' ') >= 0 ? label : Pretty(label);
        if (fromScene != CoopRunner.CurrentScene()) {
            Log.Info($"Viajar juntos: {traveler.Name} viaja a {scene} desde otra sala");
            Notice.Info(Lang.F("{0} viajó a {1}", "{0} travelled to {1}", traveler.Name, place));
            return;
        }

        _inviter = origin;
        _kind = kind;
        _scene = scene;
        _label = place;
        _until = Time.unscaledTime + InviteSeconds;
        _accepted = false;
        Log.Info($"Viajar juntos: {traveler.Name} viaja a {scene} desde esta sala; invitación abierta {InviteSeconds:0} s");
        Notice.Show(Lang.F("{0} viaja a {1}. Para ir también: pausa → Compañeros → «Viajar también»",
            "{0} is travelling to {1}. To go too: pause → Partners → \"Travel too\"", traveler.Name, place), 8f);
    }

    /// <summary>Solo las salas a las que lleva de verdad la campana o el tubo.</summary>
    private static bool IsDestination(byte kind, string scene) {
        if (string.IsNullOrEmpty(scene)) {
            return false;
        }

        try {
            if (kind == Bell) {
                foreach (FastTravelLocations location in Enum.GetValues(typeof(FastTravelLocations))) {
                    if (location != FastTravelLocations.None && FastTravelScenes.GetSceneName(location) == scene) {
                        return true;
                    }
                }
            } else if (kind == Tube) {
                foreach (TubeTravelLocations location in Enum.GetValues(typeof(TubeTravelLocations))) {
                    if (location != TubeTravelLocations.None && FastTravelScenes.GetSceneName(location) == scene) {
                        return true;
                    }
                }
            }
        } catch (Exception) {
            // Un destino sin sala en la tabla del juego
        }

        return false;
    }

    /// <summary>«CoralTower» como «Coral Tower».</summary>
    private static string Pretty(string label) {
        if (string.IsNullOrEmpty(label)) {
            return "?";
        }

        var spaced = System.Text.RegularExpressions.Regex.Replace(label, "(?<=[a-z])(?=[A-Z])", " ");
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced);
    }

    // =====================================================================================================
    // Aceptar
    // =====================================================================================================

    /// <summary>Si ese compañero acaba de viajar desde esta sala y aún se puede ir con él.</summary>
    public bool HasInvite(ushort playerId) => _scene != null && _inviter == playerId && Time.unscaledTime < _until;

    /// <summary>Ir también, al quitar la pausa. Devuelve el error para el panel, o null si se aceptó.</summary>
    public string Accept(ushort playerId) {
        if (!HasInvite(playerId)) {
            return Lang.T("Ese viaje ya no está disponible", "That trip is no longer available");
        }

        var busy = PartnerTravel.LocalBusy();
        if (busy != null) {
            return busy;
        }

        _accepted = true;
        return null;
    }

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        if (_scene != null && Time.unscaledTime >= _until && !_accepted) {
            Clear();
            return;
        }

        if (!_accepted) {
            return;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.isPaused || gm.GameState != GameState.PLAYING) {
            return;
        }

        var scene = _scene;
        var kind = _kind;
        var label = _label;
        Clear();
        var busy = PartnerTravel.LocalBusy();
        if (busy != null) {
            Notice.Show(busy);
            return;
        }

        try {
            Log.Info($"Viajar juntos: este jugador acepta y viaja a {scene}");
            var pd = PlayerData.instance;
            if (pd != null) {
                pd.nextScene = scene;
            }

            gm.SaveLevelState();
            gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
                SceneName = scene,
                EntryGateName = kind == Bell ? BellGate : TubeGate,
                EntryDelay = 0f,
                Visualization = GameManager.SceneLoadVisualizations.Default,
                PreventCameraFadeOut = true,
                WaitForSceneTransitionCameraFade = true,
                AlwaysUnloadUnusedAssets = true
            });
            Notice.Show(Lang.F("Viajando a {0}", "Travelling to {0}", label));
        } catch (Exception e) {
            Log.Warn($"Viajar juntos: no se pudo viajar a {scene} ({e.GetType().Name}: {e.Message})");
            Notice.Show(Lang.T("No se pudo viajar", "Couldn't travel"));
        }
    }

    public string Describe() =>
        _scene == null ? "sin invitación" : $"invitación de {_inviter} a {_scene} ({_until - Time.unscaledTime:0} s)";
}
