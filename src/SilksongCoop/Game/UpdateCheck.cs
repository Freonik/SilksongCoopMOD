using System;
using System.Collections;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Plugin;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Networking;

namespace SilksongCoop.Game;

/// <summary>
/// Versiones del mod: al abrir el juego se mira en GitHub cuál es la más nueva publicada y, si es más nueva que la
/// instalada, el menú Multijugador del título lo dice y ofrece abrir su página (todos tienen que llevar la misma versión
/// para jugar juntos). Nunca descarga nada: solo abre la página en el navegador cuando el jugador lo pide.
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

    private static string _latest;
    private static bool _newerAvailable;
    private static bool _begun;
    private static bool _checking;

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

    /// <summary>Si hay una versión publicada más nueva que la instalada.</summary>
    public static bool NewerAvailable => _newerAvailable;

    /// <summary>Cambió algo de lo de arriba (llegó la respuesta).</summary>
    public static event Action Changed;

    /// <summary>Al cargar el mod: si está activado, consulta GitHub (una vez por sesión).</summary>
    public static void Begin(MonoBehaviour host) {
        if (_begun) {
            return;
        }

        _begun = true;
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
        using var request = UnityWebRequest.Get(ReleasesApi);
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

        try {
            string best = null;
            string bestUrl = null;
            foreach (var release in JArray.Parse(request.downloadHandler.text)) {
                if (release["draft"]?.Value<bool>() == true) {
                    continue;
                }

                var tag = release["tag_name"]?.Value<string>()?.TrimStart('v', 'V');
                if (tag != null && Version.TryParse(tag, out _) && (best == null || IsNewer(tag, best))) {
                    best = tag;
                    bestUrl = release["html_url"]?.Value<string>();
                }
            }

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

    /// <summary>Si la versión <paramref name="a"/> es más nueva que <paramref name="b"/> ("0.25.0" &gt; "0.24.1").</summary>
    public static bool IsNewer(string a, string b) =>
        Version.TryParse(a, out var left) && Version.TryParse(b, out var right) && left > right;
}
