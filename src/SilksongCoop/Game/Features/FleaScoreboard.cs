using System.Collections.Generic;
using System.Linq;
using System.Text;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Los juegos de las pulgas como competencia (audit §11): cada uno juega su ronda en su PC (las pulgas, globos y
/// obstáculos se crean solo para su Hornet y salen al azar en cada PC), y la puntuación de todos va en vivo arriba en la
/// pantalla. Cuando acaba la última ronda de un juego en el que jugaron dos o más, sale quién ganó. El récord y el premio
/// son de cada personaje (<c>CharacterData.MinigameFields</c>).
/// <para>La ronda la lleva el FSM <c>flea_game_master_control</c> de cada juego (<c>Flea Game - Bouncing</c>,
/// <c>Dodging</c>, <c>Juggling</c>): se juega en sus estados <c>Begin Game</c>, <c>Playing</c> e <c>Increment Score</c>, y
/// los puntos están en su variable <c>Score</c>. Se lee cada poco; no se toca el juego.</para>
/// </summary>
internal sealed class FleaScoreboard {
    /// <summary>Puntos de un jugador en un juego de las pulgas (jugador → todos): juego (1-3), jugando (0/1) y puntos.</summary>
    public const MessageType Message = (MessageType) 92;

    /// <summary>La sala donde se juega; el festival es una escena que se carga encima (<see cref="FestivalScene"/>).</summary>
    private const string Room = "Aqueduct_05";

    private const string FestivalScene = "Aqueduct_05_festival";
    private const string FsmName = "flea_game_master_control";
    private const float PollSeconds = 0.2f;

    /// <summary>Cuánto se ve el marcador después de que acaba la última ronda.</summary>
    private const float ShowAfterSeconds = 6f;

    /// <summary>Rondas acabadas hace más que esto no cuentan para decidir quién ganó.</summary>
    private const float RoundWindowSeconds = 180f;

    private const int MaxScore = 9999;

    private static readonly string[] PlayingStates = { "Begin Game", "Playing", "Increment Score" };

    private static readonly (string Object, string Es, string En)[] Games = {
        (string.Empty, string.Empty, string.Empty),
        ("Flea Game - Bouncing", "Rebote", "Bouncing"),
        ("Flea Game - Dodging", "Esquiva", "Dodging"),
        ("Flea Game - Juggling", "Malabares", "Juggling")
    };

    private sealed class Round {
        public int Game;
        public int Score;
        public bool Playing;
        public float EndedAt;
    }

    private readonly Dictionary<ushort, Round> _rounds = new();
    private readonly List<(int Game, PlayMakerFSM Fsm)> _fsms = new();
    private GameSession _session;
    private string _cachedScene;
    private float _nextPoll;
    private float _nextSearch;
    private (int Game, int Score, bool Playing) _sent;
    private bool _forceSend;
    private float _visibleUntil;

    private RectTransform _panel;
    private Text _text;

    // El marcador solo se vuelve a armar cuando algo cambia (y se revisan los plazos cada medio segundo): sin LINQ ni
    // cadenas nuevas por fotograma
    private bool _dirty = true;
    private bool _shown;
    private float _nextRefresh;
    private readonly List<ushort> _stale = new();
    private readonly List<KeyValuePair<ushort, Round>> _sorted = new();
    private readonly StringBuilder _builder = new();

    static FleaScoreboard() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
    }

    public void Attach(GameSession session) {
        _session = session;
        _rounds.Clear();
        _sent = default;
        _forceSend = false;
        session.On(Message, OnScore);
        session.PlayerJoined += OnPlayerJoined;
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
        }

        _session = null;
        _rounds.Clear();
        _fsms.Clear();
        _cachedScene = null;
        Hide();
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (Time.unscaledTime >= _nextPoll) {
            _nextPoll = Time.unscaledTime + PollSeconds;
            Poll(scene);
        }

        Draw();
    }

    // =====================================================================================================
    // Ronda propia
    // =====================================================================================================

    private void Poll(string scene) {
        var now = ReadLocal(scene);
        if (_session.LocalPlayer is { } local) {
            Track(local.Id, now.Game, now.Score, now.Playing);
        }

        if (!_session.CanSend || (!_forceSend && now == _sent)) {
            return;
        }

        // Fuera de una ronda solo se avisa una vez de que acabó (con la puntuación final)
        if (!now.Playing && !_sent.Playing && !_forceSend) {
            _sent = now;
            return;
        }

        var game = now.Playing ? now.Game : _sent.Game;
        var score = now.Playing ? now.Score : _sent.Score;
        if (game <= 0) {
            _forceSend = false;
            _sent = now;
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte((byte) game);
        writer.WriteBool(now.Playing);
        writer.WriteUShort((ushort) Mathf.Clamp(score, 0, MaxScore));
        _session.End();
        if (now.Playing != _sent.Playing) {
            Log.Info(now.Playing
                ? $"Pulgas: empieza la ronda de {Games[game].Es}"
                : $"Pulgas: acaba la ronda de {Games[game].Es} con {score} puntos");
        }

        _sent = now.Playing ? now : (game, score, false);
        _forceSend = false;
    }

    private (int Game, int Score, bool Playing) ReadLocal(string scene) {
        if (scene != Room) {
            _fsms.Clear();
            _cachedScene = null;
            return (0, 0, false);
        }

        // El festival se carga después de la sala: mientras no aparezca, se vuelve a buscar cada poco
        var search = _cachedScene != scene || _fsms.Any(entry => entry.Fsm == null) ||
                     (_fsms.Count == 0 && Time.unscaledTime >= _nextSearch);
        // Hasta que el índice trae la sala nueva no se busca (vería la anterior)
        if (search && RoomIndex.IsReady<PlayMakerFSM>()) {
            _cachedScene = scene;
            _nextSearch = Time.unscaledTime + 2f;
            _fsms.Clear();
            foreach (var fsm in RoomIndex.All<PlayMakerFSM>()) {
                if (fsm == null || fsm.FsmName != FsmName || fsm.gameObject.scene.name != FestivalScene) {
                    continue;
                }

                for (var game = 1; game < Games.Length; game++) {
                    if (fsm.gameObject.name == Games[game].Object) {
                        _fsms.Add((game, fsm));
                    }
                }
            }

            if (_fsms.Count > 0) {
                Log.Info($"Pulgas: {_fsms.Count} juegos encontrados en la sala");
            }
        }

        foreach (var (game, fsm) in _fsms) {
            if (fsm == null || !fsm.isActiveAndEnabled || System.Array.IndexOf(PlayingStates, fsm.ActiveStateName) < 0) {
                continue;
            }

            var score = fsm.FsmVariables.GetFsmInt("Score");
            return (game, score != null ? score.Value : 0, true);
        }

        return (0, 0, false);
    }

    // =====================================================================================================
    // Rondas de todos
    // =====================================================================================================

    private void OnScore(SessionPlayer from, PacketReader reader) {
        var game = reader.ReadByte();
        var playing = reader.ReadBool();
        var score = reader.ReadUShort();
        if (from == null || from.IsLocal) {
            return;
        }

        if (game < 1 || game >= Games.Length) {
            Log.Warn($"Pulgas: juego desconocido ({game}) del jugador {from.Id}");
            return;
        }

        Track(from.Id, game, Mathf.Min(score, MaxScore), playing);
    }

    private void Track(ushort player, int game, int score, bool playing) {
        _rounds.TryGetValue(player, out var round);
        if (playing) {
            if (round == null) {
                round = new Round();
                _rounds[player] = round;
                _dirty = true;
            }

            if (round.Game != game || round.Score != score || !round.Playing) {
                _dirty = true;
            }

            round.Game = game;
            round.Score = score;
            round.Playing = true;
            return;
        }

        if (round is not { Playing: true }) {
            return;
        }

        // Acabó su ronda: la puntuación final es la del mensaje (o la última vista, para la propia)
        if (game > 0) {
            round.Game = game;
            round.Score = score;
        }

        round.Playing = false;
        _dirty = true;
        round.EndedAt = Time.unscaledTime;
        _visibleUntil = Time.unscaledTime + ShowAfterSeconds;
        Decide(round.Game);
    }

    /// <summary>Si ya nadie juega ese juego y lo jugaron dos o más, quién ganó.</summary>
    private void Decide(int game) {
        if (_rounds.Values.Any(round => round.Game == game && round.Playing)) {
            return;
        }

        var finished = _rounds.Where(entry => entry.Value.Game == game && !entry.Value.Playing &&
                                              Time.unscaledTime - entry.Value.EndedAt <= RoundWindowSeconds)
            .OrderByDescending(entry => entry.Value.Score).ToList();
        if (finished.Count < 2) {
            return;
        }

        var best = finished[0].Value.Score;
        var winners = finished.Where(entry => entry.Value.Score == best).Select(entry => NameOf(entry.Key)).ToList();
        var gameName = Lang.T(Games[game].Es, Games[game].En);
        var localWon = _session != null && finished.Any(entry => entry.Key == _session.LocalId && entry.Value.Score == best);
        string text;
        if (winners.Count == 1) {
            text = localWon
                ? Lang.F("{0}: ganaste con {1} puntos", "{0}: you won with {1} points", gameName, best)
                : Lang.F("{0}: ganó {1} con {2} puntos", "{0}: {1} won with {2} points", gameName, winners[0], best);
        } else {
            text = Lang.F("{0}: empate a {1} puntos entre {2}", "{0}: {2} tied at {1} points", gameName, best,
                string.Join(Lang.T(" y ", " and "), winners));
        }
        Log.Info($"Pulgas: {text}");
        Notice.Info(text, 6f);
        foreach (var entry in finished) {
            _rounds.Remove(entry.Key);
        }
    }

    private string NameOf(ushort player) {
        if (_session != null && player == _session.LocalId) {
            return Lang.T("tú", "you");
        }

        return _session != null && _session.TryGetPlayer(player, out var info) && info.Name.Length > 0
            ? info.Name
            : Lang.F("jugador {0}", "player {0}", player);
    }

    private void OnPlayerJoined(SessionPlayer player) {
        // Quien entra a mitad de una ronda propia ve los puntos desde ya
        if (!player.IsLocal && _sent.Playing) {
            _forceSend = true;
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_rounds.TryGetValue(player.Id, out var round)) {
            _rounds.Remove(player.Id);
            _dirty = true;
            Decide(round.Game);
        }
    }

    // =====================================================================================================
    // Marcador en pantalla
    // =====================================================================================================

    private void Draw() {
        var now = Time.unscaledTime;
        if (!_dirty && now < _nextRefresh) {
            return;
        }

        _nextRefresh = now + 0.5f;

        // Las rondas acabadas hace rato ya no salen
        _stale.Clear();
        var anyPlaying = false;
        var remote = false;
        foreach (var entry in _rounds) {
            var round = entry.Value;
            if (!round.Playing && now - round.EndedAt > RoundWindowSeconds) {
                _stale.Add(entry.Key);
                continue;
            }

            anyPlaying |= round.Playing;
            remote |= entry.Key != _session.LocalId;
        }

        if (_stale.Count > 0) {
            foreach (var key in _stale) {
                _rounds.Remove(key);
            }

            _dirty = true;
            _stale.Clear();
        }

        if (!remote || (!anyPlaying && now >= _visibleUntil)) {
            Hide();
            return;
        }

        if (_panel == null) {
            Create();
        }

        if (_dirty || !_shown) {
            _dirty = false;
            _text.text = BuildText();
        }

        if (!_shown || !_panel.gameObject.activeSelf) {
            _panel.gameObject.SetActive(true);
            _shown = true;
        }
    }

    /// <summary>Una línea por juego (de menor a mayor), con los jugadores de más a menos puntos.</summary>
    private string BuildText() {
        _builder.Length = 0;
        for (var game = 1; game < Games.Length; game++) {
            _sorted.Clear();
            foreach (var entry in _rounds) {
                if (entry.Value.Game != game) {
                    continue;
                }

                // Inserción ordenada por puntos (de más a menos); a igualdad queda antes el que llegó antes
                var at = _sorted.Count;
                while (at > 0 && _sorted[at - 1].Value.Score < entry.Value.Score) {
                    at--;
                }

                _sorted.Insert(at, entry);
            }

            if (_sorted.Count == 0) {
                continue;
            }

            if (_builder.Length > 0) {
                _builder.Append('\n');
            }

            _builder.Append(Lang.T(Games[game].Es, Games[game].En)).Append(":  ");
            for (var i = 0; i < _sorted.Count; i++) {
                if (i > 0) {
                    _builder.Append("   ");
                }

                var entry = _sorted[i];
                _builder.Append(NameOf(entry.Key)).Append(' ').Append(entry.Value.Score);
                if (!entry.Value.Playing) {
                    _builder.Append(Lang.T(" (acabó)", " (done)"));
                }
            }
        }

        return _builder.ToString();
    }

    private void Create() {
        _panel = CoopHudCanvas.NewGroup("SilksongCoopFleaScores");
        _panel.anchorMin = _panel.anchorMax = new Vector2(0.5f, 1f);
        _panel.anchoredPosition = new Vector2(0f, -70f);
        _text = CoopHudCanvas.NewText("Scores", _panel, 34, TextAnchor.UpperCenter);
        ((RectTransform) _text.transform).anchorMin = ((RectTransform) _text.transform).anchorMax = new Vector2(0.5f, 0.5f);
        ((RectTransform) _text.transform).sizeDelta = new Vector2(1400f, 120f);
    }

    private void Hide() {
        _shown = false;
        if (_panel != null && _panel.gameObject.activeSelf) {
            _panel.gameObject.SetActive(false);
        }
    }
}
