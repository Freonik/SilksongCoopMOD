using System;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Plugin;

/// <summary>
/// Punto de entrada del mod como plugin de BepInEx 5. Abre el registro propio (<c>BepInEx/SilksongCoop.log</c>), escribe
/// la cabecera y comprueba la versión del juego. Si no es una comprobada, el mod no parchea nada y el juego sigue normal.
/// </summary>
[BepInPlugin(Guid, ModName, ModVersion)]
public sealed class CoopPlugin : BaseUnityPlugin {
    public const string Guid = "silksong.coop";
    public const string ModName = "SilksongCoop";

    /// <summary>Versión del mod; va a la par con <c>Version</c> del .csproj.</summary>
    public const string ModVersion = "0.70.0";

    /// <summary>
    /// Versión del fork de Freonik sobre la <see cref="ModVersion"/> del autor: sus releases se etiquetan
    /// «v0.70.0-freonik.N». BepInEx exige una versión numérica en <c>BepInPlugin</c>, por eso va aparte.
    /// </summary>
    public const int ForkRelease = 1;

    /// <summary>Nombre del fork en las etiquetas de sus releases.</summary>
    public const string ForkTag = "freonik";

    /// <summary>La versión que se muestra y se compara: «0.70.0-freonik.1».</summary>
    public static string DisplayVersion => $"{ModVersion}-{ForkTag}.{ForkRelease}";

    /// <summary>Si el mod está activo (versión del juego comprobada y sin errores al arrancar).</summary>
    public static bool Active { get; private set; }

    /// <summary>Versión comprobada del juego en este PC (p. ej. «1.1.33404»), o null si el mod está apagado.</summary>
    public static string GameLabel { get; private set; }

    /// <summary>
    /// Lo que el saludo compara entre host e invitado: versión del mod y del juego. Con dos versiones del juego
    /// comprobadas (p. ej. antes y después de una actualización), quien tenga otra no puede entrar.
    /// </summary>
    public static string SessionVersion => $"{DisplayVersion} {GameLabel}";

    private Harmony harmony;

    private void Awake() {
        Log.Init(Paths.BepInExRootPath, Mirror);
        try {
            Boot();
        } catch (Exception e) {
            Active = false;
            Log.Error("Arranque del mod; queda apagado y el juego sigue normal", e);
            ShutDownAfterFailedBoot();
        }
    }

    /// <summary>
    /// Si el arranque falló después de instalar parches y el ejecutor, quedarían activos aunque el registro diga «queda
    /// apagado»: se quitan los parches propios (por el id de Harmony) y se destruye el ejecutor.
    /// </summary>
    private void ShutDownAfterFailedBoot() {
        try {
            harmony?.UnpatchSelf();
        } catch (Exception e) {
            Log.Error("Arranque fallido: no se pudieron quitar los parches", e);
        }

        try {
            var runner = Game.CoopRunner.Instance;
            if (runner != null) {
                Destroy(runner.gameObject);
            }
        } catch (Exception e) {
            Log.Error("Arranque fallido: no se pudo destruir el ejecutor", e);
        }

        GameLabel = null;
    }

    private void Boot() {
        Log.Info($"{ModName} {DisplayVersion}, protocolo {Net.NetConstants.ProtocolVersion}");
        Log.Info($"Juego {GameBuild.Running}, Unity {Application.unityVersion}, {Application.platform}");
        // Con «v» delante: cuatro números con puntos la limpieza del registro los toma por una IP
        Log.Info($"BepInEx v{typeof(Chainloader).Assembly.GetName().Version}, HarmonyX v{typeof(Harmony).Assembly.GetName().Version}");

        // Nunca se registra la ruta: lleva la carpeta del usuario
        var hash = GameBuild.HashFile(typeof(GameManager).Assembly.Location);
        Log.Info($"Assembly-CSharp.dll SHA-256 {hash ?? "(no se pudo leer)"}");
        var build = GameBuild.Match(hash);
        if (build == null) {
            var windows = Application.platform is RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor;
            build = GameBuild.MatchByVersion(typeof(GameManager).Assembly, windows);
            if (build != null) {
                Log.Info($"{Application.platform}: la huella no está en la lista, pero el juego dice ser la {build}, " +
                         "comprobada: el mod se activa (si algo falla, avisa con este registro, que lleva la huella)");
            }
        }

        if (build == null) {
            Log.Warn("Esta versión del juego no está comprobada: el mod se apaga y el juego sigue normal. " +
                     "Busca una versión del mod para ella.");
            // Con el mod apagado «Multijugador» no aparece: un texto en el menú principal dice por qué
            UI.DisabledNotice.Create(gameObject);
            // Y si hay una versión nueva del mod, que quizá sí admita este juego, el aviso lo dice
            Game.UpdateCheck.BeginWhenDisabled(this);
            return;
        }

        Log.Info($"Versión comprobada: {build}");
        GameLabel = build;
        harmony = new Harmony(Guid);
        Settings.Load();
        Game.World.CoopSaves.Install(harmony);
        Game.CoopRunner.Create(harmony);
        // El código del mod, compilado ya en otro hilo: la primera vez de cada parte (al unirse, la primera sala) no da tirones
        Util.PreJit.Start();
        PatchAudit.Report(harmony);
        Active = true;
    }

    private void Start() {
        // En Start ya cargaron todos los plugins; se registran los demás por si un fallo viene de una mezcla
        var others = Chainloader.PluginInfos.Values
            .Where(p => p.Metadata.GUID != Guid)
            .Select(p => $"{p.Metadata.Name} {p.Metadata.Version}")
            .ToArray();
        Log.Info(others.Length == 0 ? "Sin otros plugins de BepInEx" : $"Otros plugins: {string.Join(", ", others)}");
    }

    private void OnDestroy() {
        harmony?.UnpatchSelf();
        Log.Info("Mod descargado");
        Log.Close();
    }

    /// <summary>Copia los avisos y errores al registro de BepInEx (consola y LogOutput.log).</summary>
    private void Mirror(int level, string message) {
        if (level == 1) {
            Logger.LogWarning(message);
        } else if (level >= 2) {
            Logger.LogError(message);
        }
    }
}
