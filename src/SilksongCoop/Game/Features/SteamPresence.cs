using SilksongCoop.Session;
using SilksongCoop.Steam;
using SilksongCoop.UI;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// La presencia de Steam durante una partida coop: dónde está el jugador y con cuántos juega («Coop (2/4) · Moss
/// Grotto»), en la ficha del juego que ven sus amigos, y los que juegan juntos agrupados en su lista de amigos. Se quita al
/// salir de la partida. Sin Steam no hace nada.
/// <para>
/// El grupo es un identificador al azar que crea el anfitrión al abrir y reparte en la bienvenida (igual para todos los
/// de la partida), no una huella del código: una huella del código se podría recuperar por fuerza bruta y con él
/// cualquiera podría unirse. Mientras el identificador no llega, no se pone grupo. No lleva nada del PC ni del jugador.
/// </para>
/// </summary>
internal sealed class SteamPresence {
    private const float Interval = 5f;

    private GameSession _session;
    private float _next;
    private string _sent;

    public void Attach(GameSession session) {
        _session = session;
        _sent = null;
        _next = 0f;
    }

    public void Detach() {
        _session = null;
        if (_sent != null) {
            SteamLink.Current?.SetPresence(null, null, 0);
            _sent = null;
        }
    }

    /// <summary>Cada frame: si cambió la zona o el número de jugadores, se actualiza (como mucho cada 5 s).</summary>
    public void Update() {
        var now = Time.unscaledTime;
        var steam = SteamLink.Platform;
        if (_session == null || steam == null || now < _next || !_session.IsActive) {
            return;
        }

        _next = now + Interval;
        var gm = GameManager.instance;
        var zone = gm != null ? Zones.Name((ushort) gm.GetCurrentMapZoneEnum()) : string.Empty;
        var count = _session.Players.Count;
        var text = Lang.F("Coop ({0}/{1})", "Co-op ({0}/{1})", count, _session.MaxPlayers) + (string.IsNullOrEmpty(zone) || zone == "-" ? string.Empty : $" · {zone}");
        if (text == _sent) {
            return;
        }

        _sent = text;
        var group = _session.PresenceGroup;
        steam.SetPresence(text, string.IsNullOrEmpty(group) ? null : "sscp" + group, count);
    }
}
