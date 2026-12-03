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
/// </summary>
internal sealed class CaptureSync {
    /// <summary>Atraparon a este jugador en esta sala (jugador → todos).</summary>
    public const MessageType Captured = (MessageType) 72;

    private const string CageScene = "Slab_03";
    private const string CageGate = "door_slabCaged";

    /// <summary>Variable del juego que pone la mosca al atrapar: dura una transición de sala.</summary>
    private const string HeroInCageVariable = "HeroInCage";

    /// <summary>Lo que se espera a que el jugador pueda ir (banco, escena) antes de dejarlo.</summary>
    private const float PendingSeconds = 60f;

    private static CaptureSync _current;

    /// <summary>La captura la aplica el mod por la de un compañero: no se vuelve a avisar.</summary>
    private static bool _applyingGroup;

    private GameSession _session;

    private string _pendingScene;
    private string _pendingBy;
    private float _pendingUntil;

    // Diagnóstico
    private int _sent;
    private int _joined;

    static CaptureSync() {
        MessageRoutes.Register(Captured, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var apply = AccessTools.Method(typeof(HeroSlabCapture), nameof(HeroSlabCapture.ApplyCaptured));
        if (apply == null) {
            Log.Error("No se encontró HeroSlabCapture.ApplyCaptured: la captura en grupo no funcionará");
            return;
        }

        harmony.Patch(apply, postfix: new HarmonyMethod(typeof(CaptureSync), nameof(ApplyCapturedPostfix)));
        Log.Info("Gancho de captura: HeroSlabCapture.ApplyCaptured (captura en grupo)");
    }

    public void Attach(GameSession session) {
        _session = session;
        _current = this;
        _pendingScene = null;
        session.On(Captured, OnCaptured);
    }

    public void Detach() {
        _session?.On(Captured, null);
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
            Notice.Show(Lang.F("Se llevaron a {0} a la Losa", "{0} was taken to the Slab", name), 6f);
            return;
        }

        if (AlreadyCaught()) {
            Log.Info($"Atraparon a {from.Id} en {scene}: Hornet ya va a la Losa");
            return;
        }

        var why = WhyNotCatchable(PlayerData.instance);
        if (why != null) {
            Log.Info($"Atraparon a {from.Id} en {scene}: {why}, no se va");
            Notice.Show(Lang.F("Se llevaron a {0} a la Losa", "{0} was taken to the Slab", name), 6f);
            return;
        }

        _pendingScene = scene;
        _pendingBy = name;
        _pendingUntil = UnityEngine.Time.unscaledTime + PendingSeconds;
        Log.Info($"Atraparon a {from.Id} en {scene}: captura en grupo, Hornet va también");
        Notice.Show(Lang.F("Se llevaron a {0} a la Losa: tú también vas", "{0} was taken to the Slab: you're going too", name), 6f);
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

    /// <summary>Llamar cada frame: lleva a Hornet a la Losa en cuanto puede.</summary>
    public void Update() {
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
        if (gm == null || gm.IsInSceneTransition || PartnerTravel.LocalBusy() != null ||
            CoopRunner.Instance?.Revive.Waking == true) {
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

    public string Describe() => $"capturas avisadas {_sent}, en grupo {_joined}{(_pendingScene != null ? $", esperando para ir desde {_pendingScene}" : string.Empty)}";
}
