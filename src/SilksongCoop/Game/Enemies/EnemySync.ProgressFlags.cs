using System;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Progreso que escribe la FSM de un jefe (la Madre Musgosa pone <c>defeatedMossMother</c> y
/// <c>encounteredMossMother</c> desde su propia FSM). Esa FSM solo corre en el PC que lo mueve, y en los demás la
/// marca se quedaba sin poner. El dueño avisa a la sala y los demás la ponen igual. Solo marcas de historia que pasan a
/// true (vencido, encontrado, despejado): las del héroe (invencible, inventario apagado) son de cada PC.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Delante del nombre de la marca, en un evento de registro (los PC sin esto lo mandan a un registro vacío).</summary>
    private const string ProgressMark = "#pd:";

    private static readonly Regex ProgressFlag = new("(defeated|encountered|killed|cleared)", RegexOptions.IgnoreCase);

    private static FieldInfo _flagNameField;
    private static FieldInfo _flagValueField;

    private int _flagsSent;
    private int _flagsApplied;

    private static void InstallProgressFlags(Harmony harmony) {
        var type = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.SetPlayerDataBool");
        var enter = type != null ? AccessTools.DeclaredMethod(type, "OnEnter") : null;
        if (enter == null) {
            Log.Warn("No se encontró SetPlayerDataBool: el progreso que pone la FSM de un jefe no llegará a los otros PC");
            return;
        }

        foreach (var field in AccessTools.GetDeclaredFields(type)) {
            if (_flagNameField == null && field.FieldType == typeof(FsmString)) {
                _flagNameField = field;
            } else if (_flagValueField == null && field.FieldType == typeof(FsmBool)) {
                _flagValueField = field;
            }
        }

        if (_flagNameField == null || _flagValueField == null) {
            Log.Warn("SetPlayerDataBool sin nombre o valor reconocibles: el progreso de los jefes no se compartirá");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(SetFlagPrefix)));
    }

    /// <summary>En el dueño: la FSM de su jefe pone una marca de historia.</summary>
    private static void SetFlagPrefix(FsmStateAction __instance) {
        var sync = _current;
        var enemy = _context;
        if (sync == null || _applyingRoomEvent || enemy == null || enemy.Puppet || sync._session == null ||
            enemy.Controller != sync._session.LocalId || enemy.CalmStates == null && !sync._bossRoom) {
            return;
        }

        try {
            if (_flagNameField.GetValue(__instance) is not FsmString name || _flagValueField.GetValue(__instance) is not FsmBool value ||
                !value.Value || string.IsNullOrEmpty(name.Value) || !ProgressFlag.IsMatch(name.Value)) {
                return;
            }

            sync._flagsSent++;
            sync._writeRoomEvent.ActionIndex = 0;
            sync.SendRoomEvent(EnemyFrame.RoomEventKind.Register, 0, string.Empty, ProgressMark + name.Value);
        } catch (Exception e) {
            Log.Warn($"Compartir una marca de {enemy.Path}: {e.Message}");
        }
    }

    /// <summary>Para el registro: lo que llega de otro PC, corto y solo con letras, cifras y «_».</summary>
    private static string Clip(string text) {
        var clean = Regex.Replace(text, "[^A-Za-z0-9_]", "?");
        return clean.Length > 48 ? clean.Substring(0, 48) : clean;
    }

    /// <summary>Si PlayerData tiene un bool con ese nombre (campo o propiedad).</summary>
    private static bool IsBoolOfPlayerData(string name) =>
        AccessTools.Field(typeof(PlayerData), name)?.FieldType == typeof(bool) ||
        AccessTools.Property(typeof(PlayerData), name)?.PropertyType == typeof(bool);

    /// <summary>En los demás: la marca que puso la FSM del jefe en el PC que lo mueve. False si no es una marca.</summary>
    private bool ApplyProgressFlag(int from, string name) {
        if (!name.StartsWith(ProgressMark, StringComparison.Ordinal)) {
            return false;
        }

        var flag = name.Substring(ProgressMark.Length);
        var pd = PlayerData.instance;
        // Solo un bool de historia que exista: lo que llega de otro PC no puede tocar cualquier campo
        if (pd == null || !ProgressFlag.IsMatch(flag) || !IsBoolOfPlayerData(flag)) {
            Log.Warn($"Marca de progreso no válida del PC de {from} ({Clip(flag)}): se ignora");
            return true;
        }

        if (!pd.GetBool(flag)) {
            pd.SetBool(flag, true);
            _flagsApplied++;
            Log.Info($"Marca {flag} del jefe, puesta en el PC de {from}: también aquí");
        }

        return true;
    }
}
