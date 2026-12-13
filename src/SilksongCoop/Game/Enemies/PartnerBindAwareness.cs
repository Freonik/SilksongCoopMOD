using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Algunos jefes castigan la curación (Guerrero gris del Coral, Trampero): una FSM suya escucha el registro «STARTED BIND»
/// que manda la Hornet local al empezar el bind, mira su blasón (con Bruja, Maldito o Guerrero no hace nada) y pone «Hero
/// Binding» 2 s, con lo que el jefe acorta su pausa o salta. El jefe solo corre en el PC que lo mueve, así que no se daba
/// cuenta de que se curaba un compañero. Ahora quien empieza el bind avisa a la sala (con si su blasón cuenta) y el dueño
/// lleva esa FSM a «Hero Binding», como si fuera su propia Hornet.
/// </summary>
internal sealed class PartnerBindAwareness {
    /// <summary>Un jugador empieza a curarse con bind (PC → la sala): si su blasón hace reaccionar a los jefes.</summary>
    public const MessageType Message = (MessageType) 123;

    private const string ReactState = "Hero Binding";
    private const string CheckState = "Exceptions";
    private const string IdleState = "Idle";

    /// <summary>Blasones con los que el juego no avisa al jefe (su bind es distinto).</summary>
    private static readonly string[] IgnoredCrests = { "Witch", "Cursed", "Warrior" };

    private static PartnerBindAwareness _active;
    private GameSession _session;
    private int _sent;
    private int _reacted;

    static PartnerBindAwareness() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        RoomIndex.Track<PlayMakerFSM>();
        _active = this;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
    }

    /// <summary>La Hornet local entra en «Bind Start» (lo llama el gancho de la FSM «Bind» de <c>Revive</c>).</summary>
    public static void OnLocalBindStart() {
        var sync = _active;
        if (sync?._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            var crest = PlayerData.instance?.CurrentCrestID ?? string.Empty;
            var writer = sync._session.Begin(Message);
            writer.WriteBool(Array.IndexOf(IgnoredCrests, crest) < 0);
            sync._session.End();
            sync._sent++;
        } catch (Exception e) {
            Log.Warn($"Aviso de bind a los jefes: {e.GetType().Name}: {e.Message}");
        }
    }

    private readonly List<PlayMakerFSM> _bindFound = new();

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var counts = reader.ReadBool();
        if (from == null || from.IsLocal || !counts) {
            return;
        }

        foreach (var fsm in RoomIndex.ActiveNow(_bindFound)) {
            // Solo las FSM que corren aquí (en una marioneta están apagadas) y esperan el bind en reposo
            if (fsm == null || !fsm.enabled || fsm.ActiveStateName != IdleState || !HasState(fsm.Fsm, ReactState) ||
                !HasState(fsm.Fsm, CheckState)) {
                continue;
            }

            try {
                fsm.SetState(ReactState);
                _reacted++;
                Log.Info($"{fsm.name}: reacciona al bind de {from.Name}, como al de la Hornet de aquí");
            } catch (Exception e) {
                Log.Warn($"{fsm.name}: no se pudo avisar del bind de {from.Name} ({e.GetType().Name}: {e.Message})");
            }
        }
    }

    private static bool HasState(Fsm fsm, string name) {
        if (fsm?.States == null) {
            return false;
        }

        foreach (var state in fsm.States) {
            if (state.Name == name) {
                return true;
            }
        }

        return false;
    }

    public string Describe() => $"bindJefes[avisos={_sent} reacciones={_reacted}]";
}
