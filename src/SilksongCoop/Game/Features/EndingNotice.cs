using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Cuando alguien llega a un final (su partida carga <c>Cinematic_Ending_A</c> a <c>E</c>), los demás lo saben. Cada uno
/// ve el final en su PC si estaba en la pelea; los de fuera reciben un aviso. Tras los créditos el juego vuelve al menú
/// (<c>ReturnToMainMenu</c>): si es el anfitrión, la partida se cierra para todos después de recoger y guardar a los
/// invitados (<see cref="CoopRunner"/>). El aviso lo dice antes, para que nadie se quede a medias sin saber por qué.
/// <para>El paso al acto 3 (<c>blackThreadWorld</c>) es del mundo: si llega mientras se juega (lo hizo otro jugador), se
/// avisa de que empieza al volver a cargar el mundo. Lo empieza el anfitrión: hasta que despierte, quien se une espera
/// (<see cref="SilksongCoop.Game.World.WorldSync"/>).</para>
/// </summary>
internal sealed class EndingNotice {
    /// <summary>Un jugador empezó un final (jugador → anfitrión → los demás).</summary>
    public const MessageType EndingStarted = (MessageType) 88;

    private const string EndingPrefix = "Cinematic_Ending_";

    /// <summary>Cuánto se espera antes de avisar del acto 3: si quien lo cambió es este jugador, ya estará en su final.</summary>
    private const float Act3NoticeDelay = 5f;

    private GameSession _session;
    private string _lastScene = string.Empty;

    /// <summary>Si ya se sabe cómo estaba el mundo al entrar en la partida (para ver solo los cambios de después).</summary>
    private bool _knowsAct;
    private bool _blackThread;
    private float _act3NoticeAt = -1f;

    static EndingNotice() {
        MessageRoutes.Register(EndingStarted, Route.Server, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        _lastScene = string.Empty;
        _knowsAct = false;
        _act3NoticeAt = -1f;
        session.On(EndingStarted, OnEndingStarted);
    }

    public void Detach() {
        _session = null;
    }

    /// <summary>Llamar cada frame: mira si la partida local acaba de entrar en un final.</summary>
    public void Update() {
        WatchAct();
        var scene = UnitySceneManager.GetActiveScene().name ?? string.Empty;
        if (scene == _lastScene) {
            return;
        }

        _lastScene = scene;
        if (_session == null || !_session.CanSend || !scene.StartsWith(EndingPrefix) || scene.Length != EndingPrefix.Length + 1) {
            return;
        }

        var letter = scene[scene.Length - 1];
        Log.Info($"Final: este jugador ve el final {letter}");
        if (_session.IsHost) {
            Relay(_session.LocalId, (byte) letter, null);
            return;
        }

        var writer = _session.Begin(EndingStarted);
        writer.WriteUShort(_session.LocalId);
        writer.WriteByte((byte) letter);
        _session.End();
    }

    /// <summary>Avisa si el mundo pasa al acto 3 mientras se juega.</summary>
    private void WatchAct() {
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (_session == null || gm == null || pd == null || gm.GameState == GlobalEnums.GameState.MAIN_MENU) {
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

        if (_act3NoticeAt < 0f || Time.unscaledTime < _act3NoticeAt || gm.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        _act3NoticeAt = -1f;
        var scene = UnitySceneManager.GetActiveScene().name ?? string.Empty;
        // Quien está en el final o en el despertar ya lo ve
        if (!pd.IsAct3IntroQueued || scene.StartsWith(EndingPrefix) || scene.StartsWith("End_") || gm.IsCinematicScene()) {
            return;
        }

        Notice.Show(_session.IsHost
            ? Lang.T("El mundo pasó al acto 3. Para empezarlo, sal al menú y vuelve a cargar el mundo; hasta entonces nadie más puede unirse.",
                "The world moved to act 3. To start it, quit to the menu and load the world again; until then nobody else can join.")
            : Lang.T("El mundo pasó al acto 3: empieza cuando el anfitrión vuelva a cargar el mundo.",
                "The world moved to act 3: it starts when the host loads the world again."), 12f);
    }

    private void Relay(ushort origin, byte letter, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, EndingStarted);
            writer.WriteUShort(origin);
            writer.WriteByte(letter);
            _session.EndTo();
        }
    }

    private void OnEndingStarted(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null) {
            return;
        }

        var origin = reader.ReadUShort();
        var letter = reader.ReadByte();
        if (_session.IsHost) {
            origin = from.Id;
            Relay(origin, letter, from);
        } else if (from.Id != GameSession.HostPlayerId) {
            return;
        }

        // Solo los finales que existen (A a E)
        if (letter < 'A' || letter > 'E' || origin == _session.LocalId || !_session.TryGetPlayer(origin, out var player)) {
            return;
        }

        var ending = ((char) letter).ToString();
        Log.Info($"Final: {player.Name} ve el final {ending}");
        Notice.Show(origin == GameSession.HostPlayerId
            ? Lang.F("{0} llegó al final {1}. Al acabar sus créditos se cerrará la partida; tu personaje se guarda.",
                "{0} reached ending {1}. When their credits end the game will close; your character is saved.", player.Name, ending)
            : Lang.F("{0} llegó al final {1} y está viendo los créditos", "{0} reached ending {1} and is watching the credits",
                player.Name, ending), 10f);
    }
}
