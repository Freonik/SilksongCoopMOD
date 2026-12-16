using System.Text;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>El resumen del registro de «Reportar un problema» (en HKMultiplayer solo llegaba el final del registro).</summary>
public static partial class Program {
    private static void RunLogSummaryTests() {
        Run("Resumen del registro: versiones y cortes de conexión aunque el registro sea largo", SummaryKeepsHeadAndCuts);
        Run("Resumen del registro: sin IP, ID de Steam ni código de partida", SanitizeRemovesIdentifiers);
        Run("Registro del mod: cada línea sale sin datos personales", SanitizeLineKeepsLogSafe);
        Run("Registro para pegar: si no cabe, versiones y final", ClipKeepsHeadAndTail);
        Run("Registro: fecha, nivel y hora común de la sesión en cada línea", LogLineFormat);
        Run("Registro: el del arranque anterior pasa a .prev y el nuevo empieza vacío", LogRotatesOnInit);
        Run("Registro: un error repetido en cada fotograma sale entero pocas veces y luego contado", LogRateLimitsRepeatedErrors);
    }

    private static void LogLineFormat() {
        var now = new System.DateTime(2026, 12, 1, 18, 4, 5, 123);
        Assert(Log.Format(now, 0, null, "hola") == "2026-12-01 18:04:05.123 [INFO] hola", "línea de info sin sesión");
        Assert(Log.Format(now, 1, 1234567, "x") == "2026-12-01 18:04:05.123 [AVISO] s=1234.567 x", "aviso con sesión");
        Assert(Log.Format(now, 2, 5, "y") == "2026-12-01 18:04:05.123 [ERROR] s=0.005 y", "error con sesión corta");
    }

    private static void LogRotatesOnInit() {
        // Junto al ejecutable de las pruebas: %TEMP% puede negar el acceso en algunos equipos (ver «Guardado seguro»)
        var dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "log-test-" + System.Guid.NewGuid().ToString("N"));
        try {
            Log.Init(dir, null);
            Log.Info("primer arranque");
            Log.Close();
            Log.Init(dir, null);
            Log.Warn("segundo arranque");
            Log.Close();
            var current = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, Log.FileName));
            var previous = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, Log.PreviousFileName));
            Assert(current.Contains("[AVISO] segundo arranque") && !current.Contains("primer"), "el actual no es solo el nuevo");
            Assert(previous.Contains("[INFO] primer arranque"), "el anterior no quedó en .prev");
        } finally {
            Log.Close();
            try {
                System.IO.Directory.Delete(dir, true);
            } catch {
                // Se limpia con la carpeta de compilación
            }
        }
    }

    private static void LogRateLimitsRepeatedErrors() {
        var dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "log-test-" + System.Guid.NewGuid().ToString("N"));
        try {
            Log.Init(dir, null);
            for (var i = 0; i < 200; i++) {
                try {
                    throw new System.InvalidOperationException("siempre igual");
                } catch (System.Exception e) {
                    Log.Error("Actualizando algo en cada fotograma", e);
                }
            }

            Log.Error("Otro contexto", new System.InvalidOperationException("siempre igual"));
            Log.Close();
            var text = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, Log.FileName));
            var full = CountOf(text, "LogRateLimitsRepeatedErrors");
            Assert(full == Log.FullRepeats, $"trazas enteras: {full}");
            Assert(text.Contains($"se repitió {200 - Log.FullRepeats} veces más"), "falta el resumen de las repeticiones al cerrar");
            Assert(text.Contains("Otro contexto: System.InvalidOperationException: siempre igual"), "otro contexto quedó silenciado");
        } finally {
            Log.Close();
            try {
                System.IO.Directory.Delete(dir, true);
            } catch {
                // Se limpia con la carpeta de compilación
            }
        }
    }

    private static int CountOf(string text, string part) {
        var count = 0;
        for (var at = text.IndexOf(part, System.StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, System.StringComparison.Ordinal)) {
            count++;
        }

        return count;
    }

    private static void ClipKeepsHeadAndTail() {
        var log = new StringBuilder();
        log.AppendLine("Iniciando SilksongCoop 9.9.9");
        for (var i = 0; i < 5000; i++) {
            log.AppendLine($"línea número {i} del registro con algo de texto");
        }

        Assert(LogSummary.Clip("corto", 100) == "corto", "recortó un registro que cabía");
        var clip = LogSummary.Clip(log.ToString(), 20000);
        Assert(clip.Length <= 20000, $"ocupa {clip.Length}");
        Assert(clip.StartsWith("Iniciando SilksongCoop 9.9.9"), "sin la versión del mod");
        Assert(clip.Contains("línea número 4999 "), "sin el final");
        Assert(!clip.Contains("línea número 2000 "), "con el medio");
        var tailStart = clip.IndexOf("…\n", System.StringComparison.Ordinal) + 2;
        Assert(clip.Substring(tailStart).StartsWith("línea número"), "el final no empieza en una línea entera");
    }

    private static void SummaryKeepsHeadAndCuts() {
        var log = new StringBuilder();
        log.AppendLine("2026-12-01 10:00:00.000 [INFO] Iniciando SilksongCoop 9.9.9");
        for (var i = 0; i < 11; i++) {
            log.AppendLine($"2026-12-01 10:00:00.000 [INFO] línea de cabecera {i}");
        }

        for (var i = 0; i < 2000; i++) {
            log.AppendLine($"2026-12-01 10:{i / 60:00}:{i % 60:00}.000 [INFO] algo normal de la partida número {i}");
            if (i == 900) {
                log.AppendLine("2026-12-01 10:15:00.000 [INFO] Desconectado del host (TimedOut)");
                log.AppendLine("2026-12-01 10:15:05.000 [INFO] Reconectando con el host (intento 1 de 12)");
            }

            if (i == 1500) {
                log.AppendLine("2026-12-01 10:25:00.000 [AVISO] No llega nada del host: 3 s sin paquetes");
                log.AppendLine("2026-12-01 10:25:00.000 [AVISO] El mod tardó 80 ms en un frame: red 80");
            }
        }

        foreach (var max in new[] { 6500, 2500, 1200 }) {
            var summary = LogSummary.Summary(log.ToString(), max);
            Assert(summary.Length <= max, $"el resumen de {max} ocupa {summary.Length}");
            Assert(summary.Contains("Iniciando SilksongCoop 9.9.9"), $"con {max}, sin la versión del mod");
            Assert(summary.Contains("Desconectado del host (TimedOut)"), $"con {max}, sin el corte y su motivo");
            Assert(summary.Contains("No llega nada del host"), $"con {max}, sin el aviso de silencio");
            Assert(!summary.Contains("tardó 80 ms"), $"con {max}, con un aviso de coste por frame");
        }

        var big = LogSummary.Summary(log.ToString(), 6500);
        Assert(big.Contains("número 1999"), "con espacio de sobra, sin el final del registro");
    }

    private static void SanitizeRemovesIdentifiers() {
        var clean = LogSummary.Sanitize("Conectando a 192.168.1.20:27300 con el código ABCD-1234, Steam 76561198000000001; " +
                                        "local 127.0.0.1");
        Assert(!clean.Contains("192.168.1.20"), "quedó la IP");
        Assert(!clean.Contains("76561198000000001"), "quedó el ID de Steam");
        Assert(!clean.Contains("ABCD-1234"), "quedó el código de partida");
        Assert(clean.Contains("127.0.0.1"), "quitó la IP local, que no identifica a nadie");

        // El código sin guion (copiado de otra forma) también se tapa; lo que no es un código, no
        var plain = LogSummary.Sanitize("Código K7M2QX9R de la partida; no es código: mundo1, version 0.52.0, Ab3Defgh, K7M2QX9RA");
        Assert(!plain.Contains("K7M2QX9R "), "quedó el código sin guion: " + plain);
        Assert(plain.Contains("mundo1") && plain.Contains("0.52.0") && plain.Contains("Ab3Defgh") && plain.Contains("K7M2QX9RA"),
            "tapó de más: " + plain);
    }

    private static void SanitizeLineKeepsLogSafe() {
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var message = $"Falló al guardar: Acceso denegado a la ruta '{home}\\AppData\\LocalLow\\x.json' " +
                      "y 'C:\\Users\\<otro>\\AppData\\Roaming\\y.json'";
        var clean = LogSummary.SanitizeLine(message);
        Assert(!clean.Contains("<otro>"), "quedó la carpeta de otro usuario: " + clean);
        if (home.Length > 3) {
            Assert(!clean.Contains(home), "quedó la carpeta personal: " + clean);
        }

        Assert(clean.Contains("Acceso denegado"), "perdió el texto del error");

        var ip = LogSummary.SanitizeLine("Cliente 10.1.2.3 con 76561198000000001 en ABCD-1234 y 127.0.0.1");
        Assert(!ip.Contains("10.1.2.3") && !ip.Contains("76561198000000001") && !ip.Contains("ABCD-1234"), ip);
        Assert(ip.Contains("127.0.0.1"), "quitó la IP local");

        const string normal = "Escena Town: 3 jugadores, vida 5/9, paquete 12.5 ms (v0.50.0)";
        Assert(LogSummary.SanitizeLine(normal) == normal, "cambió una línea normal");
        Assert(LogSummary.SanitizeLine(clean) == clean, "limpiar dos veces cambió la línea");
        Assert(LogSummary.SanitizeLine(null) == string.Empty, "null no da texto vacío");
    }
}
