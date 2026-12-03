using System;
using System.IO;
using System.Text;

namespace SilksongCoop.Util;

/// <summary>
/// Registro propio del mod, en <c>SilksongCoop.log</c> dentro de la carpeta de partidas del juego. Cada línea lleva fecha,
/// hora, nivel y, durante una partida, la hora común de la sesión, para poder cruzar los registros de dos jugadores sin
/// buscar la diferencia entre sus relojes. Se vuelca al disco línea a línea (un cierre de golpe no se come la última) y
/// el registro del arranque anterior queda como <c>SilksongCoop.prev.log</c>, así que nunca crece sin límite.
/// </summary>
internal static class Log {
    public const string FileName = "SilksongCoop.log";
    public const string PreviousFileName = "SilksongCoop.prev.log";

    /// <summary>Un registro de más de 8 MB deja de escribirse (salvo errores) para no llenar el disco en un bucle.</summary>
    private const long MaxBytes = 8L * 1024 * 1024;

    private static readonly object Gate = new();
    private static StreamWriter writer;
    private static long written;
    private static bool capped;

    /// <summary>Copia de cada línea en otro registro (el de BepInEx); nivel 0 = info, 1 = aviso, 2 = error.</summary>
    private static Action<int, string> mirror;

    /// <summary>Hora común de la sesión en milisegundos, o null fuera de una partida.</summary>
    public static Func<long?> SessionClock;

    /// <summary>Ruta completa del registro actual (para el informe de errores), o null si no se pudo abrir.</summary>
    public static string FilePath { get; private set; }

    /// <summary>
    /// Abre el registro en <paramref name="directory"/>, moviendo el del arranque anterior a <see cref="PreviousFileName"/>.
    /// Si falla, el mod sigue y solo escribe en el registro espejo.
    /// </summary>
    public static void Init(string directory, Action<int, string> mirrorTo) {
        lock (Gate) {
            mirror = mirrorTo;
            try {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, FileName);
                var previous = Path.Combine(directory, PreviousFileName);
                if (File.Exists(path)) {
                    if (File.Exists(previous)) {
                        File.Delete(previous);
                    }

                    File.Move(path, previous);
                }

                var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                FilePath = path;
            } catch (Exception e) {
                writer = null;
                mirror?.Invoke(1, LogSummary.SanitizeLine($"No se pudo abrir {FileName}: {e.GetType().Name}: {e.Message}"));
            }
        }
    }

    public static void Info(string message) => Write(0, message);

    public static void Warn(string message) => Write(1, message);

    public static void Error(string message) => Write(2, message);

    /// <summary>Error con su excepción y lo que se intentaba hacer.</summary>
    public static void Error(string context, Exception e) => Write(2, $"{context}: {e}");

    private static void Write(int level, string message) {
        // Limpio al escribirlo: ni el registro propio ni el de BepInEx reciben datos personales
        message = LogSummary.SanitizeLine(message);
        string line;
        try {
            line = Format(DateTime.Now, level, SessionClock?.Invoke(), message);
        } catch {
            line = Format(DateTime.Now, level, null, message);
        }

        lock (Gate) {
            mirror?.Invoke(level, message);
            if (writer == null || (capped && level < 2)) {
                return;
            }

            try {
                writer.WriteLine(line);
                written += line.Length + 2;
                if (!capped && written > MaxBytes) {
                    capped = true;
                    writer.WriteLine(Format(DateTime.Now, 1, null,
                        "El registro superó 8 MB: desde aquí solo se escriben los errores."));
                }
            } catch {
                // Sin disco no hay registro, pero el juego sigue
            }
        }
    }

    /// <summary>Línea con fecha, hora, nivel y, si hay sesión, la hora común: «2026-12-01 18:04:05.123 [AVISO] s=1234.567 ...».</summary>
    internal static string Format(DateTime now, int level, long? sessionMs, string message) {
        var label = level switch {
            1 => "AVISO",
            2 => "ERROR",
            _ => "INFO"
        };
        var session = sessionMs.HasValue ? $" s={sessionMs.Value / 1000}.{sessionMs.Value % 1000:000}" : "";
        return $"{now:yyyy-MM-dd HH:mm:ss.fff} [{label}]{session} {message}";
    }

    /// <summary>Cierra el registro al salir del juego.</summary>
    public static void Close() {
        lock (Gate) {
            try {
                writer?.Dispose();
            } catch {
                // Ya cerrado
            }

            writer = null;
        }
    }
}
