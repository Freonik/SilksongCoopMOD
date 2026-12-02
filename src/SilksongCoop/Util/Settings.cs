using System;
using System.IO;
using BepInEx;
using Newtonsoft.Json;

namespace SilksongCoop.Util;

/// <summary>
/// Ajustes del jugador, en <c>SilksongCoop.settings.json</c> junto al registro. Solo lo que el menú recuerda: el nombre,
/// el último puerto y la última dirección. El código de la partida no se guarda nunca.
/// </summary>
internal sealed class Settings {
    public const string FileName = "SilksongCoop.settings.json";

    /// <summary>Nombre con el que aparece el jugador ante sus compañeros.</summary>
    public string PlayerName = "Hornet";

    /// <summary>Último puerto usado para hostear o unirse.</summary>
    public int Port = Game.CoopRunner.DefaultPort;

    /// <summary>Última dirección del host a la que se unió.</summary>
    public string LastAddress = string.Empty;

    public static Settings Current { get; private set; } = new();

    private static string FilePath => Path.Combine(Paths.BepInExRootPath, FileName);

    /// <summary>Lee los ajustes (los de fábrica si no existen o están rotos).</summary>
    public static void Load() {
        foreach (var path in SafeFile.Candidates(FilePath)) {
            try {
                if (!File.Exists(path)) {
                    continue;
                }

                var loaded = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));
                if (loaded != null) {
                    Current = loaded;
                    Current.Fix();
                    return;
                }
            } catch (Exception e) when (e is IOException or JsonException) {
                Log.Warn($"No se pudieron leer los ajustes ({e.GetType().Name}): se prueba con la copia anterior");
            }
        }
    }

    public static void Save() {
        try {
            SafeFile.Write(FilePath, JsonConvert.SerializeObject(Current, Formatting.Indented));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudieron guardar los ajustes: {e.Message}");
        }
    }

    /// <summary>Un archivo editado a mano no debe romper el menú.</summary>
    private void Fix() {
        PlayerName = string.IsNullOrWhiteSpace(PlayerName) ? "Hornet" : Session.GameSession.CleanName(PlayerName);
        LastAddress = (LastAddress ?? string.Empty).Trim();
        if (Port is <= 0 or >= 65536) {
            Port = Game.CoopRunner.DefaultPort;
        }
    }
}
