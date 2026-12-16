using System;
using System.IO;
using System.Linq;
using BepInEx;
using Newtonsoft.Json;

namespace SilksongCoop.Util;

/// <summary>
/// Ajustes del jugador, en <c>SilksongCoop.settings.json</c> junto al registro. Solo lo que el menú recuerda: el nombre,
/// el último puerto, la última dirección, las partidas recientes y la clave de personaje (que identifica al jugador en los
/// mundos de otros hosts). El código de la partida solo se guarda en las partidas recientes (para volver con un clic), nunca
/// va al registro.
/// </summary>
internal sealed class Settings {
    public const string FileName = "SilksongCoop.settings.json";

    /// <summary>Nombre con el que aparece el jugador ante sus compañeros.</summary>
    public string PlayerName = "Hornet";

    /// <summary>Último puerto usado para hostear o unirse.</summary>
    public int Port = Game.CoopRunner.DefaultPort;

    /// <summary>Última dirección del host a la que se unió.</summary>
    public string LastAddress = string.Empty;

    /// <summary>
    /// Clave de personaje (32 hexadecimales): se crea la primera vez y es siempre la misma, para que el host reconozca el
    /// personaje del jugador en cada mundo. No sale de este archivo salvo hacia el host al unirse, y no va al registro.
    /// </summary>
    public string PlayerKey = string.Empty;

    /// <summary>Si este PC envía mensajes rápidos con las teclas 1 a 4 o L3/R3 y el stick derecho (los de los demás siempre llegan).</summary>
    public bool QuickMessages = true;

    /// <summary>Color de la capa de la Hornet de este PC (índice de <see cref="Game.Features.CapeColor"/>; 0, el rojo de siempre).</summary>
    public int CapeColor;

    /// <summary>Tono de Hornet de este PC (índice de <see cref="Game.Features.CapeColor"/>; 0, el normal).</summary>
    public int CapeTone;

    /// <summary>Si al abrir el juego se mira en GitHub si hay una versión nueva del mod (solo avisa; no descarga nada).</summary>
    public bool CheckForUpdates = true;

    /// <summary>
    /// Lista de versiones en otro sitio (vacía = la de GitHub). Solo para probar el botón «Actualizar» sin publicar: se
    /// acepta https, o http a 127.0.0.1.
    /// </summary>
    public string ReleasesFeed = string.Empty;

    /// <summary>La versión del mod de la última vez que se abrió el juego (para avisar una vez de que se actualizó).</summary>
    public string LastRunVersion = string.Empty;

    /// <summary>Skin de Hornet de este PC (nombre de su carpeta; vacío = la normal). Ver <see cref="Game.Features.Skins"/>.</summary>
    public string SkinName = string.Empty;

    /// <summary>Si este PC ve las skins de los demás (ajuste propio; apagado, los demás se ven normales).</summary>
    public bool ShowOthersSkins = true;

    /// <summary>Volumen en % del sonido de revivir en este PC (uno de <see cref="Game.Features.ReviveAudio.VolumeSteps"/>; 100 = el del juego, sin añadir nada).</summary>
    public int ReviveVolume = 100;

    /// <summary>
    /// Quién puede entrar por Steam en las partidas que hosteas: <see cref="SteamAccessFriends"/> (cualquier amigo de Steam,
    /// con «Unirse» en su lista de amigos o en el menú Multijugador), <see cref="SteamAccessInvited"/> (solo quien invites
    /// desde la pausa) o <see cref="SteamAccessNobody"/> (la partida no se abre por Steam, solo por dirección y código).
    /// Sin Steam no hace nada.
    /// </summary>
    public int SteamAccess = SteamAccessFriends;

    public const int SteamAccessFriends = 0;
    public const int SteamAccessInvited = 1;
    public const int SteamAccessNobody = 2;

    /// <summary>
    /// Las últimas partidas por dirección en las que entró este jugador (la más reciente primero, hasta
    /// <see cref="MaxRecentGames"/>), para volver con un clic sin escribir otra vez la dirección ni el código. Solo se
    /// guardan en este archivo: no van al registro ni a la red. Las de Steam no hacen falta: los amigos salen solos.
    /// </summary>
    public System.Collections.Generic.List<RecentGame> RecentGames = new();

    public const int MaxRecentGames = 3;

    public static Settings Current { get; private set; } = new();

    private static string FilePath => Path.Combine(Paths.BepInExRootPath, FileName);

    /// <summary>Lee los ajustes (los de fábrica si no existen o están rotos).</summary>
    public static void Load() {
        WarmSerializer();
        foreach (var path in SafeFile.Candidates(FilePath)) {
            try {
                if (!File.Exists(path)) {
                    continue;
                }

                var loaded = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));
                if (loaded != null) {
                    Current = loaded;
                    Current.Fix();
                    EnsurePlayerKey();
                    return;
                }
            } catch (Exception e) when (e is IOException or JsonException) {
                Log.Warn($"No se pudieron leer los ajustes ({e.GetType().Name}): se prueba con la copia anterior");
            }
        }

        EnsurePlayerKey();
    }

    /// <summary>
    /// Con el mod apagado (versión del juego no comprobada): solo se leen los ajustes, para saber si el jugador quiere que se
    /// busquen versiones y de dónde. Ni se arreglan (eso toca partes del mod que con el mod apagado no se cargan), ni se crea
    /// la clave, ni se guarda nada.
    /// </summary>
    public static void LoadReadOnly() {
        foreach (var path in SafeFile.Candidates(FilePath)) {
            try {
                if (!File.Exists(path)) {
                    continue;
                }

                var loaded = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));
                if (loaded != null) {
                    Current = loaded;
                    return;
                }
            } catch (Exception e) when (e is IOException or JsonException) {
                Log.Warn($"No se pudieron leer los ajustes ({e.GetType().Name}): se prueba con la copia anterior");
            }
        }
    }

    /// <summary>Crea la clave de personaje si falta o no es válida, y guarda los ajustes. Nunca se escribe en el registro.</summary>
    private static void EnsurePlayerKey() {
        if (CharacterKey.IsValid(Current.PlayerKey)) {
            return;
        }

        Current.PlayerKey = CharacterKey.New();
        Log.Info("Clave de personaje creada");
        Save();
    }

    /// <summary>
    /// El texto se arma aquí (los ajustes solo se tocan en el hilo del juego) y se escribe en el hilo de guardados: esperar
    /// al disco en el del juego eran varios ms de tirón cada vez (al unirse a una partida, al mover una opción). Al cerrar
    /// el juego se escribe lo pendiente, y si falla, <see cref="SafeFile"/> lo avisa y se conserva el anterior.
    /// </summary>
    /// <summary>
    /// Newtonsoft prepara la primera vez cómo leer cada campo para pasarlo a texto (~10 ms): se hace en otro hilo con un
    /// objeto aparte, para que el primer guardado (apuntar la partida en «Recientes» al unirse) no lo pague en el juego.
    /// </summary>
    private static void WarmSerializer() {
        System.Threading.ThreadPool.QueueUserWorkItem(_ => {
            try {
                JsonConvert.SerializeObject(new Settings { RecentGames = { new RecentGame() } }, Formatting.Indented);
            } catch (Exception) {
                // Solo era para adelantar trabajo: si falla, el primer guardado lo hace como siempre
            }
        });
    }

    public static void Save() {
        SafeFile.WriteLater(FilePath, JsonConvert.SerializeObject(Current, Formatting.Indented));
    }

    /// <summary>Un archivo editado a mano no debe romper el menú.</summary>
    private void Fix() {
        PlayerName = string.IsNullOrWhiteSpace(PlayerName) ? "Hornet" : Session.GameSession.CleanName(PlayerName);
        LastAddress = (LastAddress ?? string.Empty).Trim();
        if (Port is <= 0 or >= 65536) {
            Port = Game.CoopRunner.DefaultPort;
        }

        SkinName = (SkinName ?? string.Empty).Trim();
        if (SkinName.Length > 64) {
            SkinName = SkinName.Substring(0, 64);
        }

        ReviveVolume = Game.Features.ReviveAudio.SnapVolume(ReviveVolume);

        if (SteamAccess is < SteamAccessFriends or > SteamAccessNobody) {
            SteamAccess = SteamAccessFriends;
        }

        // Un archivo editado a mano: solo entradas completas, con un código válido y no más de las permitidas
        RecentGames = (RecentGames ?? new System.Collections.Generic.List<RecentGame>())
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Address) && g.Address.Length <= 64 &&
                        g.Port is > 0 and < 65536 && Net.Crypto.RoomCode.IsValid(Net.Crypto.RoomCode.Normalize(g.RoomCode)))
            .Take(MaxRecentGames).ToList();

        if (CapeColor < 0 || CapeColor >= Game.Features.CapeColor.Count) {
            CapeColor = 0;
        }
    }
}

/// <summary>Una partida por dirección en la que entró este jugador (ver <see cref="Settings.RecentGames"/>).</summary>
public sealed class RecentGame {
    /// <summary>Dirección del host, tal como se escribió.</summary>
    public string Address = string.Empty;

    public int Port;

    /// <summary>Código de la partida (el host abre un mismo mundo siempre con el mismo).</summary>
    public string RoomCode = string.Empty;

    /// <summary>Nombre del host, para reconocer la partida en la lista.</summary>
    public string HostName = string.Empty;

    public DateTime LastPlayed;
}
