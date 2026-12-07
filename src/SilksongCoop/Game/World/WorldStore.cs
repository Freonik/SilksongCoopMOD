using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    /// <summary>Si aún no se ha guardado nunca (mundo recién creado: se empieza partida nueva).</summary>
    [JsonIgnore]
    public bool IsNew { get; set; }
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
    /// Devuelve el nombre de la copia, o null si no se hizo.
    /// </summary>
    public static string Backup(string id, BackupKind kind = BackupKind.Session) {
        try {
            var dir = WorldDir(id);
            if (dir == null || !HasSave(dir)) {
                return null;
            }

            // Lo que aún se está escribiendo en segundo plano entra en la copia
            SafeFile.Flush(SafeFile.WaitMilliseconds);
            var backups = Path.Combine(dir, BackupFolder);
            var name = DateTime.Now.ToString(DateFormat) + Suffix(kind);
            var target = Path.Combine(backups, name);
            // Dos en el mismo segundo (un rescate justo al abrir): la segunda lleva número
            for (var i = 2; Directory.Exists(target); i++) {
                target = Path.Combine(backups, $"{name}-{i}");
            }

            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(dir, "*.json")) {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }

            var players = Path.Combine(dir, PlayersFolder);
            if (Directory.Exists(players)) {
                var playersTarget = Path.Combine(target, PlayersFolder);
                Directory.CreateDirectory(playersTarget);
                foreach (var file in Directory.GetFiles(players, "*.json")) {
                    File.Copy(file, Path.Combine(playersTarget, Path.GetFileName(file)), true);
                }
            }

            PruneBackups(backups);
            Log.Info($"Copia de seguridad del mundo en {BackupFolder}/{Path.GetFileName(target)}");
            return Path.GetFileName(target);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudo hacer la copia de seguridad del mundo: {e.Message}");
            return null;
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
    private static void PruneBackups(string backups) {
        var names = Directory.GetDirectories(backups).Select(Path.GetFileName).ToList();
        var keep = BackupRetention.Keep(names, n => KindOf(n) == BackupKind.Session);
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
                list.Add(new SavedCharacter { IsHost = true, Summary = CharacterSummary.From(world["playerData"] as JObject) });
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
                    Summary = CharacterSummary.From(character)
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
    public static bool RestoreWorld(CoopWorldInfo info, string backup) {
        var source = FolderOf(info.Id, backup);
        if (source == null || !File.Exists(Path.Combine(source, WorldFile))) {
            return false;
        }

        try {
            var undo = Backup(info.Id, BackupKind.BeforeRestore);
            var dir = WorldDir(info.Id);
            foreach (var file in Directory.GetFiles(source, "*.json")) {
                var fileName = Path.GetFileName(file);
                // La ficha se rehace abajo: conserva el nombre, el código, el modo y los ajustes de ahora
                if (fileName != InfoFile) {
                    SafeFile.Write(Path.Combine(dir, fileName), File.ReadAllText(file));
                }
            }

            var players = Path.Combine(source, PlayersFolder);
            if (Directory.Exists(players)) {
                var target = Path.Combine(dir, PlayersFolder);
                Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(players, "*.json")) {
                    SafeFile.Write(Path.Combine(target, Path.GetFileName(file)), File.ReadAllText(file));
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
            WriteInfo(info);
            Log.Info($"Mundo {info.Name} restaurado a la copia {backup} (lo de antes, en {undo ?? "ninguna copia"})");
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Error($"No se pudo restaurar el mundo {info.Name} a la copia {backup}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Vuelve un solo personaje (de un invitado) a como estaba en una copia; el mundo y los demás no se tocan. Antes se
    /// copia el estado actual, para poder deshacerlo. Solo desde el menú, sin el mundo abierto.
    /// </summary>
    public static bool RestoreCharacter(CoopWorldInfo info, string backup, string playerKey) {
        var source = FolderOf(info.Id, backup);
        if (source == null || !CharacterKey.IsValid(playerKey)) {
            return false;
        }

        var file = Path.Combine(Path.Combine(source, PlayersFolder), playerKey + ".json");
        if (!File.Exists(file)) {
            return false;
        }

        try {
            var undo = Backup(info.Id, BackupKind.BeforeRestore);
            var path = CharacterPath(info.Id, playerKey);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SafeFile.Write(path, File.ReadAllText(file));
            Log.Info($"Personaje {Short(playerKey)} del mundo {info.Name} restaurado a la copia {backup} " +
                     $"(lo de antes, en {undo ?? "ninguna copia"})");
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Error($"No se pudo restaurar el personaje {Short(playerKey)} a la copia {backup}: {e.Message}");
            return false;
        }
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
                var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(File.ReadAllText(candidate));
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
        SafeFile.WriteLater(Path.Combine(dir, WorldFile), () => SaveDataUtility.SerializeSaveData(data));

        info.PlayTime = data.playerData.playTime;
        info.Area = data.playerData.mapZone.ToString();
        info.LastSaved = DateTime.UtcNow;
        info.IsNew = false;
        // Modo Acero: el juego guarda la muerte de verdad con permadeathMode = Dead antes de llevar a su pantalla final
        if (data.playerData.permadeathMode == PermadeathModes.Dead && !info.Lost) {
            info.Lost = true;
            Log.Info($"Mundo de Acero perdido: {info.Name}");
        }

        WriteInfo(info);
    }

    /// <summary>Personaje guardado de un jugador en este mundo (null si es la primera vez).</summary>
    public static JObject LoadCharacter(string worldId, string playerKey) {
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

                    return character;
                }
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo leer un personaje ({Path.GetFileName(candidate)}): {e.Message}");
            }
        }

        return null;
    }

    /// <summary>
    /// Como el mundo: se escribe aparte y el anterior queda como <c>.bak</c>. Con <paramref name="name"/> (el del jugador, que
    /// pone el anfitrión) el personaje lo lleva guardado; sin él se conserva el que ya tenía. Un nombre que venga dentro del
    /// personaje (de otro PC) se descarta.
    /// </summary>
    public static void SaveCharacter(string worldId, string playerKey, JObject character, string name = null) {
        var path = CharacterPath(worldId, playerKey) ?? throw new InvalidOperationException("Id o clave no válidos");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var clean = CleanName(name);
        if (clean.Length == 0) {
            clean = SavedName(LoadCharacter(worldId, playerKey));
        }

        character.Remove(NameProperty);
        if (clean.Length > 0) {
            character[NameProperty] = clean;
        }

        // En segundo plano: llega uno por invitado cada 30 s y escribirlo en el hilo del juego era un tirón
        SafeFile.WriteLater(path, character.ToString(Formatting.None));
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

    /// <summary>Con copia: un apagón no debe dejar la ficha vacía.</summary>
    private static void WriteInfo(CoopWorldInfo info) {
        var dir = WorldDir(info.Id) ?? throw new InvalidOperationException("Id de mundo no válido");
        SafeFile.Write(Path.Combine(dir, InfoFile), JsonConvert.SerializeObject(info, Formatting.Indented));
    }
}
