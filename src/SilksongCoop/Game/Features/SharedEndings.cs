using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Los finales se ven juntos. Cuando alguien llega a uno (su partida carga <c>Cinematic_Ending_A</c> a <c>E</c>), los que
/// estaban en su sala (la pelea final) lo ven a la vez en su PC; los de otra sala reciben un aviso y, en la pausa
/// («Compañeros»), «Ver el final» durante dos minutos. Nadie de otra sala va sin pedirlo.
/// <para>Saltar es por votación: mientras otro ve la misma escena (el final, los créditos, la pantalla de resultados),
/// pulsar saltar cuenta como voto y se salta a la vez cuando todos los que la ven han votado. El anfitrión lleva la
/// cuenta: cada jugador le dice qué escena del final ve (<see cref="EndingReport"/>). Cuando los créditos acaban solos no
/// hay votación: el juego no pasa por <c>SkipCutscene</c>.</para>
/// <para>Tras los créditos el juego vuelve al menú (<c>ReturnToMainMenu</c>). Si es el anfitrión, espera a que los demás
/// acaben su final y recoge a los invitados antes de cerrar (<see cref="CoopRunner"/>).</para>
/// <para>El paso al acto 3 (<c>blackThreadWorld</c>) es del mundo: si llega mientras se juega (lo hizo otro jugador), se
/// avisa de que empieza al volver a cargar el mundo. Lo empieza el anfitrión: hasta que despierte, quien se une espera
/// (<see cref="SilksongCoop.Game.World.WorldSync"/>).</para>
/// </summary>
internal sealed class SharedEndings {
    /// <summary>Un jugador empezó un final (jugador → anfitrión → los demás).</summary>
    public const MessageType EndingStarted = (MessageType) 88;

    /// <summary>Qué escena del final ve un jugador, o su voto para saltarla (jugador → anfitrión).</summary>
    public const MessageType EndingReport = (MessageType) 89;

    /// <summary>Cuántos de los que ven una escena votaron saltarla (anfitrión → los que la ven).</summary>
    public const MessageType EndingVotes = (MessageType) 90;

    /// <summary>Saltar ya esa escena, todos a la vez (anfitrión → los que la ven).</summary>
    public const MessageType EndingSkip = (MessageType) 91;

    private const byte Watching = 1;
    private const byte Left = 2;
    private const byte SkipVote = 3;

    private const string EndingPrefix = "Cinematic_Ending_";

    /// <summary>Las escenas del final: la cinemática, los créditos y la pantalla de resultados.</summary>
    private static readonly HashSet<string> EndingScenes = new() {
        "Cinematic_Ending_A", "Cinematic_Ending_B", "Cinematic_Ending_C", "Cinematic_Ending_D", "Cinematic_Ending_E",
        "Cinematic_MrMushroom", "End_Credits", "End_Credits_Scroll", "End_Game_Completion"
    };

    /// <summary>Cuánto vale la invitación a ver el final desde otra sala.</summary>
    private const float InviteSeconds = 120f;

    /// <summary>Cuánto se espera antes de avisar del acto 3: si quien lo cambió es este jugador, ya estará en su final.</summary>
    private const float Act3NoticeDelay = 5f;

    private static SharedEndings _instance;

    private GameSession _session;
    private string _lastScene = string.Empty;

    /// <summary>La última sala de juego de este jugador (de dónde se llega al final).</summary>
    private string _lastGameplayScene = string.Empty;

    /// <summary>La escena del final que ve este jugador (null si ninguna).</summary>
    private string _watching;

    /// <summary>Si este jugador entró en el final porque lo empezó otro (no lo vuelve a anunciar).</summary>
    private bool _followed;

    /// <summary>El salto lo ordenó el anfitrión: deja pasar <c>SkipCutscene</c>.</summary>
    private bool _skipGranted;

    // ---- Ir al final de otro ----
    private ushort _inviter;
    private char _inviteLetter;
    private float _inviteUntil;
    private bool _goNow;

    // ---- Anfitrión: quién ve qué y quién votó ----
    private readonly Dictionary<ushort, string> _scenes = new();
    private readonly Dictionary<ushort, string> _votes = new();

    // ---- Acto 3 ----
    private bool _knowsAct;
    private bool _blackThread;
    private float _act3NoticeAt = -1f;

    static SharedEndings() {
        MessageRoutes.Register(EndingStarted, Route.Server, reliable: true);
        MessageRoutes.Register(EndingReport, Route.Server, reliable: true);
        MessageRoutes.Register(EndingVotes, Route.Server, reliable: true);
        MessageRoutes.Register(EndingSkip, Route.Server, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var skip = AccessTools.Method(typeof(GameManager), "SkipCutscene", Type.EmptyTypes);
        if (skip == null) {
            Log.Warn("Finales: no se encontró GameManager.SkipCutscene; cada uno saltará el final por su cuenta");
            return;
        }

        harmony.Patch(skip, prefix: new HarmonyMethod(typeof(SharedEndings), nameof(SkipCutscenePrefix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _instance = this;
        _lastScene = string.Empty;
        _watching = null;
        _followed = false;
        _knowsAct = false;
        _act3NoticeAt = -1f;
        ClearInvite();
        _scenes.Clear();
        _votes.Clear();
        session.On(EndingStarted, OnEndingStarted);
        session.On(EndingReport, OnEndingReport);
        session.On(EndingVotes, OnEndingVotes);
        session.On(EndingSkip, OnEndingSkip);
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.PlayerLeft -= OnPlayerLeft;
        }

        if (_instance == this) {
            _instance = null;
        }

        _session = null;
        _scenes.Clear();
        _votes.Clear();
        ClearInvite();
    }

    private void ClearInvite() {
        _inviter = 0;
        _goNow = false;
    }

    /// <summary>Si quedan otros jugadores viendo su final (solo lo sabe el anfitrión): se espera a que acaben antes de cerrar.</summary>
    public bool OthersWatching => _session != null && _session.IsHost && _scenes.Keys.Any(id => id != _session.LocalId);

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        WatchAct();
        var current = CoopRunner.CurrentScene();
        if (current.Length > 0) {
            _lastGameplayScene = current;
        }

        if (_inviter != 0 && Time.unscaledTime >= _inviteUntil) {
            ClearInvite();
        }

        GoIfAsked();

        var scene = UnitySceneManager.GetActiveScene().name ?? string.Empty;
        if (scene == _lastScene) {
            return;
        }

        _lastScene = scene;
        var watching = EndingScenes.Contains(scene) ? scene : null;
        if (watching == _watching) {
            return;
        }

        var started = _watching == null && watching != null;
        _watching = watching;
        if (watching != null) {
            // Ya en el final: la invitación (o el aviso de verlo juntos) se cumplió
            ClearInvite();
        }

        if (_session == null || !_session.CanSend) {
            return;
        }

        Report(watching != null ? Watching : Left, watching ?? string.Empty);
        if (watching == null) {
            _followed = false;
            return;
        }

        // Quien llega al final por su cuenta lo anuncia; quien lo sigue (o ya lo veía) no
        if (!started || _followed || !scene.StartsWith(EndingPrefix) || scene.Length != EndingPrefix.Length + 1) {
            return;
        }

        var letter = scene[scene.Length - 1];
        Log.Info($"Final: este jugador ve el final {letter} (desde {_lastGameplayScene})");
        if (_session.IsHost) {
            Relay(_session.LocalId, (byte) letter, _lastGameplayScene, null);
            return;
        }

        var writer = _session.Begin(EndingStarted);
        writer.WriteUShort(_session.LocalId);
        writer.WriteByte((byte) letter);
        writer.WriteString(Cut(_lastGameplayScene, 128));
        _session.End();
    }

    private static string Cut(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text.Substring(0, max);

    // =====================================================================================================
    // Alguien llega a un final
    // =====================================================================================================

    private void Relay(ushort origin, byte letter, string fromScene, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, EndingStarted);
            writer.WriteUShort(origin);
            writer.WriteByte(letter);
            writer.WriteString(Cut(fromScene, 128));
            _session.EndTo();
        }
    }

    private void OnEndingStarted(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null) {
            return;
        }

        var origin = reader.ReadUShort();
        var letter = reader.ReadByte();
        var fromScene = reader.ReadString(128);
        if (_session.IsHost) {
            origin = from.Id;
            Relay(origin, letter, fromScene, from);
        } else if (from.Id != GameSession.HostPlayerId) {
            return;
        }

        // Solo los finales que existen (A a E)
        if (letter < 'A' || letter > 'E' || origin == _session.LocalId || !_session.TryGetPlayer(origin, out var player)) {
            return;
        }

        var ending = ((char) letter).ToString();
        Log.Info($"Final: {player.Name} ve el final {ending} (desde {fromScene})");
        if (_watching != null) {
            // Ya se está viendo un final (los dos llegaron a la vez)
            return;
        }

        _inviter = origin;
        _inviteLetter = (char) letter;
        _inviteUntil = Time.unscaledTime + InviteSeconds;
        var closes = origin == GameSession.HostPlayerId
            ? Lang.T(" Al acabar sus créditos se cerrará la partida; tu personaje se guarda.",
                " When their credits end the game will close; your character is saved.")
            : string.Empty;
        if (fromScene.Length > 0 && fromScene == _lastGameplayScene) {
            // Estaba en la misma sala (la pelea final): lo ve a la vez, como si hubiera llegado él
            Log.Info("Final: estaba en la misma sala; lo ve también");
            _goNow = true;
            Notice.Info(Lang.F("{0} llegó al final {1}: lo ven juntos.", "{0} reached ending {1}: you watch it together.",
                player.Name, ending) + closes, 10f);
            return;
        }

        Notice.Show(Lang.F("{0} llegó al final {1}. Para verlo también: pausa → Compañeros → «Ver el final».",
            "{0} reached ending {1}. To watch it too: pause → Partners → \"Watch the ending\".", player.Name, ending) + closes, 10f);
    }

    /// <summary>Si ese compañero está viendo un final al que se puede ir.</summary>
    public bool HasInvite(ushort playerId) => _inviter == playerId && Time.unscaledTime < _inviteUntil;

    /// <summary>Ir a ver el final, al quitar la pausa. Devuelve el error para el panel, o null si se aceptó.</summary>
    public string Accept(ushort playerId) {
        if (!HasInvite(playerId)) {
            return Lang.T("Ese final ya no está disponible", "That ending is no longer available");
        }

        var busy = PartnerTravel.LocalBusy();
        if (busy != null) {
            return busy;
        }

        _goNow = true;
        return null;
    }

    private void GoIfAsked() {
        if (!_goNow) {
            return;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.isPaused || gm.GameState != GameState.PLAYING || gm.IsInSceneTransition) {
            return;
        }

        var letter = _inviteLetter;
        ClearInvite();
        if (_watching != null) {
            return;
        }

        var scene = EndingPrefix + letter;
        try {
            Log.Info($"Final: este jugador va a ver el final {letter}");
            _followed = true;
            gm.SaveLevelState();
            // Como el juego: A a D por «door1» (Cradle_03), E sin puerta (Abyss_Cocoon)
            gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
                SceneName = scene,
                EntryGateName = letter == 'E' ? string.Empty : "door1",
                EntryDelay = 0f,
                Visualization = GameManager.SceneLoadVisualizations.Default,
                PreventCameraFadeOut = letter == 'E',
                WaitForSceneTransitionCameraFade = true
            });
        } catch (Exception e) {
            _followed = false;
            Log.Warn($"Finales: no se pudo ir al final {letter} ({e.GetType().Name}: {e.Message})");
            Notice.Show(Lang.T("No se pudo ir al final", "Couldn't go to the ending"));
        }
    }

    // =====================================================================================================
    // Saltar por votación
    // =====================================================================================================

    private static bool SkipCutscenePrefix() {
        var self = _instance;
        if (self == null || self._skipGranted || self._watching == null || self._session == null || !self._session.CanSend ||
            self._session.Players.Count < 2) {
            return true;
        }

        try {
            self.Report(SkipVote, self._watching);
            ResetSkipInput();
        } catch (Exception e) {
            Log.Warn($"Finales: no se pudo votar el salto ({e.GetType().Name}: {e.Message}); se salta solo aquí");
            return true;
        }

        return false;
    }

    /// <summary>El juego marca que está saltando al pulsar; sin el salto hay que desmarcarlo o no se podría volver a pulsar.</summary>
    private static void ResetSkipInput() {
        var input = GameManager.instance != null ? GameManager.instance.inputHandler : null;
        if (input == null) {
            return;
        }

        var traverse = Traverse.Create(input);
        traverse.Field("skippingCutscene").SetValue(false);
        traverse.Field("readyToSkipCutscene").SetValue(false);
    }

    private void Report(byte kind, string scene) {
        if (_session.IsHost) {
            Record(_session.LocalId, kind, scene);
            return;
        }

        var writer = _session.Begin(EndingReport);
        writer.WriteByte(kind);
        writer.WriteString(Cut(scene, 64));
        _session.End();
    }

    private void OnEndingReport(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var kind = reader.ReadByte();
        var scene = reader.ReadString(64);
        if (kind is Watching or SkipVote && !EndingScenes.Contains(scene)) {
            return;
        }

        Record(from.Id, kind, scene);
    }

    /// <summary>Anfitrión: apunta qué ve cada uno y su voto, y salta cuando votaron todos los que ven esa escena.</summary>
    private void Record(ushort id, byte kind, string scene) {
        string before = null;
        switch (kind) {
            case Watching:
                _scenes.TryGetValue(id, out before);
                _scenes[id] = scene;
                _votes.Remove(id);
                break;
            case Left:
                _scenes.TryGetValue(id, out before);
                _scenes.Remove(id);
                _votes.Remove(id);
                break;
            case SkipVote:
                if (!_scenes.TryGetValue(id, out var watching) || watching != scene) {
                    return;
                }

                _votes[id] = scene;
                break;
            default:
                return;
        }

        // Quien se va de una escena puede dejar a los que quedan con todos los votos
        if (before != null && before != scene) {
            Evaluate(before);
        }

        if (kind != Left) {
            Evaluate(scene);
        }
    }

    private void Evaluate(string scene) {
        var watchers = _scenes.Where(pair => pair.Value == scene).Select(pair => pair.Key).ToList();
        var voted = watchers.Count(id => _votes.TryGetValue(id, out var vote) && vote == scene);
        if (watchers.Count == 0 || voted == 0) {
            return;
        }

        var skip = voted == watchers.Count;
        if (skip) {
            foreach (var id in watchers) {
                _votes.Remove(id);
            }

            Log.Info($"Finales: todos votaron saltar {scene} ({voted})");
        }

        foreach (var id in watchers) {
            if (id == _session.LocalId) {
                if (skip) {
                    SkipNow(scene);
                } else {
                    ShowVotes(voted, watchers.Count);
                }

                continue;
            }

            if (!_session.TryGetPlayer(id, out var player)) {
                continue;
            }

            var writer = _session.BeginTo(player, skip ? EndingSkip : EndingVotes);
            writer.WriteString(Cut(scene, 64));
            if (!skip) {
                writer.WriteByte((byte) Math.Min(voted, 255));
                writer.WriteByte((byte) Math.Min(watchers.Count, 255));
            }

            _session.EndTo();
        }
    }

    private void OnEndingVotes(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        var scene = reader.ReadString(64);
        var voted = reader.ReadByte();
        var total = reader.ReadByte();
        if (scene == _watching && voted <= total) {
            ShowVotes(voted, total);
        }
    }

    private static void ShowVotes(int voted, int total) =>
        Notice.Show(Lang.F("Saltar: {0} de {1}. Se salta cuando todos lo pulsen.",
            "Skip: {0} of {1}. It skips when everyone presses it.", voted, total), 4f);

    private void OnEndingSkip(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        SkipNow(reader.ReadString(64));
    }

    private void SkipNow(string scene) {
        var gm = GameManager.instance;
        if (scene != _watching || gm == null) {
            return;
        }

        _skipGranted = true;
        try {
            gm.SkipCutscene();
        } finally {
            _skipGranted = false;
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_session == null || !_session.IsHost || player == null) {
            return;
        }

        if (_scenes.TryGetValue(player.Id, out var scene)) {
            _scenes.Remove(player.Id);
            _votes.Remove(player.Id);
            Evaluate(scene);
        }
    }

    // =====================================================================================================
    // Acto 3
    // =====================================================================================================

    /// <summary>Avisa si el mundo pasa al acto 3 mientras se juega.</summary>
    private void WatchAct() {
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (_session == null || gm == null || pd == null || gm.GameState == GameState.MAIN_MENU) {
            _knowsAct = false;
            _act3NoticeAt = -1f;
            return;
        }

        if (!_knowsAct) {
            _knowsAct = true;
            _blackThread = pd.blackThreadWorld;
            return;
        }

        if (_blackThread != pd.blackThreadWorld) {
            _blackThread = pd.blackThreadWorld;
            if (!_blackThread) {
                _act3NoticeAt = -1f;
                return;
            }

            _act3NoticeAt = Time.unscaledTime + Act3NoticeDelay;
            Log.Info("Acto 3: el mundo pasa al acto 3 durante la partida");
        }

        if (_act3NoticeAt < 0f || Time.unscaledTime < _act3NoticeAt || gm.GameState != GameState.PLAYING) {
            return;
        }

        _act3NoticeAt = -1f;
        var scene = UnitySceneManager.GetActiveScene().name ?? string.Empty;
        // Quien está en el final o en el despertar ya lo ve
        if (!pd.IsAct3IntroQueued || EndingScenes.Contains(scene) || gm.IsCinematicScene()) {
            return;
        }

        Notice.Show(_session.IsHost
            ? Lang.T("El mundo pasó al acto 3. Para empezarlo, sal al menú y vuelve a cargar el mundo; hasta entonces nadie más puede unirse.",
                "The world moved to act 3. To start it, quit to the menu and load the world again; until then nobody else can join.")
            : Lang.T("El mundo pasó al acto 3: empieza cuando el anfitrión vuelva a cargar el mundo.",
                "The world moved to act 3: it starts when the host loads the world again."), 12f);
    }

    public string Describe() =>
        $"viendo={_watching ?? "-"} invitación={(_inviter != 0 ? $"{_inviter} final {_inviteLetter}" : "-")} " +
        $"escenas=[{string.Join(", ", _scenes.Select(pair => $"{pair.Key}:{pair.Value}"))}] votos={_votes.Count}";
}
