using System;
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
            var json = JObject.Parse(SaveDataUtility.SerializeSaveData(data));
            var previous = CharacterData.ExtractFromSave(json);
            if (previous == null) {
                return data;
            }

            previous = CharacterData.Sanitize(previous);
            if (CharacterKey.IsValid(world.OwnerKey)) {
                WorldStore.SaveCharacter(world.Id, world.OwnerKey, previous);
            } else {
                WorldStore.SaveExtra(world.Id, PreviousHostExtra, previous);
            }

            var fresh = CharacterData.CreateNew(data.playerData);
            var sharedMap = world.HostOptions == null ||
                            !world.HostOptions.TryGetValue(Features.HostSettings.SharedMapOption.Key, out var map) || map == 0;
            CharacterData.ApplyToWorld(json, mine != null ? CharacterData.Sanitize(mine) : fresh, fresh, sharedMap);
            var result = SaveDataUtility.DeserializeSaveData<SaveGameData>(json.ToString(Newtonsoft.Json.Formatting.None));
            if (result?.playerData == null) {
                Log.Warn("Cambio de anfitrión: la partida con tu personaje no se pudo leer; se abre como estaba");
                return data;
            }

            Log.Info($"Cambio de anfitrión en {world.Name}: el personaje de quien lo hospedaba se guardó aparte y se carga " +
                     $"el tuyo ({(mine != null ? "guardado" : "nuevo")})");
            world.OwnerKey = myKey;
            WorldStore.UpdateInfo(world);
            return result;
        } catch (Exception e) {
            Log.Error($"Cambio de anfitrión fallido en {world.Name}; se abre como estaba: {e.Message}");
            return data;
        }
    }

    /// <summary>
    /// El personaje para un invitado sin clave conocida en el mundo: si quedó guardado el del anfitrión anterior (sin clave)
    /// y el invitado no tiene personaje o el suyo es casi nuevo, es el suyo. Lo pasa a su clave y lo devuelve.
    /// </summary>
    public static JObject Claim(CoopWorldInfo world, string key, JObject character, int playerId) {
        if (world == null || !CharacterKey.IsValid(key) ||
            CharacterData.PlayTimeOf(character) >= ClaimMaxPlayTime || WorldStore.LoadExtra(world.Id, PreviousHostExtra) is not { } previous ||
            CharacterData.PlayTimeOf(previous) <= CharacterData.PlayTimeOf(character)) {
            return character;
        }

        if (character != null) {
            // El casi nuevo no se pierde: queda en las copias de seguridad del mundo y aquí al lado
            WorldStore.SaveExtra(world.Id, "replaced-" + key, character);
        }

        previous = CharacterData.Sanitize(previous);
        WorldStore.SaveCharacter(world.Id, key, previous);
        WorldStore.DeleteExtra(world.Id, PreviousHostExtra);
        Log.Info($"El jugador {playerId} recupera el personaje con el que hospedaba este mundo");
        return previous;
    }
}
