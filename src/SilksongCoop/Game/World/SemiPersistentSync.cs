using System;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo que vuelve al morir o al descansar en un banco (lo «semipersistente»: plantas y rompibles de seda, ruecas de hilo,
/// lo del hilo negro). Al morir Hornet, y también al sentarse en un banco (la FSM del banco manda
/// <c>ResetSemiPersistentItems</c>), el juego lo borra de los datos de todas las salas
/// (<c>GameManager.ResetSemiPersistentItems</c>) y vuelve a salir al entrar en ellas. Solo pasaba en el PC de quien moría
/// o descansaba: en las salas a las que iba el compañero seguía gastado.
/// <list type="bullet">
/// <item>Quien muere o descansa avisa a todos y cada PC borra lo semipersistente de sus datos de sala (<c>SceneData</c>), como el
/// juego.</item>
/// <item>Lo que el compañero tiene delante no se toca (no aparece nada de golpe): al salir de la sala el juego vuelve a
/// guardar esa sala tal como está, y lo demás vuelve al entrar en cada una.</item>
/// </list>
/// </summary>
internal sealed class SemiPersistentSync {
    /// <summary>Un jugador murió o descansó en un banco y se reinició lo semipersistente (jugador → todos).</summary>
    public const MessageType Message = (MessageType) 116;

    private static SemiPersistentSync _active;
    private static MethodInfo _sceneReset;
    private static bool _applying;

    private GameSession _session;
    private int _sent;
    private int _applied;

    static SemiPersistentSync() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var reset = AccessTools.Method(typeof(GameManager), "ResetSemiPersistentItems");
        _sceneReset = AccessTools.Method(typeof(SceneData), "ResetSemiPersistentItems");
        if (reset == null || _sceneReset == null) {
            Log.Warn("Lo semipersistente: no se encontró ResetSemiPersistentItems; al morir solo vuelve en el PC de quien muere");
            return;
        }

        harmony.Patch(reset, postfix: new HarmonyMethod(typeof(SemiPersistentSync), nameof(ResetPostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _sent = _applied = 0;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
    }

    /// <summary>
    /// Al morir o descansar aquí (el juego lo llama dos veces por muerte y una al sentarse: basta con avisar; repetirlo no
    /// cambia nada).
    /// </summary>
    private static void ResetPostfix() {
        var sync = _active;
        if (sync == null || _applying || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            sync._session.Begin(Message);
            sync._session.End();
            sync._sent++;
            if (sync._sent == 1 || sync._sent % 20 == 0) {
                Log.Info($"Lo semipersistente vuelve (muerte o banco): se avisa a los demás ({sync._sent} avisos)");
            }
        } catch (Exception e) {
            Log.Warn($"Lo semipersistente: al avisar: {e.GetType().Name}: {e.Message}");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scenes = SceneData.instance;
        if (from == null || from.IsLocal || scenes == null || _sceneReset == null) {
            return;
        }

        _applying = true;
        try {
            _sceneReset.Invoke(scenes, null);
            _applied++;
            Log.Info($"El jugador {from.Id} murió o descansó en un banco: lo semipersistente vuelve en los datos de las salas " +
                     "(la de aquí, al salir)");
        } catch (Exception e) {
            Log.Warn($"Lo semipersistente: al reiniciarlo por el jugador {from.Id}: {e.GetType().Name}: {e.Message}");
        } finally {
            _applying = false;
        }
    }

    public string Describe() => $"semipersistente[avisos={_sent} aplicados={_applied}]";
}
