using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Resumen al acabar una partida coop (audit §16, como en HK): cuánto se jugó, los jefes vencidos, los rosarios
/// conseguidos, las veces que este jugador cayó y las muertes de verdad. Se cuenta en cada PC durante la sesión (sin red),
/// se enseña al volver al menú y queda en el registro.
/// <para>Los jefes se cuentan por los datos <c>defeated…</c> de PlayerData que se encienden durante la sesión: los
/// enciende quien vence al jefe y llegan a todos con el mundo compartido, así que cuenta igual en todos los PC.</para>
/// </summary>
internal sealed class SessionSummary {
    private static readonly FieldInfo[] BossFields = typeof(PlayerData).GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(field => field.FieldType == typeof(bool) && field.Name.StartsWith("defeated", StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private GameSession _session;
    private float _startedAt;
    private int _rosaries;
    private int _downs;
    private int _deaths;
    private int _lastRosaries = -1;
    private bool _wasDown;
    private bool _wasDead;

    /// <summary>Partida de la que se tomaron los jefes ya vencidos (al cargar otra, se vuelve a tomar).</summary>
    private PlayerData _baselineOwner;

    private readonly HashSet<string> _defeatedBefore = new();
    private readonly HashSet<string> _defeatedNow = new();
    private float _nextBossCheck;

    /// <summary>El último resumen (vacío si no hay).</summary>
    public static string Last { get; private set; } = string.Empty;

    public void Attach(GameSession session) {
        _session = session;
        _startedAt = Time.unscaledTime;
        _rosaries = _downs = _deaths = 0;
        _lastRosaries = -1;
        _wasDown = _wasDead = false;
        _baselineOwner = null;
        _defeatedBefore.Clear();
        _defeatedNow.Clear();
    }

    /// <summary>Al dejar la partida: el resumen, en el registro y en un aviso.</summary>
    public void Detach() {
        if (_session == null) {
            return;
        }

        CheckBosses();
        var bosses = _defeatedNow.Count;
        var minutes = Mathf.Max(0, Mathf.RoundToInt((Time.unscaledTime - _startedAt) / 60f));
        var time = minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
        Last = Lang.F("Resumen de la partida: {0} · {1} · {2} rosarios · caíste {3} · {4}",
            "Session summary: {0} · {1} · {2} rosaries · went down {3} · {4}", time,
            Lang.F(bosses == 1 ? "{0} jefe" : "{0} jefes", bosses == 1 ? "{0} boss" : "{0} bosses", bosses), _rosaries,
            Lang.F(_downs == 1 ? "{0} vez" : "{0} veces", _downs == 1 ? "{0} time" : "{0} times", _downs),
            Lang.F(_deaths == 1 ? "{0} muerte" : "{0} muertes", _deaths == 1 ? "{0} death" : "{0} deaths", _deaths));
        Log.Info($"Resumen de la sesión: {minutes} min, jefes={bosses} ({string.Join(", ", _defeatedNow)}), " +
                 $"rosarios={_rosaries}, caídas={_downs}, muertes={_deaths}");
        // Solo si se jugó algo: al fallar la conexión no hay nada que resumir
        if (minutes > 0 || bosses > 0 || _rosaries > 0) {
            // Siempre se ve (no depende del ajuste de avisos) y espera al aviso de que se cerró la partida, que se muestra a la
            // vez: antes lo tapaba y no se leía
            Notice.Later(Last, 12f);
        }

        _session = null;
    }

    /// <summary>Cada frame: los rosarios que entran, los jefes vencidos y las caídas y muertes del jugador local.</summary>
    public void Update() {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        if (_session == null || pd == null || hero == null) {
            return;
        }

        if (pd != _baselineOwner) {
            // Partida nueva (la del mundo coop al entrar): lo ya vencido no cuenta, ni los rosarios que trae
            _baselineOwner = pd;
            _defeatedBefore.Clear();
            foreach (var field in BossFields) {
                if ((bool) field.GetValue(pd)) {
                    _defeatedBefore.Add(field.Name);
                }
            }

            _lastRosaries = pd.geo;
        }

        // Solo lo que sube (gastar en tiendas no resta); un salto enorme es cargar otra partida, no rosarios ganados
        if (_lastRosaries >= 0 && pd.geo > _lastRosaries && pd.geo - _lastRosaries < 100000) {
            _rosaries += pd.geo - _lastRosaries;
        }

        _lastRosaries = pd.geo;
        if (Time.unscaledTime >= _nextBossCheck) {
            _nextBossCheck = Time.unscaledTime + 1f;
            CheckBosses();
        }

        var down = Revive.LocalDowned;
        if (down && !_wasDown) {
            _downs++;
        }

        _wasDown = down;
        var dead = hero.cState.dead;
        if (dead && !_wasDead && !down) {
            _deaths++;
        }

        _wasDead = dead;
    }

    private void CheckBosses() {
        var pd = PlayerData.instance;
        if (pd == null || pd != _baselineOwner) {
            return;
        }

        foreach (var field in BossFields) {
            if (!_defeatedBefore.Contains(field.Name) && (bool) field.GetValue(pd) && _defeatedNow.Add(field.Name)) {
                Log.Info($"Resumen: jefe vencido en esta sesión ({field.Name})");
            }
        }
    }

    public string Describe() =>
        $"resumen[min={Mathf.RoundToInt((Time.unscaledTime - _startedAt) / 60f)} jefes={_defeatedNow.Count} rosarios={_rosaries} " +
        $"caídas={_downs} muertes={_deaths}]";
}
