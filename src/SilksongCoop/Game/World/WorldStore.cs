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

    /// <summary>Carpeta de las copias de seguridad dentro de la del mundo, y cuántas se guardan.</summary>
    public const string BackupFolder = "Backups";

    private const int MaxBackups = 5;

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
    /// Copia de seguridad del mundo al abrirlo (cada sesión): sus archivos (mundo, ficha y personajes) en
    /// <c>Backups/&lt;fecha y hora&gt;/</c> dentro de su carpeta. Se guardan las últimas <see cref="MaxBackups"/>. Para volver
    /// a una, se copian sus archivos encima de los del mundo con el juego cerrado. Un fallo no impide abrir el mundo.
    /// </summary>
    public static void Backup(string id) {
        try {
            var dir = WorldDir(id);
            if (dir == null || !HasSave(dir)) {
                return;
            }

            // Lo que aún se está escribiendo en segundo plano entra en la copia
            SafeFile.Flush(SafeFile.WaitMilliseconds);
            var backups = Path.Combine(dir, BackupFolder);
            var target = Path.Combine(backups, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(dir, "*.json")) {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }

            var players = Path.Combine(dir, "players");
            if (Directory.Exists(players)) {
                var playersTarget = Path.Combine(target, "players");
                Directory.CreateDirectory(playersTarget);
                foreach (var file in Directory.GetFiles(players, "*.json")) {
                    File.Copy(file, Path.Combine(playersTarget, Path.GetFileName(file)), true);
                }
            }

            // Solo las últimas: los nombres son la fecha, así que el orden alfabético es el del tiempo
            var old = Directory.GetDirectories(backups).OrderBy(d => d, StringComparer.Ordinal).ToList();
            for (var i = 0; i < old.Count - MaxBackups; i++) {
                Directory.Delete(old[i], true);
            }

            Log.Info($"Copia de seguridad del mundo en {BackupFolder}/{Path.GetFileName(target)}");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudo hacer la copia de seguridad del mundo: {e.Message}");
        }
    }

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

    /// <summary>Como el mundo: se escribe aparte y el anterior queda como <c>.bak</c>.</summary>
    public static void SaveCharacter(string worldId, string playerKey, JObject character) {
        var path = CharacterPath(worldId, playerKey) ?? throw new InvalidOperationException("Id o clave no válidos");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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
