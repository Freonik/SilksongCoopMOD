using System;
using HarmonyLib;
using GlobalSettings;
using HutongGames.PlayMaker;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Features;

/// <summary>
/// La maldición de la Bruja del Bosque y su cura, del grupo como las misiones. El blasón (crest) es de cada personaje, pero
/// las misiones «Wood Witch Curse» y «Doctor Curse Cure» son del mundo: cuando un jugador aceptaba la maldición, la bruja
/// desaparecía para los demás (su FSM se apaga con la misión completada) y nadie más podía conseguir el blasón de la Bruja;
/// y quien estaba maldito cuando otro se curaba ya no encontraba cura. Ahora, como las misiones del grupo (uno acepta y la
/// tienen todos, cada uno recibe la recompensa):
/// <list type="bullet">
/// <item>cuando la bruja se lleva a un jugador (FSM «Dialogue» de «Wood Witch», estado «Change Scene»), los que están en la
/// misma sala van también, cada uno a su propia escena de la maldición (Shellwood_25b, <c>door_curseSequenceEnd</c>), en
/// cuanto pueden. Los que están en otra sala solo ven el aviso;</item>
/// <item>cuando el doctor de Belltown cura a un jugador (FSM «Dialogue» de «Doctor Fly», estado «Crest Change»), los demás
/// malditos se curan igual (lo que hace ese estado: desbloquea y equipa el blasón de la Bruja, devuelve la seda) y quien
/// no lo estaba recibe el blasón de la Bruja. Quien se une a un mundo donde la cura ya pasó (<c>BelltownDoctorCuredCurse</c>)
/// recibe lo mismo al cargar.</item>
/// </list>
/// </summary>
internal sealed class SharedCurse {
    /// <summary>La maldición o la cura de un jugador (jugador → todos; un byte de tipo y la sala).</summary>
    public const MessageType Message = (MessageType) 109;

    private const byte KindCursed = 0;
    private const byte KindCured = 1;

    private const string WitchObject = "Wood Witch";
    private const string WitchState = "Change Scene";
    private const string DoctorObject = "Doctor Fly";
    private const string DoctorState = "Crest Change";
    private const string DialogueFsm = "Dialogue";

    private const string CurseScene = "Shellwood_25b";
    private const string CurseGate = "door_curseSequenceEnd";
    private const string WitchMemoryField = "completedMemory_witch";
    private const string CuredField = "BelltownDoctorCuredCurse";

    /// <summary>Lo que se espera a poder ir (fuera de un cambio de sala, de un viaje, de un despertar).</summary>
    private const float PendingSeconds = 60f;

    private static SharedCurse _current;
    private static bool _applying;

    private GameSession _session;
    private SharedProgress _progress;
    private string _pendingScene;
    private string _pendingBy;
    private float _pendingUntil;
    private string _cureBy;
    private int _sent;
    private int _cursed;
    private int _cured;

    static SharedCurse() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var enter = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enter == null) {
            Log.Warn("Maldición compartida: no se encontró Fsm.EnterState; la maldición y la cura serán de cada uno");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(SharedCurse), nameof(EnterStatePrefix)));
    }

    public void Attach(GameSession session, SharedProgress progress) {
        Detach();
        _session = session;
        _progress = progress;
        _current = this;
        session.On(Message, OnMessage);
        progress.Loaded += OnLoaded;
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_progress != null) {
            _progress.Loaded -= OnLoaded;
        }

        if (_current == this) {
            _current = null;
        }

        _session = null;
        _progress = null;
        _pendingScene = null;
        _cureBy = null;
    }

    private static void EnterStatePrefix(Fsm __instance, FsmState state) {
        var current = _current;
        if (current == null || _applying || state == null || __instance == null || __instance.Name != DialogueFsm) {
            return;
        }

        try {
            var owner = __instance.GameObject;
            if (owner == null) {
                return;
            }

            if (state.Name == WitchState && owner.name == WitchObject) {
                current.Send(KindCursed);
            } else if (state.Name == DoctorState && owner.name == DoctorObject) {
                current.Send(KindCured);
            }
        } catch (Exception e) {
            Log.Warn($"Maldición compartida: {e.Message}");
        }
    }

    private void Send(byte kind) {
        var scene = CoopRunner.CurrentScene();
        _sent++;
        // Si iba a ir por la maldición de otro, ya va por la suya
        if (kind == KindCursed) {
            _pendingScene = null;
        }

        Log.Info(kind == KindCursed
            ? $"La bruja se lleva a Hornet en {scene}: se avisa a todos"
            : $"El doctor cura la maldición de Hornet en {scene}: se avisa a todos");
        if (_session == null || !_session.CanSend || scene.Length == 0) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        ReviveFrame.WriteScene(writer, scene);
        _session.End();
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        if (from == null || !ReviveFrame.TryReadScene(reader, out var scene)) {
            return;
        }

        var name = from.Name.Length > 0 ? from.Name : Lang.F("jugador {0}", "player {0}", from.Id);
        if (kind == KindCured) {
            _cureBy = name;
            Log.Info($"El jugador {from.Id} se curó de la maldición en {scene}: aquí también, en cuanto haya mando");
            return;
        }

        if (kind != KindCursed) {
            return;
        }

        var pd = PlayerData.instance;
        var why = WhyNotCursable(pd);
        if (CoopRunner.CurrentScene() != scene || why != null) {
            Log.Info($"La bruja se llevó a {from.Id} en {scene}{(why != null ? $" ({why})" : " (aquí, en otra sala)")}: Hornet no va");
            Notice.Info(Lang.F("La bruja maldijo a {0}", "The witch cursed {0}", name), 6f);
            return;
        }

        _pendingScene = scene;
        _pendingBy = name;
        _pendingUntil = UnityEngine.Time.unscaledTime + PendingSeconds;
        Log.Info($"La bruja se llevó a {from.Id} en {scene}: misión del grupo, Hornet va también a su maldición");
        Notice.Info(Lang.F("La bruja maldijo a {0}: a ti también", "The witch cursed {0}: you too", name), 6f);
    }

    /// <summary>Por qué Hornet local no va a la maldición de otro, o null si va.</summary>
    private static string WhyNotCursable(PlayerData pd) {
        if (pd == null) {
            return "sin datos del jugador";
        }

        if (pd.IsAnyCursed) {
            return "ya está maldita";
        }

        if (pd.GetBool(WitchMemoryField)) {
            return "ya pasó por la maldición";
        }

        var witch = Gameplay.WitchCrest;
        return witch != null && witch.IsUnlocked ? "ya tiene el blasón de la Bruja" : null;
    }

    /// <summary>Al cargar el mundo: si la cura ya pasó, quien sigue maldito se cura y quien no tiene el blasón lo recibe.</summary>
    private void OnLoaded() {
        var pd = PlayerData.instance;
        if (pd != null && pd.GetBool(CuredField) && NeedsCure(pd)) {
            _cureBy = string.Empty;
            Log.Info("El mundo ya tiene la maldición curada: Hornet se cura o recibe el blasón de la Bruja en cuanto haya mando");
        }
    }

    private static bool NeedsCure(PlayerData pd) {
        var witch = Gameplay.WitchCrest;
        return pd.IsAnyCursed || witch != null && !witch.IsUnlocked;
    }

    /// <summary>Llamar cada frame: lleva a Hornet a su maldición en cuanto puede y la cura cuando toca.</summary>
    public void Update() {
        UpdateCure();
        if (_pendingScene == null) {
            return;
        }

        var scene = CoopRunner.CurrentScene();
        if (scene != _pendingScene || UnityEngine.Time.unscaledTime > _pendingUntil) {
            Log.Info($"Maldición en grupo cancelada: {(scene != _pendingScene ? $"Hornet ya está en {scene}" : "no se pudo a tiempo")}");
            _pendingScene = null;
            return;
        }

        var gm = GameManager.instance;
        if (gm == null || gm.IsInSceneTransition || PartnerTravel.LocalBusy() != null ||
            CoopRunner.Instance?.Revive.Waking == true) {
            return;
        }

        _pendingScene = null;
        GoToCurse(gm);
    }

    /// <summary>Lo que hace «Change Scene» de la bruja: la memoria de la Bruja hecha y a la escena de la maldición.</summary>
    private void GoToCurse(GameManager gm) {
        var hero = HeroController.instance;
        try {
            PlayerData.instance.SetBool(WitchMemoryField, true);
            hero?.RelinquishControl();
            gm.BeginSceneTransition(new GameManager.SceneLoadInfo {
                SceneName = CurseScene,
                EntryGateName = CurseGate,
                EntryDelay = 0f,
                Visualization = GameManager.SceneLoadVisualizations.Default,
                PreventCameraFadeOut = false
            });
            _cursed++;
            Log.Info($"Maldición en grupo: Hornet va a {CurseScene} ({CurseGate}) con {_pendingBy}");
        } catch (Exception e) {
            Log.Error("Maldición en grupo", e);
            try {
                hero?.RegainControl();
            } catch {
                // Sin héroe no hay mando que devolver
            }
        }
    }

    private void UpdateCure() {
        if (_cureBy == null) {
            return;
        }

        var pd = PlayerData.instance;
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        if (pd == null || !NeedsCure(pd)) {
            _cureBy = null;
            return;
        }

        if (gm == null || hero == null || gm.IsInSceneTransition || hero.controlReqlinquished || World.BenchSeat.LocalSitting() ||
            PartnerTravel.LocalBusy() != null) {
            return;
        }

        var by = _cureBy;
        _cureBy = null;
        CureLocal(pd, hero, by);
    }

    /// <summary>Lo que hace «Crest Change» del doctor: blasón de la Bruja desbloqueado y puesto, y la seda de vuelta.</summary>
    private void CureLocal(PlayerData pd, HeroController hero, string by) {
        var witch = Gameplay.WitchCrest;
        if (witch == null) {
            Log.Warn("Maldición compartida: no se encontró el blasón de la Bruja");
            return;
        }

        var wasCursed = pd.IsAnyCursed;
        _applying = true;
        try {
            witch.Unlock();
            if (wasCursed) {
                BindOrbHudFrame.SkipToNextAppear = true;
                try {
                    ToolItemManager.AutoEquip(witch, false, true);
                } finally {
                    BindOrbHudFrame.SkipToNextAppear = false;
                }

                hero.SetSilkRegenBlocked(false);
                hero.UpdateSilkCursed();
            }

            _cured++;
            Log.Info(wasCursed
                ? $"Hornet se cura de la maldición ({(by.Length > 0 ? $"la curó {by}" : "el mundo ya la tenía curada")}): blasón de la Bruja puesto"
                : $"Hornet recibe el blasón de la Bruja ({(by.Length > 0 ? $"se curó {by}" : "el mundo ya tenía la cura")})");
            Notice.Info(wasCursed
                ? Lang.T("La maldición se curó: tienes el blasón de la Bruja", "The curse is cured: you have the Witch crest")
                : Lang.T("Recibiste el blasón de la Bruja", "You got the Witch crest"), 6f);
        } catch (Exception e) {
            Log.Error("Curar la maldición", e);
        } finally {
            _applying = false;
        }
    }

    public string Describe() =>
        $"maldición[avisadas={_sent} en grupo={_cursed} curas={_cured}{(_pendingScene != null ? $" esperando para ir desde {_pendingScene}" : string.Empty)}]";
}
