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
    /// cerró entre mover uno y otro. Si falta el último, el <c>.tmp</c> va antes que el <c>.bak</c>: <see cref="Write"/>
    /// solo aparta el archivo a <c>.bak</c> después de forzar el <c>.tmp</c> entero al disco, así que un cierre entre los
    /// dos movimientos deja en el <c>.tmp</c> lo más nuevo, completo, y en el <c>.bak</c> lo anterior. Si el <c>.tmp</c>
    /// quedó a medias (cierre mientras se escribía), quien lee lo descarta al no poder leerlo y pasa al <c>.bak</c>.
    /// Espera antes a que se escriba lo pendiente de ese archivo (<see cref="WriteLater"/>).
    /// </summary>
    public static string[] Candidates(string path) {
        WaitFor(path, WaitMilliseconds);
        return File.Exists(path)
            ? new[] { path, path + ".bak", path + ".tmp" }
            : new[] { path, path + ".tmp", path + ".bak" };
    }

    // =====================================================================================================
    // Escritura en segundo plano
    // =====================================================================================================

    /// <summary>Lo más que se espera a un archivo pendiente antes de leerlo, o a todos al cerrar el juego.</summary>
    public const int WaitMilliseconds = 5000;

    private static readonly object Gate = new();

    /// <summary>
    /// Lo pendiente de cada archivo: quien arma su texto. Solo cuenta el último (uno más nuevo sustituye al que esperaba).
    /// </summary>
    private static readonly Dictionary<string, Func<string>> Pending = new(StringComparer.OrdinalIgnoreCase);

    private static readonly List<string> Order = new();

    /// <summary>A quién avisar cuando se escriba lo pendiente de cada archivo (ver la sobrecarga con aviso de <see cref="WriteLater(string, Func{string}, Action{bool})"/>).</summary>
    private static readonly Dictionary<string, List<Action<bool>>> Callbacks = new(StringComparer.OrdinalIgnoreCase);
    private static string _writing;
    private static Thread _worker;

    /// <summary>
    /// Se escribió mal un archivo tras los reintentos (con su nombre, sin ruta). Se lanza en el hilo de escritura, una vez
    /// por archivo hasta que uno se escriba bien y no más de uno cada <see cref="NoticeGapMilliseconds"/>: quien lo oye lo
    /// pasa al hilo del juego para avisar en pantalla.
    /// </summary>
    public static event Action<string> WriteFailed;

    private const long NoticeGapMilliseconds = 10000;
    private static readonly HashSet<string> Failing = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Stopwatch NoticeClock = Stopwatch.StartNew();
    private static long _lastNotice = -NoticeGapMilliseconds;

    /// <summary>Veces que se reintenta armar un texto que falló (lo que lee cambió a mitad, en el hilo del juego).</summary>
    private const int ProduceAttempts = 3;

    /// <summary>
    /// Como <see cref="Write"/>, pero en otro hilo y en orden. Forzar el archivo al disco tarda decenas de ms (cientos en
    /// un disco duro o con el PC cargado), y en el hilo del juego cada personaje que llegaba cada 30 s era un tirón.
    /// </summary>
    public static void WriteLater(string path, string text) => WriteLater(path, () => text);

    /// <summary>Marca de «borrar» en la cola (ver <see cref="DeleteLater"/>).</summary>
    private static readonly Func<string> DeleteMarker = () => null;

    /// <summary>
    /// Borra el archivo (y su .bak y .tmp) en el mismo hilo, en orden con lo que haya pendiente de él: borrarlo aquí
    /// obligaba a esperar a que acabara de escribirse (60 ms de tirón en el invitado). Si después llega algo más nuevo
    /// para ese archivo, lo nuevo gana y no se borra.
    /// </summary>
    public static void DeleteLater(string path) => WriteLater(path, DeleteMarker);

    /// <summary>
    /// Como el otro, pero el texto también se arma en ese hilo: convertir el mundo entero a texto tardaba 50–70 ms en el
    /// hilo del juego (más en un PC lento), un tirón cada 30 s en el anfitrión. El juego hace lo mismo con sus partidas
    /// (<c>SaveDataUtility.AddTaskToAsyncQueue</c> serializa la partida viva en otro hilo).
    /// </summary>
    public static void WriteLater(string path, Func<string> produce) => WriteLater(path, produce, null);

    /// <summary>
    /// Como el otro, y al acabar se llama a <paramref name="written"/> en el hilo de escritura (quien toque el juego o la red
    /// lo pasa al del juego): true si el archivo quedó en el disco, false si falló o un borrado posterior lo sustituyó. Si
    /// antes de escribirse llega algo más nuevo para el mismo archivo, se avisa al escribir ese (lo que queda en el disco
    /// es igual o más nuevo que lo de esta llamada).
    /// </summary>
    public static void WriteLater(string path, Func<string> produce, Action<bool> written) {
        lock (Gate) {
            if (!Pending.ContainsKey(path)) {
                Order.Add(path);
            }

            Pending[path] = produce;
            if (written != null) {
                if (!Callbacks.TryGetValue(path, out var list)) {
                    list = new List<Action<bool>>();
                    Callbacks[path] = list;
                }

                list.Add(written);
            }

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

    private static void NoticeFailure(string path) {
        lock (Gate) {
            var now = NoticeClock.ElapsedMilliseconds;
            if (!Failing.Add(path) || now - _lastNotice < NoticeGapMilliseconds) {
                return;
            }

            _lastNotice = now;
        }

        try {
            WriteFailed?.Invoke(Path.GetFileName(path));
        } catch (Exception e) {
            Log.Warn($"Aviso de fallo de disco: {e.GetType().Name}");
        }
    }

    private static void WriteLoop() {
        while (true) {
            string path;
            Func<string> produce;
            List<Action<bool>> callbacks = null;
            lock (Gate) {
                while (Order.Count == 0) {
                    Monitor.Wait(Gate);
                }

                path = Order[0];
                Order.RemoveAt(0);
                produce = Pending[path];
                Pending.Remove(path);
                _writing = path;
                if (Callbacks.TryGetValue(path, out callbacks)) {
                    Callbacks.Remove(path);
                }
            }

            var ok = false;
            try {
                if (ReferenceEquals(produce, DeleteMarker)) {
                    foreach (var file in new[] { path, path + ".bak", path + ".tmp" }) {
                        if (File.Exists(file)) {
                            File.Delete(file);
                        }
                    }

                    continue;
                }

                var watch = Stopwatch.StartNew();
                string text;
                for (var attempt = 1;; attempt++) {
                    try {
                        text = produce() ?? throw new InvalidDataException("texto vacío");
                        break;
                    } catch (Exception e) when (attempt < ProduceAttempts && e is InvalidOperationException or NullReferenceException) {
                        // Una lista de la partida cambió mientras se leía: se vuelve a armar
                    }
                }

                var produced = watch.ElapsedMilliseconds;
                Write(path, text);
                ok = true;
                lock (Gate) {
                    Failing.Remove(path);
                }

                if (watch.ElapsedMilliseconds >= 50) {
                    Log.Info($"Guardar {Path.GetFileName(path)} en segundo plano: {produced} ms armando el texto, " +
                             $"{watch.ElapsedMilliseconds - produced} ms en el disco");
                }
            } catch (Exception e) {
                Log.Warn($"No se pudo guardar {Path.GetFileName(path)}: {e.Message}");
                NoticeFailure(path);
            } finally {
                lock (Gate) {
                    _writing = null;
                    Monitor.PulseAll(Gate);
                }

                if (callbacks != null) {
                    foreach (var callback in callbacks) {
                        try {
                            callback(ok);
                        } catch (Exception e) {
                            Log.Warn($"Aviso tras guardar {Path.GetFileName(path)}: {e.GetType().Name}: {e.Message}");
                        }
                    }
                }
            }
        }
    }
}
