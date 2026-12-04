using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Cuando alguien llega a un final (su partida carga <c>Cinematic_Ending_A</c> a <c>E</c>), los demás lo saben. Cada uno
/// ve el final en su PC si estaba en la pelea; los de fuera reciben un aviso. Tras los créditos el juego vuelve al menú
/// (<c>ReturnToMainMenu</c>): si es el anfitrión, la partida se cierra para todos después de recoger y guardar a los
/// invitados (<see cref="CoopRunner"/>). El aviso lo dice antes, para que nadie se quede a medias sin saber por qué.
/// </summary>
internal sealed class EndingNotice {
    /// <summary>Un jugador empezó un final (jugador → anfitrión → los demás).</summary>
    public const MessageType EndingStarted = (MessageType) 88;

    private const string EndingPrefix = "Cinematic_Ending_";

    private GameSession _session;
    private string _lastScene = string.Empty;

    static EndingNotice() {
        MessageRoutes.Register(EndingStarted, Route.Server, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        _lastScene = string.Empty;
        session.On(EndingStarted, OnEndingStarted);
    }

    public void Detach() {
        _session = null;
    }

    /// <summary>Llamar cada frame: mira si la partida local acaba de entrar en un final.</summary>
    public void Update() {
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
