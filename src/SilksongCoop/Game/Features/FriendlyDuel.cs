using System;
using GlobalEnums;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Duelo amistoso (audit §16, como el de NieR): dos jugadores que lo aceptan pueden herirse entre ellos sin que cambie nada
/// de la partida. Se reta desde Pausa › Multijugador › Compañeros y el retado acepta allí mismo (el reto caduca a los
/// <see cref="InviteSeconds"/> s).
/// <para>
/// Mientras dura, en el PC de cada uno la marioneta del rival lleva un blanco (collider en la capa de los enemigos con un
/// <c>IHitResponder</c>): los ataques de Hornet la golpean como a un enemigo, y cada golpe le llega al rival como el de un
/// enemigo, de una máscara. Nadie cae ni muere por el duelo: el golpe que lo dejaría a cero termina el duelo (pierde él) y
/// al acabar cada uno recupera la vida que le quitó el duelo. También acaba si se separan (otra sala o más de
/// <see cref="MaxDistance"/> u), si uno se va, si cae por otra cosa o si cualquiera lo termina desde el menú.
/// </para>
/// <para>Lo que llega se valida: solo cuenta lo que va dirigido a este jugador y viene de su rival (o de quien lo retó).</para>
/// </summary>
internal sealed class FriendlyDuel {
    /// <summary>Retar, aceptar, rechazar o terminar (jugador → todos, fiable; solo cuenta para el destinatario).</summary>
    public const MessageType Message = (MessageType) 99;

    /// <summary>Un golpe del duelo (atacante → todos, fiable; solo cuenta para el rival).</summary>
    public const MessageType HitMessage = (MessageType) 100;

    public const float InviteSeconds = 30f;
    public const float MaxDistance = 45f;

    private const byte Invite = 0;
    private const byte Accept = 1;
    private const byte Decline = 2;
    private const byte End = 3;

    private const byte EndCancelled = 0;
    private const byte EndLost = 1;
    private const byte EndFar = 2;
    private const byte EndGone = 3;

    /// <summary>Como mucho un golpe cada tanto (el juego ya da invulnerabilidad tras un golpe; esto frena la red).</summary>
    private const float HitCooldown = 0.35f;

    /// <summary>Tiempo en otra sala antes de dar el duelo por acabado (cruzar una puerta juntos no lo termina).</summary>
    private const float ApartSeconds = 3f;

    private GameSession _session;
    private PlayerSync _players;
    private ushort _opponent;
    private ushort _inviter;
    private float _inviterAt;
    private ushort _invited;
    private float _invitedAt;
    private int _taken;
    private float _apartSince = -1f;
    private float _lastHitSent;
    private float _lastHitTaken;
    private GameObject _target;

    static FriendlyDuel() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
        MessageRoutes.Register(HitMessage, Route.Everyone, reliable: true);
    }

    public static FriendlyDuel Active { get; private set; }

    public ushort Opponent => _opponent;

    /// <summary>Quién retó a este jugador (sin contestar todavía), o 0.</summary>
    public ushort Inviter => _inviter != 0 && Time.unscaledTime - _inviterAt < InviteSeconds ? _inviter : (ushort) 0;

    /// <summary>A quién retó este jugador (sin respuesta todavía), o 0.</summary>
    public ushort Invited => _invited != 0 && Time.unscaledTime - _invitedAt < InviteSeconds ? _invited : (ushort) 0;

    public int HitsLanded { get; private set; }
    public int HitsTaken { get; private set; }

    public void Attach(GameSession session, PlayerSync players) {
        _session = session;
        _players = players;
        Active = this;
        Reset();
        session.On(Message, OnMessage);
        session.On(HitMessage, OnHit);
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.On(HitMessage, null);
            _session.PlayerLeft -= OnPlayerLeft;
        }

        Finish(null);
        _session = null;
        if (Active == this) {
            Active = null;
        }
    }

    private void Reset() {
        _opponent = _inviter = _invited = 0;
        _taken = 0;
        _apartSince = -1f;
        HitsLanded = HitsTaken = 0;
        DestroyTarget();
    }

    // =====================================================================================================
    // Desde el menú
    // =====================================================================================================

    /// <summary>
    /// El botón del duelo de un compañero: retarlo, aceptar su reto o terminar el duelo con él. Devuelve el error para
    /// mostrar, o null.
    /// </summary>
    public string Press(ushort partner) {
        if (_session == null || !_session.CanSend || !_session.TryGetPlayer(partner, out var player) || player.IsLocal) {
            return Lang.T("No se puede: no hay partida", "Not possible: no game");
        }

        if (_opponent == partner) {
            Send(partner, End, EndCancelled);
            Finish(Lang.F("Terminaste el duelo con {0}", "You ended the duel with {0}", NameOf(partner)));
            return null;
        }

        if (_opponent != 0) {
            return Lang.T("Ya estás en un duelo", "You're already in a duel");
        }

        if (Inviter == partner) {
            if (!Together(partner, out var why)) {
                return why;
            }

            Send(partner, Accept, 0);
            Begin(partner);
            return null;
        }

        if (Invited == partner) {
            return Lang.T("Ya lo retaste: espera su respuesta", "You already challenged them: wait for their answer");
        }

        if (!Together(partner, out var reason)) {
            return reason;
        }

        _invited = partner;
        _invitedAt = Time.unscaledTime;
        Send(partner, Invite, 0);
        Notice.Show(Lang.F("Retaste a {0} a un duelo", "You challenged {0} to a duel", NameOf(partner)), 3f);
        return null;
    }

    /// <summary>Rechaza el reto pendiente (orden de diagnóstico).</summary>
    public string DeclineInvite() {
        var inviter = Inviter;
        if (inviter == 0) {
            return "sin reto";
        }

        Send(inviter, Decline, 0);
        _inviter = 0;
        return null;
    }

    /// <summary>El texto del botón del duelo de un compañero.</summary>
    public string ButtonText(ushort partner) =>
        _opponent == partner ? Lang.T("Terminar duelo", "End duel")
        : Inviter == partner ? Lang.T("Aceptar duelo", "Accept duel")
        : Invited == partner ? Lang.T("Retado…", "Challenged…")
        : Lang.T("Duelo", "Duel");

    /// <summary>Los dos en la misma sala, en pie y no demasiado lejos.</summary>
    private bool Together(ushort partner, out string why) {
        why = null;
        if (!_session.TryGetPlayer(partner, out var player) || player.Scene != CoopRunner.CurrentScene() ||
            CoopRunner.CurrentScene().Length == 0) {
            why = Lang.T("Tiene que estar en tu sala", "They must be in your room");
        } else if (Revive.LocalDowned || CoopRunner.Instance?.Revive.IsDowned(partner) == true) {
            why = Lang.T("No con alguien caído", "Not with someone downed");
        } else if (Distance(partner) > MaxDistance) {
            why = Lang.T("Está demasiado lejos", "They're too far away");
        }

        return why == null;
    }

    private float Distance(ushort partner) {
        var hero = HeroController.instance;
        return hero != null && _players != null && _players.TryGetAvatarPosition(partner, out var at)
            ? Vector2.Distance(hero.transform.position, at)
            : float.MaxValue;
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    private void Send(ushort to, byte action, byte reason) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteUShort(to);
        writer.WriteByte(action);
        writer.WriteByte(reason);
        _session.End();
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var to = reader.ReadUShort();
        var action = reader.ReadByte();
        var reason = reader.ReadByte();
        if (from == null || from.IsLocal || _session == null || to != _session.LocalId || action > End) {
            return;
        }

        var name = NameOf(from.Id);
        switch (action) {
            case Invite:
                if (_opponent != 0) {
                    Send(from.Id, Decline, 0);
                    return;
                }

                _inviter = from.Id;
                _inviterAt = Time.unscaledTime;
                Log.Info($"Duelo: {name} reta a este jugador");
                Notice.Show(Lang.F("{0} te reta a un duelo: acéptalo en Pausa › Multijugador › Compañeros",
                    "{0} challenges you to a duel: accept it in Pause › Multiplayer › Partners", name), 6f);
                break;
            case Accept:
                // Solo vale si este jugador lo retó y el reto sigue en pie
                if (Invited == from.Id && _opponent == 0) {
                    Begin(from.Id);
                } else {
                    Send(from.Id, End, EndCancelled);
                }

                break;
            case Decline:
                if (_invited == from.Id) {
                    _invited = 0;
                    Notice.Show(Lang.F("{0} no aceptó el duelo", "{0} declined the duel", name), 3f);
                }

                break;
            default:
                if (_opponent == from.Id) {
                    Finish(reason == EndLost ? Lang.F("¡Ganaste el duelo a {0}!", "You won the duel against {0}!", name)
                        : reason == EndFar ? Lang.F("Duelo con {0} terminado: se separaron", "Duel with {0} over: you split up", name)
                        : Lang.F("{0} terminó el duelo", "{0} ended the duel", name));
                } else if (_invited == from.Id) {
                    _invited = 0;
                }

                break;
        }
    }

    private void Begin(ushort partner) {
        _opponent = partner;
        _inviter = _invited = 0;
        _taken = 0;
        _apartSince = -1f;
        HitsLanded = HitsTaken = 0;
        Log.Info($"Duelo: empieza con {NameOf(partner)} ({partner})");
        Notice.Show(Lang.F("Duelo con {0}: ¡en guardia!", "Duel with {0}: en garde!", NameOf(partner)), 3f);
    }

    /// <summary>Acaba el duelo en este PC: quita el blanco y devuelve la vida que quitó el duelo.</summary>
    private void Finish(string notice) {
        var had = _opponent != 0;
        var taken = _taken;
        var hero = HeroController.instance;
        Reset();
        if (!had) {
            return;
        }

        if (taken > 0 && hero != null && PlayerData.instance != null && !hero.cState.dead) {
            hero.AddHealth(taken);
        }

        Log.Info($"Duelo: termina ({notice ?? "sin aviso"}); vida devuelta {taken}");
        if (notice != null) {
            Notice.Show(notice, 4f);
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (player.Id == _opponent) {
            Finish(Lang.F("{0} se fue: duelo terminado", "{0} left: duel over", player.Name));
        }

        if (player.Id == _inviter) {
            _inviter = 0;
        }

        if (player.Id == _invited) {
            _invited = 0;
        }
    }

    // =====================================================================================================
    // Golpes
    // =====================================================================================================

    /// <summary>Un ataque de Hornet alcanzó el blanco del rival: se le manda el golpe.</summary>
    internal bool LandHit(in HitInstance hit, Vector3 targetPosition) {
        if (_opponent == 0 || _session == null || !_session.CanSend || hit.DamageDealt <= 0 && !hit.CanWeakHit) {
            return false;
        }

        var now = Time.unscaledTime;
        if (now - _lastHitSent < HitCooldown) {
            return true;
        }

        _lastHitSent = now;
        var hero = HeroController.instance;
        // Desde dónde le llega: si Hornet está a su izquierda, el golpe entra por la izquierda y lo empuja a la derecha
        var side = hero != null && hero.transform.position.x < targetPosition.x ? CollisionSide.left : CollisionSide.right;
        var writer = _session.Begin(HitMessage);
        writer.WriteUShort(_opponent);
        writer.WriteByte((byte) side);
        _session.End();
        HitsLanded++;
        return true;
    }

    private void OnHit(SessionPlayer from, PacketReader reader) {
        var to = reader.ReadUShort();
        var sideByte = reader.ReadByte();
        if (from == null || from.IsLocal || _session == null || to != _session.LocalId || from.Id != _opponent) {
            return;
        }

        var now = Time.unscaledTime;
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        if (now - _lastHitTaken < HitCooldown * 0.5f || hero == null || pd == null || hero.cState.dead || Revive.LocalDowned) {
            return;
        }

        _lastHitTaken = now;
        var side = sideByte == (byte) CollisionSide.left ? CollisionSide.left : CollisionSide.right;
        if (pd.health <= 1) {
            // Este golpe lo dejaría a cero: pierde el duelo (sin caer)
            Send(from.Id, End, EndLost);
            Finish(Lang.F("{0} te ganó el duelo", "{0} won the duel", NameOf(from.Id)));
            return;
        }

        // El golpe viene del cuerpo del rival tal como se ve en este PC (el juego mira su posición y su capa)
        var source = _players?.AvatarBody(from.Id) ?? hero.gameObject;
        var before = pd.health;
        hero.TakeDamage(source, side, 1, HazardType.ENEMY);
        var lost = Mathf.Max(0, before - pd.health);
        _taken += lost;
        if (lost > 0) {
            HitsTaken++;
        }
    }

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    public void Update() {
        if (_session == null) {
            return;
        }

        if (_inviter != 0 && Inviter == 0) {
            _inviter = 0;
        }

        if (_invited != 0 && Invited == 0) {
            _invited = 0;
        }

        if (_opponent == 0) {
            return;
        }

        if (!_session.TryGetPlayer(_opponent, out var player)) {
            Finish(Lang.T("Duelo terminado: el rival ya no está", "Duel over: your opponent is gone"));
            return;
        }

        // Caer por otra cosa (un enemigo, el vacío) termina el duelo sin ganador
        if (Revive.LocalDowned || HeroController.instance is { cState.dead: true }) {
            Send(_opponent, End, EndCancelled);
            Finish(Lang.T("Duelo terminado", "Duel over"));
            return;
        }

        var scene = CoopRunner.CurrentScene();
        var apart = player.Scene != scene || scene.Length == 0 || Distance(_opponent) > MaxDistance;
        if (!apart) {
            _apartSince = -1f;
            EnsureTarget();
            return;
        }

        DestroyTarget();
        if (_apartSince < 0f) {
            _apartSince = Time.unscaledTime;
        } else if (Time.unscaledTime - _apartSince > ApartSeconds) {
            Send(_opponent, End, EndFar);
            Finish(Lang.F("Duelo con {0} terminado: se separaron", "Duel with {0} over: you split up", NameOf(_opponent)));
        }
    }

    /// <summary>El blanco en la marioneta del rival (se rehace si la marioneta cambió, p. ej. tras cambiar de sala).</summary>
    private void EnsureTarget() {
        var body = _players?.AvatarBody(_opponent);
        if (body == null) {
            DestroyTarget();
            return;
        }

        if (_target != null && _target.transform.parent == body.transform) {
            return;
        }

        DestroyTarget();
        _target = new GameObject("SilksongCoop blanco del duelo") { layer = 11 };
        _target.transform.SetParent(body.transform, false);
        var scale = body.transform.lossyScale;
        var box = _target.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        // Más o menos el tamaño de Hornet, en unidades del mundo sea cual sea la escala de la marioneta
        box.size = new Vector2(0.9f / Mathf.Max(0.01f, Mathf.Abs(scale.x)), 1.6f / Mathf.Max(0.01f, Mathf.Abs(scale.y)));
        var body2D = _target.AddComponent<Rigidbody2D>();
        body2D.bodyType = RigidbodyType2D.Kinematic;
        body2D.simulated = true;
        _target.AddComponent<DuelTarget>();
    }

    private void DestroyTarget() {
        if (_target != null) {
            Object.Destroy(_target);
        }

        _target = null;
    }

    private string NameOf(ushort id) =>
        _session != null && _session.TryGetPlayer(id, out var player) && player.Name.Length > 0
            ? player.Name
            : Lang.F("jugador {0}", "player {0}", id);

    public string Describe() =>
        $"duelo[rival={_opponent} retó={Inviter} retado={Invited} dados={HitsLanded} recibidos={HitsTaken} vida-quitada={_taken} " +
        $"blanco={(_target != null ? _target.transform.position.ToString("F1") : "-")} contactos={DuelTarget.Contacts} " +
        $"golpes={DuelTarget.Hits} último={DuelTarget.LastContact}]";
}

/// <summary>El blanco del duelo en la marioneta del rival: recibe los ataques de Hornet como un enemigo.</summary>
internal sealed class DuelTarget : MonoBehaviour, IHitResponder {
    /// <summary>Diagnóstico: colliders que tocaron el blanco, golpes que le llegaron y lo último que lo tocó.</summary>
    public static int Contacts;

    public static int Hits;
    public static string LastContact = "-";

    private void OnTriggerEnter2D(Collider2D other) {
        Contacts++;
        LastContact = $"{other.name}/{other.gameObject.layer}";
    }

    public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
        Hits++;
        LastContact = $"golpe {damageInstance.AttackType} {damageInstance.DamageDealt} héroe={damageInstance.IsHeroDamage}";
        try {
            var duel = FriendlyDuel.Active;
            if (duel == null || !damageInstance.IsHeroDamage) {
                return IHitResponder.Response.None;
            }

            return duel.LandHit(damageInstance, transform.position) ? IHitResponder.Response.GenericHit : IHitResponder.Response.None;
        } catch (Exception e) {
            Log.Error("Duelo: un golpe al rival", e);
            return IHitResponder.Response.None;
        }
    }
}
