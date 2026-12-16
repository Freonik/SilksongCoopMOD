using System;
using System.Collections.Generic;
using UnityEngine;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Regalar rosarios a un compañero desde el panel «Multijugador». Quien da se los quita al pedirlo (quedan apartados) y
/// lo valida el anfitrión: que el ajuste lo permita, que el otro siga ahí y que le quepan (el juego tiene un máximo y lo
/// que pase de él se perdería). Si vale, al que recibe le llegan sumados como al recogerlos y a quien da solo se le
/// confirma; si no, se le devuelven los apartados y se le dice por qué. Antes se quitaban al confirmar: si entretanto
/// los había gastado, al otro le llegaban enteros igualmente y se creaban rosarios.
/// </summary>
internal sealed class RosaryGifts {
    /// <summary>Dar rosarios a un jugador (jugador → anfitrión).</summary>
    public const MessageType GiftRequest = (MessageType) 46;

    /// <summary>Resultado de un regalo para uno de los dos (anfitrión → jugador).</summary>
    public const MessageType GiftResult = (MessageType) 47;

    private const byte Received = 0;
    private const byte Sent = 1;
    private const byte Refused = 2;

    private const byte ReasonNotAllowed = 1;
    private const byte ReasonNoPartner = 2;
    // Este anfitrión ya no lo manda (quien da ya se los quitó; ver Check), pero uno de una versión anterior con el mismo
    // protocolo sí: se sigue entendiendo para devolver lo apartado
    private const byte ReasonNotEnough = 3;
    private const byte ReasonNoRoom = 4;
    private const byte ReasonBadAmount = 5;

    /// <summary>Segundos que se espera la respuesta de un regalo antes de dejar dar otro.</summary>
    private const float PendingSeconds = 5f;

    private GameSession _session;
    private PartnerVitals _vitals;

    /// <summary>Hora (sin escala) en que quien regala pidió un regalo aún sin respuesta; 0 si no hay.</summary>
    private float _giftAskedAt;

    /// <summary>
    /// Regalos pedidos y aún sin respuesta, con los rosarios ya quitados. Es una lista y no uno solo porque pasados
    /// <see cref="PendingSeconds"/> se deja pedir otro aunque el anterior no haya contestado. La respuesta repite el
    /// destinatario y la cantidad tal cual, y dos apartados iguales son intercambiables: basta con buscar uno igual.
    /// </summary>
    private readonly List<(ushort Target, int Amount)> _escrow = new();

    /// <summary>Último resultado para el panel (dar, recibir o el motivo del rechazo).</summary>
    public string LastMessage {
        get => _lastMessage;
        private set {
            _lastMessage = value;
            MessageCount++;
        }
    }

    private string _lastMessage = string.Empty;

    /// <summary>Cuántos resultados hubo (para que el panel muestre cada uno aunque repita el texto).</summary>
    public int MessageCount { get; private set; }

    static RosaryGifts() {
        MessageRoutes.Register(GiftRequest, Route.Server, reliable: true);
        MessageRoutes.Register(GiftResult, Route.Server, reliable: true);
    }

    public void Attach(GameSession session, PartnerVitals vitals) {
        _session = session;
        _vitals = vitals;
        _giftAskedAt = 0f;
        _escrow.Clear();
        LastMessage = string.Empty;
        session.On(GiftRequest, OnRequest);
        session.On(GiftResult, OnResult);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(GiftRequest, null);
            _session.On(GiftResult, null);
        }

        // Lo apartado sin respuesta NO se devuelve: no se sabe si el anfitrión llegó a dárselo al otro (pudo mandar el
        // «recibido» y perderse solo la confirmación al cortarse), y devolverlo entonces crearía rosarios. Tampoco en
        // el propio anfitrión: su petición se atiende en el sitio, así que si sigue apartado es que su manejador falló
        // a medias y pudo haberlo dado ya. Solo se pierde si la partida se corta justo durante la ida y vuelta
        var lost = 0;
        foreach (var gift in _escrow) {
            lost += gift.Amount;
        }

        if (lost > 0) {
            Log.Warn($"Se sale con {_escrow.Count} regalo(s) de rosarios sin respuesta: {lost} rosarios apartados no se devuelven");
        }

        _escrow.Clear();
        _session = null;
        _vitals = null;
    }

    /// <summary>Máximo de rosarios que puede llevar Hornet (el mismo en todos los PC).</summary>
    public static int Cap {
        get {
            try {
                return GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money);
            } catch (Exception) {
                return 9999;
            }
        }
    }

    /// <summary>Pide dar <paramref name="amount"/> rosarios. Devuelve el error para el panel, o null si se envió.</summary>
    public string Give(ushort targetId, int amount) {
        if (_session == null || !_session.CanSend) {
            return Lang.T("No hay partida", "No game");
        }

        if (!HostSettings.RosaryGifts) {
            return Lang.T("El host no permite regalar rosarios", "The host doesn't allow rosary gifts");
        }

        var pd = PlayerData.instance;
        if (pd == null || amount <= 0) {
            return Lang.T("No tienes rosarios para dar", "You have no rosaries to give");
        }

        if (amount > pd.geo) {
            return Lang.F("Solo tienes {0} rosarios", "You only have {0} rosaries", pd.geo);
        }

        if (_giftAskedAt > 0f && Time.unscaledTime - _giftAskedAt < PendingSeconds) {
            return Lang.T("Espera a que llegue el regalo anterior", "Wait for the previous gift to arrive");
        }

        // Se quitan ya y quedan apartados hasta la respuesta: así nunca llega al otro algo que quien da ya no tiene (antes
        // se quitaban al confirmar, y si entretanto los gastaba se quitaba menos de lo que el otro recibía). Todo esto va
        // antes de Begin: en el anfitrión la petición se atiende dentro de End, y su respuesta ya busca lo apartado y
        // vuelve a poner la espera a 0; y no entre Begin y End, porque si quitarlos hiciera mandar otro mensaje se
        // descartaría este a medio escribir
        _escrow.Add((targetId, amount));
        ChangeGeo(-amount);
        _giftAskedAt = Time.unscaledTime;
        PacketWriter writer;
        try {
            writer = _session.Begin(GiftRequest);
        } catch (InvalidOperationException) {
            // Sin conexión con el host (Begin falla antes de enviar nada): no salió, así que se devuelve sin riesgo
            _giftAskedAt = 0f;
            Release(targetId, amount);
            ChangeGeo(amount);
            return Lang.T("No hay partida", "No game");
        }

        writer.WriteUShort(targetId);
        writer.WriteInt(amount);
        _session.End();
        return null;
    }

    /// <summary>Suma (o resta, si es negativo) rosarios como el juego: por Hornet si está, si no en los datos.</summary>
    private static void ChangeGeo(int amount) {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        if (pd == null || amount == 0) {
            return;
        }

        if (amount > 0) {
            if (hero != null) {
                hero.AddGeo(amount);
            } else {
                pd.AddGeo(amount);
            }
        } else if (hero != null) {
            hero.TakeGeo(-amount);
        } else {
            pd.TakeGeo(-amount);
        }
    }

    /// <summary>Quita de lo apartado un regalo con ese destinatario y esa cantidad. Devuelve si lo había.</summary>
    private bool Release(ushort targetId, int amount) {
        var index = _escrow.FindIndex(gift => gift.Target == targetId && gift.Amount == amount);
        if (index < 0) {
            return false;
        }

        _escrow.RemoveAt(index);
        return true;
    }

    // =====================================================================================================
    // Anfitrión
    // =====================================================================================================

    private void OnRequest(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        var targetId = reader.ReadUShort();
        var amount = reader.ReadInt();
        var reason = Check(from.Id, targetId, amount);
        if (reason != 0) {
            Log.Info($"Regalo de rosarios de {from.Id} a {targetId} rechazado (motivo {reason})");
            Deliver(from.Id, Refused, targetId, amount, reason);
            return;
        }

        Log.Info($"Regalo de {amount} rosarios de {from.Id} a {targetId}");
        Deliver(targetId, Received, from.Id, amount, 0);
        Deliver(from.Id, Sent, targetId, amount, 0);
    }

    private byte Check(ushort giverId, ushort targetId, int amount) {
        if (!HostSettings.RosaryGifts) {
            return ReasonNotAllowed;
        }

        if (targetId == giverId || !_session.TryGetPlayer(targetId, out _)) {
            return ReasonNoPartner;
        }

        if (amount <= 0 || amount > Cap) {
            return ReasonBadAmount;
        }

        // No se mira si quien da tiene esos rosarios: ya se los quitó al pedirlo (lo comprobó en su PC, con su cifra en
        // vivo). Sus vitales aquí van con retraso y pueden traer ya el descuento (los del propio anfitrión se leen en vivo
        // y lo traen siempre), así que esa comprobación rechazaba regalos buenos
        var target = _vitals?.Get(targetId);
        if (target == null || target.Rosaries + amount > Cap) {
            return ReasonNoRoom;
        }

        return 0;
    }

    /// <summary>Resultado para ese jugador (si es el propio anfitrión, se aplica aquí).</summary>
    private void Deliver(ushort playerId, byte kind, ushort otherId, int amount, byte reason) {
        if (playerId == _session.LocalId) {
            Apply(kind, otherId, amount, reason);
            return;
        }

        if (!_session.TryGetPlayer(playerId, out var player)) {
            return;
        }

        var writer = _session.BeginTo(player, GiftResult);
        writer.WriteByte(kind);
        writer.WriteUShort(otherId);
        writer.WriteInt(amount);
        writer.WriteByte(reason);
        _session.EndTo();
    }

    // =====================================================================================================
    // Cada jugador
    // =====================================================================================================

    private void OnResult(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.Id != GameSession.HostPlayerId || _session.IsHost) {
            return;
        }

        var kind = reader.ReadByte();
        var otherId = reader.ReadUShort();
        var amount = reader.ReadInt();
        var reason = reader.ReadByte();
        Apply(kind, otherId, amount, reason);
    }

    private void Apply(byte kind, ushort otherId, int amount, byte reason) {
        if (kind != Received) {
            _giftAskedAt = 0f;
        }

        var name = _session != null && _session.TryGetPlayer(otherId, out var other) ? other.Name : "?";
        var pd = PlayerData.instance;
        // La cantidad de un rechazo no se usa más que para buscar lo apartado igual (que ya se comprobó al pedirlo): si
        // se descartara aquí, lo apartado no volvería nunca
        if ((amount <= 0 || amount > Cap) && kind != Refused) {
            return;
        }

        switch (kind) {
            case Received: {
                if (pd == null) {
                    return;
                }

                var add = Math.Min(amount, Math.Max(0, Cap - pd.geo));
                ChangeGeo(add);
                LastMessage = Lang.F("{0} te dio {1} rosarios", "{0} gave you {1} rosaries", name, add);
                Notice.Info(LastMessage);
                Log.Info($"Recibidos {add} rosarios del jugador {otherId}");
                break;
            }
            case Sent: {
                if (pd == null) {
                    return;
                }

                // Ya se quitaron al pedirlo: solo se confirma. Sin apartado que case (no debería pasar: la respuesta
                // repite lo pedido) se quitan como antes, porque al otro ya le llegaron y si no se crearían rosarios
                if (!Release(otherId, amount)) {
                    var take = Math.Min(amount, pd.geo);
                    ChangeGeo(-take);
                    Log.Warn($"Confirmado un regalo de {amount} rosarios al jugador {otherId} sin apartar: se quitan {take} ahora");
                }

                LastMessage = Lang.F("Le diste {0} rosarios a {1}", "You gave {0} rosaries to {1}", amount, name);
                Log.Info($"Dados {amount} rosarios al jugador {otherId}");
                break;
            }
            default:
                // Rechazado: se devuelve lo apartado (al otro no le llegó nada). Lo que no quepa por haber recogido
                // rosarios entretanto hasta el máximo se pierde, igual que al recogerlos
                if (pd != null && Release(otherId, amount)) {
                    var refund = Math.Min(amount, Math.Max(0, Cap - pd.geo));
                    ChangeGeo(refund);
                    Log.Info($"Regalo de {amount} rosarios al jugador {otherId} rechazado (motivo {reason}): se devuelven {refund}");
                }

                LastMessage = reason switch {
                    ReasonNotAllowed => Lang.T("El host no permite regalar rosarios", "The host doesn't allow rosary gifts"),
                    ReasonNotEnough => Lang.T("No tienes tantos rosarios", "You don't have that many rosaries"),
                    ReasonNoRoom => Lang.F("A {0} no le caben tantos rosarios", "{0} can't carry that many rosaries", name),
                    ReasonNoPartner => Lang.T("Ese compañero ya no está", "That partner is gone"),
                    _ => Lang.T("No se pudo dar los rosarios", "Couldn't give the rosaries")
                };
                break;
        }
    }
}
