using System;
using System.IO;
using System.Text;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// «Reportar un problema» (menú «Multijugador» del título y de la pausa): una página con los pasos para reportarlo en el
/// servidor de Discord, que tiene un formulario (#bug-reports) donde se adjunta el registro. Los reportes van solo a
/// Discord: el mod ya no abre issues de GitHub.
/// <para>
/// El mod no envía nada por su cuenta: abre la invitación del servidor en el navegador y la carpeta con una copia limpia
/// del registro, que el jugador adjunta él mismo. A esa copia se le quita lo que podría identificarlo
/// (<see cref="LogSummary.Sanitize"/>: su carpeta personal, su usuario y el del PC, direcciones IP, ID de Steam y códigos
/// de partida); se guarda en <see cref="ReportFolder"/> y el original nunca se abre ni se toca.
/// </para>
/// </summary>
internal static class BugReport {
    /// <summary>Invitación permanente al servidor de Discord del proyecto (está en inglés). Único sitio del código con ella.</summary>
    public const string DiscordInvite = "https://discord.gg/xAa9xr9P8h";

    /// <summary>Carpeta (dentro de la de datos del juego) con la copia limpia del registro.</summary>
    private const string ReportFolder = "SilksongCoop/BugReport";

    /// <summary>La carpeta preparada al abrir la página (<see cref="Prepare"/>).</summary>
    private static string _folder;

    /// <summary>
    /// Al abrir la página: lee y limpia el registro y guarda la copia limpia. False si no se pudo (el jugador tendrá que
    /// buscar el SilksongCoop.log a mano; el README dice dónde está).
    /// </summary>
    public static bool Prepare() {
        try {
            var log = LogSummary.Sanitize(ReadLog());
            _folder = Path.GetFullPath(Path.Combine(Application.persistentDataPath, ReportFolder));
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, Log.FileName), log, new UTF8Encoding(false));
            Log.Info($"Reportar un problema: registro limpio de {log.Length} caracteres preparado");
            return true;
        } catch (Exception e) {
            Log.Warn($"Reportar un problema: no se pudo preparar el registro limpio: {e.Message}");
            return false;
        }
    }

    /// <summary>Abre la invitación del servidor de Discord en el navegador.</summary>
    public static bool OpenDiscord() {
        try {
            Application.OpenURL(DiscordInvite);
            Log.Info("Discord: se abre la invitación del servidor");
            return true;
        } catch (Exception e) {
            Log.Warn($"Discord: no se pudo abrir la invitación: {e.Message}");
            return false;
        }
    }

    /// <summary>«Reportar en Discord»: el servidor y la carpeta con el registro limpio, para adjuntarlo al formulario.</summary>
    public static bool ReportOnDiscord() {
        var opened = OpenDiscord();
        OpenFolder();
        return opened;
    }

    /// <summary>Abre la carpeta con la copia limpia del registro.</summary>
    public static bool OpenFolder() {
        if (_folder == null) {
            return false;
        }

        try {
            Application.OpenURL(new Uri(_folder + Path.DirectorySeparatorChar).AbsoluteUri);
            return true;
        } catch (Exception e) {
            Log.Warn($"Reportar un problema: no se pudo abrir la carpeta del registro: {e.Message}");
            return false;
        }
    }

    /// <summary>El registro de esta sesión (abierto por el mod para escribir: se lee compartido).</summary>
    private static string ReadLog() {
        var path = Log.FilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
            return string.Empty;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
