using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SilksongCoop.Util;

/// <summary>
/// Guardado que aguanta un cierre de golpe o un corte de luz (visto en HKMultiplayer). El texto se escribe en un <c>.tmp</c>, se fuerza
/// al disco y solo entonces sustituye al archivo, cuya versión anterior queda como <c>.bak</c>. Sin forzarlo, Windows
/// puede renombrar el archivo antes de escribir su contenido, y tras un apagón queda vacío o lleno de ceros.
/// </summary>
internal static class SafeFile {
    private static readonly UTF8Encoding Utf8 = new(false);

    public static void Write(string path, string text) {
        var temp = path + ".tmp";
        var bytes = Utf8.GetBytes(text);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096,
                   FileOptions.WriteThrough)) {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        if (File.Exists(path)) {
            if (File.Exists(path + ".bak")) {
                File.Delete(path + ".bak");
            }

            File.Move(path, path + ".bak");
        }

        File.Move(temp, path);
    }

    /// <summary>
    /// Dónde buscar lo guardado, en orden: el último, su copia anterior y el <c>.tmp</c> que pudo quedar si el juego se
    /// cerró entre mover uno y otro. Espera antes a que se escriba lo pendiente de ese archivo (<see cref="WriteLater"/>).
    /// </summary>
    public static string[] Candidates(string path) {
        WaitFor(path, WaitMilliseconds);
        return new[] { path, path + ".bak", path + ".tmp" };
    }

    // =====================================================================================================
    // Escritura en segundo plano
    // =====================================================================================================

    /// <summary>Lo más que se espera a un archivo pendiente antes de leerlo, o a todos al cerrar el juego.</summary>
    public const int WaitMilliseconds = 5000;

    private static readonly object Gate = new();

    /// <summary>Lo pendiente de cada archivo: solo cuenta el último texto (uno más nuevo sustituye al que esperaba).</summary>
    private static readonly Dictionary<string, string> Pending = new(StringComparer.OrdinalIgnoreCase);

    private static readonly List<string> Order = new();
    private static string _writing;
    private static Thread _worker;

    /// <summary>
    /// Como <see cref="Write"/>, pero en otro hilo y en orden. Forzar el archivo al disco tarda decenas de ms (cientos en
    /// un disco duro o con el PC cargado), y en el hilo del juego cada personaje que llegaba cada 30 s era un tirón.
    /// </summary>
    public static void WriteLater(string path, string text) {
        lock (Gate) {
            if (!Pending.ContainsKey(path)) {
                Order.Add(path);
            }

            Pending[path] = text;
            if (_worker == null) {
                _worker = new Thread(WriteLoop) { IsBackground = true, Name = "SilksongCoop.SafeFile" };
                _worker.Start();
            }

            Monitor.PulseAll(Gate);
        }
    }

    /// <summary>Espera a que lo pendiente de este archivo esté en el disco (false si se pasó el tiempo).</summary>
    public static bool WaitFor(string path, int milliseconds) => WaitUntil(() => !Pending.ContainsKey(path) &&
        !string.Equals(_writing, path, StringComparison.OrdinalIgnoreCase), milliseconds);

    /// <summary>Espera a que todo lo pendiente esté en el disco (al cerrar el juego).</summary>
    public static bool Flush(int milliseconds) => WaitUntil(() => Order.Count == 0 && _writing == null, milliseconds);

    private static bool WaitUntil(Func<bool> done, int milliseconds) {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        lock (Gate) {
            while (!done()) {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) {
                    return false;
                }

                Monitor.Wait(Gate, left);
            }
        }

        return true;
    }

    private static void WriteLoop() {
        while (true) {
            string path;
            string text;
            lock (Gate) {
                while (Order.Count == 0) {
                    Monitor.Wait(Gate);
                }

                path = Order[0];
                Order.RemoveAt(0);
                text = Pending[path];
                Pending.Remove(path);
                _writing = path;
            }

            try {
                var watch = Stopwatch.StartNew();
                Write(path, text);
                if (watch.ElapsedMilliseconds >= 50) {
                    Log.Info($"Guardar {Path.GetFileName(path)} en el disco tardó {watch.ElapsedMilliseconds} ms (en segundo plano)");
                }
            } catch (Exception e) {
                Log.Warn($"No se pudo guardar {Path.GetFileName(path)}: {e.Message}");
            } finally {
                lock (Gate) {
                    _writing = null;
                    Monitor.PulseAll(Gate);
                }
            }
        }
    }
}
