using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Redirige la carga y el guardado del juego a un mundo coop mientras se juega en él. Las ranuras normales no se tocan:
/// durante el mundo coop el juego cree estar en la ranura -1, que su propio guardado rechaza, y además una red de
/// seguridad frena cualquier escritura o borrado de ranuras normales de la plataforma, así que aunque algún camino se
/// saltara el desvío no escribiría en ninguna partida normal.
/// </summary>
internal static class CoopSaves {
    /// <summary>Ranura que se usa durante un mundo coop (el juego no guarda en ranuras negativas; la 0 tiene un efecto especial).</summary>
    public const int CoopSlot = -1;

    private static readonly MethodInfo ResetGameTimer = AccessTools.Method(typeof(GameManager), "ResetGameTimer");

    private static Harmony _harmony;
    private static bool _installed;
    private static bool _platformPatched;

    /// <summary>Métodos de la plataforma ya avisados en el registro (una vez cada uno).</summary>
    private static readonly HashSet<string> WarnedMethods = new();

    /// <summary>Mundo en el que se está jugando (null = partida normal o menú).</summary>
    public static CoopWorldInfo ActiveWorld { get; private set; }

    /// <summary>Si el mundo activo es de este PC (host). Si no, es el de otro y aquí no se guarda nada.</summary>
    public static bool IsHostWorld { get; private set; }

    /// <summary>Mientras se juega el mundo de otro: el juego quiere guardar y hay que enviar el personaje al host.</summary>
    public static event Action<PlayerData> GuestSaving;

    /// <summary>
    /// Quien envía el personaje al host mientras hay sesión (lo pone <c>WorldSync</c>). Devuelve false si no salió (sin
    /// sesión o sin conexión): el guardado no se da por bueno en silencio.
    /// </summary>
    public static Func<PlayerData, bool> GuestCharacterSender;

    /// <summary>Un guardado del invitado no salió: al haber conexión otra vez se pide uno nuevo (lo atiende <c>WorldSync</c>).</summary>
    public static bool GuestSendPending;

    /// <summary>Se volvió al menú principal desde un mundo coop.</summary>
    public static event Action ExitedWorld;

    /// <summary>Se avisa tras cada guardado del mundo (en el host).</summary>
    public static event Action<CoopWorldInfo> Saved;

    /// <summary>Instala los parches de Harmony del guardado y la carga (los de la plataforma, cuando exista).</summary>
    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        _harmony = harmony;
        PatchGame(typeof(GameManager), "SaveGame",
            new[] { typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName) }, nameof(SaveGamePrefix));
        PatchGame(typeof(GameManager), "CreateRestorePoint",
            new[] { typeof(int), typeof(AutoSaveName), typeof(Action<bool>) }, nameof(CreateRestorePointPrefix));
        PatchGame(typeof(GameManager), "SaveGameData",
            new[] { typeof(int), typeof(SaveGameData), typeof(bool), typeof(Action<bool>) }, nameof(SaveGameDataPrefix));
        PatchGame(typeof(GameManager), "StartNewGame", new[] { typeof(bool), typeof(bool) }, nameof(StartNewGamePrefix));
        PatchGame(typeof(GameManager), "SetLoadedGameData", new[] { typeof(SaveGameData), typeof(int) },
            nameof(SetLoadedGameDataPrefix));
        PatchGame(typeof(GameManager), "ContinueGame", Type.EmptyTypes, nameof(LoadStartingPrefix));
        TryInstallPlatform();
    }

    private static void PatchGame(Type type, string name, Type[] parameters, string prefix) {
        var original = AccessTools.Method(type, name, parameters);
        if (original == null) {
            Log.Error($"No se encontró {type.Name}.{name}: los mundos coop no están protegidos del todo");
            return;
        }

        _harmony.Patch(original, prefix: new HarmonyMethod(typeof(CoopSaves), prefix));
    }

    /// <summary>
    /// Red de seguridad en la plataforma: sus escrituras y borrados de ranuras se saltan con un mundo activo. La clase
    /// concreta (en PC, la de escritorio) no existe hasta que arranca la plataforma, así que se llama cada frame hasta
    /// que se instala.
    /// </summary>
    public static void TryInstallPlatform() {
        if (_platformPatched || _harmony == null) {
            return;
        }

        var platform = Platform.Current;
        if (platform == null) {
            return;
        }

        _platformPatched = true;
        var names = new[] {
            "WriteSaveSlot", "WriteSaveBackup", "CreateSaveRestorePoint", "ClearSaveSlot", "DeleteRestorePointsForSlot",
            "DeleteVersionBackupsForSlot", "PrepareForNewGame"
        };
        var patched = new HashSet<string>();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        // La clase concreta y las de arriba: un método virtual puede estar redefinido en cada nivel
        for (var type = platform.GetType(); type != null && typeof(Platform).IsAssignableFrom(type); type = type.BaseType) {
            foreach (var name in names) {
                foreach (var method in type.GetMethods(flags)) {
                    if (method.Name != name || method.IsAbstract) {
                        continue;
                    }

                    try {
                        _harmony.Patch(method, prefix: new HarmonyMethod(typeof(CoopSaves), nameof(PlatformPrefix)));
                        patched.Add(name);
                    } catch (Exception e) {
                        Log.Error($"No se pudo proteger {type.Name}.{name}", e);
                    }
                }
            }
        }

        foreach (var name in names) {
            if (!patched.Contains(name)) {
                Log.Error($"La red de seguridad no cubre Platform.{name}");
            }
        }

        Log.Info($"Red de seguridad de las ranuras normales instalada ({patched.Count}/{names.Length} métodos de {platform.GetType().Name})");
    }

    // =====================================================================================================
    // Parches
    // =====================================================================================================

    /// <summary>Guardado del juego (muerte, banco, salir): con un mundo activo nunca corre el original.</summary>
    private static bool SaveGamePrefix(GameManager __instance, Action<bool> ogCallback) {
        if (ActiveWorld == null) {
            return true;
        }

        SaveWorld(__instance, ogCallback);
        return false;
    }

    /// <summary>Puntos de restauración automáticos: en un mundo coop no se crean (el mundo tiene sus propias copias).</summary>
    private static bool CreateRestorePointPrefix(Action<bool> callback) {
        if (ActiveWorld == null) {
            return true;
        }

        WarnBlocked("GameManager.CreateRestorePoint");
        callback?.Invoke(true);
        return false;
    }

    private static bool SaveGameDataPrefix(Action<bool> ogCallback) {
        if (ActiveWorld == null) {
            return true;
        }

        WarnBlocked("GameManager.SaveGameData");
        ogCallback?.Invoke(true);
        return false;
    }

    private static void LoadStartingPrefix() => _loadStartedAt = Time.unscaledTime;

    /// <summary>
    /// Una partida nueva normal (desde una ranura del menú, con otra ranura que la coop) apaga el mundo activo: si quedara
    /// encendido por no haberse visto la vuelta al menú, esa partida no se guardaría nunca.
    /// </summary>
    private static void StartNewGamePrefix(GameManager __instance) {
        LoadStartingPrefix();
        if (ActiveWorld != null && __instance.profileID != CoopSlot) {
            Log.Warn($"Partida nueva normal con el mundo coop {ActiveWorld.Name} aún activo: se desactiva");
            OnMainMenu();
        }
    }

    /// <summary>Lo mismo al cargar una ranura normal: el mundo coop deja de estar activo antes de que se juegue en ella.</summary>
    private static void SetLoadedGameDataPrefix(int saveSlot) {
        if (ActiveWorld != null && saveSlot != CoopSlot) {
            Log.Warn($"Se carga la ranura {saveSlot} con el mundo coop {ActiveWorld.Name} aún activo: se desactiva");
            OnMainMenu();
        }
    }

    /// <summary>
    /// Escrituras y borrados de ranuras de la plataforma: con un mundo activo, o sobre la ranura coop, no se hacen y se da
    /// por buena la operación al callback (si lo hay). Los argumentos se leen sin mirar la firma de cada método.
    /// </summary>
    private static bool PlatformPrefix(MethodBase __originalMethod, object[] __args) {
        var slot = __args.Length > 0 && __args[0] is int first ? first : int.MinValue;
        if (ActiveWorld == null && slot != CoopSlot) {
            return true;
        }

        WarnBlocked($"{__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}");
        foreach (var arg in __args) {
            if (arg is Action<bool> callback) {
                callback(true);
                break;
            }
        }

        return false;
    }

    private static void WarnBlocked(string method) {
        if (WarnedMethods.Add(method)) {
            Log.Warn($"{method} bloqueado: hay un mundo coop activo y las partidas normales no se tocan");
        }
    }

    // =====================================================================================================
    // Guardado
    // =====================================================================================================

    /// <summary>Cuadro del último guardado (del mundo, del invitado o de un personaje que llegó): ver los tirones del registro.</summary>
    public static int LastSaveFrame = -10;

    private static void SaveWorld(GameManager gm, Action<bool> callback) {
        LastSaveFrame = Time.frameCount;
        var world = ActiveWorld;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try {
            if (!IsHostWorld) {
                // Mundo de otro: el personaje va al host, aquí no se escribe nada
                PrepareGuestSave(gm);
                FinishGuestSave(gm, watch);
                Complete(callback, true);
                return;
            }

            gm.SaveLevelState();
            var playerData = gm.playerData;
            PreparePlayerData(gm, playerData);

            WorldStore.Save(world, new SaveGameData(playerData, gm.sceneData));
            Log.Info($"Mundo coop guardado: {world.Name} ({watch.ElapsedMilliseconds} ms en el juego; el disco, en segundo plano)");
            Saved?.Invoke(world);
            Complete(callback, true);
        } catch (Exception e) {
            Log.Error("Error al guardar el mundo coop", e);
            // Como el juego ante un fallo al guardar: aviso en pantalla y luego el callback
            try {
                GenericMessageCanvas.Show("SAVE_FAILED", () => callback?.Invoke(false));
            } catch (Exception) {
                Complete(callback, false);
            }
        }
    }

    /// <summary>
    /// Primera mitad del guardado del invitado: el estado de la sala y la partida preparada como antes de guardar. El
    /// guardado automático la hace un cuadro antes que <see cref="FinishGuestSave"/> (las dos juntas eran ~5 ms).
    /// </summary>
    public static void PrepareGuestSave(GameManager gm, bool autosave = false) {
        LastSaveFrame = Time.frameCount;
        gm.SaveLevelState();
        PreparePlayerData(gm, gm.playerData);
        Autosaving = autosave;
        try {
            GuestSaving?.Invoke(gm.playerData);
        } finally {
            Autosaving = false;
        }
    }

    /// <summary>
    /// Mientras avisa <see cref="GuestSaving"/> desde el guardado automático (no al salir ni al cerrar): lo que no corre
    /// prisa puede repartirse en los cuadros siguientes.
    /// </summary>
    public static bool Autosaving { get; private set; }

    /// <summary>Segunda mitad: leer el personaje y mandarlo al host (o dejar la copia local si no hay con quién).</summary>
    public static void FinishGuestSave(GameManager gm, System.Diagnostics.Stopwatch watch = null) {
        LastSaveFrame = Time.frameCount;
        watch ??= System.Diagnostics.Stopwatch.StartNew();
        var playerData = gm.playerData;
        if (GuestCharacterSender?.Invoke(playerData) == true) {
            Log.Info($"Guardado del invitado: {watch.ElapsedMilliseconds} ms en el juego");
            return;
        }

        // Sin sesión o sin conexión con el host: el personaje no salió. Se avisa y se reenvía al reconectar
        Log.Warn("Guardado del invitado: el personaje no se pudo enviar al host (sin conexión)");
        if (GuestCharacterSender == null) {
            // Sin sesión (ya no hay quien envíe): la copia local la guarda esta rama
            GuestPending.Store(CharacterData.Extract(playerData));
        }

        // Espera su turno: al salir porque el host cerró o te sacó, el guardado llega con su aviso aún en pantalla y no lo tapa
        Notice.Later(Lang.T("No se pudo mandar tu personaje al anfitrión; se mandará la próxima vez que entres en su mundo",
            "Your character could not be sent to the host; it will be sent the next time you enter their world"), 6f);
        GuestSendPending = true;
    }

    /// <summary>
    /// Prepara la partida antes de guardarla como lo hace el juego, sin la parte de logros (que no es de la partida):
    /// tiempo jugado, versión y cuenta de completado.
    /// </summary>
    private static void PreparePlayerData(GameManager gm, PlayerData playerData) {
        gm.FixUpSaveState();
        playerData.playTime = gm.PlayTime;
        ResetGameTimer?.Invoke(gm, null);
        // La del juego que corre (no la constante de la compilación): el mod se activa en varias versiones
        playerData.version = Plugin.GameBuild.Running;
        playerData.RevisionBreak = SaveDataUtility.MANUAL_REVISION_BREAK;
        playerData.profileID = CoopSlot;
        playerData.CountGameCompletion();
        playerData.OnBeforeSave();
    }

    /// <summary>El juego llama a su callback de forma asíncrona, en su hilo: aquí igual, en el siguiente frame.</summary>
    private static void Complete(Action<bool> callback, bool ok) {
        if (callback != null) {
            CoreLoop.InvokeNext(() => callback(ok));
        }
    }

    // =====================================================================================================
    // Abrir un mundo
    // =====================================================================================================

    /// <summary>Si el juego está en el menú principal, sin personaje.</summary>
    public static bool AtMainMenu {
        get {
            var gm = GameManager.instance;
            return gm != null && gm.GameState == GameState.MAIN_MENU && HeroController.instance == null;
        }
    }

    /// <summary>
    /// Cuándo empezó a cargarse una partida (<c>ContinueGame</c> o <c>StartNewGame</c>). El juego sigue unos segundos en el
    /// menú principal sin personaje durante el fundido: si el mundo del host llegaba entonces, se empezaba otra carga
    /// encima.
    /// </summary>
    private static float _loadStartedAt = -100f;

    private const float LoadStartWindow = 5f;

    /// <summary>Si ya se llegó a jugar en el mundo activo (antes de eso el juego aún está en estado de menú).</summary>
    private static bool _enteredGame;

    /// <summary>Si el mundo activo ya cargó de verdad y se está jugando (no basta con haber pedido abrirlo).</summary>
    public static bool WorldEntered => _enteredGame;

    /// <summary>
    /// Cuánto se lleva esperando a que cargue el mundo activo, contado por cuadros: si el juego sigue en el menú mucho
    /// después, no llegó a cargar. Cada cuadro cuenta como mucho <see cref="MaxCountedFrame"/>: un tirón del PC (un solo
    /// cuadro de 19,7 s al abrir un mundo de 82 h) no es esperar, y antes daba la carga por
    /// fallida y dejaba al jugador en el título.
    /// </summary>
    private static float _worldStartWaited;

    private const float StartTimeoutSeconds = 20f;

    /// <summary>Lo más que suma un cuadro a <see cref="_worldStartWaited"/>.</summary>
    private const float MaxCountedFrame = 0.25f;

    /// <summary>Si se puede empezar un mundo ahora: en el menú principal, sin mundo activo y sin otra carga empezando.</summary>
    public static bool CanStart => ActiveWorld == null && AtMainMenu && Time.unscaledTime - _loadStartedAt > LoadStartWindow;

    /// <summary>Empieza a jugar un mundo coop desde el menú principal: partida nueva si es nuevo, si no lo carga.</summary>
    public static bool Start(CoopWorldInfo world) {
        if (!CanStart) {
            Log.Warn("Los mundos coop se abren desde el menú principal");
            return false;
        }

        if (world.Lost) {
            Log.Warn($"El mundo {world.Name} se perdió en el modo Acero: no se puede abrir");
            return false;
        }

        var gm = GameManager.instance;
        if (world.IsNew) {
            ActiveWorld = world;
            IsHostWorld = true;
            _enteredGame = false;
            _worldStartWaited = 0f;
            gm.profileID = CoopSlot;
            Log.Info($"Mundo coop nuevo: {world.Name} ({world.Mode})");
            // Como el menú del juego al empezar: se corta la entrada del menú y suena el inicio
            UIManager.instance.ContinueGame();
            gm.StartNewGame(world.Mode == CoopWorldMode.SteelSoul, false);
            return true;
        }

        WorldStore.Backup(world.Id);
        var data = WorldStore.Load(world.Id);
        if (data == null) {
            Log.Error($"No se pudo cargar el mundo {world.Name}");
            return false;
        }

        // Si el mundo lo hospedaba otro (se lo pasaron), cada uno con su personaje
        data = HostCharacters.TakeOver(world, data);

        ActiveWorld = world;
        IsHostWorld = true;
        _enteredGame = false;
        _worldStartWaited = 0f;
        Log.Info($"Cargando el mundo coop {world.Name}");
        // Con la pantalla a negro: lo que el anfitrión copia cuando entra alguien con un personaje nuevo
        CharacterData.WarmNew();
        // La partida se pasa directa: el juego no lee ninguna ranura
        gm.LoadGameFromUI(CoopSlot, data);
        return true;
    }

    /// <summary>
    /// Juega el mundo de otro (recibido del host) desde el menú principal. Aquí no se guarda nada. Un invitado con personaje
    /// nuevo ve antes el prólogo del juego (<see cref="GuestPrologue"/>) y entra donde reaparece el host.
    /// </summary>
    public static bool StartGuest(SaveGameData world) {
        if (!CanStart) {
            Log.Warn("El mundo del host llegó fuera del menú principal");
            return false;
        }

        ActiveWorld = new CoopWorldInfo { Id = string.Empty, Name = Lang.T("Mundo del host", "Host's world") };
        IsHostWorld = false;
        _enteredGame = false;
        _worldStartWaited = 0f;
        Log.Info("Entrando en el mundo del host");
        GuestPrologue.QueueIfNew(world);
        GameManager.instance.LoadGameFromUI(CoopSlot, world);
        return true;
    }

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    /// <summary>Llamar cada frame: instala la red de seguridad de la plataforma y detecta la vuelta al menú principal.</summary>
    public static void Update() {
        TryInstallPlatform();
        if (ActiveWorld == null) {
            return;
        }

        // Por el estado del juego y no por si existe Hornet: el héroe puede seguir existiendo en el título
        var gm = GameManager.instance;
        if (gm == null) {
            return;
        }

        if (gm.GameState == GameState.PLAYING) {
            _enteredGame = true;
            return;
        }

        if (gm.GameState != GameState.MAIN_MENU) {
            return;
        }

        if (_enteredGame) {
            OnMainMenu();
            return;
        }

        _worldStartWaited += Mathf.Min(Time.unscaledDeltaTime, MaxCountedFrame);
        if (_worldStartWaited > StartTimeoutSeconds && Time.unscaledTime - _loadStartedAt > LoadStartWindow) {
            // El juego no llegó a cargar el mundo y sigue en el título: no se queda un mundo activo sin jugar
            Log.Warn("El mundo no llegó a cargarse: se desactiva");
            OnMainMenu();
        }
    }

    /// <summary>Se volvió al menú: el mundo deja de estar activo (el juego ya guardó al salir).</summary>
    private static void OnMainMenu() {
        if (ActiveWorld != null) {
            Log.Info($"Fuera del mundo coop {ActiveWorld.Name}");
        }

        ActiveWorld = null;
        IsHostWorld = false;
        _enteredGame = false;
        GuestSendPending = false;
        GuestPending.Forget();
        GuestPrologue.Reset();
        ExitedWorld?.Invoke();
    }
}
