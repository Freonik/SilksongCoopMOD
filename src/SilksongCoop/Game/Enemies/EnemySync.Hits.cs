using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Game.Players;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Enemies;

/// <summary>Golpes y muertes: ganchos en <see cref="HealthManager"/> y lo que viaja al dueño de cada enemigo.</summary>
internal sealed partial class EnemySync {
    /// <summary>Se está corriendo la muerte que mandó el dueño (en una marioneta no se deja morir por otra vía).</summary>
    private static bool _allowDie;

    /// <summary>Se está aplicando un golpe de otro PC: sin escalado de aquí y sin seda para la Hornet de aquí.</summary>
    private static bool _applyingRemote;

    private static readonly AccessTools.FieldRef<HealthManager, float> EvasionByHit =
        AccessTools.FieldRefAccess<HealthManager, float>("evasionByHitRemaining");

    public static void Install(Harmony harmony) {
        var hit = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit));
        Patch(harmony, hit, nameof(HitPrefix), nameof(HitPostfix), "HealthManager.Hit (golpes a enemigos de otro PC)");

        var die = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Die), new[] {
            typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject), typeof(bool), typeof(float),
            typeof(bool), typeof(bool)
        });
        Patch(harmony, die, nameof(DiePrefix), nameof(DiePostfix), "HealthManager.Die (muertes compartidas)");

        var scaling = AccessTools.Method(typeof(HealthManager), "ApplyDamageScaling");
        Patch(harmony, scaling, nameof(ScalingPrefix), null, "HealthManager.ApplyDamageScaling (daño de otro PC)");

        var recoil = AccessTools.Method(typeof(Recoil), nameof(Recoil.RecoilByDirection), new[] { typeof(int), typeof(float) });
        Patch(harmony, recoil, nameof(RecoilPrefix), null, "Recoil.RecoilByDirection (retroceso de las marionetas)");

        // Un golpe de otro PC no da seda ni cuenta como golpe de aguja de la Hornet de aquí
        var silk = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(HeroController))) {
            if (method.Name is "SilkGain" or "NailHitEnemy" && !method.IsAbstract &&
                Array.Exists(method.GetParameters(), p => p.ParameterType == typeof(HitInstance))) {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(SkipWhileRemote)));
                silk++;
            }
        }

        // Cada grupo por separado: si uno falla, los demás siguen instalándose
        InstallPart(InstallSounds, harmony, "sonidos");
        InstallPart(InstallSpawns, harmony, "lo que crean");
        InstallPart(InstallLaunched, harmony, "lo lanzado");
        InstallPart(InstallStatus, harmony, "efectos de estado");
        InstallPart(InstallBattles, harmony, "arenas");
        InstallPart(InstallRoomEvents, harmony, "eventos de sala");
        InstallPart(InstallSharedFinals, harmony, "finales compartidos");
        InstallPart(InstallDirectors, harmony, "directores de jefe");
        InstallPart(InstallDifficulty, harmony, "vida extra");
        InstallPart(InstallBlackThread, harmony, "hilo negro");
        InstallPart(InstallToOwner, harmony, "eventos al dueño");
        InstallPart(InstallProgressFlags, harmony, "progreso de los jefes");
        InstallPart(InstallRoomChoices, harmony, "lo que la sala elige al azar");
        InstallPart(InstallClaims, harmony, "reclamos de enemigos para escenas de un jugador");
        InstallPart(InstallJournal, harmony, "diario del cazador");
        InstallPart(InstallFlags, harmony, "marcas de alerta de los enemigos");
        InstallPart(InstallBellBeast, harmony, "llamada a la Bestia Campana");
        InstallPart(InstallRemoved, harmony, "enemigos que se borran solos");
        InstallPart(InstallReleased, harmony, "piezas que suelta un enemigo");
        InstallPart(InstallPartEvents, harmony, "avisos a las piezas con FSM propia");
        InstallPart(InstallPuppetNpcEvents, harmony, "charlas de las marionetas");
        if (silk == 0) {
            Log.Warn("No se encontraron HeroController.SilkGain/NailHitEnemy: un golpe de otro PC podría dar seda aquí");
        }
    }

    private static void InstallPart(Action<Harmony> install, Harmony harmony, string what) {
        try {
            install(harmony);
        } catch (Exception e) {
            Log.Error($"Ganchos de los enemigos ({what}): no se instalaron", e);
        }
    }

    private static void Patch(Harmony harmony, MethodInfo method, string prefix, string postfix, string what) {
        if (method == null) {
            Log.Error($"No se encontró {what}");
            return;
        }

        harmony.Patch(method,
            prefix: prefix != null ? new HarmonyMethod(typeof(EnemySync), prefix) : null,
            postfix: postfix != null ? new HarmonyMethod(typeof(EnemySync), postfix) : null);
    }

    // =====================================================================================================
    // Ganchos
    // =====================================================================================================

    /// <summary>Lo que el prefijo de un golpe le pasa al postfijo.</summary>
    private struct HitState {
        /// <summary>Vida antes del golpe; <see cref="int.MinValue"/> si no hay nada que hacer después.</summary>
        public int Hp;

        /// <summary>
        /// Cuerpo al que esta parte pasa su daño (<c>sendDamageTo</c>, partes de jefe) y su vida antes del golpe: el juego
        /// le resta allí y la parte golpeada no cambia.
        /// </summary>
        public HealthManager Redirect;

        public int RedirectHp;

        /// <summary>El enemigo lo mueve este PC (si no, es una marioneta).</summary>
        public bool Owner;

        /// <summary>Quien pegó: ya vio los efectos en su PC (0 si fue un peligro de la sala).</summary>
        public ushort Hitter;
    }

    /// <summary>
    /// Banderas con las que el juego divide el daño de golpes rápidos seguidos al mismo enemigo (un contador por enemigo
    /// en <c>TakeDamage</c>: alfileres, bombas, tormenta de seda).
    /// </summary>
    private const SpecialTypes RapidFlags = SpecialTypes.RapidBullet | SpecialTypes.RapidBomb | SpecialTypes.RapidStorm;

    /// <summary>Quien mandó el golpe que se está aplicando (<see cref="_applyingRemote"/>).</summary>
    private static ushort _remoteHitter;

    private static readonly FieldInfo SendDamageToField = AccessTools.Field(typeof(HealthManager), "sendDamageTo");

    /// <summary>Apunta en el estado el cuerpo que recibe el daño de esta parte, si lo hay.</summary>
    private static void NoteRedirect(HealthManager health, ref HitState state) {
        if (SendDamageToField?.GetValue(health) is HealthManager target && target != null && target != health) {
            state.Redirect = target;
            state.RedirectHp = target.hp;
        }
    }

    /// <summary>Vida que el golpe quitó: en la parte golpeada y en el cuerpo al que pasa su daño.</summary>
    private static int DamageDone(HealthManager health, in HitState state) {
        var damage = state.Hp - health.hp;
        if (state.Redirect != null) {
            damage += Math.Max(0, state.RedirectHp - state.Redirect.hp);
        }

        return damage;
    }

    /// <summary>
    /// Golpe a un enemigo. En una marioneta corre entero (efectos, seda para quien pega) apuntando la vida de antes; los
    /// golpes que no son de la Hornet de aquí (peligros de la sala) no le hacen nada: ya los vive el dueño.
    /// </summary>
    private static bool HitPrefix(HealthManager __instance, HitInstance hitInstance, out HitState __state) {
        __state = new HitState { Hp = int.MinValue };
        var sync = _current;
        if (sync == null || !sync._byHealth.TryGetValue(__instance, out var enemy)) {
            return true;
        }

        // Un jefe sin vida que sigue aquí el final del dueño ya no recibe golpes: uno más volvía a mandar ZERO HP y su
        // muerte empezaba otra vez (las rocas del Cuarto Coro explotan al morir y le quitan 500 a la cabeza)
        if (enemy.FinalFollow && __instance.hp <= 0) {
            return false;
        }

        if (_applyingRemote) {
            // Golpe de otro PC en un enemigo que muevo: los demás también ven sus efectos
            __state = new HitState { Hp = __instance.hp, Owner = true, Hitter = _remoteHitter };
            NoteRedirect(__instance, ref __state);
            return true;
        }

        var local = hitInstance.Source != null && HeroOwnership.IsOwned(hitInstance.Source.transform);
        if (!enemy.Puppet) {
            if (local) {
                enemy.LastHitter = sync._session.LocalId;
                enemy.LastHitAt = Time.unscaledTime;
            }

            __state = new HitState { Hp = __instance.hp, Owner = true, Hitter = local ? sync._session.LocalId : (ushort) 0 };
            NoteRedirect(__instance, ref __state);
            return true;
        }

        if (!local) {
            return false;
        }

        // Lo que el juego descarta al empezar (ya muerto, ventana tras otro golpe): no viaja
        if (!__instance.isDead && EvasionByHit(__instance) <= 0f) {
            __state.Hp = __instance.hp;
            NoteRedirect(__instance, ref __state);
        }

        return true;
    }

    private static void HitPostfix(HealthManager __instance, HitInstance hitInstance, HitState __state) {
        if (__state.Hp == int.MinValue) {
            return;
        }

        var sync = _current;
        if (sync == null || !sync._byHealth.TryGetValue(__instance, out var enemy)) {
            return;
        }

        var damage = DamageDone(__instance, __state);
        if (__state.Owner) {
            if (damage > 0 && !enemy.Puppet) {
                try {
                    sync.SendHitEffect(enemy, hitInstance, damage, __state.Hitter);
                } catch (Exception e) {
                    Log.Warn($"Avisar de los efectos del golpe a {enemy.Path}: {e.Message}");
                }
            }

            return;
        }

        try {
            // En la marioneta no se muere: la vida la manda el dueño
            __instance.hp = Math.Max(1, __instance.hp);
            if (__state.Redirect != null && sync._byHealth.TryGetValue(__state.Redirect, out var body) && body.Puppet) {
                __state.Redirect.hp = Math.Max(1, __state.Redirect.hp);
            }

            sync.SendHit(enemy, hitInstance, damage);
        } catch (Exception e) {
            Log.Error($"Golpe a la marioneta {enemy.Path}", e);
        }
    }

    /// <summary>Lo que <see cref="DiePrefix"/> le pasa a <see cref="DiePostfix"/>.</summary>
    private struct DieState {
        /// <summary>Muerte especial: Die solo avisa a la FSM (ZERO HP) y no mata.</summary>
        public bool Special;

        /// <summary>Estado de la FSM principal antes de morir (para ver si Die la llevó a su propia muerte).</summary>
        public string FsmState;
    }

    private static bool DiePrefix(HealthManager __instance, bool overrideSpecialDeath, out DieState __state) {
        // Muerte especial: Die solo avisa a la FSM (ZERO HP) y no mata; la FSM decide (caer, volver, quedarse)
        __state = new DieState { Special = !__instance.isDead && __instance.hasSpecialDeath && !overrideSpecialDeath };
        var sync = _current;
        if (sync == null || _allowDie || !sync._byHealth.TryGetValue(__instance, out var enemy)) {
            return true;
        }

        if (!enemy.Puppet && enemy.MainFsm != null) {
            __state.FsmState = enemy.MainFsm.ActiveStateName;
        }

        return !enemy.Puppet;
    }

    private static void DiePostfix(HealthManager __instance, float? attackDirection, AttackTypes attackType, DieState __state) {
        var sync = _current;
        if (sync == null || _allowDie || !__instance.isDead || !sync._byHealth.TryGetValue(__instance, out var enemy) ||
            enemy.Puppet || enemy.Dead) {
            return;
        }

        if (__state.Special && enemy.MainFsm == null) {
            // Su FSM lleva la muerte y puede devolverlo a la vida: en los otros PC la marioneta la copia con el estado
            // (isDead incluido). Matarla allí la destruía y, al volver aquí, allí ya no existía
            if (!enemy.SpecialDying) {
                enemy.SpecialDying = true;
                Log.Info($"{enemy.Root.name} cae con la muerte de su FSM: los demás la copian con su estado");
            }

            return;
        }

        enemy.SpecialDying = false;
        if (__state.Special && NpcFighterDefeat(enemy) is { } defeat) {
            // NPC que ofrece pelea y pierde: su FSM la marcó muerta y sigue con la derrota (aturdida, vuelve a sentarse y da
            // la recompensa). Cada PC la sigue desde el mismo estado en vez de matar su marioneta
            sync.SendFinalSequence(enemy, defeat);
            return;
        }

        if (__state.Special && sync.EnteredOwnDeath(enemy, __state.FsmState)) {
            // Muerte especial cuya FSM se marca muerta ella misma al recibir ZERO HP y lleva el final (la Hilandera:
            // SetIsDead en Death Stagger, Hornet la enlaza y va a la memoria). Matar la marioneta con Die la quitaba en
            // los otros PC sin final: cada uno sigue esa FSM con su Hornet. Los jefes sin muerte especial siguen
            // mandando la muerte (su cadáver sale de Die)
            sync.SendFinalSequence(enemy, enemy.MainFsm.ActiveStateName);
            return;
        }

        enemy.Dead = true;
        try {
            sync.SendDied(enemy, attackDirection, attackType);
        } catch (Exception e) {
            Log.Error($"Avisar de la muerte de {enemy.Path}", e);
        }
    }

    private static bool ScalingPrefix(HitInstance hitInstance, ref HitInstance __result) {
        if (!_applyingRemote) {
            return true;
        }

        // El daño ya viene escalado con la aguja y las herramientas de quien pegó
        __result = hitInstance;
        return false;
    }

    private static bool RecoilPrefix(Recoil __instance) {
        var sync = _current;
        if (sync == null) {
            return true;
        }

        var health = __instance.GetComponent<HealthManager>();
        return health == null || !sync._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet;
    }

    private static bool SkipWhileRemote() => !_applyingRemote;

    // =====================================================================================================
    // Golpe a una marioneta → dueño
    // =====================================================================================================

    private void SendHit(Enemy enemy, in HitInstance hit, int damage) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var frame = new EnemyFrame.Hit {
            SceneHash = _sceneHash,
            Id = enemy.Id,
            Controller = enemy.Controller,
            // Si la marioneta lo paró, el dueño decide con el daño del golpe (con su multiplicador, como lo contaría el juego)
            Damage = Mathf.Clamp(damage > 0 ? damage : Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier), 0, EnemyFrame.MaxDamage),
            Blocked = damage <= 0,
            AttackType = (byte) hit.AttackType,
            NailElement = (byte) hit.NailElement,
            SpecialType = (int) hit.SpecialType,
            Direction = hit.Direction,
            Magnitude = Mathf.Clamp(hit.MagnitudeMultiplier, 0f, 100f),
            StunDamage = Mathf.Clamp(hit.StunDamage, 0f, EnemyFrame.MaxDamage),
            IgnoreInvulnerable = hit.IgnoreInvulnerable,
            IgnoreBlock = hit.IgnoreBlock,
            NonLethal = hit.NonLethal
        };
        SendOwnHit(enemy, frame);
        _hitsSent++;
        enemy.LastHitter = _session.LocalId;
        enemy.LastHitAt = Time.unscaledTime;
    }

    /// <summary>
    /// Manda un golpe de la Hornet de aquí a quien mueve la marioneta, con quién pegó y su número. Si es este PC (le tocó
    /// y espera el traspaso), nadie más lo aplicaría: se guarda aquí con los demás y se aplica al tomarlo, después de la
    /// vida del traspaso (que no lo cuenta).
    /// </summary>
    private void SendOwnHit(Enemy enemy, EnemyFrame.Hit frame) {
        frame.Origin = _session.LocalId;
        frame.Seq = NextHitSeq();
        if (enemy.Controller == _session.LocalId) {
            KeepHit(enemy, frame, _session.LocalId);
            return;
        }

        frame.Write(_session.Begin(HitMessage));
        _session.End();
    }

    /// <summary>
    /// El dueño avisa a la sala de un golpe que hizo daño: sin esto, en los otros PC un golpe del PC que mueve al jefe
    /// (o de un peligro de la sala) no sacaba engranajes, sangre, destello ni sonido.
    /// </summary>
    private void SendHitEffect(Enemy enemy, in HitInstance hit, int damage, ushort hitter) {
        if (_session == null || !_session.CanSend || hit.AttackType == AttackTypes.RuinsWater) {
            return;
        }

        var frame = new EnemyFrame.Hit {
            SceneHash = _sceneHash,
            Id = enemy.Id,
            Controller = hitter,
            Damage = Mathf.Clamp(damage, 1, EnemyFrame.MaxDamage),
            AttackType = (byte) hit.AttackType,
            NailElement = (byte) hit.NailElement,
            SpecialType = (int) hit.SpecialType,
            Direction = Finite(hit.Direction) ? Mathf.Clamp(hit.Direction, -3600f, 3600f) : 0f,
            Magnitude = Mathf.Clamp(hit.MagnitudeMultiplier, 0f, 100f),
            Kind = EnemyFrame.HitKind.Effect
        };
        frame.Write(_session.Begin(HitMessage));
        _session.End();
        _hitEffectsSent++;
    }

    /// <summary>Los efectos de un golpe que vivió el dueño, en la marioneta de aquí (la vida no se toca).</summary>
    private void ApplyHitEffect(Enemy enemy) {
        if (_readHit.Controller == _session.LocalId || !enemy.Puppet || !enemy.Alive || enemy.Health == null ||
            !Enum.IsDefined(typeof(AttackTypes), (int) _readHit.AttackType) ||
            !Enum.IsDefined(typeof(NailElements), (int) _readHit.NailElement)) {
            return;
        }

        var receiver = enemy.Health.GetComponent<IHitEffectReciever>();
        if (receiver == null) {
            return;
        }

        var hit = new HitInstance {
            AttackType = (AttackTypes) _readHit.AttackType,
            NailElement = (NailElements) _readHit.NailElement,
            SpecialType = (SpecialTypes) _readHit.SpecialType,
            DamageDealt = Math.Max(1, _readHit.Damage),
            Direction = _readHit.Direction,
            MagnitudeMultiplier = _readHit.Magnitude,
            Multiplier = 1f,
            IsFirstHit = true
        };

        try {
            PartnerVibration.Mute(() => receiver.ReceiveHitEffect(hit));
            _hitEffectsShown++;
        } catch (Exception e) {
            Log.Warn($"Efectos del golpe en {enemy.Path}: {e.Message}");
        }
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private void OnHit(SessionPlayer from, PacketReader reader) {
        if (!_readHit.Read(reader) || !InMyScene(from, _readHit.SceneHash) ||
            !_enemies.TryGetValue(_readHit.Id, out var enemy)) {
            return;
        }

        if (_readHit.Kind == EnemyFrame.HitKind.Effect) {
            ApplyHitEffect(enemy);
            return;
        }

        // Quien pegó de verdad (un reenvío lo conserva; sin él, el remitente)
        if (_readHit.Origin == 0) {
            _readHit.Origin = from.Id;
        }

        var origin = _readHit.Origin;
        // El dueño de la sala lo apunta para el reparto (quien pega cuenta como más cerca)
        enemy.LastHitter = origin;
        enemy.LastHitAt = Time.unscaledTime;
        var me = _session.LocalId;
        if (!enemy.Alive) {
            return;
        }

        // Qué hacer lo decide HitRouting (sin Unity, probado con un simulador de todos los órdenes); que no se aplique dos
        // veces lo asegura la ventana de golpes al aplicarlo
        switch (HitRouting.Decide(me, _readHit.Controller, enemy.Controller, enemy.Puppet, enemy.ReleasedHere)) {
            case HitRoute.Queue:
                // Espero el traspaso (o el reparto que me lo da): el golpe se guarda y se aplica al tomar el control
                QueueHit(enemy, origin);
                break;
            case HitRoute.Forward:
                // Ya lo solté y el que pegó aún lo creía mío: se lo paso a quien lo mueve ahora. También si es el mismo que
                // pegó: antes se descartaba y ese daño se perdía (su vida la pisaba la del traspaso)
                ForwardHit(enemy, from.Id);
                break;
            case HitRoute.Apply:
                ApplyReadHit(enemy, origin);
                break;
        }
    }

    /// <summary>Golpe o parada recibido durante un traspaso, con quién lo mandó y cuándo llegó.</summary>
    private sealed class PendingHit {
        public EnemyFrame.Hit Frame;
        public ushort From;
        public float At;
    }

    private const int MaxPendingHits = 16;
    private const float PendingHitSeconds = 3f;

    private void QueueHit(Enemy enemy, ushort from) {
        var frame = new EnemyFrame.Hit();
        CopyHit(_readHit, frame);
        KeepHit(enemy, frame, from);
    }

    /// <summary>Guarda un golpe (ya copiado) hasta tomar el control.</summary>
    private void KeepHit(Enemy enemy, EnemyFrame.Hit frame, ushort from) {
        enemy.PendingHits ??= new List<PendingHit>();
        if (enemy.PendingHits.Count >= MaxPendingHits) {
            return;
        }

        enemy.PendingHits.Add(new PendingHit { Frame = frame, From = from, At = Time.unscaledTime });
        if (!enemy.HandoverHitLogged) {
            enemy.HandoverHitLogged = true;
            Log.Info(enemy.Controller == _session.LocalId
                ? $"{enemy.Root.name}: espero el traspaso; guardo los golpes de {from} para aplicarlos al tomarlo"
                : $"{enemy.Root.name}: golpe de {from} para mí, que aún no tengo el reparto; lo guardo hasta que llegue");
        }
    }

    /// <summary>
    /// Pasa a otro el control de un enemigo con golpes guardados: los que eran para este PC (los suyos mientras esperaba el
    /// traspaso, o los de quien vio el reparto antes) se reenvían a quien lo mueve ahora; antes se borraban y ese daño se
    /// perdía. Los que iban al dueño anterior los reenvía él.
    /// </summary>
    private void ForwardPendingHits(Enemy enemy, ushort controller) {
        var pending = enemy.PendingHits;
        enemy.PendingHits = null;
        if (pending == null || pending.Count == 0 || _session == null || !_session.CanSend) {
            return;
        }

        var me = _session.LocalId;
        var now = Time.unscaledTime;
        var forwarded = 0;
        foreach (var item in pending) {
            if (item.Frame.Controller != me || now - item.At > PendingHitSeconds) {
                continue;
            }

            item.Frame.Controller = controller;
            item.Frame.Write(_session.Begin(HitMessage));
            _session.End();
            forwarded++;
        }

        if (forwarded > 0 && enemy.Root != null) {
            Log.Info($"{enemy.Root.name}: pasa a {controller} con {forwarded} golpes guardados para mí; se los reenvío");
        }
    }

    /// <summary>Al tomar el control: aplica en orden los golpes guardados que no caducaron.</summary>
    private void ApplyPendingHits(Enemy enemy) {
        var pending = enemy.PendingHits;
        enemy.PendingHits = null;
        if (pending == null || pending.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var applied = 0;
        var duplicates = _duplicateHits;
        var saved = new EnemyFrame.Hit();
        CopyHit(_readHit, saved);
        try {
            foreach (var item in pending) {
                if (now - item.At > PendingHitSeconds || !enemy.Alive || enemy.Puppet) {
                    continue;
                }

                CopyHit(item.Frame, _readHit);
                ApplyReadHit(enemy, item.From);
                applied++;
            }
        } finally {
            CopyHit(saved, _readHit);
        }

        Log.Info($"{enemy.Root.name}: aplico {applied - (_duplicateHits - duplicates)} de {pending.Count} golpes guardados " +
                 $"durante el traspaso ({_duplicateHits - duplicates} ya contados en la vida del traspaso)");
    }

    /// <summary>
    /// Reenvía el golpe leído a quien mueve ahora el enemigo: el mismo mensaje con otro destinatario, con el mismo quién y
    /// número (el nuevo dueño lo descarta si ya lo aplicó por el otro camino).
    /// </summary>
    private void ForwardHit(Enemy enemy, ushort from) {
        if (!_session.CanSend) {
            return;
        }

        _readHit.Controller = enemy.Controller;
        _readHit.Write(_session.Begin(HitMessage));
        _session.End();
        if (!enemy.HandoverHitLogged) {
            enemy.HandoverHitLogged = true;
            Log.Info($"{enemy.Root.name}: golpe de {from} para mí, pero ya lo mueve {enemy.Controller}: se lo reenvío");
        }
    }

    private static void CopyHit(EnemyFrame.Hit source, EnemyFrame.Hit target) {
        target.SceneHash = source.SceneHash;
        target.Id = source.Id;
        target.Controller = source.Controller;
        target.Damage = source.Damage;
        target.AttackType = source.AttackType;
        target.NailElement = source.NailElement;
        target.SpecialType = source.SpecialType;
        target.Direction = source.Direction;
        target.Magnitude = source.Magnitude;
        target.StunDamage = source.StunDamage;
        target.IgnoreInvulnerable = source.IgnoreInvulnerable;
        target.IgnoreBlock = source.IgnoreBlock;
        target.NonLethal = source.NonLethal;
        target.Blocked = source.Blocked;
        target.Kind = source.Kind;
        target.Part = source.Part;
        target.Origin = source.Origin;
        target.Seq = source.Seq;
    }

    /// <summary>En el dueño: aplica el golpe, la parada o el daño sin golpe que hay en <c>_readHit</c>.</summary>
    private void ApplyReadHit(Enemy enemy, ushort fromId) {
        var from = fromId;
        // En un traspaso el mismo golpe llega por dos caminos (el original y el reenvío del dueño anterior), y el dueño
        // anterior pudo contarlo ya en la vida del traspaso: solo vale la primera vez
        enemy.Hits ??= new HitWindow();
        if (!enemy.Hits.Mark(_readHit.Origin != 0 ? _readHit.Origin : from, _readHit.Seq)) {
            _duplicateHits++;
            Log.Info($"{enemy.Root.name}: el golpe {_readHit.Seq} de {from} ya estaba contado; no se aplica otra vez");
            return;
        }

        if (_readHit.Kind == EnemyFrame.HitKind.Parried) {
            try {
                ApplyParried(enemy);
            } catch (Exception e) {
                Log.Error($"Parada de {from} contra {enemy.Path}", e);
            }

            return;
        }

        if (!Enum.IsDefined(typeof(AttackTypes), (int) _readHit.AttackType) ||
            !Enum.IsDefined(typeof(NailElements), (int) _readHit.NailElement)) {
            return;
        }

        if (_readHit.Kind == EnemyFrame.HitKind.Extra) {
            ApplyExtra(enemy, from);
            return;
        }

        var source = RemoteSource(from);
        var hit = new HitInstance {
            Source = source,
            AttackType = (AttackTypes) _readHit.AttackType,
            NailElement = (NailElements) _readHit.NailElement,
            // El daño ya viene con la reducción de golpes rápidos seguidos del PC de quien pegó: sin estas banderas el
            // dueño no la aplica otra vez (el segundo alfiler del Tri Pin hacía 5 allí y 2 aquí)
            SpecialType = (SpecialTypes) _readHit.SpecialType & ~RapidFlags,
            DamageDealt = _readHit.Damage,
            Direction = _readHit.Direction,
            MagnitudeMultiplier = _readHit.Magnitude,
            Multiplier = 1f,
            StunDamage = _readHit.StunDamage,
            IgnoreInvulnerable = _readHit.IgnoreInvulnerable,
            IgnoreBlock = _readHit.IgnoreBlock,
            NonLethal = _readHit.NonLethal,
            IsFirstHit = true
        };

        // La ventana tras un golpe ya la pasó la marioneta del que pegó: aquí no lo descarta
        EvasionByHit(enemy.Health) = 0f;
        _applyingRemote = true;
        _remoteHitter = from;
        try {
            // El mando vibra solo con los golpes de la Hornet de aquí
            PartnerVibration.Mute(() => enemy.Health.Hit(hit));
            _hitsApplied++;
        } catch (Exception e) {
            Log.Error($"Golpe de {from} a {enemy.Path}", e);
        } finally {
            _applyingRemote = false;
            _remoteHitter = 0;
        }
    }

    /// <summary>«Quien pega» en un golpe de otro PC: un objeto vacío donde está su marioneta (sin FSM ni etiqueta).</summary>
    private GameObject RemoteSource(ushort player) {
        if (_remoteSource == null) {
            _remoteSource = new GameObject("SilksongCoop golpe de un compañero");
            Object.DontDestroyOnLoad(_remoteSource);
        }

        if (_players != null && _players.TryGetAvatarPosition(player, out var position)) {
            _remoteSource.transform.position = position;
        }

        return _remoteSource;
    }

    private void SendDied(Enemy enemy, float? direction, AttackTypes attack) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(Health);
        EnemyFrame.WriteHealthHeader(writer, _sceneHash, EnemyFrame.HealthKind.Died, 1);
        // Con la asignación en la que lo movía: si el reparto ya se lo dio a otro, la muerte le vale igual (ver OnHealth)
        var died = new EnemyFrame.Health {
            Id = enemy.Id,
            Hp = enemy.Health.hp,
            Direction = direction ?? float.NaN,
            AttackType = (byte) attack,
            EpochKnown = enemy.Ownership.Known,
            Epoch = enemy.Ownership.Current
        };
        EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Died, died);
        EnemyFrame.WriteHealthEpoch(writer, died);
        _session.End();
        Log.Info($"Murió {enemy.Root.name} (lo movía yo)");
    }
}
