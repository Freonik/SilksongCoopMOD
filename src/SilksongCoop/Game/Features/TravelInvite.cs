using System;
using System.Collections.Generic;
using System.Globalization;
using GlobalEnums;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Viajar juntos en campana, en tubo o en el submarino y la lancha del barquero de Sea of Sorrow, siempre aceptándolo (el anfitrión puede apagarlo con «Viajar juntos»: cada uno viaja solo). Quien llama a la bestia o al tubo elige el destino; a los que
/// están en su sala les sale un aviso y, en la pausa («Compañeros»), su botón pasa a «Viajar también»: si lo pulsan, van
/// al mismo destino y llegan por la misma puerta que el juego (<c>door_fastTravelExit</c> o <c>door_tubeEnter</c>). Los de
/// otra sala solo reciben un aviso. Nunca se viaja sin aceptarlo.
/// <para>El destino se sabe al confirmarlo en el mapa (<c>FastTravelMapBase.ConfirmLocation</c>); cancelar o elegir la
/// estación en la que se está no es un viaje. Lo que llega se comprueba: solo se viaja a una sala de destino del juego.</para>
/// <para>La caravana de las pulgas (Bone_10, Greymoor_08, Coral_Judge_Arena): al despedirla, su jefe pregunta si Hornet
/// viaja con ella. Con sí o con no, la caravana se va de la sala; antes solo se iba en el PC de quien hablaba y los demás
/// la seguían viendo, con su banco. Ahora se va también en los PC de la sala (con el mismo fundido del juego), y si quien
/// habló viajó con ella, a los demás les queda la invitación para ir también (por el viaje de la caravana, que lleva a donde
/// ella para). Que se vaya no depende de «Viajar juntos»; la invitación, sí.</para>
/// </summary>
internal sealed class TravelInvite {
    /// <summary>Un jugador sale de viaje (jugador → anfitrión → los demás).</summary>
    public const MessageType Departed = (MessageType) 87;

    /// <summary>Cuánto vale la invitación.</summary>
    private const float InviteSeconds = 90f;

    private const byte Bell = 0;
    private const byte Tube = 1;

    /// <summary>Quien habló se va con la caravana: en la sala, la caravana se va y queda la invitación.</summary>
    private const byte CaravanTravel = 2;

    /// <summary>Quien habló se queda: en la sala, la caravana se va sin nadie.</summary>
    private const byte CaravanLeave = 3;

    /// <summary>
    /// El submarino de Sea of Sorrow (1.1.33339): se elige el destino en su mapa, dentro de Bay_Submersible, y el juego
    /// llega por <c>door_fastTravelExit</c>, como la campana (<c>FastTravelCutscene</c>).
    /// </summary>
    private const byte Sub = 4;

    /// <summary>
    /// La lancha del barquero de Sea of Sorrow (Bay_01 y las islas): se paga el viaje en su tienda, o se acepta la vuelta en
    /// la isla, y su FSM «Control» carga la sala en su estado «Load Scene» con el destino y la puerta de llegada en sus
    /// variables. Quien acepta va gratis (lo pagó quien eligió) y llega por la misma puerta, con su escena de llegada.
    /// </summary>
    private const byte Boat = 5;

    private const string BoatFsm = "Control";
    private const string BoatLoadState = "Load Scene";

    /// <summary>
    /// La pesca del insecto del bote (Bay_01 → Bay_Open_Sea): quien acepta jugar invita a los de la sala, que llegan por la
    /// misma puerta (<c>door_startGame</c>) y compiten en el mismo mar (<see cref="CatchingGameSync"/>). La invitación dura
    /// lo que se les espera allí.
    /// </summary>
    private const byte Catching = 6;

    private const string CatchingFsm = "Dialogue";
    private const string CatchingLoadState = "Load Next Scene";
    private const string CatchingObject = "Bay Boatbug Game Pre";
    private const string CatchingGate = "door_startGame";

    /// <summary>Las salas a las que lleva la lancha (las que tienen su puerta de llegada en bote).</summary>
    private static readonly string[] BoatStops = {
        "Bay_01", "Bay_Fort_01", "Bay_Island", "Bay_Island_Clam", "Bay_Island_Pillars", "Bay_Island_Tavern", "Bay_Island_Twins",
        "Bay_Mansion", "Bay_Raft", "Bay_Treasure_Island"
    };

    /// <summary>Las puertas por las que llega la lancha.</summary>
    private static readonly string[] BoatGates = { "door_arriveByBoat", "door_arriveAtBay", "door_arriveAtBay_BlueIslandReady" };

    private const string BellGate = "door_fastTravelExit";
    private const string TubeGate = "door_tubeEnter";

    /// <summary>La sala del viaje en caravana; al acabar, el juego lleva a donde para (lo dice el dato del mundo).</summary>
    private const string CaravanTravelScene = "Room_Caravan_Interior_Travel";

    /// <summary>Las salas donde para la caravana con su despedida («Quest End Sequence» del objeto «Caravan»).</summary>
    private static readonly string[] CaravanStops = { "Bone_10", "Greymoor_08", "Coral_Judge_Arena" };

    private const string CaravanObject = "Caravan";
    private const string CaravanFsm = "Quest End Sequence";
    private const string CaravanWaitState = "Wait";

    /// <summary>Cuándo se busca la caravana después de entrar en la sala (la de Greymoor se carga aparte, un poco después).</summary>
    private static readonly float[] CaravanSearchDelays = { 1f, 3f, 6f };

    private static TravelInvite _instance;

    private GameSession _session;
    private ushort _inviter;
    private byte _kind;
    private string _scene;
    private string _label;
    private string _gate;
    private float _until;
    private bool _accepted;

    /// <summary>La sala en la que se buscó la caravana, la caravana encontrada y el último estado visto de su despedida.</summary>
    private string _caravanRoom;
    private PlayMakerFSM _caravan;
    private string _caravanState;
    private float _caravanEnteredAt;
    private int _caravanSearches;

    /// <summary>La despedida que se ve ahora la mandó otro PC: no se vuelve a avisar.</summary>
    private bool _caravanFromRemote;

    static TravelInvite() {
        MessageRoutes.Register(Departed, Route.Server, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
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
        var sub = AccessTools.Method(typeof(FastTravelMapBase<BaySubTravelLocations>), "ConfirmLocation");
        if (sub != null) {
            harmony.Patch(sub, postfix: new HarmonyMethod(typeof(TravelInvite), nameof(SubConfirmed)));
        } else {
            Log.Warn("Viajar juntos: no se encontró ConfirmLocation del mapa del submarino; ese viaje no invitará");
        }

        var enter = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enter != null) {
            harmony.Patch(enter, prefix: new HarmonyMethod(typeof(TravelInvite), nameof(BoatEnterStatePrefix)));
        } else {
            Log.Warn("Viajar juntos: no se encontró Fsm.EnterState; la lancha del barquero no invitará");
        }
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
        _caravanRoom = null;
        _caravan = null;
    }

    private void Clear() {
        _inviter = 0;
        _scene = null;
        _gate = null;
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

    private static void SubConfirmed(FastTravelMapBase<BaySubTravelLocations> __instance, BaySubTravelLocations location) {
        try {
            if (location != BaySubTravelLocations.None && location != __instance.AutoSelectLocation) {
                _instance?.LocalDeparted(Sub, FastTravelScenes.GetSceneName(location), LabelOf(__instance, location));
            }
        } catch (Exception e) {
            Log.Warn($"Viajar juntos: no se pudo avisar del viaje en submarino ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>
    /// La lancha del barquero sale: su FSM va a entrar en «Load Scene». Antes de sus acciones, que ya cambian de sala (y
    /// la sala de origen se perdía): el destino está en PlayerData y la puerta, en su variable.
    /// </summary>
    private static void BoatEnterStatePrefix(Fsm __instance, FsmState __0) {
        try {
            if (_instance != null && __0 != null && __0.Name == CatchingLoadState && __instance?.Name == CatchingFsm &&
                __instance.GameObject != null && __instance.GameObject.name == CatchingObject) {
                // El insecto del bote lleva a la pesca
                _instance.LocalDeparted(Catching, CatchingGameSync.Room, CatchingGameSync.Room, CatchingGate);
                return;
            }

            if (_instance == null || __0 == null || __0.Name != BoatLoadState || __instance?.Name != BoatFsm) {
                return;
            }

            var owner = __instance.GameObject;
            if (owner == null || owner.name.IndexOf("Boatbug", StringComparison.Ordinal) < 0) {
                return;
            }

            var scene = PlayerData.instance?.BayBoatbugTargetScene;

            var gate = __instance.Variables.GetFsmString("Door Name")?.Value;
            _instance.LocalDeparted(Boat, scene, scene, gate);
        } catch (Exception e) {
            Log.Warn($"Viajar juntos: no se pudo avisar del viaje en lancha ({e.GetType().Name}: {e.Message})");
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

    private void LocalDeparted(byte kind, string scene, string label, string gate = null) {
        if (_session == null || !_session.CanSend || string.IsNullOrEmpty(scene)) {
            return;
        }

        // La caravana se va del mundo igual: eso se avisa aunque no se viaje juntos
        if (!HostSettings.TravelTogether && !IsCaravan(kind)) {
            Log.Info($"Viajar juntos: desactivado por el host; este jugador viaja solo a {scene}");
            return;
        }

        var from = CoopRunner.CurrentScene();
        Log.Info($"Viajar juntos: este jugador {KindText(kind)} de {from} ({label})");
        if (_session.IsHost) {
            Relay(_session.LocalId, kind, scene, label, from, gate, null);
            return;
        }

        var writer = _session.Begin(Departed);
        Write(writer, _session.LocalId, kind, scene, label, from, gate);
        _session.End();
    }

    private static void Write(PacketWriter writer, ushort origin, byte kind, string scene, string label, string from, string gate) {
        writer.WriteUShort(origin);
        writer.WriteByte(kind);
        writer.WriteString(Cut(scene, 64));
        writer.WriteString(Cut(label, 32));
        writer.WriteString(Cut(from, 128));
        writer.WriteString(Cut(gate, 48));
    }

    /// <summary>Lo que se lee al otro lado tiene un largo máximo (en bytes; 32 letras caben en 128): se corta antes de enviarlo.</summary>
    private static string Cut(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text.Substring(0, max);

    private void Relay(ushort origin, byte kind, string scene, string label, string from, string gate, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, Departed);
            Write(writer, origin, kind, scene, label, from, gate);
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
        // El nombre del destino viene de otro PC y se muestra en un aviso con texto enriquecido: sin limpiarlo, uno como
        // «<size=400>…» tapaba la pantalla (los nombres de jugador ya se limpian igual)
        var label = GameSession.CleanName(reader.ReadString(128), 64);
        var fromScene = reader.ReadString(128);
        var gate = reader.ReadString(48);
        if (_session.IsHost) {
            origin = from.Id;
            Relay(origin, kind, scene, label, fromScene, gate, from);
        } else if (from.Id != GameSession.HostPlayerId) {
            return;
        }

        Receive(origin, kind, scene, label, fromScene, gate);
    }

    private void Receive(ushort origin, byte kind, string scene, string label, string fromScene, string gate) {
        // Con «Viajar juntos» en No no hay invitaciones ni avisos de viaje (pero la caravana se va igual)
        if (!HostSettings.TravelTogether && !IsCaravan(kind)) {
            return;
        }

        if (origin == _session.LocalId || !_session.TryGetPlayer(origin, out var traveler) || !IsDestination(kind, scene) ||
            kind == Boat && Array.IndexOf(BoatGates, gate) < 0 || kind == Catching && gate != CatchingGate) {
            Log.Warn($"Viajar juntos: aviso de viaje no válido de {origin} ({kind}, {scene}, {gate})");
            return;
        }

        // Un nombre del mapa ya va bien escrito; el del destino («CoralTower») se separa
        var place = label.IndexOf(' ') >= 0 ? label : Pretty(label);
        if (IsCaravan(kind)) {
            if (fromScene == CoopRunner.CurrentScene()) {
                CaravanLeavesHere(traveler.Name);
            }

            // Si nadie viaja, o no se viaja juntos, no hay nada más que ofrecer
            if (kind == CaravanLeave || !HostSettings.TravelTogether) {
                return;
            }
        }

        if (kind == Catching) {
            place = Lang.T("la pesca del insecto del bote", "the boatbug's fishing game");
        }

        if (fromScene != CoopRunner.CurrentScene()) {
            Log.Info($"Viajar juntos: {traveler.Name} viaja a {scene} desde otra sala");
            Notice.Info(kind == Catching
                ? Lang.F("{0} se fue a pescar con el insecto del bote", "{0} went fishing with the boatbug", traveler.Name)
                : Lang.F("{0} viajó a {1}", "{0} travelled to {1}", traveler.Name, place));
            return;
        }

        var seconds = kind == Catching ? CatchingGameSync.InviteSeconds : InviteSeconds;
        _inviter = origin;
        _kind = kind;
        _scene = scene;
        _label = place;
        _gate = kind is Boat or Catching ? gate : null;
        _until = Time.unscaledTime + seconds;
        _accepted = false;
        Log.Info($"Viajar juntos: {traveler.Name} viaja a {scene} desde esta sala; invitación abierta {seconds:0} s");
        if (kind == Catching) {
            Notice.Show(Lang.F("{0} va a pescar con el insecto del bote. Para competir: pausa → Compañeros → «Viajar también»",
                "{0} is going fishing with the boatbug. To compete: pause → Partners → \"Travel too\"", traveler.Name), 8f);
            return;
        }

        Notice.Show(Lang.F("{0} viaja a {1}. Para ir también: pausa → Compañeros → «Viajar también»",
            "{0} is travelling to {1}. To go too: pause → Partners → \"Travel too\"", traveler.Name, place), 8f);
    }

    /// <summary>Solo las salas a las que lleva de verdad la campana, el tubo, el submarino o la lancha (o el viaje de la caravana).</summary>
    private static bool IsDestination(byte kind, string scene) {
        if (string.IsNullOrEmpty(scene)) {
            return false;
        }

        if (IsCaravan(kind)) {
            return scene == CaravanTravelScene;
        }

        if (kind == Boat) {
            return Array.IndexOf(BoatStops, scene) >= 0;
        }

        if (kind == Catching) {
            return scene == CatchingGameSync.Room;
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
            } else if (kind == Sub) {
                foreach (BaySubTravelLocations location in Enum.GetValues(typeof(BaySubTravelLocations))) {
                    if (location != BaySubTravelLocations.None && FastTravelScenes.GetSceneName(location) == scene) {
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
        try {
            WatchCaravan();
        } catch (Exception e) {
            Log.Warn($"Caravana: no se pudo vigilar su despedida ({e.GetType().Name}: {e.Message})");
            _caravan = null;
            _caravanSearches = CaravanSearchDelays.Length;
        }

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
        var gate = _gate;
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
                if (IsCaravan(kind)) {
                    // Si acepta a mitad de la despedida de la caravana, su «Return Control» ya no llega: lo que quita
                    // al empezar se devuelve aquí, como hace el juego al subir a ella
                    pd.disableSaveQuit = false;
                    pd.disableInventory = false;
                }
            }

            gm.SaveLevelState();
            gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
                SceneName = scene,
                EntryGateName = kind is Bell or Sub ? BellGate : kind == Tube ? TubeGate : kind is Boat or Catching ? gate : string.Empty,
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

    // =====================================================================================================
    // La caravana
    // =====================================================================================================

    private static bool IsCaravan(byte kind) => kind is CaravanTravel or CaravanLeave;

    private static string KindText(byte kind) => kind switch {
        Bell => "viaja en campana",
        Tube => "viaja en tubo",
        Sub => "viaja en submarino",
        Boat => "viaja en la lancha del barquero",
        Catching => "se va a pescar con el insecto del bote",
        CaravanTravel => "se va con la caravana",
        _ => "despide a la caravana"
    };

    /// <summary>
    /// Mira la despedida de la caravana de esta sala. Cuando deja de esperar por algo de este PC (su jefe acaba de
    /// preguntar si Hornet viaja), se avisa a los demás con lo que se eligió.
    /// </summary>
    private void WatchCaravan() {
        var room = CoopRunner.CurrentScene();
        if (room != _caravanRoom) {
            _caravanRoom = room;
            _caravan = null;
            _caravanState = null;
            _caravanFromRemote = false;
            _caravanEnteredAt = Time.unscaledTime;
            _caravanSearches = Array.IndexOf(CaravanStops, room) >= 0 ? 0 : CaravanSearchDelays.Length;
        }

        if (_caravan == null) {
            // Sin el índice de esta sala no se gasta una de las pocas búsquedas
            if (_caravanSearches >= CaravanSearchDelays.Length ||
                Time.unscaledTime - _caravanEnteredAt < CaravanSearchDelays[_caravanSearches] || !RoomIndex.IsReady<PlayMakerFSM>()) {
                return;
            }

            _caravanSearches++;
            _caravan = FindCaravan();
            _caravanState = _caravan != null ? _caravan.ActiveStateName : null;
            if (_caravan != null) {
                Log.Info($"Caravana en {room}: su despedida está en «{_caravanState}»");
            }

            return;
        }

        var state = _caravan.ActiveStateName;
        if (state == _caravanState) {
            return;
        }

        var previous = _caravanState;
        _caravanState = state;
        if (previous != CaravanWaitState) {
            return;
        }

        if (_caravanFromRemote) {
            _caravanFromRemote = false;
            return;
        }

        var travels = _caravan.FsmVariables.GetFsmBool("Do Travel")?.Value == true;
        var next = _caravan.FsmVariables.GetFsmEnum("Next Location")?.Value;
        var label = next != null ? Pretty(next.ToString()) : "?";
        LocalDeparted(travels ? CaravanTravel : CaravanLeave, CaravanTravelScene, label);
    }

    /// <summary>La despedida de la caravana encendida en la sala (si la caravana no está aquí, no hay ninguna).</summary>
    private static readonly List<PlayMakerFSM> CaravanFound = new();

    private static PlayMakerFSM FindCaravan() {
        foreach (var fsm in RoomIndex.Active(CaravanFound)) {
            if (fsm != null && fsm.FsmName == CaravanFsm && fsm.gameObject.name == CaravanObject && fsm.Fsm?.GetState(CaravanWaitState) != null) {
                return fsm;
            }
        }

        return null;
    }

    /// <summary>Otro de la sala despidió a la caravana: aquí se va también, con la despedida del juego sin viajar.</summary>
    private void CaravanLeavesHere(string who) {
        if (_caravan == null) {
            _caravan = FindCaravan();
            _caravanState = _caravan != null ? _caravan.ActiveStateName : null;
        }

        if (_caravan == null || _caravan.ActiveStateName != CaravanWaitState) {
            Log.Info($"Caravana: {who} la despidió, pero aquí no está esperando ({_caravan?.ActiveStateName ?? "no está"})");
            return;
        }

        _caravanFromRemote = true;
        _caravan.SendEvent("QUEST END NOTRAVEL");
        Log.Info($"Caravana: {who} la despidió en esta sala; aquí se va también");
    }

    public string Describe() =>
        _scene == null ? "sin invitación" : $"invitación de {_inviter} a {_scene} ({_until - Time.unscaledTime:0} s)";
}
