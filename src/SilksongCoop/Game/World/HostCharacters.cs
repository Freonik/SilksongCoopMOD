using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// Cambio de anfitrión de un mundo. El personaje de quien hospeda es el de la partida principal y los demás van en
/// <c>players/</c>; si el mundo pasa a otro PC (se copia su carpeta) y lo hospeda otro jugador, al abrirlo se cambian:
/// el personaje de la partida pasa a <c>players/</c> con la clave de su dueño y el de quien abre ahora pasa a la partida.
/// Así nadie juega con el personaje de otro ni empieza de cero (con el prólogo) en un mundo donde ya jugó.
/// </summary>
internal static class HostCharacters {
    /// <summary>
    /// Personaje del anfitrión anterior cuando no se sabe su clave (mundos de antes de la 0.42.0): lo reclama el primer
    /// invitado que entra sin personaje propio, o con uno casi nuevo.
    /// </summary>
    public const string PreviousHostExtra = "previous-host";

    /// <summary>
    /// Personaje que el anfitrión dejó esperando desde el menú de personajes («Para el próximo que entre sin personaje»): lo
    /// reclama el primer invitado que entra en las mismas condiciones que con <see cref="PreviousHostExtra"/>. Solo cabe uno.
    /// </summary>
    public const string ClaimableExtra = "claimable";

    /// <summary>Un personaje con menos de esto jugado se cambia por el del anfitrión anterior (se lo dieron nuevo por error).</summary>
    private const float ClaimMaxPlayTime = 30 * 60f;

    /// <summary>
    /// Deja en la partida el personaje de quien abre el mundo. Devuelve la partida que se debe cargar (la misma si no
    /// hacía falta cambiar nada o si algo falla).
    /// </summary>
    public static SaveGameData TakeOver(CoopWorldInfo world, SaveGameData data) {
        var myKey = Settings.Current.PlayerKey;
        if (world == null || data == null || !CharacterKey.IsValid(myKey) || world.OwnerKey == myKey) {
            return data;
        }

        var mine = WorldStore.LoadCharacter(world.Id, myKey);
        if (string.IsNullOrEmpty(world.OwnerKey) && mine == null) {
            // Mundo de antes o creado aquí: quien lo abre sin personaje propio en él es su dueño
            world.OwnerKey = myKey;
            WorldStore.UpdateInfo(world);
            return data;
        }

        try {
            var result = ReplaceHost(world, data, mine, out var previous);
            if (previous == null) {
                return data;
            }

            if (result?.playerData == null) {
                Log.Warn("Cambio de anfitrión: la partida con tu personaje no se pudo leer; se abre como estaba");
                return data;
            }

            // La partida que se escribe es una copia: Save la pasa a texto en el hilo del disco y la que se devuelve la carga
            // y la cambia el juego enseguida. Se hace antes de escribir nada, por si falla
            var onDisk = SaveDataUtility.DeserializeSaveData<SaveGameData>(SaveDataUtility.SerializeSaveData(result));
            if (CharacterKey.IsValid(world.OwnerKey)) {
                WorldStore.SaveCharacter(world.Id, world.OwnerKey, previous);
            } else {
                WorldStore.SaveExtra(world.Id, PreviousHostExtra, previous);
            }

            Log.Info($"Cambio de anfitrión en {world.Name}: el personaje de quien lo hospedaba se guardó aparte y se carga " +
                     $"el tuyo ({(mine != null ? "guardado" : "nuevo")})");
            // Antes solo se escribía la ficha con el dueño nuevo y la partida seguía con el personaje del anterior hasta el
            // siguiente guardado: un cierre de golpe entre medias hacía jugar al nuevo anfitrión con el personaje del
            // anterior. Ahora todo se escribe ya y en este orden: el personaje apartado (ya en el disco), la ficha y la
            // partida. Un corte entre la ficha y la partida deja el fallo de antes, pero con el apartado ya a salvo; al revés
            // (partida nueva con la ficha vieja), al volver a abrir se apartaría el personaje propio encima del ajeno
            if (!SafeFile.Flush(SafeFile.WaitMilliseconds)) {
                Log.Warn("Cambio de anfitrión: el personaje apartado aún no está en el disco; se sigue igualmente");
            }

            world.OwnerKey = myKey;
            WorldStore.UpdateInfo(world);
            // UpdateInfo y Save escriben en el hilo del disco: se espera a cada uno para que el orden en el disco sea de verdad
            // ficha → partida y no quede nada a medias si el juego se cierra de golpe justo después de cargar
            if (!SafeFile.Flush(SafeFile.WaitMilliseconds)) {
                Log.Warn("Cambio de anfitrión: la ficha con el dueño nuevo aún no está en el disco; se sigue igualmente");
            }

            try {
                WorldStore.Save(world, onDisk);
                if (!SafeFile.Flush(SafeFile.WaitMilliseconds)) {
                    Log.Warn("Cambio de anfitrión: la partida con tu personaje aún no está en el disco; se sigue igualmente");
                }
            } catch (Exception e) {
                // La ficha ya dice que el dueño es quien abre: se carga su personaje igualmente (no el de antes) y la
                // partida queda bien en el siguiente guardado, como antes de este cambio
                Log.Warn($"Cambio de anfitrión: no se pudo guardar ya la partida con tu personaje ({e.Message}); se guardará en el próximo guardado");
            }

            return result;
        } catch (Exception e) {
            Log.Error($"Cambio de anfitrión fallido en {world.Name}; se abre como estaba: {e.Message}");
            return data;
        }
    }

    /// <summary>
    /// Pone <paramref name="incoming"/> (o uno nuevo si es null) como personaje de la partida del mundo. Devuelve la partida
    /// resultante y, en <paramref name="previous"/>, el personaje que había (ya limpio); null en <paramref name="previous"/>
    /// si la partida no lo lleva. No escribe nada en el disco.
    /// </summary>
    private static SaveGameData ReplaceHost(CoopWorldInfo world, SaveGameData data, JObject incoming, out JObject previous) {
        previous = null;
        var json = JObject.Parse(SaveDataUtility.SerializeSaveData(data));
        var extracted = CharacterData.ExtractFromSave(json);
        if (extracted == null) {
            return null;
        }

        previous = CharacterData.Sanitize(extracted);
        var fresh = CharacterData.CreateNew(data.playerData);
        var sharedMap = world.HostOptions == null ||
                        !world.HostOptions.TryGetValue(Features.HostSettings.SharedMapOption.Key, out var map) || map == 0;
        CharacterData.ApplyToWorld(json, incoming != null ? CharacterData.Sanitize(incoming) : fresh, fresh, sharedMap);
        return SaveDataUtility.DeserializeSaveData<SaveGameData>(json.ToString(Formatting.None));
    }

    /// <summary>
    /// El personaje para un invitado sin clave conocida en el mundo: si quedó guardado el del anfitrión anterior (sin clave)
    /// y el invitado no tiene personaje o el suyo es casi nuevo, es el suyo. Lo pasa a su clave y lo devuelve.
    /// </summary>
    public static JObject Claim(CoopWorldInfo world, string key, JObject character, int playerId) {
        if (world == null || !CharacterKey.IsValid(key) || CharacterData.PlayTimeOf(character) >= ClaimMaxPlayTime) {
            return character;
        }

        // El del anfitrión anterior primero; luego el que dejó esperando el anfitrión desde el menú
        var source = PreviousHostExtra;
        var previous = WorldStore.LoadExtra(world.Id, source);
        if (previous == null) {
            source = ClaimableExtra;
            previous = WorldStore.LoadExtra(world.Id, source);
        }

        if (previous == null || CharacterData.PlayTimeOf(previous) <= CharacterData.PlayTimeOf(character)) {
            return character;
        }

        if (character != null) {
            // El casi nuevo no se pierde: queda en las copias de seguridad del mundo y aquí al lado
            WorldStore.SaveExtra(world.Id, "replaced-" + key, character);
        }

        previous = CharacterData.Sanitize(previous);
        WorldStore.SaveCharacter(world.Id, key, previous);
        WorldStore.DeleteExtra(world.Id, source);
        Log.Info(source == PreviousHostExtra
            ? $"El jugador {playerId} recupera el personaje con el que hospedaba este mundo"
            : $"El jugador {playerId} se queda el personaje que el anfitrión dejó esperando en este mundo");
        return previous;
    }

    /// <summary>Si ya hay un personaje esperando a quien entre sin personaje (el del anfitrión anterior o uno dejado desde el menú).</summary>
    public static bool HasClaimable(string worldId) =>
        WorldStore.LoadExtra(worldId, PreviousHostExtra) != null || WorldStore.LoadExtra(worldId, ClaimableExtra) != null;

    /// <summary>
    /// «Es mío»: el anfitrión se queda con un personaje guardado del mundo. El de la partida pasa a <c>players/</c> con la
    /// clave de su dueño (la del anfitrión si el mundo no tiene) y el elegido pasa a la partida; su archivo se quita. Antes se
    /// hace una copia «antes de restaurar» y, si falla a mitad, todo vuelve a como estaba. Solo con el mundo cerrado (lo
    /// comprueba el menú).
    /// </summary>
    public static RestoreResult TakeStored(CoopWorldInfo world, SavedCharacter stored) {
        var myKey = Settings.Current.PlayerKey;
        if (world == null || stored == null || !CharacterKey.IsValid(myKey) || (stored.Extra == null && !CharacterKey.IsValid(stored.Key))) {
            return RestoreResult.NotFound;
        }

        var label = stored.Extra ?? WorldStore.Short(stored.Key);
        var hostKey = CharacterKey.IsValid(world.OwnerKey) ? world.OwnerKey : myKey;
        try {
            var chosen = WorldStore.ReadStoredCharacter(world.Id, stored.Key, stored.Extra, out var newer);
            // Donde se guarda el de la partida: si ahí hay uno de una versión más nueva, no se pisa
            WorldStore.ReadStoredCharacter(world.Id, hostKey, null, out var hostNewer);
            if (world.NewerVersion || newer || hostNewer) {
                Log.Warn($"No se cambia al personaje {label} del mundo {world.Name}: se guardó con una versión más nueva del mod");
                return RestoreResult.NewerVersion;
            }

            var data = WorldStore.Load(world.Id);
            if (chosen == null || data == null) {
                Log.Warn($"No se cambia al personaje {label} del mundo {world.Name}: no se pudo leer el personaje o la partida");
                return RestoreResult.NotFound;
            }

            var result = ReplaceHost(world, data, chosen, out var previous);
            if (previous == null || result?.playerData == null) {
                Log.Warn($"No se cambia al personaje {label} del mundo {world.Name}: la partida con ese personaje no se pudo armar");
                return RestoreResult.NotFound;
            }

            // Hasta aquí no se ha escrito nada; sin copia para deshacer, tampoco después
            var undo = WorldStore.Backup(world.Id, BackupKind.BeforeRestore);
            if (undo == null) {
                Log.Error($"No se cambia al personaje {label} del mundo {world.Name}: no se pudo guardar antes lo de ahora en una copia " +
                          "«antes de restaurar» (no se tocó nada)");
                return RestoreResult.NoUndoCopy;
            }

            var touched = new List<string> { WorldStore.CharacterRelative(hostKey), WorldStore.WorldRelative, WorldStore.InfoRelative };
            var oldOwner = world.OwnerKey;
            try {
                WorldStore.SaveCharacter(world.Id, hostKey, previous);
                if (stored.Extra != null) {
                    touched.Add(stored.Extra + ".json");
                    WorldStore.DeleteExtra(world.Id, stored.Extra);
                } else if (stored.Key != hostKey) {
                    touched.Add(WorldStore.CharacterRelative(stored.Key));
                    WorldStore.DeleteCharacter(world.Id, stored.Key);
                }

                world.OwnerKey = myKey;
                WorldStore.Save(world, result);
                SafeFile.Flush(SafeFile.WaitMilliseconds);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) {
                Log.Error($"Falló a mitad el cambio al personaje {label} del mundo {world.Name}: {e.Message}");
                world.OwnerKey = oldOwner;
                return WorldStore.RollbackChanges(world, undo, touched) ? RestoreResult.RolledBack : RestoreResult.RollbackFailed;
            }

            Log.Info($"El anfitrión se quedó con el personaje {label} del mundo {world.Name}; el de la partida se guardó " +
                     $"como {WorldStore.Short(hostKey)} (lo de antes, en {undo})");
            return RestoreResult.Ok;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            Log.Error($"No se pudo cambiar al personaje {label} del mundo {world.Name}: {e.Message}");
            return RestoreResult.NotFound;
        }
    }

    /// <summary>
    /// «Para el próximo que entre sin personaje»: un personaje de <c>players/</c> pasa a <see cref="ClaimableExtra"/> y
    /// <see cref="Claim"/> se lo da al primer invitado que entre sin personaje propio o con uno casi nuevo. Solo cabe uno
    /// esperando. Antes se hace una copia «antes de restaurar» y, si falla a mitad, todo vuelve a como estaba.
    /// </summary>
    public static RestoreResult LeaveForNext(CoopWorldInfo world, SavedCharacter stored) {
        if (world == null || stored == null || stored.Extra != null || !CharacterKey.IsValid(stored.Key)) {
            return RestoreResult.NotFound;
        }

        var label = WorldStore.Short(stored.Key);
        try {
            if (HasClaimable(world.Id)) {
                return RestoreResult.ClaimPending;
            }

            var chosen = WorldStore.ReadStoredCharacter(world.Id, stored.Key, null, out var newer);
            if (world.NewerVersion || newer) {
                Log.Warn($"No se deja al personaje {label} del mundo {world.Name} para el próximo: se guardó con una versión más nueva del mod");
                return RestoreResult.NewerVersion;
            }

            if (chosen == null) {
                return RestoreResult.NotFound;
            }

            var undo = WorldStore.Backup(world.Id, BackupKind.BeforeRestore);
            if (undo == null) {
                Log.Error($"No se deja al personaje {label} del mundo {world.Name} para el próximo: no se pudo guardar antes lo de ahora " +
                          "en una copia «antes de restaurar» (no se tocó nada)");
                return RestoreResult.NoUndoCopy;
            }

            var touched = new List<string> { ClaimableExtra + ".json", WorldStore.CharacterRelative(stored.Key) };
            try {
                WorldStore.SaveExtra(world.Id, ClaimableExtra, chosen);
                WorldStore.DeleteCharacter(world.Id, stored.Key);
                SafeFile.Flush(SafeFile.WaitMilliseconds);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) {
                Log.Error($"Falló a mitad dejar al personaje {label} del mundo {world.Name} para el próximo: {e.Message}");
                return WorldStore.RollbackChanges(world, undo, touched) ? RestoreResult.RolledBack : RestoreResult.RollbackFailed;
            }

            Log.Info($"El personaje {label} del mundo {world.Name} queda esperando a quien entre sin personaje (lo de antes, en {undo})");
            return RestoreResult.Ok;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            Log.Error($"No se pudo dejar al personaje {label} del mundo {world.Name} para el próximo: {e.Message}");
            return RestoreResult.NotFound;
        }
    }
}
