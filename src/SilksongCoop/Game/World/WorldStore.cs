using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GlobalEnums;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>Datos de un mundo coop para listarlo sin cargarlo.</summary>
public sealed class CoopWorldInfo {
    /// <summary>Nombre de la carpeta (único, sin caracteres raros).</summary>
    [JsonIgnore]
    public string Id { get; set; }

    /// <summary>Nombre que eligió el host.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Tiempo jugado del host, en segundos.</summary>
    public float PlayTime { get; set; }

    /// <summary>Zona del último guardado (nombre interno de la zona del mapa).</summary>
    public string Area { get; set; } = string.Empty;

    /// <summary>Cuándo se guardó por última vez (UTC).</summary>
    public DateTime LastSaved { get; set; }

    /// <summary>
    /// Código de la partida de este mundo: se crea la primera vez que se abre y es siempre el mismo, para que los
    /// compañeros no tengan que volver a escribirlo. Solo está en este PC y nunca va al registro.
    /// </summary>
    public string RoomCode { get; set; } = string.Empty;

    /// <summary>
    /// Etiqueta al azar y estable de este mundo (32 caracteres hexadecimales), distinta del código de la partida: el
    /// anfitrión la manda a los invitados para que reconozcan este mundo al volver a entrar (<see cref="GuestPending"/>) sin
    /// saber nada más de él. Se crea al primer invitado. Vacía en los mundos de antes.
    /// </summary>
    public string WorldTag { get; set; } = string.Empty;

    /// <summary>Modo del mundo: clásico o Acero.</summary>
    public CoopWorldMode Mode { get; set; }

    /// <summary>
    /// Clave de personaje (<c>PlayerKey</c>, al azar, sin datos del jugador) de quien hospeda el mundo: su personaje es el
    /// de la partida principal y los demás van en <c>players/</c>. Si otro hospeda el mundo (se lo pasaron), los
    /// personajes se cambian (<see cref="HostCharacters"/>). Vacía en los mundos de antes.
    /// </summary>
    public string OwnerKey { get; set; } = string.Empty;

    /// <summary>
    /// Mundo de Acero en el que cayó el host: se perdió, como la partida de ese modo jugando solo. No se puede volver a
    /// hostear; solo borrar.
    /// </summary>
    public bool Lost { get; set; }

    /// <summary>
    /// Ajustes del anfitrión para este mundo (pausa, regalar rosarios, ir con un compañero...), por su clave: así un
    /// ajuste nuevo de otra versión no mueve los demás. Ver <c>HostSettings</c>.
    /// </summary>
    public Dictionary<string, int> HostOptions { get; set; } = new();

    /// <summary>
    /// Versión del formato con que se escribió la ficha (<see cref="WorldStore.CurrentFormat"/>). 0 en los mundos de antes de
    /// este dato, que se leen como siempre.
    /// </summary>
    [JsonProperty("formatVersion")]
    public int FormatVersion { get; set; }

    /// <summary>
    /// El mundo (su ficha o su partida) lo guardó una versión más nueva del mod: no se abre ni se escribe, para no
    /// estropearlo. Se calcula al leerlo.
    /// </summary>
    [JsonIgnore]
    public bool NewerVersion { get; set; }

    /// <summary>Si aún no se ha guardado nunca (mundo recién creado: se empieza partida nueva).</summary>
    [JsonIgnore]
    public bool IsNew { get; set; }
}

/// <summary>Cómo acabó restaurar una copia (ver <see cref="WorldStore.RestoreWorld"/>).</summary>
public enum RestoreResult {
    Ok,

    /// <summary>La copia no existe o está incompleta.</summary>
    NotFound,

    /// <summary>No se pudo guardar antes lo de ahora en una copia «antes de restaurar»: no se tocó nada.</summary>
    NoUndoCopy,

    /// <summary>La copia (o el mundo) se guardó con una versión más nueva del mod: no se tocó nada.</summary>
    NewerVersion,

    /// <summary>Falló a mitad, pero el mundo volvió a como estaba.</summary>
    RolledBack,

    /// <summary>Falló a mitad y no se pudo dejar el mundo como estaba del todo: lo de antes está en la copia «antes de restaurar».</summary>
    RollbackFailed,

    /// <summary>Ya hay un personaje esperando a quien entre sin personaje (solo se deja uno): no se tocó nada.</summary>
    ClaimPending
}

/// <summary>Modo de juego de un mundo coop, como los de una partida nueva del juego.</summary>
public enum CoopWorldMode {
    Classic = 0,

    /// <summary>Modo Acero: si el personaje cae, el mundo se pierde.</summary>
    SteelSoul = 1
}

/// <summary>Por qué se hizo una copia de seguridad (va al final de su nombre de carpeta).</summary>
public enum BackupKind {
    /// <summary>Al abrir el mundo (cada sesión).</summary>
    Session,

    /// <summary>Un personaje llegó con menos progreso del que tenía guardado: lo de antes queda aquí.</summary>
    Rescue,

    /// <summary>El estado justo antes de restaurar otra copia, para poder deshacerlo.</summary>
    BeforeRestore
}

/// <summary>Una copia de seguridad de un mundo, para la lista del menú.</summary>
public sealed class BackupInfo {
    /// <summary>Nombre de su carpeta dentro de <c>Backups/</c>.</summary>
    public string Name { get; set; }

    /// <summary>Cuándo se hizo (hora de este PC).</summary>
    public DateTime Date { get; set; }

    public BackupKind Kind { get; set; }

    /// <summary>Tiempo jugado del anfitrión en esa copia, en segundos.</summary>
    public float HostPlayTime { get; set; }

    /// <summary>Cuántos personajes de invitados hay en la copia.</summary>
    public int Characters { get; set; }
}

/// <summary>Un personaje de un mundo o de una copia, con lo que lleva.</summary>
internal sealed class SavedCharacter {
    /// <summary>El anfitrión: su personaje es la partida del mundo.</summary>
    public bool IsHost { get; set; }

    /// <summary>Clave del invitado (nombre de su archivo); null para el anfitrión.</summary>
    public string Key { get; set; }

    /// <summary>Nombre con el que jugó la última vez (vacío en los guardados anteriores a este dato).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Cuándo se guardó (hora de este PC); no aplica al anfitrión.</summary>
    public DateTime LastSaved { get; set; }

    public CharacterSummary Summary { get; set; }

    /// <summary>Lo guardó una versión más nueva del mod: se muestra, pero no se restaura.</summary>
    public bool NewerVersion { get; set; }

    /// <summary>
    /// Nombre del archivo aparte del mundo (<see cref="HostCharacters.PreviousHostExtra"/> o
    /// <see cref="HostCharacters.ClaimableExtra"/>) si el personaje no es de <c>players/</c>; null si es de un invitado con clave.
    /// </summary>
    public string Extra { get; set; }
}

/// <summary>
/// Mundos coop guardados en el PC del host, aparte de las 4 partidas normales del juego (que nunca se tocan):
/// <c>&lt;datos del juego&gt;/SilksongCoop/Worlds/&lt;id&gt;/</c> con <c>info.json</c> (para la lista), <c>world.json</c>
/// (la partida completa, en el mismo formato que la del juego) y <c>players/&lt;clave&gt;.json</c> (el personaje de cada
/// invitado). Cada guardado deja el anterior como <c>.bak</c>.
/// </summary>
internal static class WorldStore {
    /// <summary>Máximo de mundos coop (como las ranuras del juego).</summary>
    public const int MaxWorlds = 4;

    private const string InfoFile = "info.json";
    private const string WorldFile = "world.json";

    /// <summary>Carpeta de las copias de seguridad dentro de la del mundo.</summary>
    public const string BackupFolder = "Backups";

    /// <summary>Carpeta de los personajes de los invitados dentro de la del mundo (y de cada copia).</summary>
    private const string PlayersFolder = "players";

    private const string DateFormat = "yyyy-MM-dd_HH-mm-ss";

    /// <summary>Propiedad del JSON del personaje con el nombre del jugador (la pone el anfitrión; ver <see cref="SaveCharacter"/>).</summary>
    private const string NameProperty = "_name";

    private const int MaxNameLength = 32;

    /// <summary>
    /// Versión del formato de lo que escribe esta clase (ficha, partida del mundo y personajes). Sube cuando un cambio hace
    /// que una versión anterior del mod lea mal lo guardado. Falta en lo guardado antes de este dato: se lee como 0.
    /// </summary>
    public const int CurrentFormat = 1;

    /// <summary>Propiedad con la versión del formato dentro de la partida del mundo y de cada personaje.</summary>
    private const string FormatProperty = "formatVersion";

    /// <summary>La versión al principio del texto de la partida del mundo (se pone ahí al guardar; ver <see cref="WithFormat"/>).</summary>
    private static readonly Regex FormatPrefix = new(@"^\s*\{\s*""formatVersion""\s*:\s*(\d+)\s*,?", RegexOptions.Compiled);

    /// <summary>Nombres que Windows no deja usar como carpeta.</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase) {
        "con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    };

    public static string Root => Path.Combine(Application.persistentDataPath, "SilksongCoop", "Worlds");

    /// <summary>Mundos cuyo problema ya se escribió en el registro: la lista se vuelve a leer cada vez que se abre el menú.</summary>
    private static readonly HashSet<string> Reported = new();

    /// <summary>
    /// Si el id es el de una carpeta de mundo creada por el mod: letras, números y guiones, sin separadores de ruta. Llega
    /// de la lista de carpetas y de las órdenes de prueba; con esto no puede salirse de <see cref="Root"/>.
    /// </summary>
    public static bool IsValidId(string id) {
        if (string.IsNullOrEmpty(id) || id.Length > 64) {
            return false;
        }

        foreach (var c in id) {
            if (!(char.IsLetterOrDigit(c) || c == '-')) {
                return false;
            }
        }

        return true;
    }

    private static string WorldDir(string id) => IsValidId(id) ? Path.Combine(Root, id) : null;

    public static List<CoopWorldInfo> List() {
        var worlds = new List<CoopWorldInfo>();
        if (!Directory.Exists(Root)) {
            return worlds;
        }

        foreach (var dir in Directory.GetDirectories(Root)) {
            var info = ReadInfo(Path.GetFileName(dir));
            if (info != null) {
                worlds.Add(info);
            }
        }

        return worlds.OrderByDescending(w => w.LastSaved).ToList();
    }

    /// <summary>La ficha de un mundo; si falta o está dañada, se rehace a partir de su partida.</summary>
    public static CoopWorldInfo ReadInfo(string id) {
        var dir = WorldDir(id);
        if (dir == null) {
            return null;
        }

        var path = Path.Combine(dir, InfoFile);
        foreach (var candidate in SafeFile.Candidates(path)) {
            try {
                if (!File.Exists(candidate)) {
                    continue;
                }

                // Un archivo vacío da null: tras un apagón puede quedar así
                var info = JsonConvert.DeserializeObject<CoopWorldInfo>(File.ReadAllText(candidate));
                if (info == null) {
                    ReportOnce(id, $"La ficha del mundo {id} ({Path.GetFileName(candidate)}) está vacía");
                    continue;
                }

                if (candidate != path) {
                    ReportOnce(id, $"La ficha del mundo {id} estaba dañada: se usa {Path.GetFileName(candidate)}");
                }

                info.Id = id;
                info.IsNew = !HasSave(dir);
                info.NewerVersion = info.FormatVersion > CurrentFormat || WorldFileVersion(dir) > CurrentFormat;
                if (info.NewerVersion) {
                    ReportOnce(id, $"El mundo {id} se guardó con una versión más nueva del mod (formato {Math.Max(info.FormatVersion, WorldFileVersion(dir))}, " +
                                   $"esta entiende hasta el {CurrentFormat}): no se abre ni se toca hasta actualizar el mod");
                }

                return info;
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                ReportOnce(id, $"No se pudo leer la ficha del mundo {id} ({Path.GetFileName(candidate)}): {e.Message}");
            }
        }

        return RebuildInfo(id);
    }

    /// <summary>
    /// Rehace la ficha de un mundo que tiene partida pero cuya ficha falta o no se puede leer, para que no desaparezca de
    /// la lista tras un corte de luz. El código de la partida no se puede recuperar: se crea uno nuevo al abrirlo.
    /// </summary>
    private static CoopWorldInfo RebuildInfo(string id) {
        var dir = WorldDir(id);
        if (dir == null || !HasSave(dir)) {
            return null;
        }

        if (WorldFileVersion(dir) > CurrentFormat) {
            // Sin ficha y con la partida de una versión más nueva: se muestra, pero ni se lee ni se rehace nada
            ReportOnce(id, $"El mundo {id} se guardó con una versión más nueva del mod y no tiene ficha: no se abre ni se toca hasta actualizar el mod");
            return new CoopWorldInfo {
                Id = id, Name = id, NewerVersion = true, LastSaved = File.GetLastWriteTimeUtc(Path.Combine(dir, WorldFile))
            };
        }

        var data = Load(id);
        if (data == null) {
            ReportOnce(id, $"El mundo {id} no tiene ficha ni partida legible: no se muestra");
            return null;
        }

        var lastSaved = SafeFile.Candidates(Path.Combine(dir, WorldFile)).Where(File.Exists)
            .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.UtcNow).Max();
        var info = new CoopWorldInfo {
            Id = id,
            Name = id,
            PlayTime = data.playerData.playTime,
            Area = data.playerData.mapZone.ToString(),
            LastSaved = lastSaved,
            Mode = data.playerData.permadeathMode == PermadeathModes.Off ? CoopWorldMode.Classic : CoopWorldMode.SteelSoul,
            Lost = data.playerData.permadeathMode == PermadeathModes.Dead
        };

        try {
            WriteInfo(info);
            Log.Warn($"Ficha del mundo {id} rehecha a partir de su partida");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            ReportOnce(id, $"Ficha del mundo {id} rehecha, pero no se pudo guardar: {e.Message}");
        }

        return info;
    }

    /// <summary>Versión del formato de la partida del mundo (la primera de sus archivos que exista); 0 si falta o es de antes.</summary>
    private static int WorldFileVersion(string dir) {
        foreach (var candidate in SafeFile.Candidates(Path.Combine(dir, WorldFile))) {
            try {
                if (!File.Exists(candidate)) {
                    continue;
                }

                // Solo el principio: la partida entera pesa varios MB
                using var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var buffer = new char[256];
                return PrefixVersion(new string(buffer, 0, reader.Read(buffer, 0, buffer.Length)));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Se prueba con el siguiente archivo
            }
        }

        return 0;
    }

    private static int PrefixVersion(string text) {
        var match = FormatPrefix.Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out var version) ? version : 0;
    }

    /// <summary>Candado de <see cref="SerializeLive"/>.</summary>
    private static readonly object LiveSerializeGate = new();

    /// <summary>
    /// La partida viva del juego (<c>gm.playerData</c> y <c>gm.sceneData</c>) a texto, una conversión cada vez. El guardado
    /// del mundo y el mundo para quien entra se arman en otros hilos, y convertir las colecciones de las salas rehace su
    /// lista interna (<c>OnBeforeSerialize</c>): dos a la vez se pisaban. Al entrar alguien justo con el guardado automático,
    /// el mundo le llegaba con huecos (NullReferenceException al leerlo) y se quedaba en el título sin entrar; el archivo
    /// del mundo podía salir igual de roto.
    /// </summary>
    public static string SerializeLive(SaveGameData data) {
        lock (LiveSerializeGate) {
            return SaveDataUtility.SerializeSaveData(data);
        }
    }

    /// <summary>El texto de la partida del mundo con su versión de formato al principio (la lee <see cref="PrefixVersion"/>).</summary>
    private static string WithFormat(string text) {
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) {
            start++;
        }

        if (start >= text.Length || text[start] != '{') {
            return text;
        }

        var next = start + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next])) {
            next++;
        }

        var separator = next < text.Length && text[next] == '}' ? string.Empty : ",";
        return text.Substring(0, start + 1) + $"\"{FormatProperty}\":{CurrentFormat}{separator}" + text.Substring(start + 1);
    }

    /// <summary>El texto de la partida tal como lo escribe el juego: sin la versión de formato que le pone <see cref="WithFormat"/>.</summary>
    private static string WithoutFormat(string text) => FormatPrefix.Replace(text, "{", 1);

    /// <summary>Si el mundo ya se guardó alguna vez (el último guardado o su copia).</summary>
    private static bool HasSave(string dir) => SafeFile.Candidates(Path.Combine(dir, WorldFile)).Any(File.Exists);

    private static void ReportOnce(string id, string message) {
        if (Reported.Add(id + "|" + message)) {
            Log.Warn(message);
        }
    }

    /// <summary>
    /// Lee una de las partidas normales del juego (ranuras 1 a 4) sin tocarla, como lo hace el juego al cargarla (cifrada o
    /// no, y luego JSON). Llama a <paramref name="done"/> en el hilo del juego con la partida, o null si la ranura está
    /// vacía o no se lee.
    /// </summary>
    public static void ReadSlot(int slot, Action<SaveGameData> done) {
        var gm = GameManager.instance;
        if (Platform.Current == null || gm == null || !Platform.IsSaveSlotIndexValid(slot)) {
            done(null);
            return;
        }

        Platform.Current.ReadSaveSlot(slot, bytes => {
            SaveGameData data = null;
            try {
                if (bytes != null && bytes.Length > 0) {
                    data = SaveDataUtility.DeserializeSaveData<SaveGameData>(gm.GetJsonForSaveBytes(bytes));
                    if (data?.playerData == null || data.sceneData == null) {
                        data = null;
                    }
                }
            } catch (Exception e) when (e is not OutOfMemoryException) {
                Log.Warn($"No se pudo leer la partida de la ranura {slot}: {e.Message}");
                data = null;
            }

            done(data);
        });
    }

    /// <summary>
    /// Crea un mundo como copia de una partida del juego: su progreso y el personaje del host. La partida original no se
    /// toca (lo jugado en coop no vuelve a ella). El modo sale de la partida (Acero). Null si ya hay el máximo de mundos o
    /// si la partida de Acero ya se perdió.
    /// </summary>
    public static CoopWorldInfo CreateFromSave(string name, SaveGameData data) {
        var pd = data.playerData;
        if (pd.permadeathMode == PermadeathModes.Dead) {
            Log.Warn("No se crea el mundo: esa partida de Acero ya se perdió");
            return null;
        }

        var mode = pd.permadeathMode == PermadeathModes.On ? CoopWorldMode.SteelSoul : CoopWorldMode.Classic;
        var info = Create(name, mode);
        if (info == null) {
            return null;
        }

        Save(info, data);
        Log.Info($"Mundo coop {info.Name} creado desde una partida ({mode}, {pd.playTime / 3600f:0.0} h)");
        return info;
    }

    /// <summary>
    /// Copia de seguridad del mundo: sus archivos (mundo, ficha, datos y personajes) en
    /// <c>Backups/&lt;fecha y hora&gt;[_tipo]/</c> dentro de su carpeta. Se hace al abrirlo (cada sesión), antes de guardar
    /// un personaje que llega con menos progreso (<see cref="BackupKind.Rescue"/>) y antes de restaurar otra copia. Se
    /// vuelve a una desde el menú (<see cref="RestoreWorld"/>, <see cref="RestoreCharacter"/>). Un fallo no impide seguir.
    /// Devuelve el nombre de la copia, o null si no se hizo. La poda de las viejas nunca borra <paramref name="protect"/>
    /// (la copia que se va a restaurar).
    /// </summary>
    public static string Backup(string id, BackupKind kind = BackupKind.Session, string protect = null) =>
        MakeBackup(id, kind, protect, true, null, null, (warn, message) => {
            if (warn) {
                Log.Warn(message);
            } else {
                Log.Info(message);
            }
        });

    /// <summary>Una sola copia (o poda) a la vez: la de rescate corre en segundo plano y no debe pisar a otra.</summary>
    private static readonly object BackupGate = new();

    /// <summary>
    /// Copia de rescate sin tocar el hilo del juego: no espera a lo que aún se escribe (copia lo que ya está en disco) y
    /// el personaje anterior, que ya está en memoria, se escribe en la copia desde allí (el guardado que sigue pisa su
    /// archivo antes de que la copia llegue a él). <paramref name="done"/> corre en el hilo del juego con el nombre de la
    /// copia (null si no se hizo); el registro de lo que pasó dentro se vuelca allí también.
    /// </summary>
    public static void BackupRescueAsync(string id, string playerKey, JObject previous, Action<string> done) {
        string previousText = null;
        if (previous != null && CharacterKey.IsValid(playerKey)) {
            // El objeto es del que llama y no se vuelve a usar; el texto sale en segundo plano
            previous[FormatProperty] = CurrentFormat;
        } else {
            previous = null;
        }

        var messages = new List<(bool Warn, string Message)>();
        var snapshot = previous;
        Task.Run(() => {
            string name = null;
            try {
                if (snapshot != null) {
                    previousText = snapshot.ToString(Formatting.None);
                }

                name = MakeBackup(id, BackupKind.Rescue, null, false, playerKey, previousText,
                    (warn, message) => { lock (messages) { messages.Add((warn, message)); } });
            } catch (Exception e) {
                lock (messages) {
                    messages.Add((true, $"Copia de rescate en segundo plano: {e.GetType().Name}: {e.Message}"));
                }
            }

            MainThread.Post(() => {
                lock (messages) {
                    foreach (var (warn, message) in messages) {
                        if (warn) {
                            Log.Warn(message);
                        } else {
                            Log.Info(message);
                        }
                    }
                }

                done?.Invoke(name);
            });
        });
    }

    private static string MakeBackup(string id, BackupKind kind, string protect, bool flush, string previousKey, string previousText,
        Action<bool, string> report) {
        try {
            var dir = WorldDir(id);
            if (dir == null || !HasSave(dir)) {
                return null;
            }

            lock (BackupGate) {
                // Lo que aún se está escribiendo en segundo plano entra en la copia
                if (flush) {
                    SafeFile.Flush(SafeFile.WaitMilliseconds);
                }

                var backups = Path.Combine(dir, BackupFolder);
                var name = DateTime.Now.ToString(DateFormat) + Suffix(kind);
                var target = Path.Combine(backups, name);
                // Dos en el mismo segundo (un rescate justo al abrir): la segunda lleva número
                for (var i = 2; Directory.Exists(target); i++) {
                    target = Path.Combine(backups, $"{name}-{i}");
                }

                Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(dir, "*.json")) {
                    CopyFile(file, Path.Combine(target, Path.GetFileName(file)), flush);
                }

                var players = Path.Combine(dir, PlayersFolder);
                var playersTarget = Path.Combine(target, PlayersFolder);
                if (Directory.Exists(players)) {
                    Directory.CreateDirectory(playersTarget);
                    foreach (var file in Directory.GetFiles(players, "*.json")) {
                        CopyFile(file, Path.Combine(playersTarget, Path.GetFileName(file)), flush);
                    }
                }

                if (previousKey != null && previousText != null) {
                    // El personaje anterior, desde memoria: el archivo del disco puede estar ya pisado
                    Directory.CreateDirectory(playersTarget);
                    File.WriteAllText(Path.Combine(playersTarget, previousKey + ".json"), previousText);
                }

                try {
                    PruneBackups(backups, protect);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    // La copia ya está hecha: que no se pueda podar no la invalida
                    report(true, $"No se pudieron podar las copias viejas del mundo: {e.Message}");
                }

                report(false, $"Copia de seguridad del mundo en {BackupFolder}/{Path.GetFileName(target)}");
                return Path.GetFileName(target);
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            report(true, $"No se pudo hacer la copia de seguridad del mundo: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Copia un archivo del mundo. Sin esperar a las escrituras (<paramref name="strict"/> falso), un archivo puede estar
    /// justo entre «se apartó el anterior» y «entra el nuevo»: entonces se toma su <c>.bak</c>.
    /// </summary>
    private static void CopyFile(string source, string target, bool strict) {
        try {
            File.Copy(source, target, true);
        } catch (FileNotFoundException) when (!strict && File.Exists(source + ".bak")) {
            File.Copy(source + ".bak", target, true);
        }
    }

    private static string Suffix(BackupKind kind) => kind switch {
        BackupKind.Rescue => "_rescue",
        BackupKind.BeforeRestore => "_before-restore",
        _ => string.Empty
    };

    private static BackupKind KindOf(string name) =>
        name.Contains("_rescue") ? BackupKind.Rescue
        : name.Contains("_before-restore") ? BackupKind.BeforeRestore
        : BackupKind.Session;

    /// <summary>Borra las copias que ya no hacen falta (ver <see cref="BackupRetention"/>).</summary>
    private static void PruneBackups(string backups, string protect) {
        var names = Directory.GetDirectories(backups).Select(Path.GetFileName).ToList();
        var keep = BackupRetention.Keep(names, n => KindOf(n) == BackupKind.Session, protect);
        foreach (var name in names.Where(n => !keep.Contains(n))) {
            Directory.Delete(Path.Combine(backups, name), true);
        }
    }

    /// <summary>Copias de un mundo, de la más nueva a la más vieja (sin leer sus partidas: solo la ficha).</summary>
    public static List<BackupInfo> ListBackups(string id) {
        var list = new List<BackupInfo>();
        var dir = WorldDir(id);
        var backups = dir == null ? null : Path.Combine(dir, BackupFolder);
        if (backups == null || !Directory.Exists(backups)) {
            return list;
        }

        foreach (var folder in Directory.GetDirectories(backups).OrderByDescending(d => d, StringComparer.Ordinal)) {
            var name = Path.GetFileName(folder);
            if (name.Length < DateFormat.Length || !DateTime.TryParseExact(name.Substring(0, DateFormat.Length), DateFormat,
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) {
                continue;
            }

            if (!File.Exists(Path.Combine(folder, WorldFile))) {
                continue;
            }

            var backup = new BackupInfo { Name = name, Date = date, Kind = KindOf(name) };
            backup.HostPlayTime = ReadBackupInfo(folder)?.PlayTime ?? 0f;
            var players = Path.Combine(folder, PlayersFolder);
            backup.Characters = Directory.Exists(players) ? Directory.GetFiles(players, "*.json").Length : 0;
            list.Add(backup);
        }

        return list;
    }

    /// <summary>La ficha guardada dentro de una copia (null si falta o no se lee: la copia se ve igual, sin esos datos).</summary>
    private static CoopWorldInfo ReadBackupInfo(string folder) {
        try {
            return JsonConvert.DeserializeObject<CoopWorldInfo>(File.ReadAllText(Path.Combine(folder, InfoFile)));
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            return null;
        }
    }

    /// <summary>
    /// Quién hay en una copia (o en el mundo tal como está, con <paramref name="backup"/> null) y qué lleva cada uno: el
    /// anfitrión (la partida del mundo) y cada personaje de <c>players/</c>. Lee las partidas: solo al abrir una copia.
    /// </summary>
    internal static List<SavedCharacter> ReadCharacters(string id, string backup) {
        var list = new List<SavedCharacter>();
        var dir = FolderOf(id, backup);
        if (dir == null) {
            return list;
        }

        foreach (var candidate in SafeFile.Candidates(Path.Combine(dir, WorldFile))) {
            try {
                if (!File.Exists(candidate)) {
                    continue;
                }

                var world = JObject.Parse(File.ReadAllText(candidate));
                list.Add(new SavedCharacter {
                    IsHost = true, Summary = CharacterSummary.From(world["playerData"] as JObject), NewerVersion = IsNewer(world)
                });
                break;
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer la partida de la copia {backup ?? "actual"} del mundo {id}: {e.Message}");
            }
        }

        var players = Path.Combine(dir, PlayersFolder);
        if (!Directory.Exists(players)) {
            return list;
        }

        foreach (var file in Directory.GetFiles(players, "*.json").OrderBy(f => f, StringComparer.Ordinal)) {
            var key = Path.GetFileNameWithoutExtension(file);
            if (!CharacterKey.IsValid(key)) {
                continue;
            }

            try {
                var character = JObject.Parse(File.ReadAllText(file));
                list.Add(new SavedCharacter {
                    Key = key,
                    Name = SavedName(character),
                    LastSaved = File.GetLastWriteTime(file),
                    Summary = CharacterSummary.From(character),
                    NewerVersion = IsNewer(character)
                });
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer un personaje de la copia {backup ?? "actual"} del mundo {id}: {e.Message}");
            }
        }

        return list;
    }

    /// <summary>Carpeta del mundo o de una de sus copias (null si el nombre de la copia no es uno de los suyos).</summary>
    private static string FolderOf(string id, string backup) {
        var dir = WorldDir(id);
        if (dir == null) {
            return null;
        }

        if (backup == null) {
            return dir;
        }

        // Solo nombres de la lista: nunca una ruta que salga de la carpeta de copias
        var backups = Path.Combine(dir, BackupFolder);
        if (!Directory.Exists(backups) ||
            !Directory.GetDirectories(backups).Select(Path.GetFileName).Contains(backup, StringComparer.Ordinal)) {
            return null;
        }

        return Path.Combine(backups, backup);
    }

    /// <summary>
    /// Vuelve el mundo entero a una copia: la partida (el anfitrión y todo lo compartido), sus datos y los personajes que
    /// había entonces. Los personajes que llegaron después se quedan como están. Antes se copia el estado actual
    /// (<see cref="BackupKind.BeforeRestore"/>), para poder deshacerlo. Solo desde el menú, sin el mundo abierto.
    /// </summary>
    public static RestoreResult RestoreWorld(CoopWorldInfo info, string backup) {
        _restores++;
        var source = FolderOf(info.Id, backup);
        if (source == null || !File.Exists(Path.Combine(source, WorldFile))) {
            return RestoreResult.NotFound;
        }

        var dir = WorldDir(info.Id);
        if (info.NewerVersion || FolderHasNewer(source)) {
            Log.Warn($"No se restaura el mundo {info.Name} a la copia {backup}: se guardó con una versión más nueva del mod");
            return RestoreResult.NewerVersion;
        }

        try {
            // Sin copia de lo de ahora no se toca nada: si algo sale mal, no habría a dónde volver
            var hadSave = HasSave(dir);
            var undo = Backup(info.Id, BackupKind.BeforeRestore, backup);
            if (hadSave && undo == null) {
                Log.Error($"No se restaura el mundo {info.Name} a la copia {backup}: no se pudo guardar antes lo de ahora en una copia " +
                          "«antes de restaurar» (el mundo no se tocó)");
                return RestoreResult.NoUndoCopy;
            }

            var undoFolder = undo == null ? null : FolderOf(info.Id, undo);
            var written = new List<string>();
            var before = (info.OwnerKey, info.PlayTime, info.Area, info.LastSaved, info.IsNew);
            try {
                foreach (var file in Directory.GetFiles(source, "*.json")) {
                    var fileName = Path.GetFileName(file);
                    // La ficha se rehace abajo: conserva el nombre, el código, el modo y los ajustes de ahora
                    if (fileName != InfoFile) {
                        var path = Path.Combine(dir, fileName);
                        written.Add(path);
                        SafeFile.Write(path, File.ReadAllText(file));
                    }
                }

                var players = Path.Combine(source, PlayersFolder);
                if (Directory.Exists(players)) {
                    var target = Path.Combine(dir, PlayersFolder);
                    Directory.CreateDirectory(target);
                    foreach (var file in Directory.GetFiles(players, "*.json")) {
                        var path = Path.Combine(target, Path.GetFileName(file));
                        written.Add(path);
                        SafeFile.Write(path, File.ReadAllText(file));
                    }
                }

                // El personaje de la partida de la copia era el de quien hospedaba entonces: el dueño vuelve con ella, y si hoy
                // la abre otro, el cambio de anfitrión (HostCharacters) pone cada personaje en su sitio
                var owner = ReadBackupInfo(source)?.OwnerKey;
                if (CharacterKey.IsValid(owner)) {
                    info.OwnerKey = owner;
                }

                var data = Load(info.Id);
                if (data != null) {
                    info.PlayTime = data.playerData.playTime;
                    info.Area = data.playerData.mapZone.ToString();
                }

                info.LastSaved = DateTime.UtcNow;
                info.IsNew = false;
                written.Add(Path.Combine(dir, InfoFile));
                WriteInfo(info);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Error($"Falló a mitad la restauración del mundo {info.Name} a la copia {backup}: {e.Message}");
                (info.OwnerKey, info.PlayTime, info.Area, info.LastSaved, info.IsNew) = before;
                return Rollback(info.Name, dir, undoFolder, written) ? RestoreResult.RolledBack : RestoreResult.RollbackFailed;
            }

            Log.Info($"Mundo {info.Name} restaurado a la copia {backup} (lo de antes, en {undo ?? "ninguna copia"})");
            return RestoreResult.Ok;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Error($"No se pudo restaurar el mundo {info.Name} a la copia {backup}: {e.Message}");
            return RestoreResult.NotFound;
        }
    }

    /// <summary>
    /// Deja los archivos que una restauración llegó a escribir como estaban en la copia «antes de restaurar»; los que no
    /// estaban (los creó la restauración) se borran. Devuelve false si algo no se pudo devolver.
    /// </summary>
    private static bool Rollback(string worldName, string dir, string undoFolder, List<string> written) {
        var ok = true;
        foreach (var path in written) {
            try {
                var relative = path.Substring(dir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var saved = undoFolder == null ? null : Path.Combine(undoFolder, relative);
                if (saved != null && File.Exists(saved)) {
                    SafeFile.Write(path, File.ReadAllText(saved));
                } else {
                    foreach (var extra in new[] { path, path + ".tmp" }) {
                        if (File.Exists(extra)) {
                            File.Delete(extra);
                        }
                    }
                }
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                ok = false;
                Log.Error($"No se pudo devolver {Path.GetFileName(path)} del mundo {worldName} a como estaba: {e.Message}");
            }
        }

        if (ok) {
            Log.Warn($"El mundo {worldName} volvió a como estaba antes de la restauración que falló");
        } else {
            Log.Error($"El mundo {worldName} quedó a medias: lo de antes está en la copia «antes de restaurar» " +
                      $"{(undoFolder == null ? "(ninguna)" : Path.GetFileName(undoFolder))}");
        }

        return ok;
    }

    /// <summary>Si algún archivo de una copia (partida, ficha o personajes) se guardó con una versión más nueva del mod.</summary>
    private static bool FolderHasNewer(string folder) {
        try {
            if (WorldFileVersion(folder) > CurrentFormat || ReadBackupInfo(folder)?.FormatVersion > CurrentFormat) {
                return true;
            }

            var players = Path.Combine(folder, PlayersFolder);
            return Directory.Exists(players) && Directory.GetFiles(players, "*.json").Any(file => IsNewer(JObject.Parse(File.ReadAllText(file))));
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            // Una copia que no se puede leer entera falla al restaurarse, con su propio aviso
            return false;
        }
    }

    /// <summary>
    /// Vuelve un solo personaje (de un invitado) a como estaba en una copia; el mundo y los demás no se tocan. Antes se
    /// copia el estado actual, para poder deshacerlo. Solo desde el menú, sin el mundo abierto.
    /// </summary>
    public static RestoreResult RestoreCharacter(CoopWorldInfo info, string backup, string playerKey) {
        _restores++;
        var source = FolderOf(info.Id, backup);
        if (source == null || !CharacterKey.IsValid(playerKey)) {
            return RestoreResult.NotFound;
        }

        var file = Path.Combine(Path.Combine(source, PlayersFolder), playerKey + ".json");
        if (!File.Exists(file)) {
            return RestoreResult.NotFound;
        }

        try {
            var text = File.ReadAllText(file);
            var path = CharacterPath(info.Id, playerKey);
            ReadCharacterFile(info.Id, playerKey, out var currentNewer);
            if (info.NewerVersion || currentNewer || IsNewer(JObject.Parse(text))) {
                Log.Warn($"No se restaura el personaje {Short(playerKey)} a la copia {backup}: se guardó con una versión más nueva del mod");
                return RestoreResult.NewerVersion;
            }

            var dir = WorldDir(info.Id);
            var hadFile = SafeFile.Candidates(path).Any(File.Exists);
            var undo = Backup(info.Id, BackupKind.BeforeRestore, backup);
            if ((hadFile || HasSave(dir)) && undo == null) {
                Log.Error($"No se restaura el personaje {Short(playerKey)} a la copia {backup}: no se pudo guardar antes lo de ahora " +
                          "en una copia «antes de restaurar» (no se tocó nada)");
                return RestoreResult.NoUndoCopy;
            }

            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                SafeFile.Write(path, text);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Error($"Falló la restauración del personaje {Short(playerKey)} a la copia {backup}: {e.Message}");
                return Rollback($"{info.Name} (personaje {Short(playerKey)})", dir, undo == null ? null : FolderOf(info.Id, undo),
                    new List<string> { path })
                    ? RestoreResult.RolledBack
                    : RestoreResult.RollbackFailed;
            }

            Log.Info($"Personaje {Short(playerKey)} del mundo {info.Name} restaurado a la copia {backup} " +
                     $"(lo de antes, en {undo ?? "ninguna copia"})");
            return RestoreResult.Ok;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            Log.Error($"No se pudo restaurar el personaje {Short(playerKey)} a la copia {backup}: {e.Message}");
            return RestoreResult.NotFound;
        }
    }

    /// <summary>
    /// Los personajes guardados del mundo que no son el del anfitrión (<paramref name="exceptKey"/> es su clave): los de
    /// <c>players/</c> y los que esperan a quien entre sin personaje (<see cref="HostCharacters.PreviousHostExtra"/> y
    /// <see cref="HostCharacters.ClaimableExtra"/>). Lee los archivos: solo al abrir la página de personajes.
    /// </summary>
    internal static List<SavedCharacter> ReadStoredCharacters(string id, string exceptKey) {
        var list = new List<SavedCharacter>();
        var dir = WorldDir(id);
        if (dir == null) {
            return list;
        }

        foreach (var name in new[] { HostCharacters.PreviousHostExtra, HostCharacters.ClaimableExtra }) {
            var character = LoadExtra(id, name);
            if (character == null) {
                continue;
            }

            var file = SafeFile.Candidates(Path.Combine(dir, name + ".json")).FirstOrDefault(File.Exists);
            list.Add(new SavedCharacter {
                Extra = name,
                Name = SavedName(character),
                LastSaved = file == null ? DateTime.MinValue : File.GetLastWriteTime(file),
                Summary = CharacterSummary.From(character),
                NewerVersion = IsNewer(character)
            });
        }

        var players = Path.Combine(dir, PlayersFolder);
        if (!Directory.Exists(players)) {
            return list;
        }

        foreach (var file in Directory.GetFiles(players, "*.json").OrderBy(f => f, StringComparer.Ordinal)) {
            var key = Path.GetFileNameWithoutExtension(file);
            if (!CharacterKey.IsValid(key) || key == exceptKey) {
                continue;
            }

            try {
                var character = JObject.Parse(File.ReadAllText(file));
                list.Add(new SavedCharacter {
                    Key = key,
                    Name = SavedName(character),
                    LastSaved = File.GetLastWriteTime(file),
                    Summary = CharacterSummary.From(character),
                    NewerVersion = IsNewer(character)
                });
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer un personaje del mundo {id}: {e.Message}");
            }
        }

        return list;
    }

    /// <summary>
    /// Un personaje guardado tal como lo usa el juego (sin la versión de formato): el de <c>players/</c> con su clave o el
    /// archivo aparte <paramref name="extra"/>. <paramref name="newer"/> si lo guardó una versión más nueva del mod (entonces no se usa).
    /// </summary>
    internal static JObject ReadStoredCharacter(string id, string key, string extra, out bool newer) {
        newer = false;
        if (extra != null) {
            var data = LoadExtra(id, extra);
            newer = IsNewer(data);
            return newer ? null : data;
        }

        var character = ReadCharacterFile(id, key, out newer);
        if (newer) {
            return null;
        }

        character?.Remove(FormatProperty);
        return character;
    }

    /// <summary>Quita el personaje de un jugador del mundo, con su copia (si no, se volvería a leer la copia).</summary>
    internal static void DeleteCharacter(string worldId, string playerKey) {
        var path = CharacterPath(worldId, playerKey);
        if (path == null) {
            return;
        }

        foreach (var candidate in new[] { path, path + ".bak", path + ".tmp" }) {
            if (File.Exists(candidate)) {
                File.Delete(candidate);
            }
        }
    }

    /// <summary>Ruta, relativa a la carpeta del mundo, del archivo de un personaje de <c>players/</c> (para <see cref="RollbackChanges"/>).</summary>
    internal static string CharacterRelative(string playerKey) => Path.Combine(PlayersFolder, playerKey + ".json");

    internal const string WorldRelative = WorldFile;
    internal const string InfoRelative = InfoFile;

    /// <summary>
    /// Deja los archivos (rutas relativas a la carpeta del mundo) como estaban en la copia <paramref name="undo"/> («antes de
    /// restaurar»), después de un cambio que falló a mitad. Los que no estaban en la copia se borran. False si algo no se pudo devolver.
    /// </summary>
    internal static bool RollbackChanges(CoopWorldInfo info, string undo, IEnumerable<string> relatives) {
        var dir = WorldDir(info.Id);
        SafeFile.Flush(SafeFile.WaitMilliseconds);
        return Rollback(info.Name, dir, undo == null ? null : FolderOf(info.Id, undo), relatives.Select(r => Path.Combine(dir, r)).ToList());
    }

    /// <summary>Principio de la clave de un personaje: para el registro y el menú, sin la clave entera.</summary>
    public static string Short(string playerKey) =>
        string.IsNullOrEmpty(playerKey) ? "?" : playerKey.Substring(0, Math.Min(6, playerKey.Length));

    /// <summary>
    /// El nombre guardado con un personaje: lo pone el anfitrión al guardarlo (el que llega de otro PC se descarta), para
    /// reconocer a cada uno en las copias de seguridad. Vacío en los guardados anteriores a este dato.
    /// </summary>
    public static string SavedName(JObject character) =>
        character?[NameProperty] is JValue { Type: JTokenType.String } value ? CleanName((string) value) : string.Empty;

    private static string CleanName(string name) =>
        new string((name ?? string.Empty).Where(c => !char.IsControl(c)).Take(MaxNameLength).ToArray()).Trim();

    /// <summary>Borra un mundo y sus copias de este PC. Solo toca la carpeta del mundo; las partidas del juego no.</summary>
    public static void Delete(string id) {
        var dir = WorldDir(id);
        if (dir != null && Directory.Exists(dir)) {
            // Un guardado pendiente en segundo plano volvería a crear la carpeta después de borrarla
            SafeFile.Flush(SafeFile.WaitMilliseconds);
            Directory.Delete(dir, true);
            Log.Info($"Mundo coop borrado: {id}");
        }
    }

    /// <summary>Crea un mundo vacío (se empezará con partida nueva). Null si ya hay el máximo.</summary>
    public static CoopWorldInfo Create(string name, CoopWorldMode mode = CoopWorldMode.Classic) {
        if (List().Count >= MaxWorlds) {
            Log.Warn($"No se crea el mundo: ya hay {MaxWorlds}");
            return null;
        }

        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) {
            name = Lang.T("Mundo coop", "Coop world");
        }

        if (name.Length > 40) {
            name = name.Substring(0, 40);
        }

        var baseId = new string(name.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (baseId.Length == 0 || ReservedNames.Contains(baseId)) {
            baseId = "world";
        }

        var id = baseId;
        for (var i = 2; Directory.Exists(Path.Combine(Root, id)); i++) {
            id = $"{baseId}-{i}";
        }

        Directory.CreateDirectory(Path.Combine(Root, id));
        var info = new CoopWorldInfo {
            Id = id, Name = name, LastSaved = DateTime.UtcNow, IsNew = true, Mode = mode, OwnerKey = Settings.Current.PlayerKey
        };
        WriteInfo(info);
        Log.Info($"Mundo coop creado: {name} ({mode})");
        return info;
    }

    /// <summary>Lee la partida de un mundo (null si es nuevo o no se pudo leer).</summary>
    public static SaveGameData Load(string id) {
        var dir = WorldDir(id);
        if (dir == null) {
            return null;
        }

        var path = Path.Combine(dir, WorldFile);
        foreach (var candidate in SafeFile.Candidates(path)) {
            if (!File.Exists(candidate)) {
                continue;
            }

            try {
                var text = File.ReadAllText(candidate);
                if (PrefixVersion(text) > CurrentFormat) {
                    ReportOnce(id, $"La partida del mundo {id} se guardó con una versión más nueva del mod: no se carga");
                    return null;
                }

                var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(WithoutFormat(text));
                if (data?.playerData != null && data.sceneData != null) {
                    if (candidate != path) {
                        Log.Warn($"El mundo {id} estaba dañado: se cargó {Path.GetFileName(candidate)}");
                    }

                    return data;
                }

                Log.Warn($"El guardado {Path.GetFileName(candidate)} del mundo {id} está vacío");
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer {Path.GetFileName(candidate)} del mundo {id}: {e.Message}");
            }
        }

        return null;
    }

    /// <summary>Guarda la partida de un mundo (el guardado anterior queda como copia).</summary>
    public static void Save(CoopWorldInfo info, SaveGameData data) {
        var dir = WorldDir(info.Id) ?? throw new InvalidOperationException("Id de mundo no válido");
        Directory.CreateDirectory(dir);
        data.playerData.UpdateDate();
        // Texto y disco en segundo plano, como guarda el juego sus partidas: en el hilo del juego eran 50–70 ms cada 30 s
        SafeFile.WriteLater(Path.Combine(dir, WorldFile), () => WithFormat(SerializeLive(data)));

        info.PlayTime = data.playerData.playTime;
        info.Area = data.playerData.mapZone.ToString();
        info.LastSaved = DateTime.UtcNow;
        info.IsNew = false;
        // Modo Acero: el juego guarda la muerte de verdad con permadeathMode = Dead antes de llevar a su pantalla final
        if (data.playerData.permadeathMode == PermadeathModes.Dead && !info.Lost) {
            info.Lost = true;
            Log.Info($"Mundo de Acero perdido: {info.Name}");
        }

        // La ficha también en el hilo del disco: escribirla con WriteThrough en el del juego eran varios ms por guardado
        WriteInfo(info, later: true);
    }

    /// <summary>Personaje guardado de un jugador en este mundo (null si es la primera vez).</summary>
    public static JObject LoadCharacter(string worldId, string playerKey) {
        var character = ReadCharacterFile(worldId, playerKey, out var newer);
        if (newer) {
            ReportOnce(worldId, $"El personaje {Short(playerKey)} del mundo {worldId} se guardó con una versión más nueva del mod: no se carga");
            return null;
        }

        // La versión del formato es del archivo, no del personaje: no se queda en lo que se envía
        character?.Remove(FormatProperty);
        return character;
    }

    /// <summary>
    /// El personaje tal como está en el disco, con su versión de formato; <paramref name="newer"/> si lo guardó una versión
    /// más nueva del mod (el objeto sale igual, para mirarlo, no para usarlo).
    /// </summary>
    private static JObject ReadCharacterFile(string worldId, string playerKey, out bool newer) {
        newer = false;
        var path = CharacterPath(worldId, playerKey);
        if (path == null) {
            return null;
        }

        // El anterior (.bak) si el último no está o no se puede leer: el juego pudo cerrarse justo al guardarlo
        foreach (var candidate in SafeFile.Candidates(path)) {
            try {
                if (File.Exists(candidate)) {
                    var character = JObject.Parse(File.ReadAllText(candidate));
                    if (candidate != path) {
                        Log.Warn($"Un personaje estaba dañado o faltaba: se cargó {Path.GetFileName(candidate)}");
                    }

                    newer = IsNewer(character);
                    return character;
                }
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer un personaje ({Path.GetFileName(candidate)}): {e.Message}");
            }
        }

        return null;
    }

    /// <summary>Si un personaje guardado lleva una versión de formato que esta versión del mod no entiende (si falta, es 0).</summary>
    private static bool IsNewer(JObject character) =>
        character?[FormatProperty] is JValue { Type: JTokenType.Integer } version && (long) version > CurrentFormat;

    /// <summary>
    /// Como el mundo: se escribe aparte y el anterior queda como <c>.bak</c>. Con <paramref name="name"/> (el del jugador, que
    /// pone el anfitrión) el personaje lo lleva guardado; sin él se conserva el que ya tenía. Un nombre que venga dentro del
    /// personaje (de otro PC) se descarta.
    /// </summary>
    /// <param name="handOver">
    /// Quien llama ya no usa <paramref name="character"/>: el texto se arma en el hilo del disco y el objeto se queda con la
    /// versión y el nombre puestos.
    /// </param>
    /// <returns>false si no se guardó (el que hay es de una versión más nueva del mod).</returns>
    public static bool SaveCharacter(string worldId, string playerKey, JObject character, string name = null, bool handOver = false) {
        var path = CharacterPath(worldId, playerKey) ?? throw new InvalidOperationException("Id o clave no válidos");
        var stampKey = worldId + "/" + playerKey;
        var clean = CleanName(name);
        // Si lo último que se escribió en ese archivo fue de aquí (y nada se restauró desde entonces), no es de una versión
        // más nueva y no hace falta leerlo e interpretarlo otra vez (cada 30 s por invitado)
        var ours = clean.Length > 0 && WriteRestores.TryGetValue(stampKey, out var restoresAtWrite) && restoresAtWrite == _restores;
        if (!ours) {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var existing = ReadCharacterFile(worldId, playerKey, out var newer);
            if (newer) {
                ReportOnce(worldId, $"No se guarda el personaje {Short(playerKey)} del mundo {worldId}: el que hay se guardó con una versión más nueva del mod");
                return false;
            }

            if (clean.Length == 0) {
                clean = SavedName(existing);
            }
        }

        character.Remove(NameProperty);
        if (clean.Length > 0) {
            character[NameProperty] = clean;
        }

        character[FormatProperty] = CurrentFormat;
        LastWrite[stampKey] = ++_writes;
        WriteRestores[stampKey] = _restores;
        if (handOver) {
            // En segundo plano, también el texto: llega uno por invitado cada 30 s
            SafeFile.WriteLater(path, () => character.ToString(Formatting.None));
            return true;
        }

        // El texto se arma aquí y la versión se quita después: el objeto sigue siendo del que llama
        var text = character.ToString(Formatting.None);
        character.Remove(FormatProperty);

        // En segundo plano: llega uno por invitado cada 30 s y escribirlo en el hilo del juego era un tirón
        SafeFile.WriteLater(path, text);
        return true;
    }

    // Escrituras de personajes desde este proceso: con ellas se sabe si un archivo sigue siendo el último que se guardó aquí
    private static int _restores;
    private static long _writes;
    private static readonly Dictionary<string, long> LastWrite = new();
    private static readonly Dictionary<string, int> WriteRestores = new();

    /// <summary>
    /// Cambia cada vez que se escribe ese personaje o se restaura algo: lo que se recuerde de él (un resumen) vale mientras
    /// no cambie.
    /// </summary>
    public static (int Restores, long Write) CharacterStamp(string worldId, string playerKey) =>
        (_restores, LastWrite.TryGetValue(worldId + "/" + playerKey, out var write) ? write : 0L);

    /// <summary>
    /// Si lo que se mandó a escribir del personaje ya no está esperando en la cola del hilo de escritura (no bloquea: se
    /// pregunta cada cuadro). Falso si el id o la clave no valen.
    /// </summary>
    public static bool IsCharacterWritten(string worldId, string playerKey) {
        var path = CharacterPath(worldId, playerKey);
        return path != null && SafeFile.WaitFor(path, 0);
    }

    /// <summary>
    /// Si la última escritura del personaje falló (tras <see cref="IsCharacterWritten"/>: lo que quedó en el disco no es lo
    /// último que se mandó). Falso si el id o la clave no valen.
    /// </summary>
    public static bool CharacterWriteFailed(string worldId, string playerKey) {
        var path = CharacterPath(worldId, playerKey);
        return path != null && SafeFile.HasFailed(path);
    }

    /// <summary>La clave debe ser hexadecimal (<see cref="CharacterKey"/>): no puede salirse de la carpeta del mundo.</summary>
    private static string CharacterPath(string worldId, string playerKey) {
        var dir = WorldDir(worldId);
        return dir == null || !CharacterKey.IsValid(playerKey) ? null : Path.Combine(dir, "players", playerKey + ".json");
    }

    /// <summary>Un archivo de datos del coop dentro del mundo (p. ej. las llaves gastadas); null si no está o no se lee.</summary>
    public static JObject LoadExtra(string worldId, string name) {
        var dir = WorldDir(worldId);
        if (dir == null) {
            return null;
        }

        var path = Path.Combine(dir, name + ".json");
        foreach (var candidate in SafeFile.Candidates(path)) {
            try {
                if (File.Exists(candidate)) {
                    return JObject.Parse(File.ReadAllText(candidate));
                }
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer {Path.GetFileName(candidate)} del mundo: {e.Message}");
            }
        }

        return null;
    }

    /// <summary>Guarda un archivo de datos del coop dentro del mundo (con copia, como el mundo).</summary>
    public static void SaveExtra(string worldId, string name, JObject data) {
        var dir = WorldDir(worldId) ?? throw new InvalidOperationException("Id de mundo no válido");
        SafeFile.Write(Path.Combine(dir, name + ".json"), data.ToString(Formatting.None));
    }

    /// <summary>Quita un archivo de datos del coop del mundo, con su copia (si no, se volvería a leer la copia).</summary>
    public static void DeleteExtra(string worldId, string name) {
        var dir = WorldDir(worldId);
        if (dir == null) {
            return;
        }

        foreach (var candidate in SafeFile.Candidates(Path.Combine(dir, name + ".json"))) {
            try {
                if (File.Exists(candidate)) {
                    File.Delete(candidate);
                }
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo quitar {Path.GetFileName(candidate)} del mundo: {e.Message}");
            }
        }
    }

    /// <summary>Guarda los datos de la lista del mundo (p. ej. su código nuevo) sin tocar la partida.</summary>
    public static void UpdateInfo(CoopWorldInfo info) => WriteInfo(info);

    /// <summary>Como <see cref="UpdateInfo"/>, pero por el hilo de escritura: queda en orden con lo que ya se mandó escribir.</summary>
    public static void UpdateInfoLater(CoopWorldInfo info) => WriteInfo(info, later: true);

    /// <summary>Con copia: un apagón no debe dejar la ficha vacía.</summary>
    private static void WriteInfo(CoopWorldInfo info, bool later = false) {
        var dir = WorldDir(info.Id) ?? throw new InvalidOperationException("Id de mundo no válido");
        if (info.NewerVersion) {
            // Escribirla con el formato de esta versión estropearía lo que guardó la más nueva
            Log.Warn($"No se escribe la ficha del mundo {info.Id}: se guardó con una versión más nueva del mod");
            return;
        }

        info.FormatVersion = CurrentFormat;
        // El texto se arma aquí (la ficha puede cambiar después); quien la lea espera a que se escriba lo pendiente
        var text = JsonConvert.SerializeObject(info, Formatting.Indented);
        if (later) {
            SafeFile.WriteLater(Path.Combine(dir, InfoFile), text);
        } else {
            SafeFile.Write(Path.Combine(dir, InfoFile), text);
        }
    }
}
