using System;
using System.Collections.Generic;
using UnityEngine;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Regalar rosarios a un compañero desde el panel «Multijugador». Lo valida el anfitrión: que el ajuste lo permita, que
/// quien da tenga esos rosarios y que al otro le quepan (el juego tiene un máximo y lo que pase de él se perdería). Si
/// vale, al que recibe le llegan sumados como al recogerlos y al que da se le quitan; si no, se le dice por qué.
/// <para>Quien da aparta los rosarios en el momento de pedir (se le quitan ya), de modo que gastarlos entre el pedido y la
/// respuesta no crea rosarios: al confirmarse el regalo ya están quitados, y si el anfitrión lo rechaza se le devuelven.
/// Si la sesión se corta con un regalo sin respuesta no se devuelven (no se sabe si llegaron al otro): es preferible perder
/// los apartados que crear rosarios de la nada.</para>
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
    private const byte ReasonNotEnough = 3;
    private const byte ReasonNoRoom = 4;
    private const byte ReasonBadAmount = 5;

    /// <summary>Segundos que se espera la respuesta de un regalo antes de dejar dar otro.</summary>
    private const float PendingSeconds = 5f;

    /// <summary>Anfitrión: segundos que se resta lo aprobado, hasta que llegan los vitales ya descontados del que regala.</summary>
    private const float ApprovedSeconds = 2f;

    private GameSession _session;
    private PartnerVitals _vitals;

    /// <summary>Hora (sin escala) en que quien regala pidió un regalo aún sin respuesta; 0 si no hay.</summary>
    private float _giftAskedAt;

    /// <summary>Rosarios que quien regala ya se quitó y cuya respuesta del anfitrión aún no llegó.</summary>
    private int _reserved;

    /// <summary>Anfitrión: lo aprobado por jugador y hasta cuándo, porque sus vitales aún no reflejan el descuento.</summary>
    private readonly Dictionary<ushort, (int Amount, float Until)> _approved = new();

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
        _reserved = 0;
        _approved.Clear();
        LastMessage = string.Empty;
        session.On(GiftRequest, OnRequest);
        session.On(GiftResult, OnResult);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(GiftRequest, null);
            _session.On(GiftResult, null);
        }

        if (_reserved > 0) {
            Log.Warn($"Regalo de rosarios sin respuesta al cortarse la sesión: {_reserved} apartados no se devuelven (no se sabe si llegaron)");
            _reserved = 0;
        }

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

        _giftAskedAt = Time.unscaledTime;
        // Se quitan ya: lo que se gaste mientras llega la respuesta no puede dejar al otro con rosarios que aquí siguen
        var before = pd.geo;
        var hero = HeroController.instance;
        if (hero != null) {
            hero.TakeGeo(amount);
        } else {
            pd.TakeGeo(amount);
        }

        _reserved += amount;
        var writer = _session.Begin(GiftRequest);
        writer.WriteUShort(targetId);
        writer.WriteInt(amount);
        // Campo opcional al final (un anfitrión antiguo lo ignora y usa sus vitales): los rosarios que tenía antes de apartar
        writer.WriteInt(before);
        _session.End();
        return null;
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
        // Quien da ya los apartó y dice cuántos tenía; un cliente antiguo no lo manda y se comprueba con sus vitales
        int? before = reader.Remaining >= 4 ? reader.ReadInt() : null;
        var reason = Check(from.Id, targetId, amount, before);
        if (reason != 0) {
            Log.Info($"Regalo de rosarios de {from.Id} a {targetId} rechazado (motivo {reason})");
            Deliver(from.Id, Refused, targetId, amount, reason);
            return;
        }

        // Los vitales del propio anfitrión se leen en vivo: solo se descuenta lo aprobado a los demás
        if (from.Id != _session.LocalId && before == null) {
            _approved.TryGetValue(from.Id, out var previous);
            var now = Time.unscaledTime;
            _approved[from.Id] = ((previous.Until > now ? previous.Amount : 0) + amount, now + ApprovedSeconds);
        }

        Log.Info($"Regalo de {amount} rosarios de {from.Id} a {targetId}");
        Deliver(targetId, Received, from.Id, amount, 0);
        Deliver(from.Id, Sent, targetId, amount, 0);
    }

    private byte Check(ushort giverId, ushort targetId, int amount, int? before) {
        if (!HostSettings.RosaryGifts) {
            return ReasonNotAllowed;
        }

        if (targetId == giverId || !_session.TryGetPlayer(targetId, out _)) {
            return ReasonNoPartner;
        }

        if (amount <= 0 || amount > Cap) {
            return ReasonBadAmount;
        }

        if (before != null) {
            // Ya los quitó él: sus vitales aún pueden llevar el valor de antes o el de después, así que no sirven para esto
            if (before.Value < amount || before.Value > Cap) {
                return ReasonNotEnough;
            }
        } else {
            var giver = _vitals?.Get(giverId);
            var committed = _approved.TryGetValue(giverId, out var pending) && pending.Until > Time.unscaledTime ? pending.Amount : 0;
            if (giver == null || giver.Rosaries - committed < amount) {
                return ReasonNotEnough;
            }
        }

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
        var hero = HeroController.instance;
        if (amount <= 0 || amount > Cap) {
            return;
        }

        switch (kind) {
            case Received: {
                if (pd == null) {
                    return;
                }

                var add = Math.Min(amount, Math.Max(0, Cap - pd.geo));
                if (hero != null) {
                    hero.AddGeo(add);
                } else {
                    pd.AddGeo(add);
                }

                LastMessage = Lang.F("{0} te dio {1} rosarios", "{0} gave you {1} rosaries", name, add);
                Notice.Info(LastMessage);
                Log.Info($"Recibidos {add} rosarios del jugador {otherId}");
                break;
            }
            case Sent: {
                if (pd == null) {
                    return;
                }

                // Los rosarios ya se quitaron al pedirlo: aquí solo se confirma
                _reserved = Math.Max(0, _reserved - amount);
                LastMessage = Lang.F("Le diste {0} rosarios a {1}", "You gave {0} rosaries to {1}", amount, name);
                Log.Info($"Dados {amount} rosarios al jugador {otherId}");
                break;
            }
            default:
                if (_reserved > 0) {
                    // Rechazado: los que se quitaron al pedirlo vuelven
                    var back = Math.Min(amount, _reserved);
                    _reserved -= back;
                    if (hero != null) {
                        hero.AddGeo(back);
                    } else {
                        pd?.AddGeo(back);
                    }

                    Log.Info($"Regalo de {amount} rosarios rechazado (motivo {reason}): se devuelven {back}");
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
