using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Plugin;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Networking;

namespace SilksongCoop.Game;

/// <summary>
/// Versiones del mod: al abrir el juego se mira en GitHub cuál es la más nueva publicada y, si es más nueva que la
/// instalada, el menú Multijugador del título lo dice y ofrece actualizar desde el juego (<see cref="Updater"/>, solo con
/// el botón) o abrir su página (todos tienen que llevar la misma versión para jugar juntos).
/// <para>
/// Una sola consulta por sesión, sin datos del jugador (solo la lista pública de versiones). Se puede apagar en
/// Multijugador (<see cref="Settings.CheckForUpdates"/>). Si la consulta falla (sin red, o el repositorio aún es privado y
/// GitHub responde 404), queda una línea en el registro y el jugador no ve nada.
/// </para>
/// </summary>
internal static class UpdateCheck {
    /// <summary>Página de las versiones (para descargar a mano).</summary>
    public const string ReleasesPage = "https://github.com/Yesid-Robayo/SilksongCoopMOD/releases";

    // Las versiones pueden publicarse como pre-release, así que no sirve "latest": se mira la lista
    private const string ReleasesApi = "https://api.github.com/repos/Yesid-Robayo/SilksongCoopMOD/releases?per_page=20";

    private const int TimeoutSeconds = 10;

    /// <summary>Tope de la lista de versiones (20 releases con sus notas ocupan unos 100 KB).</summary>
    private const int MaxListBytes = 4 * 1024 * 1024;

    private static string _latest;
    private static bool _newerAvailable;
    private static bool _begun;
    private static bool _checking;
    private static bool _announcedUpdate;
    private static bool _announcedNewer;
    private static float _atMenuSince = -1f;

    /// <summary>Tras llegar al menú principal, lo que se espera para avisar (el título aún está apareciendo).</summary>
    private const float AnnounceDelay = 2f;

    /// <summary>Si es la primera vez que se abre esta versión (se acaba de instalar o actualizar).</summary>
    public static bool JustUpdated { get; private set; }

    /// <summary>La versión publicada más nueva (sin la "v"), o null si no se sabe (sin consultar, sin red, repositorio privado...).</summary>
    public static string Latest {
        get => _latest;
        private set {
            _latest = value;
            // Se compara una vez al saberla, no cada vez que se pregunta
            _newerAvailable = value != null && IsNewer(value, CoopPlugin.ModVersion);
        }
    }

    /// <summary>La página de esa versión.</summary>
    public static string LatestUrl { get; private set; } = ReleasesPage;

    /// <summary>Las novedades de la versión instalada (su página en GitHub).</summary>
    public static string CurrentNotesUrl => $"{ReleasesPage}/tag/v{CoopPlugin.ModVersion}";

    /// <summary>Si hay una versión publicada más nueva que la instalada.</summary>
    public static bool NewerAvailable => _newerAvailable;

    /// <summary>Cambió algo de lo de arriba (llegó la respuesta).</summary>
    public static event Action Changed;

    /// <summary>Archivos publicados con la versión más nueva (nombre → dirección de descarga), para <see cref="Updater"/>.</summary>
    public static IReadOnlyDictionary<string, string> LatestAssets { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// La lista de versiones: la de GitHub o la de <see cref="Settings.ReleasesFeed"/> si es válida (https, o http solo en
    /// este PC, para probar sin publicar).
    /// </summary>
    private static string Feed {
        get {
            var custom = Settings.Current.ReleasesFeed?.Trim();
            return !string.IsNullOrEmpty(custom) && IsAllowedUrl(custom) ? custom : ReleasesApi;
        }
    }

    /// <summary>Dirección que se puede descargar: https, o http a este mismo PC.</summary>
    public static bool IsAllowedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1");

    /// <summary>Al cargar el mod: si está activado, consulta GitHub (una vez por sesión).</summary>
    public static void Begin(MonoBehaviour host) {
        if (_begun) {
            return;
        }

        _begun = true;
        Updater.CleanUp();
        var previous = Settings.Current.LastRunVersion ?? string.Empty;
        if (previous != CoopPlugin.ModVersion) {
            // Sin versión apuntada es la primera vez con esto (instalación nueva o de una versión que no la apuntaba): sin aviso.
            // Volver a una anterior a mano tampoco es «se actualizó»
            JustUpdated = previous.Length > 0 && IsNewer(CoopPlugin.ModVersion, previous);
            Settings.Current.LastRunVersion = CoopPlugin.ModVersion;
            Settings.Save();
            if (JustUpdated) {
                Log.Info($"SilksongCoop actualizado a {CoopPlugin.ModVersion} (antes {previous})");
            } else if (previous.Length > 0) {
                Log.Info($"SilksongCoop {CoopPlugin.ModVersion}: antes estaba la {previous}");
            }
        }

        if (Settings.Current.CheckForUpdates) {
            host.StartCoroutine(Fetch());
        }
    }

    /// <summary>
    /// Con el mod apagado por una versión del juego no comprobada: se limpia lo que dejó una actualización y se mira si hay
    /// una versión nueva del mod (puede ser la que funciona con este juego), para decirlo en <see cref="UI.DisabledNotice"/>.
    /// Nada más: no apunta la versión que corre (el aviso de «se actualizó» queda para cuando el mod funcione) ni usa nada
    /// del juego. Respeta <see cref="Settings.CheckForUpdates"/>.
    /// </summary>
    public static void BeginDisabled(MonoBehaviour host) {
        if (_begun) {
            return;
        }

        _begun = true;
        Updater.CleanUp();
        Settings.LoadReadOnly();
        if (Settings.Current.CheckForUpdates) {
            host.StartCoroutine(Fetch());
        }
    }

    /// <summary>Consulta otra vez (al activar la opción en Multijugador).</summary>
    public static void CheckAgain(MonoBehaviour host) {
        if (!_checking && Settings.Current.CheckForUpdates) {
            host.StartCoroutine(Fetch());
        }
    }

    private static IEnumerator Fetch() {
        _checking = true;
        using var request = UnityWebRequest.Get(Feed);
        request.SetRequestHeader("User-Agent", "SilksongCoop/" + CoopPlugin.ModVersion);
        request.SetRequestHeader("Accept", "application/vnd.github+json");
        request.timeout = TimeoutSeconds;
        yield return request.SendWebRequest();
        _checking = false;

        if (request.result != UnityWebRequest.Result.Success) {
            // Sin aviso al jugador: con el repositorio privado GitHub responde 404, y sin red tampoco hay nada que decir
            Log.Info($"No se pudo buscar actualizaciones: {request.error}");
            yield break;
        }

        if (request.downloadHandler.data == null || request.downloadHandler.data.Length > MaxListBytes) {
            Log.Info("No se pudo buscar actualizaciones: respuesta vacía o demasiado grande");
            yield break;
        }

        try {
            string best = null;
            string bestUrl = null;
            JToken bestRelease = null;
            foreach (var release in JArray.Parse(request.downloadHandler.text)) {
                if (release["draft"]?.Value<bool>() == true) {
                    continue;
                }

                // «v0.70.0-hotfix» cuenta como 0.70.0, como en el instalador; con el mismo número gana la primera de la lista
                // (la más reciente). Solo se ofrece si el número es mayor que el instalado: nunca se baja de versión
                var tag = TagVersion(release["tag_name"]?.Value<string>());
                if (tag != null && (best == null || IsNewer(tag, best))) {
                    best = tag;
                    bestUrl = release["html_url"]?.Value<string>();
                    bestRelease = release;
                }
            }

            var assets = new Dictionary<string, string>();
            if (bestRelease?["assets"] is JArray list) {
                foreach (var asset in list) {
                    var name = asset["name"]?.Value<string>();
                    var url = asset["browser_download_url"]?.Value<string>();
                    if (!string.IsNullOrEmpty(name) && url != null && IsAllowedUrl(url)) {
                        assets[name] = url;
                    }
                }
            }

            LatestAssets = assets;
            Latest = best;
            // Solo se abre una página de GitHub de este repositorio, nunca lo que diga la respuesta
            LatestUrl = !string.IsNullOrEmpty(bestUrl) && bestUrl.StartsWith(ReleasesPage + "/", StringComparison.Ordinal)
                ? bestUrl
                : ReleasesPage;
            Log.Info(best == null ? "Sin versiones publicadas en GitHub"
                : NewerAvailable ? $"Hay una versión nueva de SilksongCoop: {best} (instalada {CoopPlugin.ModVersion})"
                : $"SilksongCoop {CoopPlugin.ModVersion} es la versión más nueva");
        } catch (Exception e) when (e is JsonException or InvalidCastException or FormatException or ArgumentException) {
            Log.Info($"No se pudo leer la lista de versiones: {e.Message}");
        }

        Changed?.Invoke();
    }

    /// <summary>Cada frame: en el menú principal, avisa de la actualización recién hecha o de la versión nueva.</summary>
    public static void Update() {
        if (_announcedUpdate && (_announcedNewer || !NewerAvailable)) {
            return;
        }

        var gm = GameManager.instance;
        var ui = UIManager.instance;
        var atMenu = gm != null && gm.GameState == GlobalEnums.GameState.MAIN_MENU && HeroController.instance == null &&
                     ui != null && ui.menuState == GlobalEnums.MainMenuState.MAIN_MENU;
        if (!atMenu) {
            _atMenuSince = -1f;
            return;
        }

        if (_atMenuSince < 0f) {
            _atMenuSince = Time.unscaledTime;
        }

        if (Time.unscaledTime - _atMenuSince < AnnounceDelay) {
            return;
        }

        if (!_announcedUpdate) {
            _announcedUpdate = true;
            if (JustUpdated) {
                _announcement = UI.Lang.F("SilksongCoop se actualizó a la {0}.", "SilksongCoop was updated to {0}.", CoopPlugin.ModVersion);
                UI.Notice.ShowLarge(_announcement, 8f);
                // El de la versión nueva, si lo hay, cuando acabe este
                _atMenuSince = Time.unscaledTime + 8f;
                return;
            }
        }

        if (!_announcedNewer && NewerAvailable) {
            _announcedNewer = true;
            _announcement = Updater.Available
                ? UI.Lang.F("Hay una versión nueva de SilksongCoop: la {0} (tienes la {1}). Actualízala desde Multijugador.",
                    "A new SilksongCoop version is out: {0} (you have {1}). Update it from Multiplayer.", Latest, CoopPlugin.ModVersion)
                : UI.Lang.F("Hay una versión nueva de SilksongCoop: la {0} (tienes la {1}). Descárgala desde Multijugador.",
                    "A new SilksongCoop version is out: {0} (you have {1}). Get it from Multiplayer.", Latest, CoopPlugin.ModVersion);
            UI.Notice.ShowLarge(_announcement, 10f);
        }
    }

    /// <summary>El último aviso del menú principal sobre versiones (para quitarlo al abrir Multijugador).</summary>
    private static string _announcement;

    /// <summary>
    /// Quita el aviso de versión nueva o de actualización si aún se ve: al abrir Multijugador, que dice lo mismo con su botón.
    /// </summary>
    public static void HideAnnouncement() {
        if (_announcement != null) {
            UI.Notice.Hide(_announcement);
        }
    }

    /// <summary>
    /// Los números del principio de una etiqueta de GitHub, igual que el instalador (<c>Releases.ParseVersion</c>):
    /// «v0.70.0-hotfix» es «0.70.0». Null si no empieza por una versión.
    /// </summary>
    public static string TagVersion(string tag) {
        var match = Regex.Match(tag ?? string.Empty, @"^[vV]?(\d+(\.\d+){1,3})");
        return match.Success && Version.TryParse(match.Groups[1].Value, out _) ? match.Groups[1].Value : null;
    }

    /// <summary>Si la versión <paramref name="a"/> es más nueva que <paramref name="b"/> ("0.25.0" &gt; "0.24.1").</summary>
    public static bool IsNewer(string a, string b) =>
        Version.TryParse(a, out var left) && Version.TryParse(b, out var right) && left > right;
}
