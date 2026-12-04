using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Los dados del peregrino (<c>Coral_33</c>, audit §11), a la vista de la sala: cada uno juega contra su propia banca
/// (<c>CharacterData.MinigameFields</c>) y los dados se lanzan solo en su PC, así que el compañero solo veía a la Hornet
/// arrodillada. Ahora a los demás de la sala les sale cada ronda que gana o pierde y cuándo deja al peregrino sin banca.
/// <para>Los dados del juego no tienen números (son tres dados que se lanzan y se juntan; quién gana la ronda es un
/// sorteo), así que no hay «sacó 5 y 3» que contar. Se mira la banca del peregrino: baja cuando gana Hornet y sube cuando
/// pierde; <c>dicePilgrimDefeated</c> se enciende al dejarlo sin banca.</para>
/// </summary>
internal sealed class DiceNotices {
    /// <summary>Una ronda de los dados (jugador → su sala): qué pasó y cuántos rosarios.</summary>
    public const MessageType Message = (MessageType) 96;

    private const string Scene = "Coral_33";
    private const byte Won = 1;
    private const byte Lost = 2;
    private const byte Beat = 3;

    private GameSession _session;
    private bool _tracking;
    private int _bank;
    private bool _defeated;

    static DiceNotices() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        _tracking = false;
        session.On(Message, OnRound);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
        }

        _session = null;
        _tracking = false;
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        var pd = PlayerData.instance;
        if (_session == null || pd == null || scene != Scene) {
            _tracking = false;
            return;
        }

        if (!_tracking) {
            _tracking = true;
            _bank = pd.dicePilgrimBank;
            _defeated = pd.dicePilgrimDefeated;
            return;
        }

        if (pd.dicePilgrimBank != _bank) {
            var change = pd.dicePilgrimBank - _bank;
            _bank = pd.dicePilgrimBank;
            Send(change < 0 ? Won : Lost, Mathf.Abs(change));
        }

        if (pd.dicePilgrimDefeated && !_defeated) {
            Send(Beat, 0);
        }

        _defeated = pd.dicePilgrimDefeated;
    }

    private void Send(byte kind, int amount) {
        Log.Info($"Dados: {(kind == Won ? "ronda ganada" : kind == Lost ? "ronda perdida" : "peregrino sin banca")} ({amount})");
        if (!_session.CanSend) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteByte((byte) Mathf.Clamp(amount, 0, 255));
        _session.End();
    }

    private void OnRound(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var amount = reader.ReadByte();
        if (from == null || from.IsLocal || kind < Won || kind > Beat) {
            return;
        }

        var name = from.Name.Length > 0 ? from.Name : Lang.F("jugador {0}", "player {0}", from.Id);
        var text = kind switch {
            Won => Lang.F("{0} ganó una ronda a los dados (+{1})", "{0} won a dice round (+{1})", name, amount),
            Lost => Lang.F("{0} perdió una ronda a los dados (-{1})", "{0} lost a dice round (-{1})", name, amount),
            _ => Lang.F("{0} dejó sin banca al peregrino de los dados", "{0} broke the dice pilgrim's bank", name)
        };
        Log.Info($"Dados: {text}");
        Notice.Show(text, 4f);
    }
}
