using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// El mundo coop entre el host y los demás:
/// <list type="bullet">
/// <item>Al unirse, cada jugador dice su clave de personaje; el host le envía el mundo (su partida, comprimida) con el
/// personaje de ese jugador dentro, o uno nuevo si es la primera vez, y el jugador lo carga.</item>
/// <item>Los demás no guardan nada en su PC: en los bancos, al salir, cada 30 segundos y cuando el host va a cerrar envían
/// su personaje al host, que lo guarda en el mundo (<c>players/&lt;clave&gt;.json</c>).</item>
/// <item>El host guarda el mundo solo cada 2 minutos (y cuando alguien entra o sale) en un momento tranquilo.</item>
/// </list>
/// </summary>
internal sealed class WorldSync {
    /// <summary>Clave de personaje del jugador (cliente → host).</summary>
    public const MessageType Identify = (MessageType) 40;

    /// <summary>El host va a cerrar o a salir del mundo: cada uno envía ya su personaje (host → todos).</summary>
    public const MessageType SaveNow = (MessageType) 41;

    /// <summary>La etiqueta estable del mundo, justo antes de enviarlo (host → invitado; ver <see cref="GuestPending"/>).</summary>
    public const MessageType WorldTagMessage = (MessageType) 132;

    /// <summary>El host guardó el personaje que el invitado subió, con su tiempo jugado (host → invitado).</summary>
    public const MessageType CharacterSavedMessage = (MessageType) 133;

    private const byte LargeWorld = 1;
    private const byte LargeCharacter = 2;

    /// <summary>Tamaño máximo aceptado de un personaje recibido (comprimido).</summary>
    private const int MaxCharacterBytes = 256 * 1024;

    /// <summary>Límites al descomprimir: unos pocos KB comprimidos no pueden convertirse en gigas.</summary>
    private const int MaxWorldChars = 64 * 1024 * 1024;

    private const int MaxCharacterChars = 1024 * 1024;

    private const float HostAutosaveSeconds = 120f;

    /// <summary>Si el host se cae sin avisar, esto es lo más que pierde un invitado.</summary>
    private const float GuestAutosaveSeconds = 30f;

    /// <summary>Lo que puede ir el mundo por detrás de un personaje recibido.</summary>
    private const float CharacterWorldGap = 30f;

    /// <summary>
    /// Segundos mínimos entre dos personajes del mismo invitado que se descomprimen y guardan: cada uno cuesta en el hilo
    /// del juego. Uno que llega antes no se pierde: queda apartado (solo el último) y se guarda al cumplirse el plazo.
    /// </summary>
    private const float MinCharacterGap = 3f;

    private readonly Dictionary<ushort, float> _lastCharacterAt = new();
    private readonly Dictionary<ushort, byte[]> _deferredCharacter = new();
    private readonly List<ushort> _deferredDue = new();

    private GameSession _session;
    private readonly Dictionary<ushort, string> _keys = new();

    /// <summary>
    /// Resumen del último personaje guardado de cada clave («mundo/clave»), para comparar el que llega sin leer y
    /// interpretar el archivo cada 30 s. Solo se lee el archivo si el que llega tiene menos (para la copia de rescate).
    /// </summary>
    private static readonly Dictionary<string, (CharacterSummary Summary, (int, long) Stamp)> SavedSummaries = new();

    /// <summary>Jugadores que ya se identificaron y esperan el mundo porque el host aún no lo tenía abierto.</summary>
    private readonly List<ushort> _waitingForWorld = new();

    /// <summary>
    /// Personaje guardado de quien acaba de identificarse, leído ya del disco (ver <see cref="OnIdentify"/>): el mundo se
    /// le arma y envía en el cuadro siguiente.
    /// </summary>
    private readonly Dictionary<ushort, (string Key, JObject Saved)> _preloaded = new();

    /// <summary>Jugadores cuyo personaje espera el host antes de cerrar.</summary>
    private readonly HashSet<ushort> _awaitingSave = new();

    private readonly List<ushort> _staleKeys = new();
    private float _nextAutosave;
    private float _lastWorldSave;
    private bool _saveSoon;

    /// <summary>
    /// Cuadro en el que ya se hizo algo pesado (enviar el mundo a quien entra, guardar un personaje recibido): el guardado
    /// automático que eso pide espera al cuadro siguiente. Juntos eran 8–12 ms en un solo cuadro del anfitrión.
    /// </summary>
    private int _busyFrame = -1;

    /// <summary>El guardado automático empieza en un cuadro tras otro del mod de esto o menos...</summary>
    private const double CalmSaveFrameMs = 1.5;

    /// <summary>...o pasado esto esperándolo.</summary>
    private const float MaxCalmSaveWait = 5f;

    private float _saveDueSince = -1f;

    /// <summary>
    /// Este invitado ya está saliendo al menú: su personaje se envió al empezar (<c>ReturnToMainMenu</c> guarda) y poco
    /// después el juego vacía el <see cref="PlayerData"/>. Un «guarda ya» del host que llegue entonces enviaría un personaje
    /// en blanco que pisaría el bueno.
    /// </summary>
    private bool _leaving;

    /// <summary>Se recuperó un personaje de la copia local al entrar: se avisa al primer momento tranquilo.</summary>
    private bool _recovered;

    /// <summary>Pasado este tiempo esperando el mundo, el menú dice por qué puede tardar.</summary>
    private const float SlowWorldSeconds = 8f;

    private string _joinStatus = string.Empty;

    /// <summary>Desde cuándo espera el mundo del host (-1 si no espera).</summary>
    private float _waitingWorldSince = -1f;

    /// <summary>Estado para el menú de unirse.</summary>
    public string JoinStatus {
        get {
            // El host no manda el mundo mientras está en una memoria, cargando una sala o antes de despertar en el acto 3:
            // sin esto parecía no conectar
            if (_waitingWorldSince >= 0f && Time.unscaledTime - _waitingWorldSince > SlowWorldSeconds) {
                return Lang.T("Conectado. Esperando el mundo del host: si está en una memoria o una escena, llega cuando acabe...",
                    "Connected. Waiting for the host's world: if they are in a memory or a cutscene, it arrives when it ends...");
            }

            return _joinStatus;
        }
        private set {
            _joinStatus = value;
            _waitingWorldSince = -1f;
        }
    }

    /// <summary>
    /// El mundo del host llegó pero no se pudo cargar: la conexión ya no sirve (el host solo lo envía una vez por
    /// conexión) y seguir conectado solo estorbaba.
    /// </summary>
    public event Action<string> WorldRejected;

    /// <summary>
    /// El invitado empieza a cargar el mundo del host (la primera vez, tarde o tras una caída): quien lo oye lo lleva al
    /// punto del anfitrión cuando pueda jugar.
    /// </summary>
    public event Action GuestEntering;

    static WorldSync() {
        MessageRoutes.Register(Identify, Route.Server, reliable: true);
        MessageRoutes.Register(SaveNow, Route.Everyone, reliable: true);
        // Solo los manda el host a un invitado concreto: si un invitado los enviara, el servidor no los reenvía
        MessageRoutes.Register(WorldTagMessage, Route.Server, reliable: true);
        MessageRoutes.Register(CharacterSavedMessage, Route.Server, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        _keys.Clear();
        SavedSummaries.Clear();
        _finishGuestSave = false;
        _waitingForWorld.Clear();
        _preloaded.Clear();
        _awaitingSave.Clear();
        _lastCharacterAt.Clear();
        _deferredCharacter.Clear();
        _confirmations.Clear();
        session.On(Identify, OnIdentify);
        session.On(SaveNow, OnSaveNow);
        session.On(WorldTagMessage, OnWorldTag);
        session.On(CharacterSavedMessage, OnCharacterSaved);
        session.LargeMessage += OnLarge;
        session.Connected += OnConnected;
        session.PlayerLeft += OnPlayerLeft;
        CoopSaves.GuestCharacterSender = OnGuestSaving;
        _nextAutosave = Time.unscaledTime + (session.IsHost ? HostAutosaveSeconds : GuestAutosaveSeconds);
        _leaving = false;
        _recovered = false;
        if (!session.IsHost) {
            GuestPending.PurgeOld();
        }

        JoinStatus = string.Empty;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Identify, null);
            _session.On(SaveNow, null);
            _session.On(WorldTagMessage, null);
            _session.On(CharacterSavedMessage, null);
            _session.LargeMessage -= OnLarge;
            _session.Connected -= OnConnected;
            _session.PlayerLeft -= OnPlayerLeft;
        }

        CoopSaves.GuestCharacterSender = null;
        _session = null;
        _keys.Clear();
        SavedSummaries.Clear();
        _finishGuestSave = false;
        _waitingForWorld.Clear();
        _preloaded.Clear();
        _awaitingSave.Clear();
        _lastCharacterAt.Clear();
        _deferredCharacter.Clear();
        _confirmations.Clear();
    }

    /// <summary>Si hay invitados jugando el mundo de este host cuyo personaje habría que recoger antes de cerrar.</summary>
    /// <summary>La clave de personaje de un invitado conectado (solo en el host).</summary>
    public bool TryGetKey(ushort playerId, out string key) => _keys.TryGetValue(playerId, out key);

    public bool HasGuestsToSave => _session != null && _session.IsHost && CoopSaves.IsHostWorld && _keys.Count > 0;

    /// <summary>
    /// El host pide a todos su personaje y espera a tenerlos (como mucho <paramref name="timeout"/> segundos): así nadie
    /// pierde lo hecho desde su último guardado cuando el host cierra la partida o sale del mundo.
    /// </summary>
    public IEnumerator CollectGuests(float timeout) {
        if (!HasGuestsToSave) {
            yield break;
        }

        _awaitingSave.Clear();
        foreach (var id in _keys.Keys) {
            _awaitingSave.Add(id);
        }

        _session.Begin(SaveNow);
        _session.End();
        Log.Info($"Recogiendo el personaje de {_awaitingSave.Count} jugador(es) antes de cerrar");
        var end = Time.unscaledTime + timeout;
        while (_session != null && _awaitingSave.Count > 0 && Time.unscaledTime < end) {
            yield return null;
        }

        if (_awaitingSave.Count > 0) {
            Log.Warn($"{_awaitingSave.Count} personaje(s) no llegaron a tiempo; se queda su último guardado");
        }

        _awaitingSave.Clear();
    }

    /// <summary>Este jugador sale del mundo al menú (lo llama el parche de <c>ReturnToMainMenu</c>).</summary>
    public void MarkLeaving() {
        if (_session != null && !_session.IsHost) {
            _leaving = true;
        }
    }

    /// <summary>El host va a cerrar: se envía el personaje tal como está ahora.</summary>
    private void OnSaveNow(SessionPlayer from, PacketReader reader) {
        var gm = GameManager.instance;
        if (_leaving) {
            Log.Info("El host pidió el personaje, pero ya se envió al salir: no se vuelve a enviar");
            return;
        }

        if (_session == null || _session.IsHost || CoopSaves.ActiveWorld == null || CoopSaves.IsHostWorld ||
            gm == null || gm.playerData == null || HeroController.instance == null) {
            return;
        }

        // Mientras el mundo carga, el personaje está a medias (sin la partida puesta): mandarlo pisaría el bueno del host
        if (!CoopSaves.WorldEntered) {
            Log.Info("El host pidió el personaje, pero el mundo aún está cargando: no se envía");
            return;
        }

        gm.SaveLevelState();
        OnGuestSaving(gm.playerData);
    }

    // =====================================================================================================
    // Cliente
    // =====================================================================================================

    private void OnConnected() {
        // La clave de personaje es lo único propio del jugador que se envía, y solo al host
        var writer = _session.Begin(Identify);
        writer.WriteString(Settings.Current.PlayerKey);
        _session.End();
        JoinStatus = Lang.T("Conectado. Recibiendo el mundo del host...", "Connected. Receiving the host's world...");
        _waitingWorldSince = Time.unscaledTime;
    }

    private void ReceiveWorld(byte[] data) {
        if (CoopSaves.ActiveWorld != null) {
            // Ya se juega un mundo (p. ej. una reconexión): no se carga otro encima
            Log.Warn("Llegó el mundo del host pero ya se está jugando uno: se ignora");
            return;
        }

        if (!CoopSaves.CanStart) {
            Log.Warn("Llegó el mundo del host pero no estamos en el menú principal: se ignora");
            Reject(Lang.T("El mundo llegó fuera del menú principal", "The world arrived outside the main menu"));
            return;
        }

        if (_readingWorld) {
            Log.Warn("Llegó otra vez el mundo del host mientras se leía el anterior: se ignora");
            return;
        }

        // Leerlo va en otro hilo: en el del juego eran ~70 ms de tirón en el menú al unirse. Si allí falla, se repite aquí
        // como antes (nadie se queda sin entrar por leerlo fuera)
        _readingWorld = true;
        var session = _session;
        MainThread.Run("Mundo del host", () => {
            try {
                return (World: ReadWorld(data), Error: (Exception) null);
            } catch (Exception e) {
                return (World: (SaveGameData) null, Error: e);
            }
        }, read => {
            _readingWorld = false;
            if (_session != session || session == null) {
                Log.Info("Mundo del host leído, pero ya no hay partida: se descarta");
                return;
            }

            if (read.Error != null) {
                Log.Info($"Leer el mundo en segundo plano falló ({read.Error.GetType().Name}): se lee en el hilo del juego");
            }

            EnterWorld(data, read.Error == null ? read.World : null, read.Error != null);
        });
    }

    /// <summary>Si se está leyendo en otro hilo el mundo recibido.</summary>
    private bool _readingWorld;

    /// <summary>Sin nombres de tipo (como el guardado del juego): quien envía no elige qué clase se crea.</summary>
    private static SaveGameData ReadWorld(byte[] data) =>
        SaveDataUtility.DeserializeSaveData<SaveGameData>(GzipText.Decompress(data, MaxWorldChars));

    private void EnterWorld(byte[] data, SaveGameData world, bool readHere) {
        if (CoopSaves.ActiveWorld != null) {
            Log.Warn("Llegó el mundo del host pero ya se está jugando uno: se ignora");
            return;
        }

        if (!CoopSaves.CanStart) {
            Log.Warn("Llegó el mundo del host pero no estamos en el menú principal: se ignora");
            Reject(Lang.T("El mundo llegó fuera del menú principal", "The world arrived outside the main menu"));
            return;
        }

        try {
            if (readHere) {
                world = ReadWorld(data);
            }
        } catch (Exception e) {
            // También lo que falla al rehacer las colecciones de las salas (TargetInvocationException): sin esto la
            // transferencia lo tragaba y el invitado se quedaba conectado en el título, sin entrar ni salir
            Log.Error($"El mundo recibido no es válido: {e.GetType().Name}: {e.InnerException?.Message ?? e.Message}");
            Reject(Lang.T("El mundo recibido no es válido", "The received world is not valid"));
            return;
        }

        if (world?.playerData == null || world.sceneData == null) {
            Log.Error("El mundo recibido no trae la partida");
            Reject(Lang.T("El mundo recibido no es válido", "The received world is not valid"));
            return;
        }

        Log.Info($"Mundo del host recibido ({data.Length / 1024} KB)");
        // Si al salir de este mundo quedó un personaje que el anfitrión no llegó a guardar, se aplica antes de cargarlo
        var recovered = GuestPending.TryRecover(world, Features.HostSettings.SharedMap);
        if (recovered != null) {
            world = recovered;
        }

        JoinStatus = Lang.T("Entrando en el mundo...", "Entering the world...");
        if (!CoopSaves.StartGuest(world)) {
            Reject(Lang.T("No se pudo entrar en el mundo", "Could not enter the world"));
            return;
        }

        if (recovered != null) {
            _recovered = true;
            _saveSoon = true;
            // El anfitrión cuenta las recompensas perdidas con el personaje que él tenía; el recuperado es más nuevo y ya
            // cobró algunas
            QuestRewardSync.SetAlreadyHad(GuestPending.RecoveredQuestsDone);
        }

        GuestEntering?.Invoke();
    }

    private void Reject(string status) {
        JoinStatus = status;
        WorldRejected?.Invoke(status);
    }

    /// <summary>La etiqueta del mundo del host (solo la manda el host, antes del mundo).</summary>
    private void OnWorldTag(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        var tag = reader.ReadString(64);
        if (!CharacterKey.IsValid(tag)) {
            Log.Warn("El host mandó una etiqueta de mundo no válida: se ignora");
            return;
        }

        GuestPending.SetWorldTag(tag);
    }

    /// <summary>El host guardó el personaje que se subió: la copia local con ese tiempo jugado ya no hace falta.</summary>
    private void OnCharacterSaved(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        var playTime = reader.ReadFloat();
        if (float.IsNaN(playTime) || playTime < 0f || playTime > 1e9f) {
            Log.Warn("El host mandó una confirmación con un tiempo no válido: se ignora");
            return;
        }

        GuestPending.Confirmed(playTime);
    }

    /// <summary>El juego del cliente guardó (banco, salir, automático): se envía el personaje al host.</summary>
    private bool OnGuestSaving(PlayerData playerData) {
        if (_session == null || _session.IsHost) {
            return false;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var character = CharacterData.Extract(playerData);
        var extractMs = watch.Elapsed.TotalMilliseconds;
        // Antes de enviar: si el envío sale hacia nadie (el anfitrión se cayó y la sesión aún no lo nota), queda esta copia
        GuestPending.Store(character);
        if (!_session.IsActive) {
            return false;
        }

        // El texto y la compresión, en otro hilo (en el del juego eran unos 5 ms cada 30 s); el envío vuelve a este. Nada
        // cambia el personaje ya extraído, así que leerlo desde allí es seguro
        var session = _session;
        MainThread.Run("Personaje para el host", () => GzipText.Compress(character.ToString(Formatting.None)), packed => {
            if (_session != session || !session.IsActive || !session.SendLargeToHost(LargeCharacter, packed)) {
                Log.Warn("Guardado del invitado: el personaje no salió hacia el host; se reenviará al reconectar");
                CoopSaves.GuestSendPending = true;
                return;
            }

            CoopSaves.GuestSendPending = false;
            Log.Info($"Personaje enviado al host ({extractMs:0.0} ms en el juego para leerlo, {packed.Length} bytes)");
        });
        return true;
    }

    // =====================================================================================================
    // Host
    // =====================================================================================================

    private void OnIdentify(SessionPlayer from, PacketReader reader) {
        var key = reader.ReadString(64);
        if (!CharacterKey.IsValid(key)) {
            Log.Warn($"El jugador {from.Id} envió una clave de personaje no válida");
            return;
        }

        // Uno por conexión: cada Identify hacía que el host armara y enviara el mundo entero en el hilo principal
        if (_keys.ContainsKey(from.Id)) {
            Log.Warn($"El jugador {from.Id} volvió a identificarse: se ignora");
            return;
        }

        // La clave del anfitrión (ajustes del mod copiados de su PC): su personaje es el de la partida y, si el mundo pasa a
        // otro PC, se aparta con esta clave en players/. Admitido, el invitado guardaba ahí el suyo y se mezclaban
        if (key == Settings.Current.PlayerKey) {
            RefuseKey(from, "es la del anfitrión");
            return;
        }

        // La misma clave en otra conexión es el mismo jugador reconectándose antes de que se corte la vieja: gana la
        // nueva (lo que guarde la vieja ya no cuenta). Si no, las dos guardaban el mismo personaje y se pisaban. Pero si la
        // vieja sigue viva (le llega el latido de la red, varias veces por segundo) no es él volviendo: es otro jugador con
        // los ajustes copiados, y se le rechaza a él (antes se echaban el uno al otro cada vez que entraban)
        _staleKeys.Clear();
        ushort? liveHolder = null;
        foreach (var pair in _keys) {
            if (pair.Value != key) {
                continue;
            }

            if (_session.SilentSeconds(pair.Key) < LiveConnectionSilence) {
                liveHolder = pair.Key;
            } else {
                _staleKeys.Add(pair.Key);
            }
        }

        if (liveHolder.HasValue) {
            // Fuera del recorrido: cerrar la conexión puede avisar ya de su salida (y tocar _keys)
            RefuseKey(from, $"ya la usa el jugador {liveHolder.Value}, que sigue conectado");
            return;
        }

        foreach (var stale in _staleKeys) {
            Log.Warn($"La clave del jugador {from.Id} ya la usaba el jugador {stale}: se queda la conexión nueva");
            _keys.Remove(stale);
            _awaitingSave.Remove(stale);
            _waitingForWorld.Remove(stale);
            _preloaded.Remove(stale);
            _deferredCharacter.Remove(stale);
            // La conexión vieja se suelta ya: si no, se le veía dos veces hasta que se cortara por tiempo
            _session.DropReplaced(stale);
        }

        _keys[from.Id] = key;
        if (!CoopSaves.IsHostWorld || CoopSaves.ActiveWorld == null || !CanSendWorld()) {
            // El mundo del host aún se está abriendo (o cambia de sala, o está en una memoria): se le envía en cuanto se pueda
            Log.Info($"El jugador {from.Id} se unió, pero el mundo aún no se puede enviar: se le enviará en cuanto se pueda");
            _waitingForWorld.Add(from.Id);
            _nextWaitingNotice = 0f;
            return;
        }

        // En dos cuadros: aquí solo se lee su personaje del disco, y el mundo se le arma y envía en el siguiente (juntos
        // eran 5–7 ms en un cuadro del anfitrión)
        _preloaded[from.Id] = (key, WorldStore.LoadCharacter(CoopSaves.ActiveWorld.Id, key));
        _waitingForWorld.Add(from.Id);
        _busyFrame = Time.frameCount;
    }

    /// <summary>
    /// Segundos sin recibir nada a partir de los que la conexión que ya tenía una clave se da por la vieja de un jugador que
    /// vuelve a entrar (como <c>NetServer.SilentBeforeReconnect</c>): una viva recibe el latido de la red cada 0,1 s.
    /// </summary>
    private const double LiveConnectionSilence = 3;

    /// <summary>No se admite a quien se identificó con una clave de personaje que no puede usar: se le dice por qué.</summary>
    private void RefuseKey(SessionPlayer from, string why) {
        Log.Warn($"El jugador {from.Id} se identificó con una clave de personaje que {why}: no se le admite (¿ajustes del mod copiados de otro PC?)");
        Notice.Show(Lang.F("{0} no pudo entrar: su clave de personaje es la tuya o la de otro jugador (¿copió los ajustes del mod?)",
            "{0} couldn't join: their character key is yours or another player's (did they copy the mod settings?)", from.Name), 8f);
        _session.Refuse(from.Id, DisconnectReason.DuplicateKey);
    }

    private void SendWorld(SessionPlayer target, CoopWorldInfo world, string key) {
        var gm = GameManager.instance;
        var total = System.Diagnostics.Stopwatch.StartNew();
        // Lo que hay en la sala actual pasa a los datos de las salas antes de copiarlos
        gm.SaveLevelState();
        var levelMs = total.Elapsed.TotalMilliseconds;
        SendWorldTag(target, world);
        // Leído ya al identificarse, si es de esta misma clave; si no, ahora
        var saved = _preloaded.TryGetValue(target.Id, out var preloaded) && preloaded.Key == key
            ? preloaded.Saved
            : WorldStore.LoadCharacter(world.Id, key);
        _preloaded.Remove(target.Id);
        var readMs = total.Elapsed.TotalMilliseconds;
        // El resumen de lo guardado, ya leído (se arma en el hilo de fondo, con la marca de ahora): el primer personaje que
        // mande no vuelve a leer el archivo para compararlo (eran ~4 ms de más en el anfitrión la primera vez)
        var savedStamp = WorldStore.CharacterStamp(world.Id, key);
        CharacterSummary savedSummary = null;

        var summaryMs = total.Elapsed.TotalMilliseconds;
        var character = HostCharacters.Claim(world, key, saved, target.Id);
        var sharedMap = Features.HostSettings.SharedMap;
        if (sharedMap && character != null) {
            // Lo que exploró con el mapa de cada uno pasa al del mundo (y de ahí a todos)
            var added = CharacterData.MergeMapInto(gm.playerData, character);
            if (added > 0) {
                Log.Info($"{added} salas del mapa del jugador {target.Id} añadidas al mapa compartido");
            }
        }

        // En el hilo del juego solo lo que necesita el juego (preparar el personaje nuevo) y lo pequeño. La partida pasa a
        // texto en segundo plano, como hacen el juego y el guardado del mundo: en el hilo del juego eran 60–90 ms de tirón
        // del anfitrión cada vez que entraba alguien. Si allí falla (la partida cambió mientras se leía), se rehace aquí
        var before = total.Elapsed.TotalMilliseconds;
        var saveData = new SaveGameData(gm.playerData, gm.sceneData);
        var fresh = CharacterData.CreateNew(gm.playerData);
        var created = total.Elapsed.TotalMilliseconds;
        var missed = CharacterData.MissedQuests(character, gm.playerData);
        // El resumen para el registro se arma en el hilo de fondo, que ya lee este personaje para el mundo
        var summary = string.Empty;
        var inGame = total.Elapsed.TotalMilliseconds;
        // Desglose del tiempo en el hilo del juego: con él, un tirón del anfitrión al entrar alguien dice qué parte fue
        var parts = $"sala {levelMs:0.0}, leer personaje {readMs - levelMs:0.0}, resumen {summaryMs - readMs:0.0}, " +
                    $"reclamar y mapa {before - summaryMs:0.0}, personaje nuevo {created - before:0.0}, " +
                    $"misiones y resumen {inGame - created:0.0}";
        var session = _session;
        byte[] Build() {
            if (saved != null) {
                savedSummary = CharacterSummary.From(saved);
            }

            summary = CharacterSummary.From(character ?? fresh).ToLog();
            var json = JObject.Parse(WorldStore.SerializeLive(saveData));
            CharacterData.ApplyToWorld(json, character ?? fresh, fresh, sharedMap);
            return GzipText.Compress(json.ToString(Formatting.None));
        }

        MainThread.Run("Mundo para el jugador " + target.Id, () => {
            try {
                return (Data: Build(), Error: (string) null);
            } catch (Exception e) {
                return (Data: (byte[]) null, Error: $"{e.GetType().Name}: {e.Message}");
            }
        }, built => {
            // Si se fue o volvió a entrar con otra conexión mientras tanto, este mundo ya no es para nadie
            if (_session != session || session == null || !_keys.TryGetValue(target.Id, out var current) || current != key) {
                Log.Info($"Mundo del jugador {target.Id} listo, pero ya no está: no se envía");
                return;
            }

            if (savedSummary != null && !SavedSummaries.ContainsKey(world.Id + "/" + key)) {
                SavedSummaries[world.Id + "/" + key] = (savedSummary, savedStamp);
            }

            var data = built.Data;
            if (data == null) {
                Log.Warn($"Mundo para el jugador {target.Id}: falló en segundo plano ({built.Error}); se arma en el hilo del juego");
                saveData = new SaveGameData(GameManager.instance.playerData, GameManager.instance.sceneData);
                data = Build();
            }

            session.SendLargeTo(target, LargeWorld, data);
            Log.Info($"Mundo enviado al jugador {target.Id} ({data.Length / 1024} KB, {inGame:0.0} ms en el juego: {parts}; personaje " +
                     $"{(character != null ? "guardado" : "nuevo desde cero")}: {summary})");
            // Las misiones que el grupo terminó sin él: recibe sus recompensas al entrar
            QuestRewardSync.SendMissed(target, missed);
        });
    }

    /// <summary>
    /// Manda al invitado la etiqueta estable de este mundo (se crea la primera vez y queda en la ficha), antes del mundo
    /// mismo: con ella reconoce su copia local al volver a entrar.
    /// </summary>
    private void SendWorldTag(SessionPlayer target, CoopWorldInfo world) {
        if (!CharacterKey.IsValid(world.WorldTag)) {
            world.WorldTag = CharacterKey.New();
            try {
                WorldStore.UpdateInfo(world);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo guardar la etiqueta del mundo en su ficha: {e.Message}");
            }
        }

        var writer = _session.BeginTo(target, WorldTagMessage);
        writer.WriteString(world.WorldTag);
        _session.EndTo();
    }

    private void ReceiveCharacter(SessionPlayer from, byte[] data) {
        var world = CoopSaves.ActiveWorld;
        if (from == null || world == null || !CoopSaves.IsHostWorld || !_keys.TryGetValue(from.Id, out var key)) {
            return;
        }

        if (data.Length > MaxCharacterBytes) {
            Log.Warn($"Personaje del jugador {from.Id} demasiado grande: se ignora");
            return;
        }

        try {
            CoopSaves.LastSaveFrame = Time.frameCount;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var step = FrameCost.Now;
            var character = JObject.Parse(GzipText.Decompress(data, MaxCharacterChars));
            step = FrameCost.Step("Character.Parse", step);
            // Solo se guardan los campos de personaje conocidos y válidos
            character = CharacterData.Sanitize(character);
            var summary = CharacterSummary.From(character);
            step = FrameCost.Step("Character.Sanitize", step);
            RescueIfWorse(from, world, key, summary);
            step = FrameCost.Step("Character.Rescue", step);
            // El nombre lo pone el anfitrión (el que viniera en el personaje ya lo descartó Sanitize)
            // El tiempo jugado antes de entregarlo: desde ahí el texto se arma en otro hilo y el objeto ya no se toca aquí
            var playTime = CharacterData.PlayTimeOf(character);
            var saved = WorldStore.SaveCharacter(world.Id, key, character, from.Name, handOver: true);
            _awaitingSave.Remove(from.Id);
            if (!saved) {
                // El del mundo es de una versión más nueva del mod: no se guardó y no se confirma (el invitado conserva su
                // copia local). Antes se confirmaba igual y el invitado la borraba
                Log.Warn($"Personaje del jugador {from.Id} no guardado en el mundo: sin confirmar, conserva su copia local");
                return;
            }

            SavedSummaries[world.Id + "/" + key] = (summary, WorldStore.CharacterStamp(world.Id, key));
            FrameCost.Probe("Character.Save", step);
            Log.Info($"Personaje del jugador {from.Id} guardado en el mundo ({watch.Elapsed.TotalMilliseconds:0.0} ms: {summary.ToLog()})");
            // La confirmación al invitado (con el tiempo jugado guardado, para que sepa qué copia local ya no hace falta) sale
            // cuando el hilo de escritura ya lo dejó en el disco, no al encolarlo: si el anfitrión se caía entremedias, el
            // invitado ya había borrado su copia y el personaje se perdía. Sin esperar: se mira cada cuadro en Update
            if (_confirmations.Count < MaxConfirmations) {
                _confirmations.Add(new CharacterConfirmation {
                    PlayerId = from.Id, WorldId = world.Id, Key = key, PlayTime = playTime, Since = Time.unscaledTime
                });
            }
            // El mundo se guarda pronto si hace rato que no: los personajes se guardan cada 30 s y el mundo cada 2 min, y
            // si el host se cerraba de golpe, los invitados conservaban objetos cuyos datos del mundo volvían atrás
            if (Time.unscaledTime - _lastWorldSave > CharacterWorldGap) {
                _saveSoon = true;
            }

            _busyFrame = Time.frameCount;
        } catch (Exception e) when (e is JsonException or InvalidDataException or IOException) {
            Log.Warn($"No se pudo guardar el personaje del jugador {from.Id}: {e.Message}");
        }
    }

    /// <summary>
    /// Si el personaje que llega tiene menos de lo que no se pierde jugando (máscaras, seda, aguja, habilidades, varias
    /// herramientas, tiempo) que el guardado, antes de pisarlo se hace una copia de rescate del mundo con el anterior y se
    /// avisa al anfitrión: desde «Copias» del menú se puede devolver. El nuevo se guarda igual: si de verdad jugó así, no se
    /// pierde lo que haga desde ahora.
    /// </summary>
    private static void RescueIfWorse(SessionPlayer from, CoopWorldInfo world, string key, CharacterSummary incoming) {
        // Con el resumen del último guardado en memoria no hace falta el archivo si no hay pérdidas (lo normal)
        if (SavedSummaries.TryGetValue(world.Id + "/" + key, out var known) && known.Stamp == WorldStore.CharacterStamp(world.Id, key) &&
            CharacterSummary.Losses(known.Summary, incoming).Count == 0) {
            return;
        }

        var saved = WorldStore.LoadCharacter(world.Id, key);
        if (saved == null) {
            return;
        }

        var before = CharacterSummary.From(saved);
        var losses = CharacterSummary.Losses(before, incoming);
        if (losses.Count == 0) {
            return;
        }

        // La copia se hace en segundo plano (copiar el mundo entero en el hilo del juego era un tirón del anfitrión). El
        // personaje anterior viaja en memoria: el guardado que sigue a esta llamada pisa su archivo antes de que se copie
        var playerId = from.Id;
        var playerName = from.Name;
        var summaryText = $"Antes: {before.ToLog()}. Ahora: {incoming.ToLog()}.";
        var lost = string.Join(", ", losses);
        WorldStore.BackupRescueAsync(world.Id, key, saved, backup => {
            Log.Warn($"El personaje del jugador {playerId} llegó con menos progreso que el guardado ({lost}). " +
                     $"{summaryText} El anterior queda en la copia {backup ?? "(no se pudo hacer)"}");
            Notice.Show(Lang.F("{0} llegó con menos progreso del que tenía. Su personaje anterior queda guardado: en el menú, «Copias» del mundo.",
                "{0} arrived with less progress than before. Their previous character is kept: in the menu, the world's \"Backups\".",
                playerName), 10f);
        });
    }

    private void OnPlayerLeft(SessionPlayer player) {
        // Lo último que mandó antes de irse se guarda ya, mientras aún se sabe de quién es
        if (_deferredCharacter.TryGetValue(player.Id, out var deferred)) {
            _deferredCharacter.Remove(player.Id);
            ReceiveCharacter(player, deferred);
        }

        _lastCharacterAt.Remove(player.Id);
        _keys.Remove(player.Id);
        _awaitingSave.Remove(player.Id);
        _waitingForWorld.Remove(player.Id);
        _preloaded.Remove(player.Id);
        if (_session != null && _session.IsHost) {
            _saveSoon = true;
        }
    }

    // =====================================================================================================
    // Común
    // =====================================================================================================

    private void OnLarge(SessionPlayer from, byte kind, byte[] data) {
        if (_session == null) {
            return;
        }

        if (!_session.IsHost && kind == LargeWorld) {
            ReceiveWorld(data);
        } else if (_session.IsHost && kind == LargeCharacter && from != null) {
            var now = Time.unscaledTime;
            if (_lastCharacterAt.TryGetValue(from.Id, out var last) && now - last < MinCharacterGap) {
                // Demasiado seguido: se aparta el último y se guarda al cumplirse el plazo
                if (!_deferredCharacter.ContainsKey(from.Id)) {
                    Log.Info($"Personaje del jugador {from.Id} recibido muy seguido: se guarda en unos segundos");
                }

                _deferredCharacter[from.Id] = data;
                return;
            }

            _lastCharacterAt[from.Id] = now;
            ReceiveCharacter(from, data);
        }
    }

    /// <summary>Guarda los personajes apartados por llegar muy seguidos cuyo plazo ya se cumplió.</summary>
    private void SaveDeferredCharacters() {
        if (_deferredCharacter.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        _deferredDue.Clear();
        foreach (var id in _deferredCharacter.Keys) {
            if (!_lastCharacterAt.TryGetValue(id, out var last) || now - last >= MinCharacterGap) {
                _deferredDue.Add(id);
            }
        }

        foreach (var id in _deferredDue) {
            var data = _deferredCharacter[id];
            _deferredCharacter.Remove(id);
            _lastCharacterAt[id] = now;
            if (_session.TryGetPlayer(id, out var player)) {
                ReceiveCharacter(player, data);
            }
        }
    }

    private const int MaxConfirmations = 32;

    /// <summary>Segundos que se espera a que un personaje llegue al disco antes de dejar de esperar su confirmación.</summary>
    private const float ConfirmationTimeoutSeconds = 30f;

    private sealed class CharacterConfirmation {
        public ushort PlayerId;
        public string WorldId;
        public string Key;
        public float PlayTime;
        public float Since;
    }

    /// <summary>Personajes mandados a escribir cuya confirmación al invitado espera a que estén en el disco.</summary>
    private readonly List<CharacterConfirmation> _confirmations = new();

    /// <summary>
    /// Host: confirma al invitado los personajes que ya están en el disco. Si pasan 30 s sin llegar (disco fallando), no se
    /// confirma: el invitado conserva su copia local y la recupera al volver, que es lo seguro.
    /// </summary>
    private void SendConfirmations() {
        for (var i = _confirmations.Count - 1; i >= 0; i--) {
            var c = _confirmations[i];
            var expired = Time.unscaledTime - c.Since > ConfirmationTimeoutSeconds;
            if (!expired && !WorldStore.IsCharacterWritten(c.WorldId, c.Key)) {
                continue;
            }

            _confirmations.RemoveAt(i);
            if (expired) {
                Log.Warn($"El personaje del jugador {c.PlayerId} tardó más de {ConfirmationTimeoutSeconds:0} s en llegar al disco: no se confirma");
                continue;
            }

            if (WorldStore.CharacterWriteFailed(c.WorldId, c.Key)) {
                // Salió de la cola, pero la escritura falló: lo del disco no es lo que mandó (conserva su copia local)
                Log.Warn($"El personaje del jugador {c.PlayerId} no se pudo escribir en el disco: no se confirma");
                continue;
            }

            if (_session != null && _session.TryGetPlayer(c.PlayerId, out var player) && !player.IsLocal &&
                _keys.TryGetValue(c.PlayerId, out var key) && key == c.Key) {
                var confirm = _session.BeginTo(player, CharacterSavedMessage);
                confirm.WriteFloat(c.PlayTime);
                _session.EndTo();
            }
        }
    }

    /// <summary>Envía el mundo a quien lo esperaba y hace el guardado automático en un momento tranquilo.</summary>
    public void Update() {
        if (_session == null || CoopSaves.ActiveWorld == null) {
            return;
        }

        if (_session.IsHost) {
            SaveDeferredCharacters();
            SendConfirmations();
        } else if (_finishGuestSave) {
            // Segunda mitad del guardado automático del invitado (la primera fue en el cuadro anterior)
            _finishGuestSave = false;
            var gm = GameManager.instance;
            if (gm != null && gm.playerData != null && HeroController.instance != null && !CoopSaves.IsHostWorld) {
                CoopSaves.FinishGuestSave(gm);
            }
        }

        // El mundo se envía aunque el host no tenga el control (el principio de una partida nueva espera a que enlace)
        if (_waitingForWorld.Count > 0 && Time.frameCount == _busyFrame) {
            // Ya se hizo algo pesado en este cuadro (leer el personaje de quien entra): el mundo sale en el siguiente
        } else if (_waitingForWorld.Count > 0 && _session.IsHost && CoopSaves.IsHostWorld && CanSendWorld()) {
            SendToWaiting();
        } else if (_waitingForWorld.Count > 0 && _session.IsHost) {
            NoticeWaiting();
        }

        // La comprobación de la lectura rápida del personaje, con la pantalla a negro y antes del primer guardado del invitado
        if (!_session.IsHost && CharacterData.FastFieldsUnchecked && HeroController.instance != null) {
            var gm = GameManager.instance;
            if (gm != null && gm.playerData != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING)) {
                CharacterData.WarmExtract(gm.playerData);
            }
        }

        if (!IsQuietMoment()) {
            return;
        }

        if (_recovered) {
            _recovered = false;
            Notice.Show(Lang.T("Se recuperó tu progreso que no había llegado al anfitrión",
                "Your progress that had not reached the host was recovered"), 8f);
        }

        // Un guardado del invitado no salió por falta de conexión: en cuanto la hay, se guarda y se envía ya
        if (CoopSaves.GuestSendPending && !_session.IsHost && _session.CanSend) {
            CoopSaves.GuestSendPending = false;
            _saveSoon = true;
        }

        var now = Time.unscaledTime;
        if (now < _nextAutosave && !_saveSoon || Time.frameCount == _busyFrame) {
            return;
        }

        // En un cuadro tranquilo del mod (como mucho se espera unos segundos): el guardado cuesta ~3–4 ms y, junto a otra
        // parte del mod en el mismo cuadro, pasaba de 5
        if (FrameCost.LastFrameMs > CalmSaveFrameMs || FrameCost.SpentMs > FrameCost.DeferrableStartMs) {
            if (_saveDueSince < 0f) {
                _saveDueSince = now;
            }

            if (now - _saveDueSince < MaxCalmSaveWait) {
                return;
            }
        }

        _saveDueSince = -1f;

        _saveSoon = false;
        _lastWorldSave = now;
        _nextAutosave = now + (_session.IsHost ? HostAutosaveSeconds : GuestAutosaveSeconds);
        if (_session.IsHost) {
            Log.Info("Guardado automático");
            GameManager.instance.SaveGame(null);
        } else if (_session.IsActive && !CoopSaves.IsHostWorld) {
            // El del invitado, en dos cuadros: lo mismo que su SaveGame, repartido
            Log.Info("Guardado automático");
            CoopSaves.PrepareGuestSave(GameManager.instance, autosave: true);
            _finishGuestSave = true;
        }
    }

    /// <summary>La segunda mitad del guardado automático del invitado toca en el próximo cuadro.</summary>
    private bool _finishGuestSave;

    /// <summary>Cada cuánto se le recuerda al host que alguien espera para entrar.</summary>
    private const float WaitingNoticeEvery = 60f;

    private float _nextWaitingNotice;

    /// <summary>
    /// Alguien espera el mundo y el host está donde no se puede copiar por un buen rato (una memoria, el despertar del
    /// acto 3): se le dice, al momento y cada minuto, para que sepa por qué su amigo no aparece. Un cambio de sala dura
    /// poco y no se avisa.
    /// </summary>
    private void NoticeWaiting() {
        var gm = GameManager.instance;
        if (gm == null || Time.unscaledTime < _nextWaitingNotice) {
            return;
        }

        var inMemory = gm.IsMemoryScene();
        var act3Intro = gm.playerData is { IsAct3IntroQueued: true } && gm.sceneName != Act3IntroScene;
        if (!inMemory && !act3Intro) {
            return;
        }

        var names = new List<string>();
        foreach (var id in _waitingForWorld) {
            if (_session.TryGetPlayer(id, out var player)) {
                names.Add(player.Name);
            }
        }

        if (names.Count == 0) {
            return;
        }

        _nextWaitingNotice = Time.unscaledTime + WaitingNoticeEvery;
        var who = string.Join(", ", names);
        Notice.Show(inMemory
            ? Lang.F("{0} espera para entrar: entrará cuando salgas de la memoria", "{0} is waiting to join: they will get in when you leave the memory", who)
            : Lang.F("{0} espera para entrar: entrará cuando despiertes", "{0} is waiting to join: they will get in when you wake up", who), 8f);
    }

    private void SendToWaiting() {
        var world = CoopSaves.ActiveWorld;
        foreach (var id in _waitingForWorld.ToArray()) {
            if (_keys.TryGetValue(id, out var key) && _session.TryGetPlayer(id, out var player)) {
                try {
                    SendWorld(player, world, key);
                } catch (Exception e) {
                    Log.Error($"No se pudo enviar el mundo al jugador {player.Id}", e);
                }
            }
        }

        _waitingForWorld.Clear();
        _saveSoon = true;
        _busyFrame = Time.frameCount;
    }

    /// <summary>La sala del despertar del acto 3 (el juego la carga tras la cinemática del acto 3).</summary>
    private const string Act3IntroScene = "Song_Tower_Destroyed";

    /// <summary>
    /// Si el mundo del host se puede copiar ahora: jugando en una sala ya cargada y fuera de una memoria (dentro, la
    /// partida lleva el estado de la memoria y no el del personaje). También con la pausa abierta, desde la que el juego
    /// también guarda: así quien entra no espera a que el host la cierre (por ejemplo, tras copiar el código desde ella).
    /// </summary>
    private static bool CanSendWorld() {
        var gm = GameManager.instance;
        return gm != null && HeroController.instance != null &&
               gm.GameState is GlobalEnums.GameState.PLAYING or GlobalEnums.GameState.PAUSED &&
               !gm.IsInSceneTransition && !gm.IsMemoryScene() &&
               // El acto 3 lo empieza el anfitrión: hasta que despierte, quien se une espera (no ve la intro por su cuenta).
               // Mientras el anfitrión está en el despertar (la sala de la intro), quien se une entra y lo ve también
               (gm.playerData is { IsAct3IntroQueued: false } || gm.sceneName == Act3IntroScene);
    }

    /// <summary>
    /// Un momento tranquilo para guardar: jugando, sin cambiar de sala, con control y vivo. En Silksong, además, nunca
    /// dentro de una memoria (su estado se guarda aparte y el mundo quedaría a medias), con la escena en curso ni a mitad
    /// de una arena o de un jefe (se guarda en cuanto acaba la pelea).
    /// </summary>
    private static bool IsQuietMoment() {
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        return gm != null && hero != null && gm.GameState == GlobalEnums.GameState.PLAYING &&
               !gm.IsInSceneTransition && hero.acceptingInput && !hero.controlReqlinquished && !hero.cState.dead &&
               !gm.IsMemoryScene() && !InGameCutsceneInfo.IsInCutscene && !Enemies.EnemySync.FightInProgress;
    }

    /// <summary>
    /// Si al cerrar el juego se puede recoger el estado vivo para guardar el mundo: lo mismo que pide el guardado
    /// automático (<see cref="IsQuietMoment"/>) salvo el control y la entrada, porque cerrar desde la pausa es lo normal y
    /// ahí el juego está quieto y el mundo es estable. En una pelea, un fundido, una cinemática o una memoria no: se queda
    /// lo último bueno, que ya está en el disco.
    /// </summary>
    public static bool CanSaveOnQuit() {
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        return gm != null && hero != null &&
               gm.GameState is GlobalEnums.GameState.PLAYING or GlobalEnums.GameState.PAUSED &&
               !gm.IsInSceneTransition && !hero.controlReqlinquished && !hero.cState.dead && !gm.IsMemoryScene() &&
               !InGameCutsceneInfo.IsInCutscene && !Enemies.EnemySync.FightInProgress;
    }
}
