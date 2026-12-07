using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Aviso de conexión arriba en el centro, como en los juegos en línea: un icono de señal y un texto que solo salen cuando
/// algo va mal. Ping alto en amarillo; sin datos del otro lado, en rojo con los segundos que lleva; y al volver, «Conexión
/// recuperada» en verde un momento. Así el jugador sabe por qué su compañero se quedó quieto (la conexión aguanta hasta
/// <see cref="NetConstants.TimeoutSeconds"/>).
/// <para>
/// En el invitado mira el enlace con el host (todo le llega por él); en el host, el del invitado que peor va (ver
/// <see cref="GameSession.TryGetWorstLink"/>). Todo se crea al principio; cada frame solo cambia colores y, si hace falta,
/// el texto.
/// </para>
/// </summary>
internal sealed class ConnectionHud {
    private const int BarCount = 4;

    /// <summary>Segundos sin datos para avisar de que la conexión va mal y para darla por perdida (hasta que vuelva o se corte).</summary>
    private const double UnstableSeconds = 1.5;

    private const double LostSeconds = 5;

    /// <summary>Latencia (ms) a partir de la que se avisa, y por debajo de la que se quita el aviso (para que no parpadee).</summary>
    private const int HighPingMs = 250;

    private const int HighPingClearMs = 200;

    /// <summary>Lo que se ve «Conexión recuperada».</summary>
    private const float RecoveredSeconds = 4f;

    private static readonly Color Yellow = new(1f, 0.85f, 0.3f, 1f);
    private static readonly Color Red = new(1f, 0.38f, 0.32f, 1f);
    private static readonly Color Green = new(0.55f, 1f, 0.6f, 1f);
    private static readonly Color Dim = new(1f, 1f, 1f, 0.25f);

    private enum Level {
        None,
        Recovered,
        HighPing,
        Unstable,
        Lost
    }

    private GameSession _session;
    private RectTransform _root;
    private readonly Image[] _bars = new Image[BarCount];
    private Text _text;
    private Image _background;
    private bool _visible;

    private Level _shown = Level.None;
    private int _shownValue;
    private string _shownName;
    private bool _highPing;
    private bool _wasSilent;
    private float _recoveredUntil;

    // Lo que el aviso dijo por última vez en el registro y desde cuándo: cada cambio queda escrito una vez
    private bool _loggedBad;
    private Level _loggedLevel = Level.None;
    private float _loggedSince;

    public void Attach(GameSession session) {
        _session = session;
        _highPing = _wasSilent = _loggedBad = false;
        _loggedLevel = Level.None;
        _recoveredUntil = 0f;
    }

    public void Detach() {
        _session = null;
        SetVisible(false);
    }

    private void Build() {
        _root = CoopHudCanvas.NewGroup("Conexión");
        _root.anchorMin = _root.anchorMax = new Vector2(0.5f, 1f);
        // Debajo del texto de la caída (-70) y de los avisos (-150), que también van arriba en el centro
        _root.anchoredPosition = new Vector2(0f, -250f);
        // Fondo oscuro detrás del icono y el texto: sobre una sala clara no se leía
        _background = CoopHudCanvas.NewImage("Fondo", _root, null, new Vector2(400f, 52f), new Color(0f, 0f, 0f, 0.6f));
        _background.rectTransform.anchorMin = _background.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        // Barras de señal de menos a más altas, a la izquierda del texto
        for (var i = 0; i < BarCount; i++) {
            var height = 10f + i * 7f;
            var bar = CoopHudCanvas.NewImage($"Barra {i + 1}", _root, null, new Vector2(7f, height), Dim);
            bar.rectTransform.anchorMin = bar.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            bar.rectTransform.pivot = new Vector2(0.5f, 0f);
            _bars[i] = bar;
        }

        _text = CoopHudCanvas.NewText("Texto", _root, 30, TextAnchor.MiddleLeft);
        _text.rectTransform.anchorMin = _text.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        _text.rectTransform.pivot = new Vector2(0f, 0.5f);
        _root.gameObject.SetActive(false);
    }

    /// <summary>Centra el icono y el texto (y ajusta el fondo) al ancho del texto que se acaba de poner.</summary>
    private void Layout() {
        const float icon = 38f;
        const float gap = 14f;
        const float padding = 22f;
        var width = icon + gap + _text.preferredWidth;
        var left = -width / 2f;
        for (var i = 0; i < BarCount; i++) {
            _bars[i].rectTransform.anchoredPosition = new Vector2(left + 4f + i * 10f, -15f);
        }

        _text.rectTransform.anchoredPosition = new Vector2(left + icon + gap, 0f);
        _background.rectTransform.sizeDelta = new Vector2(width + padding * 2f, 52f);
    }

    private void SetVisible(bool visible) {
        if (_visible == visible) {
            return;
        }

        _visible = visible;
        if (_root != null) {
            _root.gameObject.SetActive(visible);
        }
    }

    /// <summary>
    /// Apunta en el registro cada aviso que aparece y cuánto duró, para que un reporte de lag diga con solo el archivo si
    /// la conexión se cortó o fue lenta y cuándo. Solo cambia de línea al cambiar el tipo de aviso, no con cada ms.
    /// </summary>
    private void LogChange(Level level, SessionPlayer player, double silent, int ping) {
        var bad = level is Level.Unstable or Level.Lost or Level.HighPing;
        if (bad == _loggedBad && (!bad || level == _loggedLevel)) {
            return;
        }

        var now = Time.realtimeSinceStartup;
        var who = player != null ? $"J{player.Id}" : "el host";
        if (bad) {
            Log.Warn(level switch {
                Level.Lost => $"Conexión: sin nada de {who} desde hace {silent:0.0} s (ping {ping} ms)",
                Level.Unstable => $"Conexión: inestable con {who}, {silent:0.0} s sin recibir nada (ping {ping} ms)",
                _ => $"Conexión: ping alto con {who}, {ping} ms"
            });
        } else {
            Log.Info($"Conexión: recuperada con {who} tras {now - _loggedSince:0.0} s de aviso (ping {ping} ms)");
        }

        if (bad != _loggedBad) {
            _loggedSince = now;
        }

        _loggedBad = bad;
        _loggedLevel = level;
    }

    /// <summary>Llamar una vez por frame, con el resto del HUD.</summary>
    public void Update(string scene) {
        if (_session == null || scene.Length == 0 || CoopHudCanvas.GameHudHidden() ||
            !_session.TryGetWorstLink(out var player, out var silent, out var ping)) {
            _wasSilent = false;
            SetVisible(false);
            return;
        }

        _highPing = _highPing ? ping >= HighPingClearMs : ping >= HighPingMs;
        var level = silent >= LostSeconds ? Level.Lost
            : silent >= UnstableSeconds ? Level.Unstable
            : _highPing ? Level.HighPing
            : Time.unscaledTime < _recoveredUntil ? Level.Recovered
            : Level.None;
        if (level is Level.Unstable or Level.Lost) {
            _wasSilent = true;
        } else if (_wasSilent && silent < 0.5) {
            // Volvió la red: lo pendiente ya se está poniendo al día (ver NetConstants.TimeoutSeconds)
            _wasSilent = false;
            _recoveredUntil = Time.unscaledTime + RecoveredSeconds;
            level = _highPing ? Level.HighPing : Level.Recovered;
        }

        LogChange(level, player, silent, ping);
        if (level == Level.None) {
            SetVisible(false);
            return;
        }

        if (_root == null) {
            Build();
        }

        SetVisible(true);
        // El texto solo se rehace cuando cambia lo que dice (los segundos o el ping, de 10 en 10 ms)
        var value = level == Level.Lost ? (int) silent : level == Level.HighPing ? ping / 10 * 10 : 0;
        var name = player?.Name;
        if (level != _shown || value != _shownValue || !ReferenceEquals(name, _shownName)) {
            _shown = level;
            _shownValue = value;
            _shownName = name;
            var who = !string.IsNullOrEmpty(name) ? name : Lang.T("el host", "the host");
            _text.text = level switch {
                Level.Lost => Lang.F("Sin conexión con {0}: esperando ({1} s)", "No connection with {0}: waiting ({1} s)",
                    who, value),
                Level.Unstable => Lang.F("Conexión inestable con {0}", "Unstable connection with {0}", who),
                Level.HighPing => Lang.F("Ping alto: {0} ms", "High ping: {0} ms", value),
                _ => Lang.T("Conexión recuperada", "Connection restored")
            };
            var color = level switch {
                Level.Lost or Level.Unstable => Red,
                Level.HighPing => Yellow,
                _ => Green
            };
            _text.color = color;
            var lit = level switch {
                Level.Lost => 0,
                Level.Unstable => 1,
                Level.HighPing => 2,
                _ => BarCount
            };
            for (var i = 0; i < BarCount; i++) {
                _bars[i].color = i < lit ? color : Dim;
            }

            Layout();
        }
    }
}
