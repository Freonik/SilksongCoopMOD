using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Piezas con FSM propia que un enemigo lleva dentro y suelta: la baya de musgo del Aspid Collector (Bone_05b y otras salas
/// del musgo) y la pulga que rescata. Su FSM, al morir (estado «Die») o al oír la aguja («Sing Berry»), enciende su hija
/// «Mossberry Pickup» y la suelta en la sala (<c>SetParent</c> sin padre). En la marioneta esa FSM está apagada: la baya
/// no salía, y al morir se destruía con el enemigo. El compañero no veía la baya ni podía cogerla (reporte del 14/12).
/// <list type="bullet">
/// <item>En el PC que lo mueve, cuando su FSM suelta una pieza suya con FSM propia, se avisa a la sala al cuadro siguiente
/// (<see cref="EnemyFrame.RoomEventKind.Released"/>): su ruta dentro del enemigo, dónde quedó y si quedó encendida (la
/// pulga se suelta antes de encenderla).</item>
/// <item>Los demás sueltan su copia igual, en ese punto, y le devuelven su FSM (la tenía apagada como parte de la
/// marioneta): cae, se posa y se recoge en cada PC como en el del dueño. Cada jugador coge la suya.</item>
/// <item>Al morir la marioneta, antes de que el juego la quite, se apartan las piezas que alguna de sus FSM busca y suelta
/// en el mismo estado, apagadas: así el aviso, si llega después de la muerte, aún las encuentra.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Piezas soltadas aquí esperando al cuadro siguiente para avisar (su FSM aún puede encenderlas).</summary>
    private readonly List<(Enemy Enemy, Transform Piece, string Path, string Name)> _pendingReleases = new();

    /// <summary>Piezas apartadas de una marioneta al morir, por enemigo y ruta: las suelta el aviso del dueño.</summary>
    private readonly Dictionary<(uint Id, string Path), Transform> _keptPieces = new();

    private int _releasedSent;
    private int _releasedApplied;

    /// <summary>Lejos de cualquier sala: un aviso con una posición así viene mal.</summary>
    private const float MaxReleaseCoordinate = 100_000f;

    private static void InstallReleased(Harmony harmony) {
        var enter = AccessTools.Method(typeof(SetParent), nameof(SetParent.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró SetParent.OnEnter: lo que suelta un enemigo (bayas, pulgas) no saldrá en los demás PC");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(SetParentPrefix)));
    }

    private static void SetParentPrefix(SetParent __instance) {
        var sync = _current;
        if (sync == null || sync._session == null || __instance.parent == null || __instance.parent.Value != null) {
            return;
        }

        try {
            var owner = __instance.Fsm?.GameObject;
            var health = owner != null ? owner.GetComponent<HealthManager>() : null;
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || enemy.Puppet || enemy.Root == null ||
                enemy.Controller != sync._session.LocalId) {
                return;
            }

            var target = __instance.Fsm.GetOwnerDefaultTarget(__instance.gameObject);
            if (target == null || !IsReleasablePiece(enemy, target.transform)) {
                return;
            }

            var path = PiecePath(enemy, target.transform);
            if (path != null) {
                sync._pendingReleases.Add((enemy, target.transform, path, owner.name));
            }
        } catch (Exception e) {
            Log.Warn($"Pieza que suelta un enemigo: {e.Message}");
        }
    }

    /// <summary>
    /// Si es una pieza del enemigo que se suelta con su propia FSM (la baya, la pulga). Lo que no tiene FSM lo llevan los
    /// objetos sueltos (<see cref="RegisterProps"/>), y otro enemigo colgado de él va por su cuenta.
    /// </summary>
    private static bool IsReleasablePiece(Enemy enemy, Transform piece) {
        var root = enemy.Root.transform;
        if (piece == root || !piece.IsChildOf(root) || piece.GetComponent<PlayMakerFSM>() == null ||
            piece.GetComponent<HealthManager>() != null) {
            return false;
        }

        if (enemy.Props != null && Array.IndexOf(enemy.Props, piece) >= 0) {
            return false;
        }

        return true;
    }

    /// <summary>Ruta de la pieza dentro del enemigo («hija/nieta»), o null si no cabe en el aviso.</summary>
    private static string PiecePath(Enemy enemy, Transform piece) {
        var root = enemy.Root.transform;
        var path = piece.name;
        for (var up = piece.parent; up != null && up != root; up = up.parent) {
            path = up.name + "/" + path;
        }

        return path.Length is > 0 and <= EnemyFrame.MaxNameBytes / 2 ? path : null;
    }

    /// <summary>Avisa de lo soltado en el cuadro anterior, ya con lo que hizo después su FSM (encenderla).</summary>
    private void SendPendingReleases() {
        if (_pendingReleases.Count == 0) {
            return;
        }

        try {
            foreach (var (enemy, piece, path, name) in _pendingReleases) {
                // (El enemigo ya puede estar destruido: lo que se suelta al morir llega aquí después)
                if (piece == null || _session == null) {
                    continue;
                }

                var position = piece.position;
                var active = piece.gameObject.activeSelf;
                _releasedSent++;
                Log.Info($"{name} suelta {path} en ({position.x:F1}, {position.y:F1}), " +
                         $"{(active ? "encendida" : "apagada")}; se avisa a la sala");
                if (_session.CanSend) {
                    _writeRoomEvent.ActionIndex = 0;
                    SendRoomEvent(EnemyFrame.RoomEventKind.Released, enemy.Id, path,
                        EnemyFrame.FormatRelease(position.x, position.y, active));
                }
            }
        } finally {
            _pendingReleases.Clear();
        }
    }

    /// <summary>
    /// Antes de que muera la marioneta: aparta (apagadas) las piezas que una de sus FSM busca y suelta en el mismo estado.
    /// Si no, el juego las quitaba con el enemigo y el aviso del dueño ya no encontraba nada que soltar.
    /// </summary>
    private void KeepReleasablePieces(Enemy enemy) {
        if (enemy.Root == null) {
            return;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm == null || fsm.FsmStates == null) {
                continue;
            }

            foreach (var state in fsm.FsmStates) {
                var actions = state?.Actions;
                if (actions == null || !Array.Exists(actions, a => a is SetParent)) {
                    continue;
                }

                foreach (var action in actions) {
                    if (action is not FindChild find || find.childName == null || string.IsNullOrEmpty(find.childName.Value)) {
                        continue;
                    }

                    var piece = fsm.transform.Find(find.childName.Value);
                    if (piece == null || piece.gameObject.activeSelf || !IsReleasablePiece(enemy, piece)) {
                        continue;
                    }

                    var path = PiecePath(enemy, piece);
                    if (path == null || _keptPieces.ContainsKey((enemy.Id, path))) {
                        continue;
                    }

                    piece.SetParent(null, true);
                    _keptPieces[(enemy.Id, path)] = piece;
                    Log.Info($"{enemy.Root.name}: {path} se aparta antes de morir, por si su dueño la suelta");
                }
            }
        }
    }

    private void ApplyReleased(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) ||
            !EnemyFrame.TryParseRelease(received.Event, out var x, out var y, out var active) ||
            Mathf.Abs(x) > MaxReleaseCoordinate || Mathf.Abs(y) > MaxReleaseCoordinate) {
            return;
        }

        Transform piece = null;
        var key = (enemy.Id, received.FromState);
        if (_keptPieces.TryGetValue(key, out var kept)) {
            piece = kept;
            _keptPieces.Remove(key);
        } else if (enemy.Root != null) {
            piece = enemy.Root.transform.Find(received.FromState);
        }

        if (piece == null) {
            Log.Info($"{enemy.Path}: el PC de {from.Id} soltó {received.FromState}, que aquí no está");
            return;
        }

        if (enemy.Root != null && !IsReleasablePiece(enemy, piece) && piece.IsChildOf(enemy.Root.transform)) {
            return;
        }

        piece.SetParent(null, true);
        piece.position = new Vector3(x, y, piece.position.z);
        // Su FSM la apagó la marioneta: vuelve a ser suya (y el guardián de las marionetas ya no la apaga)
        foreach (var fsm in piece.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var index = enemy.Paused.FindIndex(p => p.Key == fsm);
            if (index < 0) {
                continue;
            }

            fsm.Fsm.RestartOnEnable = enemy.Paused[index].Value;
            enemy.Paused.RemoveAt(index);
            fsm.enabled = true;
        }

        piece.gameObject.SetActive(active);
        _releasedApplied++;
        Log.Info($"{enemy.Path}: el PC de {from.Id} soltó {received.FromState}; aquí también, en " +
                 $"({x:F1}, {y:F1})");
    }

    /// <summary>Al dejar la sala: lo apartado se va con ella.</summary>
    private void ClearReleasedPieces() {
        _pendingReleases.Clear();
        _keptPieces.Clear();
    }
}
