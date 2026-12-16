using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SilksongCoop.Game.World;

/// <summary>
/// El mismo laberinto en todos los PC (audit §11). El juego enlaza las puertas de cada sala del laberinto al cargarla
/// (<c>MazeController.LinkDoors</c>) con el azar global de Unity: cada PC sacaba otro laberinto y dos jugadores que
/// cruzaban juntos la misma puerta acababan en salas distintas.
/// <para>En coop, el sorteo usa una semilla que sale de la sala y del avance en el laberinto (puertas acertadas y
/// falladas, de dónde se viene). Dos jugadores que van juntos llevan el mismo avance, así que ven el mismo laberinto sin
/// enviarse nada; si se separan, cada uno está en su punto del laberinto y ve el suyo. Las puertas se ordenan por nombre
/// antes de sortear (el orden en que el juego las registra no tiene por qué ser el mismo en dos PC) y el sorteo cuenta
/// como si se tuviera el Needolin, que decide si hay puerta buena: el Needolin mira al grupo (audit §9), y sin esto quien
/// no lo tiene sacaría otro sorteo. Al acabar, el azar de Unity vuelve a como estaba.</para>
/// </summary>
internal static class MazeSync {
    /// <summary><c>LinkDoors</c> se llama a sí mismo si no quedó puerta buena: solo la primera llamada pone la semilla.</summary>
    private static int _depth;

    private static Random.State _saved;

    /// <summary>
    /// Si <see cref="_saved"/> es de esta llamada. El prefijo puede salir antes de guardarlo (sin coop, sin PlayerData o
    /// con un fallo antes de llegar): entonces el finalizador no debe devolver el azar a un estado viejo de otra llamada.
    /// </summary>
    private static bool _stateSaved;

    private static bool _restoreNeedolin;
    private static string _loggedScene;

    public static void Install(Harmony harmony) {
        var link = AccessTools.Method(typeof(MazeController), "LinkDoors");
        if (link == null) {
            Log.Warn("Laberinto: no se encontró MazeController.LinkDoors; cada PC sorteará su propio laberinto");
            return;
        }

        harmony.Patch(link, prefix: new HarmonyMethod(typeof(MazeSync), nameof(LinkDoorsPrefix)),
            finalizer: new HarmonyMethod(typeof(MazeSync), nameof(LinkDoorsFinalizer)));
    }

    private static bool InCoop => CoopRunner.Instance?.Session != null;

    private static void LinkDoorsPrefix(MazeController __instance, ref IReadOnlyList<TransitionPoint> __0) {
        if (_depth++ > 0 || !InCoop) {
            return;
        }

        var pd = PlayerData.instance;
        if (pd == null) {
            return;
        }

        try {
            if (__0 != null) {
                __0 = __0.Where(door => door != null).OrderBy(door => door.name, StringComparer.Ordinal).ToList();
            }

            // La sala del propio laberinto: mientras carga, la escena activa todavía es la anterior.
            var scene = __instance.gameObject.scene.name;
            var seed = Seed(scene, pd);
            _saved = Random.state;
            _stateSaved = true;
            Random.InitState(seed);
            _restoreNeedolin = !pd.hasNeedolin;
            pd.hasNeedolin = true;
            if (scene != _loggedScene) {
                _loggedScene = scene;
                Log.Info($"Laberinto: puertas de {scene} con la semilla común {seed:X8} (acertadas {pd.CorrectMazeDoorsEntered}, " +
                         $"falladas {pd.IncorrectMazeDoorsEntered})");
            }
        } catch (Exception e) {
            Log.Warn($"Laberinto: no se pudo preparar el sorteo común ({e.GetType().Name}: {e.Message})");
        }
    }

    private static Exception LinkDoorsFinalizer(Exception __exception) {
        if (--_depth > 0) {
            return __exception;
        }

        if (_depth < 0) {
            _depth = 0;
        }

        // Se deshace solo lo que el prefijo llegó a hacer (las marcas), sin volver a mirar si hay coop: si la sesión se
        // cerró durante la llamada, el azar y el Needolin igualmente tienen que volver a como estaban
        if (_restoreNeedolin) {
            _restoreNeedolin = false;
            var pd = PlayerData.instance;
            if (pd != null) {
                pd.hasNeedolin = false;
            }
        }

        if (_stateSaved) {
            _stateSaved = false;
            Random.state = _saved;
        }

        return __exception;
    }

    /// <summary>La semilla: la sala y todo el avance que el juego mira al enlazar las puertas.</summary>
    private static int Seed(string scene, PlayerData pd) {
        var text = string.Join("|", scene, pd.CorrectMazeDoorsEntered, pd.IncorrectMazeDoorsEntered, pd.EnteredMazeRestScene,
            pd.DidEnterPreviousMazeDoor, pd.PreviousMazeScene, pd.PreviousMazeDoor, pd.PreviousMazeTargetDoor,
            pd.MazeEntranceScene, pd.MazeEntranceDoor);
        var hash = 2166136261u;
        foreach (var c in text) {
            hash = (hash ^ c) * 16777619u;
        }

        return unchecked((int) hash);
    }
}
