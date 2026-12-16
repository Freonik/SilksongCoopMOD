using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Copia local del último personaje que un invitado subió al anfitrión. Si el anfitrión se cae, o el envío sale hacia nadie
/// justo antes de notarlo, lo hecho desde el último guardado que llegó se perdía. Ahora cada guardado deja aquí su copia, el
/// anfitrión confirma cada personaje que guarda (<see cref="Confirmed"/>) y la copia se borra al confirmarse. Si no se
/// confirmó, al volver a entrar en ese mundo se recupera (<see cref="TryRecover"/>).
/// </summary>
internal static class GuestPending {
    /// <summary>Las copias de más días que esto se borran solas.</summary>
    private const int MaxAgeDays = 30;

    /// <summary>Margen al comparar el tiempo jugado de la copia con el confirmado (segundos).</summary>
    private const float PlayTimeMargin = 0.5f;

    private static string _label;
    private static float _storedPlayTime = -1f;

    /// <summary>
    /// Misiones del grupo terminadas en el personaje recuperado de la copia local (su recompensa ya está en él). El
    /// anfitrión calcula las perdidas con su copia, más vieja, y las manda igual: no se deben dar otra vez.
    /// </summary>
    private static HashSet<string> _recoveredQuests;

    private static string Dir => Path.Combine(Application.persistentDataPath, "SilksongCoop", "GuestPending");

    private static string PathOf(string label) => Path.Combine(Dir, label + ".json");

    /// <summary>
    /// La etiqueta del mundo que manda el anfitrión (32 hexadecimales al azar, no derivada del código de la partida). La
    /// copia se llama como su SHA-256 recortado: el nombre del archivo no revela nada del mundo ni de su anfitrión.
    /// </summary>
    public static void SetWorldTag(string tag) {
        if (!CharacterKey.IsValid(tag)) {
            return;
        }

        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("guestpending|" + tag));
        var text = new StringBuilder(16);
        for (var i = 0; i < 8; i++) {
            text.Append(hash[i].ToString("x2"));
        }

        _label = text.ToString();
        _storedPlayTime = -1f;
        _recoveredQuests = null;
    }

    /// <summary>Se salió del mundo: la etiqueta ya no vale hasta que llegue la de otro mundo.</summary>
    public static void Forget() {
        _label = null;
        _storedPlayTime = -1f;
        _recoveredQuests = null;
    }

    /// <summary>
    /// Las misiones terminadas del personaje recuperado en la última entrada (null si no se recuperó nada). Se entregan una
    /// sola vez: quien las toma decide cuánto valen.
    /// </summary>
    public static HashSet<string> TakeRecoveredQuests() {
        var quests = _recoveredQuests;
        _recoveredQuests = null;
        return quests;
    }

    /// <summary>Guarda la copia local del personaje que se va a enviar (en segundo plano, con <see cref="SafeFile"/>).</summary>
    public static void Store(JObject character) {
        if (_label == null || character == null) {
            return;
        }

        try {
            Directory.CreateDirectory(Dir);
            _storedPlayTime = CharacterData.PlayTimeOf(character);
            // El texto también en el hilo del disco: el personaje ya extraído no cambia
            SafeFile.WriteLater(PathOf(_label), () => character.ToString(Formatting.None));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudo guardar la copia local del personaje: {e.Message}");
        }
    }

    /// <summary>
    /// El anfitrión guardó en el mundo un personaje con este tiempo jugado: si la copia local no tiene más, ya no hace falta.
    /// </summary>
    public static void Confirmed(float playTime) {
        if (_label == null || _storedPlayTime < 0f || float.IsNaN(playTime) || playTime < _storedPlayTime - PlayTimeMargin) {
            return;
        }

        Delete(_label);
        _storedPlayTime = -1f;
    }

    /// <summary>
    /// Al recibir el mundo del anfitrión: si la copia local de ese mundo tiene más tiempo jugado que el personaje que mandó el
    /// anfitrión, se aplica a la partida recibida. Si no tiene más, se borra sin tocar nada. Sin etiqueta, o con una copia de
    /// otro mundo, no se toca nada.
    /// </summary>
    /// <returns>La partida con el personaje recuperado, o null si no hubo nada que recuperar.</returns>
    public static SaveGameData TryRecover(SaveGameData world, bool sharedMap) {
        if (_label == null) {
            return null;
        }

        var label = _label;
        _recoveredQuests = null;
        try {
            var path = PathOf(label);
            JObject saved = null;
            foreach (var candidate in SafeFile.Candidates(path)) {
                if (!File.Exists(candidate)) {
                    continue;
                }

                try {
                    saved = JObject.Parse(File.ReadAllText(candidate));
                    break;
                } catch (JsonException e) {
                    Log.Warn($"La copia local del personaje ({Path.GetFileName(candidate)}) no se pudo leer: {e.Message}");
                }
            }

            if (saved == null) {
                return null;
            }

            saved = CharacterData.Sanitize(saved);
            var mine = CharacterData.PlayTimeOf(saved);
            var host = world.playerData.playTime;
            if (mine <= host + PlayTimeMargin) {
                Log.Info($"Copia local del personaje ({WorldStore.Short(label)}): {mine:0} s jugados, el anfitrión tiene {host:0} s; no hace falta recuperarla");
                Delete(label);
                return null;
            }

            var json = JObject.Parse(SaveDataUtility.SerializeSaveData(world));
            CharacterData.ApplyToWorld(json, saved, null, sharedMap);
            var result = SaveDataUtility.DeserializeSaveData<SaveGameData>(json.ToString(Formatting.None));
            if (result?.playerData == null || result.sceneData == null) {
                Log.Warn("La copia local del personaje no se pudo aplicar al mundo recibido: se entra con el del anfitrión");
                return null;
            }

            _recoveredQuests = CharacterData.QuestsDone(saved);
            Log.Info($"Se recuperó el personaje de la copia local ({WorldStore.Short(label)}): {mine:0} s jugados frente a {host:0} s del anfitrión");
            return result;
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) {
            Log.Warn($"No se pudo recuperar la copia local del personaje: {e.Message}");
            return null;
        }
    }

    /// <summary>Borra las copias de más de 30 días (al abrir una sesión de invitado).</summary>
    public static void PurgeOld() {
        try {
            if (!Directory.Exists(Dir)) {
                return;
            }

            var limit = DateTime.UtcNow.AddDays(-MaxAgeDays);
            foreach (var file in Directory.GetFiles(Dir, "*.json*")) {
                if (File.GetLastWriteTimeUtc(file) < limit) {
                    File.Delete(file);
                    Log.Info("Copia local de un personaje de hace más de 30 días borrada");
                }
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudieron revisar las copias locales antiguas: {e.Message}");
        }
    }

    private static void Delete(string label) {
        // En el hilo de los guardados, después de lo que se esté escribiendo de esa copia
        SafeFile.DeleteLater(PathOf(label));
    }
}
