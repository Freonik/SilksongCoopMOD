using System;
using System.Collections.Generic;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Capullos compartidos, como las sombras de HK: cada PC pone en su sala una copia del capullo de cada compañero (el
/// prefab del juego, con su aspecto: normal, con rosarios o maldito). La copia se rompe a golpes como la propia, pero no
/// devuelve nada a quien la rompe: avisa al anfitrión, y el dueño recupera sus rosarios y su seda por la vía normal del
/// juego aunque esté en otra sala («X rompió tu capullo»). El anfitrión acepta solo el primer aviso de cada capullo, para
/// no devolver los rosarios dos veces. Cuando el dueño lo recupera (o lo rompe él), las copias de los demás se rompen
/// solas. El capullo de quien no está conectado no se ve.
/// </summary>
internal sealed class CocoonSync {
    /// <summary>El capullo de un jugador (jugador → todos).</summary>
    public const MessageType State = (MessageType) 60;

    /// <summary>El jugador local rompió la copia del capullo de otro (→ anfitrión), con el id del dueño.</summary>
    public const MessageType Broken = (MessageType) 61;

    /// <summary>Un compañero rompió tu capullo: recupéralo (anfitrión → dueño), con el nombre de quien lo rompió.</summary>
    public const MessageType Yours = (MessageType) 62;

    private const float CheckSeconds = 0.5f;

    /// <summary>Nombre de las copias (el del juego es «Hornet Cocoon Corpse(Clone)»).</summary>
    private const string CopyName = "Hornet Cocoon Corpse Coop ";

    private const string BreakFsm = "Break";
    private const string BreakEvent = "BREAK HERO CORPSE";

    /// <summary>Estados de la FSM «Break» del capullo a partir del golpe: la copia se está rompiendo.</summary>
    private static readonly HashSet<string> BreakingStates = new() {
        "Hit", "Break", "Cursed Break?", "Return Currency", "Core Dissolve Start", "Disable"
    };

    private sealed class Partner {
        public ushort Owner;
        public readonly CocoonFrame.State Data = new();

        /// <summary>Copia en esta sala (null si no hay).</summary>
        public GameObject Copy;

        public PlayMakerFSM Fsm;

        /// <summary>Ya tiene el aspecto del dueño (se pone cuando su FSM termina de prepararse).</summary>
        public bool Dressed;

        /// <summary>La rompe el mod porque el dueño ya no la tiene (no se avisa a nadie).</summary>
        public bool BreakingByOwner;

        /// <summary>Ya se avisó al anfitrión de que se rompió aquí.</summary>
        public bool Reported;
    }

    private readonly Dictionary<ushort, Partner> _partners = new();
    private readonly CocoonFrame.State _own = new();
    private readonly CocoonFrame.State _lastSent = new();
    private readonly CocoonFrame.State _incoming = new();

    /// <summary>Anfitrión: dueños cuyo capullo ya se dio por roto (hasta que tengan uno nuevo).</summary>
    private readonly HashSet<ushort> _claimed = new();

    private GameSession _session;
    private bool _hasSent;
    private float _nextCheck;

    static CocoonSync() {
        MessageRoutes.Register(State, Route.Everyone, reliable: true);
        MessageRoutes.Register(Broken, Route.Server, reliable: true);
        MessageRoutes.Register(Yours, Route.Server, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
    }

    public void Attach(GameSession session) {
        _session = session;
        _hasSent = false;
        _partners.Clear();
        _claimed.Clear();
        session.On(State, OnState);
        session.On(Broken, OnBroken);
        session.On(Yours, OnYours);
        session.PlayerJoined += OnPlayerJoined;
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(State, null);
            _session.On(Broken, null);
            _session.On(Yours, null);
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
            _session = null;
        }

        foreach (var partner in _partners.Values) {
            DestroyCopy(partner);
        }

        _partners.Clear();
        _claimed.Clear();
    }

    /// <summary>Llamar cada frame.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (_session.CanSend && Time.unscaledTime >= _nextCheck) {
            _nextCheck = Time.unscaledTime + CheckSeconds;
            SendOwn();
        }

        foreach (var partner in _partners.Values) {
            try {
                UpdateCopy(partner, scene);
            } catch (Exception e) {
                Log.Error($"La copia del capullo de {partner.Owner}", e);
                DestroyCopy(partner);
            }
        }
    }

    // =====================================================================================================
    // El propio: se cuenta a los demás
    // =====================================================================================================

    private void SendOwn() {
        if (!ReadOwn(_own) || (_hasSent && _own.SameAs(_lastSent))) {
            return;
        }

        if (_session.IsHost) {
            // Un capullo propio nuevo (o ninguno) se puede volver a reclamar: antes el anfitrión solo recuperaba el suyo la
            // primera vez que se lo rompía un compañero, y los siguientes se quedaban en el mundo y se podían romper sin fin
            _claimed.Remove(_session.LocalId);
        }

        _lastSent.CopyFrom(_own);
        _hasSent = true;
        var writer = _session.Begin(State);
        CocoonFrame.Write(writer, _own);
        _session.End();
        Log.Info(_own.Has
            ? $"Capullo propio en {_own.Scene} ({_own.X:0.0}, {_own.Y:0.0}), tipo {_own.Type}{(_own.HasMarker ? ", con marcador" : string.Empty)}"
            : "Sin capullo propio");
    }

    private static bool ReadOwn(CocoonFrame.State state) {
        var pd = PlayerData.instance;
        if (pd == null) {
            return false;
        }

        state.Has = !string.IsNullOrEmpty(pd.HeroCorpseScene);
        state.Scene = state.Has ? pd.HeroCorpseScene : string.Empty;
        state.X = state.Has ? pd.HeroDeathScenePos.x : 0f;
        state.Y = state.Has ? pd.HeroDeathScenePos.y : 0f;
        state.Type = state.Has ? (byte) Mathf.Clamp((int) pd.HeroCorpseType, 0, CocoonFrame.MaxType) : (byte) 0;
        var guid = pd.HeroCorpseMarkerGuid;
        state.HasMarker = state.Has && guid != null && guid.Length == CocoonFrame.GuidBytes;
        if (state.HasMarker) {
            Array.Copy(guid, state.Marker, CocoonFrame.GuidBytes);
        } else {
            Array.Clear(state.Marker, 0, CocoonFrame.GuidBytes);
        }

        return true;
    }

    private void OnPlayerJoined(SessionPlayer player) {
        // El que entra no sabe nada: se le cuenta el propio en la siguiente comprobación
        if (!player.IsLocal) {
            _hasSent = false;
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_partners.TryGetValue(player.Id, out var partner)) {
            DestroyCopy(partner);
            _partners.Remove(player.Id);
        }

        _claimed.Remove(player.Id);
    }

    // =====================================================================================================
    // Los de los compañeros
    // =====================================================================================================

    private void OnState(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        if (!CocoonFrame.TryRead(reader, _incoming)) {
            Log.Warn($"Capullo de {from.Id} con datos imposibles: se ignora");
            return;
        }

        if (!_partners.TryGetValue(from.Id, out var partner)) {
            partner = new Partner { Owner = from.Id };
            _partners[from.Id] = partner;
        }

        var moved = partner.Data.Has != _incoming.Has || partner.Data.Scene != _incoming.Scene ||
                    !Mathf.Approximately(partner.Data.X, _incoming.X) || !Mathf.Approximately(partner.Data.Y, _incoming.Y);
        var hadIt = partner.Data.Has;
        partner.Data.CopyFrom(_incoming);
        // Uno nuevo (o ninguno) se puede volver a reclamar
        if (moved) {
            _claimed.Remove(from.Id);
        }

        if (!moved) {
            return;
        }

        if (hadIt && !_incoming.Has && partner.Copy != null && partner.Copy.activeInHierarchy && !IsBreaking(partner)) {
            // Lo recuperó su dueño: la copia de esta sala se rompe a la vista, sin avisar a nadie
            partner.BreakingByOwner = true;
            partner.Fsm.SendEvent(BreakEvent);
            Log.Info($"El capullo de {from.Name} ya no está: su copia se rompe");
        } else {
            DestroyCopy(partner);
        }
    }

    private void UpdateCopy(Partner partner, string scene) {
        var data = partner.Data;
        if (partner.Copy == null) {
            // Al salir de la sala, la copia se fue con ella
            partner.Fsm = null;
            if (!data.Has || scene.Length == 0 || scene != data.Scene || partner.Reported) {
                return;
            }

            Spawn(partner);
            return;
        }

        if (!partner.Dressed && partner.Fsm.ActiveStateName == "Init") {
            Dress(partner);
        }

        // Toda la rotura pasa en un frame y acaba apagando el objeto: apagado también cuenta como roto
        if (!partner.BreakingByOwner && !partner.Reported && (IsBreaking(partner) || !partner.Copy.activeSelf)) {
            partner.Reported = true;
            var name = NameOf(partner.Owner);
            Log.Info($"Rompí la copia del capullo de {name}: se avisa al anfitrión");
            Notice.Info(Lang.F("Rompiste el capullo de {0}: recupera lo que perdió", "You broke {0}'s cocoon: they get back what they lost", name));
            var writer = _session.Begin(Broken);
            writer.WriteUShort(partner.Owner);
            _session.End();
        }
    }

    private static bool IsBreaking(Partner partner) =>
        partner.Fsm != null && BreakingStates.Contains(partner.Fsm.ActiveStateName);

    private void Spawn(Partner partner) {
        var gm = GameManager.instance;
        var prefab = gm != null && gm.sm != null ? gm.sm.heroCorpsePrefab : null;
        if (prefab == null) {
            return;
        }

        // Los laberintos solo ponen capullos en su sala final, como el juego
        var maze = MazeController.NewestInstance;
        if (maze != null && !maze.IsCapScene) {
            return;
        }

        var data = partner.Data;
        Vector2 point = new(data.X, data.Y);
        var marker = data.HasMarker ? HeroCorpseMarker.GetByGuid(data.Marker) : null;
        if (marker != null) {
            point = marker.Position;
        }

        var copy = Object.Instantiate(prefab, new Vector3(point.x, point.y, prefab.transform.position.z), Quaternion.identity);
        copy.name = CopyName + partner.Owner;
        if (marker != null) {
            var reposition = copy.GetComponent<RepositionFromWalls>();
            if (reposition != null) {
                reposition.enabled = false;
                copy.transform.position = point;
            }
        }

        // Sin el aviso global de romper el capullo: ese es del propio (un objeto que lo devuelve lo rompería también)
        foreach (var register in copy.GetComponents<EventRegister>()) {
            Object.Destroy(register);
        }

        PlayMakerFSM fsm = null;
        foreach (var candidate in copy.GetComponents<PlayMakerFSM>()) {
            if (candidate.FsmName == BreakFsm) {
                fsm = candidate;
            }
        }

        if (fsm == null) {
            Log.Warn("El capullo del juego no tiene su FSM «Break»: no se ponen copias");
            Object.Destroy(copy);
            return;
        }

        // Al romperse no devuelve nada a quien la rompe (eso lo hace el dueño) ni se anuncia como capullo propio
        Disable(fsm, "Return Currency", null);
        Disable(fsm, "Init", "SendEventToRegisterDelay");
        partner.Copy = copy;
        partner.Fsm = fsm;
        partner.Dressed = false;
        partner.BreakingByOwner = false;
        Log.Info($"Copia del capullo de {NameOf(partner.Owner)} en ({copy.transform.position.x:0.0}, {copy.transform.position.y:0.0})");
    }

    /// <summary>Apaga las acciones de un estado (todas, o solo las del tipo dado).</summary>
    private static void Disable(PlayMakerFSM fsm, string stateName, string actionType) {
        var state = fsm.Fsm.GetState(stateName);
        if (state == null) {
            Log.Warn($"El capullo del juego no tiene el estado «{stateName}»");
            return;
        }

        foreach (var action in state.Actions) {
            if (actionType == null || action.GetType().Name == actionType) {
                action.Enabled = false;
            }
        }
    }

    /// <summary>
    /// Aspecto del dueño: la FSM lo eligió con el tipo de capullo del jugador local; si el del dueño es otro, se vuelve a
    /// elegir con el suyo (se pone un momento en los datos locales y se devuelve en la misma llamada).
    /// </summary>
    private static void Dress(Partner partner) {
        partner.Dressed = true;
        var pd = PlayerData.instance;
        var wanted = (GlobalEnums.HeroDeathCocoonTypes) partner.Data.Type;
        if (pd == null || pd.HeroCorpseType == wanted) {
            return;
        }

        var saved = pd.HeroCorpseType;
        try {
            pd.HeroCorpseType = wanted;
            partner.Fsm.SetState("Appearance?");
        } finally {
            pd.HeroCorpseType = saved;
        }
    }

    private static void DestroyCopy(Partner partner) {
        if (partner.Copy != null && !IsBreaking(partner)) {
            Object.Destroy(partner.Copy);
        }

        partner.Copy = null;
        partner.Fsm = null;
        partner.Reported = false;
    }

    // =====================================================================================================
    // Anfitrión y dueño
    // =====================================================================================================

    private void OnBroken(SessionPlayer from, PacketReader reader) {
        var owner = reader.ReadUShort();
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        // Solo vale el primer aviso de cada capullo, y solo si su dueño sigue en la partida y lo tiene
        if (owner == from.Id || !_session.TryGetPlayer(owner, out var target)) {
            return;
        }

        // Quien avisa tiene que estar en la sala del capullo: si no, el aviso no puede venir de romperlo
        var cocoonScene = target.IsLocal ? _own.Scene : _partners.TryGetValue(owner, out var seen) ? seen.Data.Scene : null;
        if (string.IsNullOrEmpty(cocoonScene) || from.Scene != cocoonScene) {
            Log.Warn($"{from.Name} avisó de romper el capullo de {target.Name} desde otra sala: se ignora");
            return;
        }

        if (!_claimed.Add(owner)) {
            return;
        }

        if (!target.IsLocal && (!_partners.TryGetValue(owner, out var partner) || !partner.Data.Has)) {
            _claimed.Remove(owner);
            return;
        }

        Log.Info($"{from.Name} rompió el capullo de {target.Name}");
        if (target.IsLocal) {
            RecoverOwn(from.Name);
            return;
        }

        var writer = _session.BeginTo(target, Yours);
        writer.WriteString(from.Name);
        _session.EndTo();
    }

    private void OnYours(SessionPlayer from, PacketReader reader) {
        var by = reader.ReadName(64);
        if (_session != null && !_session.IsHost && from != null && from.Id == GameSession.HostPlayerId) {
            RecoverOwn(by);
        }
    }

    /// <summary>
    /// Recupera el capullo propio por la vía del juego: si está en esta sala, se rompe (su FSM devuelve rosarios y seda);
    /// si no, se llama a lo mismo que llama esa FSM.
    /// </summary>
    private static void RecoverOwn(string by) {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        if (pd == null || hero == null || string.IsNullOrEmpty(pd.HeroCorpseScene)) {
            return;
        }

        var money = pd.HeroCorpseMoneyPool;
        var own = pd.HeroCorpseScene == CoopRunner.CurrentScene() ? FindOwnCocoon() : null;
        if (own != null) {
            own.SendEvent(BreakEvent);
        } else {
            hero.CocoonBroken();
        }

        Log.Info($"{by} rompió mi capullo: recupero {money} rosarios{(own != null ? " (estaba en esta sala)" : string.Empty)}");
        Notice.Info(money > 0
            ? Lang.F("{0} rompió tu capullo: recuperas {1} rosarios y tu seda", "{0} broke your cocoon: you get back {1} rosaries and your silk", by, money)
            : Lang.F("{0} rompió tu capullo: recuperas tu seda", "{0} broke your cocoon: you get your silk back", by), 6f);
    }

    private static readonly List<PlayMakerFSM> CocoonFound = new();

    /// <summary>La FSM del capullo propio de esta sala, si está entero.</summary>
    private static PlayMakerFSM FindOwnCocoon() {
        foreach (var fsm in RoomIndex.ActiveNow(CocoonFound)) {
            if (fsm.FsmName == BreakFsm && fsm.gameObject.name.StartsWith("Hornet Cocoon Corpse(", StringComparison.Ordinal) &&
                fsm.ActiveStateName == "Init") {
                return fsm;
            }
        }

        return null;
    }

    private string NameOf(ushort id) => _session != null && _session.TryGetPlayer(id, out var player) ? player.Name : "?";

    /// <summary>Resumen para el registro de pruebas.</summary>
    public string Describe() {
        var text = new System.Text.StringBuilder($"propio={(_own.Has ? _own.Scene : "-")}");
        foreach (var partner in _partners.Values) {
            text.Append($" | {partner.Owner}: {(partner.Data.Has ? partner.Data.Scene : "-")} copia={(partner.Copy != null ? partner.Fsm?.ActiveStateName ?? "?" : "no")}");
        }

        return text.ToString();
    }
}
