using System.Collections.Generic;
using GlobalEnums;
using SilksongCoop.Net;
using SilksongCoop.Session;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Cómo está cada jugador: vida (y la azul), seda, rosarios, zona del mapa y si está en pausa, muerto o sin poder jugar
/// (cambiando de sala, en una escena). Cada uno envía lo suyo a todos cuando cambia (como mucho 4 veces por segundo) y
/// cada 3 s aunque no cambie. Lo usan el panel «Multijugador» y el anfitrión para validar regalos.
/// </summary>
internal sealed class PartnerVitals {
    /// <summary>Estado de un jugador (jugador → todos).</summary>
    public const MessageType Message = (MessageType) 45;

    private const float CheckSeconds = 0.25f;
    private const float ResendSeconds = 3f;

    public const byte FlagPaused = 1;
    public const byte FlagDead = 2;
    public const byte FlagBusy = 4;
    public const byte FlagAtBench = 8;

    public sealed class Entry {
        public int Health;
        public int MaxHealth;
        public int Blue;
        public int Silk;
        public int SilkMax;
        public int Rosaries;
        public ushort Zone;
        public byte Flags;

        public bool Paused => (Flags & FlagPaused) != 0;
        public bool Dead => (Flags & FlagDead) != 0;
        public bool Busy => (Flags & FlagBusy) != 0;
        public bool AtBench => (Flags & FlagAtBench) != 0;

        public bool SameAs(Entry other) => Health == other.Health && MaxHealth == other.MaxHealth && Blue == other.Blue &&
                                           Silk == other.Silk && SilkMax == other.SilkMax && Rosaries == other.Rosaries &&
                                           Zone == other.Zone && Flags == other.Flags;

        public void CopyFrom(Entry other) {
            Health = other.Health;
            MaxHealth = other.MaxHealth;
            Blue = other.Blue;
            Silk = other.Silk;
            SilkMax = other.SilkMax;
            Rosaries = other.Rosaries;
            Zone = other.Zone;
            Flags = other.Flags;
        }
    }

    private readonly Dictionary<ushort, Entry> _entries = new();
    private readonly Entry _local = new();
    private readonly Entry _lastSent = new();
    private GameSession _session;
    private float _nextCheck;
    private float _nextResend;
    private bool _hasSent;
    private static float _nextBenchLook;
    private static bool _onBench;

    private static readonly HarmonyLib.AccessTools.FieldRef<RestBenchHelper, bool> HeroOnBench =
        HarmonyLib.AccessTools.FieldRefAccess<RestBenchHelper, bool>("heroOnBench");

    /// <summary>
    /// Si algún banco de la sala tiene a la heroína sentada. Solo se busca cuando atBench y la falta de mando lo
    /// sugieren, y como mucho una vez por segundo.
    /// </summary>
    private static bool SittingOnBench() {
        if (Time.unscaledTime < _nextBenchLook) {
            return _onBench;
        }

        _nextBenchLook = Time.unscaledTime + 1f;
        _onBench = false;
        foreach (var bench in Object.FindObjectsByType<RestBenchHelper>(FindObjectsSortMode.None)) {
            if (bench != null && HeroOnBench(bench)) {
                _onBench = true;
                break;
            }
        }

        return _onBench;
    }

    static PartnerVitals() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public void Attach(GameSession session) {
        _session = session;
        _entries.Clear();
        _hasSent = false;
        session.On(Message, OnVitals);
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
        _entries.Clear();
    }

    /// <summary>Lo último que se sabe de ese jugador (el local, leído ahora), o null.</summary>
    public Entry Get(ushort id) {
        if (_session != null && id == _session.LocalId) {
            Read(_local);
            return _local;
        }

        return _entries.TryGetValue(id, out var entry) ? entry : null;
    }

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        if (_session == null || !_session.CanSend || Time.unscaledTime < _nextCheck) {
            return;
        }

        _nextCheck = Time.unscaledTime + CheckSeconds;
        Read(_local);
        if (_hasSent && _local.SameAs(_lastSent) && Time.unscaledTime < _nextResend) {
            return;
        }

        _lastSent.CopyFrom(_local);
        _hasSent = true;
        _nextResend = Time.unscaledTime + ResendSeconds;
        var writer = _session.Begin(Message);
        writer.WriteByte((byte) Mathf.Clamp(_local.Health, 0, 255));
        writer.WriteByte((byte) Mathf.Clamp(_local.MaxHealth, 0, 255));
        writer.WriteByte((byte) Mathf.Clamp(_local.Blue, 0, 255));
        writer.WriteByte((byte) Mathf.Clamp(_local.Silk, 0, 255));
        writer.WriteByte((byte) Mathf.Clamp(_local.SilkMax, 0, 255));
        writer.WriteInt(Mathf.Max(0, _local.Rosaries));
        writer.WriteUShort(_local.Zone);
        writer.WriteByte(_local.Flags);
        _session.End();
    }

    private static void Read(Entry entry) {
        var pd = PlayerData.instance;
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        if (pd == null) {
            entry.Flags = FlagBusy;
            return;
        }

        entry.Health = pd.health;
        entry.MaxHealth = pd.maxHealth;
        entry.Blue = pd.healthBlue;
        entry.Silk = pd.silk;
        entry.SilkMax = pd.silkMax;
        entry.Rosaries = pd.geo;
        entry.Zone = gm != null ? (ushort) gm.GetCurrentMapZoneEnum() : (ushort) 0;
        byte flags = 0;
        if (gm != null && gm.isPaused) {
            flags |= FlagPaused;
        }

        if (hero != null && hero.cState.dead) {
            flags |= FlagDead;
        }

        // Caída (la vida real es 1 para que nada la vea en 0): para los demás está a 0 y caída
        if (Revive.LocalDowned) {
            flags |= FlagDead;
            entry.Health = 0;
            entry.Blue = 0;
        }

        if (hero == null || gm == null || CoopRunner.CurrentScene().Length == 0 || gm.GameState == GameState.CUTSCENE) {
            flags |= FlagBusy;
        }

        // atBench solo no basta: el juego lo deja puesto al salir del banco sin levantarse (la secuencia de la maldición,
        // un viaje, cargar la partida) y los demás veían «en un banco» mientras peleaba o hablaba (una charla también
        // quita el mando). Sentada de verdad es atBench, sin mando y con un banco de la sala que la tiene sentada
        if (pd.atBench && hero != null && hero.controlReqlinquished && SittingOnBench()) {
            flags |= FlagAtBench;
        }

        entry.Flags = flags;
    }

    private void OnVitals(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        if (!_entries.TryGetValue(from.Id, out var entry)) {
            entry = new Entry();
            _entries[from.Id] = entry;
        }

        entry.Health = reader.ReadByte();
        entry.MaxHealth = reader.ReadByte();
        entry.Blue = reader.ReadByte();
        entry.Silk = reader.ReadByte();
        entry.SilkMax = reader.ReadByte();
        // Lo que llega se acota: un número enorme o negativo no debe pasar a los regalos ni al panel
        entry.Rosaries = Mathf.Clamp(reader.ReadInt(), 0, 1_000_000);
        entry.Zone = reader.ReadUShort();
        entry.Flags = reader.ReadByte();
    }

    private void OnPlayerJoined(SessionPlayer player) {
        // El que entra no sabe nada de los demás: se reenvía lo propio en la siguiente comprobación
        if (!player.IsLocal) {
            _hasSent = false;
        }
    }

    private void OnPlayerLeft(SessionPlayer player) => _entries.Remove(player.Id);
}
