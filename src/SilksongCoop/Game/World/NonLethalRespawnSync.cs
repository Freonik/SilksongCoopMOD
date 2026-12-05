using System;
using System.Text;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los combates que ofrece una NPC (Pinstress, Shakra, Garmond) son de todo el grupo, como los jefes (decisión del 05/12):
/// pelea quien quiera. Al aceptar, la FSM de la NPC apunta un punto de reaparición no letal
/// (<c>GameManager.SetNonlethalDeathRespawn</c>: marcador, tipo y sala en <c>PlayerData</c>), y sus golpes llevan el aviso
/// de daño no letal: quien cae ahí reaparece junto a la pelea sin perder rosarios ni dejar capullo. La FSM corre en un solo
/// PC, así que los demás no tenían el punto y reaparecían en su banco. Ahora el punto se copia a los de la sala, y a quien
/// entra mientras sigue puesto; el juego lo borra solo al cambiar de sala o al usarlo.
/// </summary>
internal sealed class NonLethalRespawnSync {
    /// <summary>Punto de reaparición no letal de la sala (PC → la sala): marcador, tipo y mirada.</summary>
    public const MessageType Message = (MessageType) 122;

    private const int MaxMarkerBytes = 128;
    private const int MaxSceneBytes = 96;

    private static NonLethalRespawnSync _active;
    private static bool _applying;
    private GameSession _session;
    private int _sent;
    private int _applied;

    static NonLethalRespawnSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var set = AccessTools.Method(typeof(GameManager), "SetNonlethalDeathRespawn", new[] { typeof(string), typeof(int), typeof(bool) });
        if (set == null) {
            Log.Warn("Reaparición no letal: no se encontró GameManager.SetNonlethalDeathRespawn; solo la tendrá quien acepta el combate");
            return;
        }

        harmony.Patch(set, postfix: new HarmonyMethod(typeof(NonLethalRespawnSync), nameof(SetPostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        session.On(Message, OnMessage);
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
    }

    private static void SetPostfix(string respawnMarkerName, int respawnType, bool respawnFacingRight) {
        var sync = _active;
        if (sync == null || _applying || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            sync.Send(respawnMarkerName, respawnType, respawnFacingRight);
        } catch (Exception e) {
            Log.Warn($"Reaparición no letal: no se pudo avisar ({e.GetType().Name}: {e.Message})");
        }
    }

    private void Send(string marker, int type, bool facingRight) {
        var scene = LootSeeds.SceneName();
        if (string.IsNullOrEmpty(marker) || scene.Length == 0 || Encoding.UTF8.GetByteCount(marker) > MaxMarkerBytes ||
            Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteString(scene);
        writer.WriteString(marker);
        writer.WriteByte((byte) Math.Max(0, Math.Min(255, type)));
        writer.WriteBool(facingRight);
        _session.End();
        _sent++;
        Log.Info($"Reaparición no letal en {scene} («{marker}»): también para los de la sala");
    }

    /// <summary>Quien entra en la sala mientras el punto sigue puesto (combate en marcha) también lo recibe.</summary>
    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        var pd = PlayerData.instance;
        if (player == null || player.IsLocal || local == null || pd == null || !_session.CanSend || string.IsNullOrEmpty(local.Scene) ||
            player.Scene != local.Scene || pd.nonLethalRespawnScene != local.Scene || string.IsNullOrEmpty(pd.nonLethalRespawnMarker)) {
            return;
        }

        try {
            Send(pd.nonLethalRespawnMarker, pd.nonLethalRespawnType, true);
        } catch (Exception e) {
            Log.Warn($"Reaparición no letal: no se pudo mandar a quien entra ({e.Message})");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var marker = reader.ReadString(MaxMarkerBytes);
        var type = reader.ReadByte();
        var facingRight = reader.ReadBool();
        var gm = GameManager.instance;
        if (from == null || from.IsLocal || gm == null || string.IsNullOrEmpty(marker) || scene != LootSeeds.SceneName()) {
            return;
        }

        _applying = true;
        try {
            gm.SetNonlethalDeathRespawn(marker, type, facingRight);
            _applied++;
            Log.Info($"Reaparición no letal en {scene} («{marker}») como en el PC de {from.Id}: si caes en esta pelea, reapareces aquí");
        } catch (Exception e) {
            Log.Warn($"Reaparición no letal: no se pudo poner ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    public string Describe() => $"noLetal[enviados={_sent} puestos={_applied}]";
}
