using System.Collections.Generic;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Color de la capa: cada jugador elige uno en Pausa › Multijugador › Compañeros (ajuste de este PC) y los demás lo ven en
/// su marioneta. Usa el giro de tono que ya trae el sombreado de Hornet (palabra clave <c>CAN_HUESHIFT</c> y
/// <c>_HueShift</c>, de -1 a 1, una vuelta entera): blanco, negro y grises no tienen tono, así que solo cambia el rojo de
/// la capa, sin copiar texturas ni sombreados propios. Se pone con la API de tk2d, que lo conserva al cambiar de sprite, y
/// se repite cada segundo por si algo del juego lo apaga. Cada uno manda su color a todos al entrar, al cambiarlo y a
/// quien entra después.
/// </summary>
internal sealed class CapeColor {
    /// <summary>El color de la capa de un jugador (jugador → todos): índice en <see cref="Colors"/>.</summary>
    public const MessageType Message = (MessageType) 82;

    private const string Keyword = "CAN_HUESHIFT";
    private const float ReapplySeconds = 1f;
    private static readonly int HueShiftId = Shader.PropertyToID("_HueShift");

    /// <summary>Colores con nombre (el 0 es el rojo de siempre, sin giro). El giro va de -1 a 1 sobre el rojo de la capa.</summary>
    private static readonly (string Es, string En, float Hue)[] Colors = {
        ("Original (rojo)", "Original (red)", 0f),
        ("Naranja", "Orange", 0.09f),
        ("Amarillo", "Yellow", 0.16f),
        ("Verde", "Green", 0.33f),
        ("Turquesa", "Teal", 0.48f),
        ("Azul", "Blue", 0.6f),
        ("Morado", "Purple", 0.74f),
        ("Rosa", "Pink", 0.88f)
    };

    private sealed class Applied {
        public tk2dSprite Sprite;
        public int Color;
    }

    private readonly Dictionary<ushort, int> _remote = new();
    private readonly Dictionary<ushort, Applied> _applied = new();
    private readonly Applied _local = new();
    private GameSession _session;
    private PlayerSync _players;
    private int _sentColor = -1;
    private float _nextReapply;

    static CapeColor() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static int Count => Colors.Length;

    public static int Current => Valid(Settings.Current.CapeColor) ? Settings.Current.CapeColor : 0;

    public static string Name(int color) => Valid(color) ? Lang.T(Colors[color].Es, Colors[color].En) : string.Empty;

    private static bool Valid(int color) => color >= 0 && color < Colors.Length;

    /// <summary>Pasa al siguiente color y lo guarda (el envío y el cambio en Hornet van en el siguiente frame).</summary>
    public static void Next() {
        Settings.Current.CapeColor = (Current + 1) % Colors.Length;
        Settings.Save();
        Log.Info($"Color de la capa: {Colors[Settings.Current.CapeColor].Es}");
    }

    /// <summary>Vuelve al color original del juego (el rojo, sin giro) y lo guarda.</summary>
    public static void Reset() {
        if (Settings.Current.CapeColor == 0) {
            return;
        }

        Settings.Current.CapeColor = 0;
        Settings.Save();
        Log.Info("Color de la capa: el original");
    }

    public void Attach(GameSession session, PlayerSync players) {
        _session = session;
        _players = players;
        _remote.Clear();
        _applied.Clear();
        _sentColor = -1;
        session.On(Message, OnColor);
        session.PlayerJoined += OnPlayerJoined;
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
        }

        // Fuera de la partida, Hornet vuelve a su rojo
        Apply(_local, _local.Sprite, 0, true);
        _session = null;
        _players = null;
        _remote.Clear();
        _applied.Clear();
    }

    /// <summary>Llamar cada frame, después de que las marionetas se dibujen.</summary>
    public void LateUpdate() {
        if (_session == null) {
            return;
        }

        var local = Current;
        if (_session.CanSend && local != _sentColor) {
            var writer = _session.Begin(Message);
            writer.WriteByte((byte) local);
            _session.End();
            _sentColor = local;
        }

        var force = Time.unscaledTime >= _nextReapply;
        if (force) {
            _nextReapply = Time.unscaledTime + ReapplySeconds;
        }

        var hero = HeroController.instance;
        Apply(_local, hero != null ? hero.GetComponent<tk2dSprite>() : null, local, force);
        foreach (var player in _session.Players) {
            if (player.IsLocal) {
                continue;
            }

            if (!_applied.TryGetValue(player.Id, out var applied)) {
                applied = new Applied();
                _applied[player.Id] = applied;
            }

            Apply(applied, _players?.AvatarSprite(player.Id), _remote.TryGetValue(player.Id, out var color) ? color : 0, force);
        }
    }

    /// <summary>
    /// Pone el color en el sprite si cambió el sprite o el color, o si toca repetirlo. El rojo solo apaga el giro si lo
    /// había encendido el mod en ese sprite.
    /// </summary>
    private static void Apply(Applied applied, tk2dSprite sprite, int color, bool force) {
        if (sprite == null) {
            applied.Sprite = null;
            return;
        }

        var same = applied.Sprite == sprite;
        if (same && applied.Color == color && !force) {
            return;
        }

        if (color == 0) {
            if (same && applied.Color != 0) {
                sprite.DisableKeyword(Keyword);
            }
        } else {
            sprite.EnableKeyword(Keyword);
            sprite.SetFloat(HueShiftId, Colors[color].Hue);
        }

        applied.Sprite = sprite;
        applied.Color = color;
    }

    private void OnColor(SessionPlayer from, PacketReader reader) {
        var color = reader.ReadByte();
        if (from == null || from.IsLocal) {
            return;
        }

        if (!Valid(color)) {
            Log.Warn($"Color de capa desconocido ({color}) del jugador {from.Id}: se queda en rojo");
            color = 0;
        }

        if (!_remote.TryGetValue(from.Id, out var old) || old != color) {
            Log.Info($"Color de la capa del jugador {from.Id}: {Colors[color].Es}");
        }

        _remote[from.Id] = color;
    }

    private void OnPlayerJoined(SessionPlayer player) {
        // El que entra no sabe el color de nadie: se manda otra vez en el siguiente frame
        if (!player.IsLocal) {
            _sentColor = -1;
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        _remote.Remove(player.Id);
        _applied.Remove(player.Id);
    }
}
