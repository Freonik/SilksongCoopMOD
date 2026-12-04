using System.Collections.Generic;
using SilksongCoop.Game.World;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Aviso al grupo cuando un compañero supera un desafío (audit §11): la carrera de los tejedores, el desafío de lava, las
/// carreras contra el corredor y el desafío final de la galería de pines. Cada uno los juega en su PC; lo que marca que se
/// superó es un dato del mundo que ya llega a todos (<see cref="SharedProgress"/>), así que basta con mirar cuándo llega
/// cambiado de otro PC. Sin mensajes nuevos.
/// </summary>
internal sealed class ChallengeNotices {
    private readonly struct Entry {
        public readonly string Spanish;
        public readonly string English;

        public Entry(string spanish, string english) {
            Spanish = spanish;
            English = english;
        }
    }

    /// <summary>Sí/no que se encienden al superar el desafío.</summary>
    private static readonly Dictionary<string, Entry> Flags = new() {
        ["CompletedWeaveSprintChallenge"] = new Entry("{0} superó la carrera de los tejedores", "{0} beat the weavers' sprint"),
        ["CompletedWeaveSprintChallengeMax"] = new Entry("{0} encendió todos los paneles de los tejedores",
            "{0} lit every weaver panel"),
        ["completedLavaChallenge"] = new Entry("{0} superó el desafío de lava", "{0} beat the lava challenge"),
        ["SprintMasterExtraRaceWon"] = new Entry("{0} ganó la carrera extra del corredor", "{0} won the runner's extra race"),
        ["PinGalleryHasPlayedFinalChallenge"] = new Entry("{0} jugó el desafío final de la galería de pines",
            "{0} played the pin gallery's final challenge")
    };

    /// <summary>Números que suben al superar el desafío (la carrera que toca contra el corredor sube al ganar).</summary>
    private static readonly Dictionary<string, Entry> Steps = new() {
        ["SprintMasterCurrentRace"] = new Entry("{0} le ganó una carrera al corredor", "{0} won a race against the runner")
    };

    private GameSession _session;
    private SharedProgress _progress;

    public void Attach(GameSession session, SharedProgress progress) {
        Detach();
        _session = session;
        _progress = progress;
        progress.RemoteChanged += OnRemoteChange;
    }

    public void Detach() {
        if (_progress != null) {
            _progress.RemoteChanged -= OnRemoteChange;
        }

        _progress = null;
        _session = null;
    }

    private void OnRemoteChange(string field, int before, bool isBool, ushort origin) {
        if (_session == null || field == null || origin == _session.LocalId) {
            return;
        }

        Entry entry;
        if (isBool) {
            if (before != 0 || !Flags.TryGetValue(field, out entry) || !Now(field)) {
                return;
            }
        } else if (!Steps.TryGetValue(field, out entry) || Current(field) <= before) {
            return;
        }

        var name = _session.TryGetPlayer(origin, out var player) && player.Name.Length > 0
            ? player.Name
            : Lang.F("jugador {0}", "player {0}", origin);
        var text = Lang.F(entry.Spanish, entry.English, name);
        Log.Info($"Desafío: {field} llegó de {origin}; aviso «{text}»");
        Notice.Show(text, 5f);
    }

    private static bool Now(string field) => PlayerData.instance?.GetBool(field) ?? false;

    private static int Current(string field) => PlayerData.instance?.GetInt(field) ?? 0;
}
