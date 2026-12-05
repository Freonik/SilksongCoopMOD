using System;
using System.IO;
using BepInEx;
using Newtonsoft.Json;

namespace SilksongCoop.Util;

/// <summary>
/// Ajustes del jugador, en <c>SilksongCoop.settings.json</c> junto al registro. Solo lo que el menú recuerda: el nombre,
/// el último puerto, la última dirección y la clave de personaje (que identifica al jugador en los mundos de otros hosts).
/// El código de la partida no se guarda nunca.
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

    /// <summary>Skin de Hornet de este PC (nombre de su carpeta; vacío = la normal). Ver <see cref="Game.Features.Skins"/>.</summary>
    public string SkinName = string.Empty;

    /// <summary>Si este PC ve las skins de los demás (ajuste propio; apagado, los demás se ven normales).</summary>
    public bool ShowOthersSkins = true;

    /// <summary>Volumen en % del sonido de revivir en este PC (uno de <see cref="Game.Features.ReviveAudio.VolumeSteps"/>; 100 = el del juego, sin añadir nada).</summary>
    public int ReviveVolume = 100;

    /// <summary>
    /// Al entrar por primera vez en el mundo de otro (sin personaje guardado allí): si su Hornet empieza al nivel del
    /// anfitrión (máscaras, seda, aguja, habilidades, blasones y herramientas) o de cero. Solo cuenta para un personaje
    /// nuevo; el que ya existe en ese mundo no cambia.
    /// </summary>
    public bool StartAtHostLevel = true;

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
                    EnsurePlayerKey();
                    return;
                }
            } catch (Exception e) when (e is IOException or JsonException) {
                Log.Warn($"No se pudieron leer los ajustes ({e.GetType().Name}): se prueba con la copia anterior");
            }
        }

        EnsurePlayerKey();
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

        SkinName = (SkinName ?? string.Empty).Trim();
        if (SkinName.Length > 64) {
            SkinName = SkinName.Substring(0, 64);
        }

        ReviveVolume = Game.Features.ReviveAudio.SnapVolume(ReviveVolume);

        if (CapeColor < 0 || CapeColor >= Game.Features.CapeColor.Count) {
            CapeColor = 0;
        }
    }
}
