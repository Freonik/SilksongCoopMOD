using System;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Captura en grupo. La Mosca de Losa (Greymoor_05, Bone_East_04c, Shadow_21) atrapa a Hornet y se la lleva a la jaula
/// de Slab_03 (<c>HeroSlabCapture.ApplyCaptured</c>: guarda los rosarios aparte, blasón sin capa y sin herramientas,
/// reaparición en la Losa). En coop, cuando atrapa a un jugador:
/// <list type="bullet">
/// <item>todos reciben el aviso «Se llevaron a X a la Losa»;</item>
/// <item>con el ajuste «Captura en grupo» (del anfitrión), los que están en la misma sala van también, cada uno con su
/// propia captura y su propia jaula, en cuanto pueden (levantados del banco, fuera de una escena). El anfitrión levanta
/// antes a los caídos de esa sala, con la vida completa, para que vayan con el grupo;</item>
/// <item>los que están en otra sala no se mueven: pueden ir con «Ir con…» cuando el capturado salga de la jaula.</item>
/// </list>
/// Recuperar el equipo: el juego lo devuelve en la escena de entrada de la pelea de la capa (Slab_16, «Start Inspect»,
/// estado «Attack End»), y solo si Hornet llega sin capa por arriba. Esa sala se da por terminada con un bool del mundo
/// (del anfitrión), así que un capturado que llegaba después se quedaba sin blasón, herramientas ni rosarios. Ahora:
/// <list type="bullet">
/// <item>cuando un jugador recupera su equipo ahí, los demás que siguen sin capa recuperan el suyo (cada uno lo que
/// guardó al ser capturado), en cuanto tienen el mando;</item>
/// <item>y quien sigue sin capa con la pelea ya terminada en el mundo lo recupera solo.</item>
/// </list>
/// </summary>
internal sealed class CaptureSync {
    /// <summary>Atraparon a este jugador en esta sala (jugador → todos).</summary>
    public const MessageType Captured = (MessageType) 72;

    /// <summary>Este jugador recuperó su equipo en la Losa (jugador → todos; sin datos).</summary>
    public const MessageType Recovered = (MessageType) 75;

    /// <summary>El blasón que pone la captura.</summary>
    private const string CloaklessCrest = "Cloakless";

    /// <summary>Cada cuánto se mira si Hornet sigue sin capa con la pelea de la capa ya terminada.</summary>
    private const float RecoveryCheckSeconds = 1f;

    private const string CageScene = "Slab_03";
    private const string CageGate = "door_slabCaged";

    /// <summary>Variable del juego que pone la mosca al atrapar: dura una transición de sala.</summary>
    private const string HeroInCageVariable = "HeroInCage";

    /// <summary>Lo que se espera a que el jugador pueda ir (banco, escena) antes de dejarlo.</summary>
    private const float PendingSeconds = 60f;

    private static CaptureSync _current;

    /// <summary>La captura la aplica el mod por la de un compañero: no se vuelve a avisar.</summary>
    private static bool _applyingGroup;

    /// <summary>El equipo lo devuelve el mod: no se vuelve a avisar.</summary>
    private static bool _applyingRecovery;

    /// <summary>Quién recuperó el equipo y hace que lo recupere también Hornet local (null si nadie).</summary>
    private string _recoverBy;

    private float _nextRecoveryCheck;
    private int _recovered;

    private GameSession _session;

    private string _pendingScene;
    private string _pendingBy;
    private float _pendingUntil;

    // Diagnóstico
    private int _sent;
    private int _joined;

    static CaptureSync() {
        MessageRoutes.Register(Captured, Route.Everyone, reliable: true);
        MessageRoutes.Register(Recovered, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var apply = AccessTools.Method(typeof(HeroSlabCapture), nameof(HeroSlabCapture.ApplyCaptured));
        if (apply == null) {
            Log.Error("No se encontró HeroSlabCapture.ApplyCaptured: la captura en grupo no funcionará");
            return;
        }

        harmony.Patch(apply, postfix: new HarmonyMethod(typeof(CaptureSync), nameof(ApplyCapturedPostfix)));
        Log.Info("Gancho de captura: HeroSlabCapture.ApplyCaptured (captura en grupo)");

        // Solo lo llama la escena de la Losa que devuelve el equipo
        var restore = AccessTools.Method(typeof(HeroController), nameof(HeroController.RestoreTempStoredCurrency));
        if (restore == null) {
            Log.Error("No se encontró HeroController.RestoreTempStoredCurrency: el equipo de la Losa no se devolverá a los compañeros");
            return;
        }

        harmony.Patch(restore, postfix: new HarmonyMethod(typeof(CaptureSync), nameof(RestorePostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _current = this;
        _pendingScene = null;
        session.On(Captured, OnCaptured);
        session.On(Recovered, OnRecovered);
        _recoverBy = null;
    }

    public void Detach() {
        _session?.On(Captured, null);
        _session?.On(Recovered, null);
        _session = null;
        if (_current == this) {
            _current = null;
        }

        _pendingScene = null;
    }

    private static void ApplyCapturedPostfix() {
        if (_applyingGroup) {
            return;
        }

        try {
            _current?.SendCaptured();
        } catch (Exception e) {
            Log.Warn($"Avisar de la captura: {e.Message}");
        }
    }

    private void SendCaptured() {
        var scene = CoopRunner.CurrentScene();
        _sent++;
        // Si iba a ir por la captura de otro, ya va por la suya
        _pendingScene = null;
        Log.Info($"La Mosca de Losa atrapó a Hornet en {scene}: se avisa a todos");
        if (_session == null || !_session.CanSend || scene.Length == 0) {
            return;
        }

        // El host no recibe su propio aviso (el reenvío salta a quien lo manda): si lo atrapan a él, los caídos de la sala
        // se levantan aquí, como en OnCaptured cuando atrapan a otro. Antes se quedaban caídos y no iban con el grupo
        if (_session.IsHost) {
            CoopRunner.Instance?.Revive.RaiseForCapture(scene, _session.LocalId);
        }

        var writer = _session.Begin(Captured);
        ReviveFrame.WriteScene(writer, scene);
        _session.End();
    }

    private void OnCaptured(SessionPlayer from, PacketReader reader) {
        if (from == null || !ReviveFrame.TryReadScene(reader, out var scene)) {
            return;
        }

        var name = from.Name.Length > 0 ? from.Name : $"jugador {from.Id}";
        if (_session != null && _session.IsHost) {
            CoopRunner.Instance?.Revive.RaiseForCapture(scene, from.Id);
        }

        var here = CoopRunner.CurrentScene() == scene;
        if (!here || !HostSettings.GroupCapture) {
            Log.Info($"Atraparon a {from.Id} en {scene}{(here ? " (captura en grupo apagada)" : string.Empty)}");
            Notice.Info(Lang.F("Se llevaron a {0} a la Losa", "{0} was taken to the Slab", name), 6f);
            return;
        }

        if (AlreadyCaught()) {
            Log.Info($"Atraparon a {from.Id} en {scene}: Hornet ya va a la Losa");
            return;
        }

        var why = WhyNotCatchable(PlayerData.instance);
        if (why != null) {
            Log.Info($"Atraparon a {from.Id} en {scene}: {why}, no se va");
            Notice.Info(Lang.F("Se llevaron a {0} a la Losa", "{0} was taken to the Slab", name), 6f);
            return;
        }

        _pendingScene = scene;
        _pendingBy = name;
        _pendingUntil = UnityEngine.Time.unscaledTime + PendingSeconds;
        Log.Info($"Atraparon a {from.Id} en {scene}: captura en grupo, Hornet va también");
        Notice.Info(Lang.F("Se llevaron a {0} a la Losa: tú también vas", "{0} was taken to the Slab: you're going too", name), 6f);
    }

    /// <summary>
    /// Por qué a Hornet local no la atraparía la mosca en su propio juego, o null si sí. Son las condiciones de la mosca:
    /// <list type="bullet">
    /// <item>sin el salto de pared no aparece: de la Losa no se sale sin él, y la reaparición queda allí. Es del
    /// personaje, así que un compañero que entró tarde puede no tenerlo aunque el capturado sí;</item>
    /// <item>en el mundo de hilo negro (acto 3) no aparece;</item>
    /// <item>con el blasón maldito no encierra: la mosca muere.</item>
    /// </list>
    /// </summary>
    private static string WhyNotCatchable(PlayerData pd) {
        if (pd == null) {
            return "sin datos del jugador";
        }

        if (!pd.hasWalljump) {
            return "sin el salto de pared";
        }

        if (pd.blackThreadWorld) {
            return "en el mundo de hilo negro";
        }

        return pd.IsAnyCursed ? "con el blasón maldito" : null;
    }

    /// <summary>Si una mosca ya atrapó a Hornet local (va camino de la jaula por su cuenta).</summary>
    private static bool AlreadyCaught() {
        try {
            return StaticVariableList.Exists(HeroInCageVariable) && StaticVariableList.GetValue(HeroInCageVariable, false);
        } catch {
            return false;
        }
    }

    private static void RestorePostfix() {
        if (_applyingRecovery) {
            return;
        }

        try {
            _current?.SendRecovered();
        } catch (Exception e) {
            Log.Warn($"Avisar del equipo recuperado: {e.Message}");
        }
    }

    private void SendRecovered() {
        _recoverBy = null;
        Log.Info($"Hornet recuperó su equipo en {CoopRunner.CurrentScene()}: se avisa a todos");
        if (_session == null || !_session.CanSend) {
            return;
        }

        _session.Begin(Recovered);
        _session.End();
    }

    private void OnRecovered(SessionPlayer from, PacketReader reader) {
        if (from == null || !StillCaptured(PlayerData.instance)) {
            return;
        }

        _recoverBy = from.Name.Length > 0 ? from.Name : $"jugador {from.Id}";
        Log.Info($"El jugador {from.Id} recuperó su equipo en la Losa: Hornet recupera el suyo en cuanto tenga el mando");
    }

    private static bool IsCloakless(PlayerData pd) => pd != null && pd.CurrentCrestID == CloaklessCrest;

    /// <summary>
    /// Sin capa o con dinero guardado aparte: solo la captura guarda dinero aparte, y el juego, al guardar con la pelea de
    /// la capa terminada, devuelve el blasón pero no el dinero.
    /// </summary>
    private static bool StillCaptured(PlayerData pd) =>
        IsCloakless(pd) || pd != null && (pd.TempGeoStore > 0 || pd.TempShellShardStore > 0);

    /// <summary>
    /// Devuelve el equipo si toca (un compañero lo recuperó, o la pelea de la capa ya terminó en el mundo y Hornet sigue sin
    /// capa) y Hornet tiene el mando.
    /// </summary>
    private void UpdateRecovery() {
        var now = UnityEngine.Time.unscaledTime;
        if (_recoverBy == null && now < _nextRecoveryCheck) {
            return;
        }

        _nextRecoveryCheck = now + RecoveryCheckSeconds;
        var pd = PlayerData.instance;
        if (!StillCaptured(pd)) {
            _recoverBy = null;
            return;
        }

        if (_recoverBy == null && !pd.slab_cloak_battle_completed) {
            return;
        }

        var gm = GameManager.instance;
        var hero = HeroController.instance;
        if (gm == null || hero == null || gm.IsInSceneTransition || hero.controlReqlinquished || World.BenchSeat.LocalSitting() ||
            PartnerTravel.LocalBusy() != null) {
            return;
        }

        var by = _recoverBy;
        _recoverBy = null;
        RecoverLocal(pd, by);
    }

    /// <summary>Lo que hace el juego en «Attack End» de la escena de Slab_16 que devuelve el equipo.</summary>
    private void RecoverLocal(PlayerData pd, string by) {
        var store = pd.TempGeoStore;
        var shards = pd.TempShellShardStore;
        _applyingRecovery = true;
        try {
            if (IsCloakless(pd)) {
                ToolItemManager.ResetPreviousCrest();
                // Como la escena del juego: borra el blasón anterior, así que se pone el primero disponible
                pd.PreviousCrestID = string.Empty;
                BindOrbHudFrame.SkipToNextAppear = true;
                try {
                    ToolItemManager.AutoEquip((ToolCrest) null, false, true);
                } finally {
                    BindOrbHudFrame.SkipToNextAppear = false;
                }

                pd.cloakOdour_slabFly = 100;
            }

            CurrencyManager.RestoreTempStoredCurrency();
            _recovered++;
            Log.Info($"Hornet recupera su equipo de la Losa ({(by != null ? $"lo recuperó {by}" : "la pelea de la capa ya terminó")}): blasón {pd.CurrentCrestID}, {store} rosarios y {shards} fragmentos");
            Notice.Info(by != null
                ? Lang.F("{0} recuperó el equipo: tú también recuperas el tuyo", "{0} got the gear back: you get yours back too", by)
                : Lang.T("Recuperaste tu equipo de la Losa", "You got your gear back from the Slab"), 6f);
        } catch (Exception e) {
            Log.Error("Devolver el equipo de la Losa", e);
        } finally {
            _applyingRecovery = false;
        }
    }

    /// <summary>Llamar cada frame: lleva a Hornet a la Losa en cuanto puede y le devuelve el equipo cuando toca.</summary>
    public void Update() {
        UpdateRecovery();
        if (_pendingScene == null) {
            return;
        }

        var scene = CoopRunner.CurrentScene();
        var now = UnityEngine.Time.unscaledTime;
        if (scene != _pendingScene || now > _pendingUntil) {
            Log.Info($"Captura en grupo cancelada: {(scene != _pendingScene ? $"Hornet ya está en {scene}" : "no se pudo a tiempo")}");
            _pendingScene = null;
            return;
        }

        var gm = GameManager.instance;
        // Tampoco en mitad de una charla con una NPC (ni en el hueco entre dos seguidas): la captura la cortaba. Se espera
        // dentro del mismo plazo de PendingSeconds
        if (gm == null || gm.IsInSceneTransition || PartnerTravel.LocalBusy() != null ||
            CoopRunner.Instance?.Revive.Waking == true || LocalDialogue.OpenRecently(1f)) {
            return;
        }

        if (AlreadyCaught()) {
            _pendingScene = null;
            return;
        }

        _pendingScene = null;
        Go(gm);
    }

    /// <summary>La captura del juego, sin la mosca: lo que hace la FSM al final de la suya.</summary>
    private void Go(GameManager gm) {
        var hero = HeroController.instance;
        try {
            StaticVariableList.SetValue(HeroInCageVariable, true, 1);
            EventRegister.SendEvent("END FOLLOWERS INSTANT");
            hero?.RelinquishControl();
            _applyingGroup = true;
            try {
                HeroSlabCapture.ApplyCaptured();
            } finally {
                _applyingGroup = false;
            }

            gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
                SceneName = CageScene,
                EntryGateName = CageGate,
                EntryDelay = 0f,
                Visualization = GameManager.SceneLoadVisualizations.Default,
                PreventCameraFadeOut = false
            });
            _joined++;
            Log.Info($"Captura en grupo: Hornet va a la jaula de {CageScene} con {_pendingBy}");
        } catch (Exception e) {
            Log.Error("Captura en grupo", e);
            try {
                hero?.RegainControl();
            } catch {
                // Sin héroe no hay mando que devolver
            }
        }
    }

    public string Describe() => $"capturas avisadas {_sent}, en grupo {_joined}, equipos devueltos {_recovered}{(_pendingScene != null ? $", esperando para ir desde {_pendingScene}" : string.Empty)}";
}
