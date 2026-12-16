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
    public const string ModVersion = "0.69.0";

    /// <summary>Si el mod está activo (versión del juego comprobada y sin errores al arrancar).</summary>
    public static bool Active { get; private set; }

    /// <summary>Versión comprobada del juego en este PC (p. ej. «1.1.33404»), o null si el mod está apagado.</summary>
    public static string GameLabel { get; private set; }

    /// <summary>
    /// Lo que el saludo compara entre host e invitado: versión del mod y del juego. Con dos versiones del juego
    /// comprobadas (p. ej. antes y después de una actualización), quien tenga otra no puede entrar.
    /// </summary>
    public static string SessionVersion => $"{ModVersion} {GameLabel}";

    private Harmony harmony;

    private void Awake() {
        Log.Init(Paths.BepInExRootPath, Mirror);
        try {
            Boot();
        } catch (Exception e) {
            Active = false;
            Log.Error("Arranque del mod; queda apagado y el juego sigue normal", e);
            StopAfterFailedBoot();
        }
    }

    /// <summary>
    /// Un arranque que falló a medias no deja nada del mod en marcha: se quitan los parches ya puestos y el objeto que corre
    /// cada frame (<see cref="Game.CoopRunner"/>). Sin esto «queda apagado» no era verdad: los parches seguían cambiando el
    /// juego.
    /// </summary>
    private void StopAfterFailedBoot() {
        try {
            harmony?.UnpatchSelf();
        } catch (Exception e) {
            Log.Error("Quitar los parches tras el arranque fallido", e);
        }

        harmony = null;
        try {
            Game.CoopRunner.Shutdown();
        } catch (Exception e) {
            Log.Error("Parar el coop tras el arranque fallido", e);
        }
    }

    private void Boot() {
        Log.Info($"{ModName} {ModVersion}, protocolo {Net.NetConstants.ProtocolVersion}");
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
            // Aun apagado: se limpia lo que dejó una actualización y se busca una versión nueva (el aviso la dice); nada de
            // esto usa el juego
            try {
                Game.UpdateCheck.BeginDisabled(this);
            } catch (Exception e) {
                Log.Error("La búsqueda de actualizaciones con el mod apagado", e);
            }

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
