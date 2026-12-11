using System.Collections.Generic;
using System.Globalization;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Enemigos que la sala del PC que los mueve no tiene. La sala elige su estado con los datos del personaje de cada uno:
/// la isla del pirata está en tormenta, con el capitán, para quien no tiene el blasón de marinero mejorado, y hundida, sin
/// pelea, para quien ya lo tiene. El reparto le daba el capitán al más cercano aunque en su PC estuviera en una carpeta
/// apagada, y los demás lo escondían porque en el dueño no se ve (EnemySync.Presence): nadie podía pelear. Quien lo tiene
/// en su sala y lo esconde por eso avisa, y el dueño de la sala no se lo vuelve a dar a ese PC en toda la visita mientras
/// otro sí lo tenga. Aunque luego su marioneta encienda las carpetas para verlo (EnemySync.Presence), en su sala la pelea
/// no va: el capitán, movido por quien ya lo ganó, se quedaba quieto tras la intro (no le llegaba BATTLE START). Así la
/// pelea corre en el PC de quien la tiene, y el otro la ve y le pega.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Cada cuánto se repite el aviso mientras siga escondido aquí.</summary>
    private const float AbsentResendSeconds = 4f;

    private float _nextAbsenceCheck;

    private void UpdateAbsence(float now) {
        if (now < _nextAbsenceCheck || _session == null) {
            return;
        }

        _nextAbsenceCheck = now + 0.25f;
        var me = _session.LocalId;
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null || !enemy.HiddenByOwner || enemy.Controller == me || enemy.Controller == 0 ||
                now - enemy.AbsentSentAt < AbsentResendSeconds) {
                continue;
            }

            enemy.AbsentSentAt = now;
            NoteAbsent(enemy, enemy.Controller, me, now);
            if (_session.CanSend) {
                _writeRoomEvent.ActionIndex = 0;
                SendRoomEvent(EnemyFrame.RoomEventKind.Absent, enemy.Id,
                    enemy.Controller.ToString(CultureInfo.InvariantCulture), "1");
            }
        }
    }

    private void ApplyAbsent(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Root == null ||
            !ushort.TryParse(received.FromState, NumberStyles.None, CultureInfo.InvariantCulture, out var owner) ||
            owner == 0 || owner == from.Id) {
            return;
        }

        NoteAbsent(enemy, owner, from.Id, Time.unscaledTime);
    }

    /// <summary>La sala de <paramref name="owner"/> no tiene al enemigo y la de <paramref name="seenBy"/> sí.</summary>
    private void NoteAbsent(Enemy enemy, ushort owner, ushort seenBy, float now) {
        enemy.AbsentAt ??= new Dictionary<ushort, float>();
        var known = AbsentFor(enemy, owner, now);
        // Toda la visita: el enemigo es nuevo en cada carga de la sala
        enemy.AbsentAt[owner] = float.MaxValue;
        enemy.AbsentAt.Remove(seenBy);
        if (known) {
            return;
        }

        Log.Info($"{enemy.Root.name}: la sala del PC de {owner}, que lo mueve, no lo tiene y la de {seenBy} sí; " +
                 "el reparto se lo da a quien lo tenga, en toda la visita");
        if (_session.IsLocalSceneOwner) {
            _nextAssign = 0f;
        }
    }

    /// <summary>La sala del PC de ese jugador no tenía al enemigo (en esta visita).</summary>
    private static bool AbsentFor(Enemy enemy, ushort player, float now) =>
        enemy.AbsentAt != null && enemy.AbsentAt.TryGetValue(player, out var until) && now < until;

    /// <summary>Algún jugador que puede recibirlo lo tiene en su sala.</summary>
    private bool SomeoneHasIt(Enemy enemy, float now) {
        if (enemy.AbsentAt == null || enemy.AbsentAt.Count == 0) {
            return true;
        }

        foreach (var candidate in _candidates) {
            if (!AbsentFor(enemy, candidate.Key, now)) {
                return true;
            }
        }

        return false;
    }
}
