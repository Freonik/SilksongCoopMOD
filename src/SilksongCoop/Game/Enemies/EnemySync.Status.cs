using System;
using HarmonyLib;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que le hace la Hornet de aquí a una marioneta sin pasar por <c>HealthManager.Hit</c>:
/// <list type="bullet">
/// <item><b>daño sin golpe</b> (<c>ApplyExtraDamage</c>): los ticks de veneno y descargas que dejó su golpe, los golpes
/// retardados de herramientas y las nubes que dañan (<c>DamageEffectTicker</c>). Se mide aquí, la marioneta no baja de 1
/// (la vida la manda el dueño) y el dueño lo resta igual;</item>
/// <item><b>parada</b>: la aguja choca con un ataque del enemigo (<c>DamageHero.TryClashTinkCollider</c>). El choque y el
/// retroceso de Hornet son de aquí; la reacción del enemigo («PARRIED» en su FSM) la tiene que vivir el dueño.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Margen de vida durante el daño sin golpe en una marioneta, para que el juego no la mate ni suelte nada.</summary>
    private const int ExtraDamageCushion = 1000000;

    /// <summary>Corre un tick de estado alterado en una marioneta (lo dejó un golpe de la Hornet de aquí).</summary>
    private static bool _inTagDamage;

    /// <summary>Corre una nube que daña creada por la Hornet de aquí.</summary>
    private static bool _inLocalTicker;

    private static readonly AccessTools.FieldRef<DamageHero, Coroutine> NailClashRoutine =
        AccessTools.FieldRefAccess<DamageHero, Coroutine>("nailClashRoutine");

    private int _extraSent;
    private int _parriesSent;

    private static void InstallStatus(Harmony harmony) {
        var extraHit = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(HitInstance) });
        Patch(harmony, extraHit, nameof(ExtraHitPrefix), nameof(ExtraHitPostfix), "HealthManager.ApplyExtraDamage (veneno y descargas)");
        var extraInt = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(int) });
        Patch(harmony, extraInt, nameof(ExtraIntPrefix), nameof(ExtraIntPostfix), "HealthManager.ApplyExtraDamage (nubes que dañan)");

        var tag = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyTagDamage));
        if (tag != null) {
            harmony.Patch(tag, prefix: new HarmonyMethod(typeof(EnemySync), nameof(TagDamagePrefix)),
                finalizer: new HarmonyMethod(typeof(EnemySync), nameof(TagDamageFinalizer)));
        } else {
            Log.Error("No se encontró HealthManager.ApplyTagDamage");
        }

        var ticker = AccessTools.Method(typeof(DamageEffectTicker), "Update");
        if (ticker != null) {
            harmony.Patch(ticker, prefix: new HarmonyMethod(typeof(EnemySync), nameof(TickerPrefix)),
                finalizer: new HarmonyMethod(typeof(EnemySync), nameof(TickerFinalizer)));
        } else {
            Log.Warn("No se encontró DamageEffectTicker.Update: el daño de sus nubes a enemigos de otro PC no contará");
        }

        var tagger = AccessTools.Method(typeof(TagDamager), "OnTriggerEnter2D");
        if (tagger != null) {
            try {
                harmony.Patch(tagger, prefix: new HarmonyMethod(typeof(EnemySync), nameof(TaggerEnterPrefix)));
            } catch (Exception e) {
                Log.Warn($"Zonas dañinas del escenario: no se pudo poner el filtro de marionetas ({e.GetType().Name}: {e.Message})");
            }
        } else {
            Log.Warn("No se encontró TagDamager.OnTriggerEnter2D: las zonas dañinas del escenario podrían contar dos veces");
        }

        var clash = AccessTools.Method(typeof(DamageHero), "TryClashTinkCollider");
        Patch(harmony, clash, nameof(ClashPrefix), nameof(ClashPostfix), "DamageHero.TryClashTinkCollider (paradas)");
    }

    // =====================================================================================================
    // Daño sin golpe
    // =====================================================================================================

    /// <summary>
    /// Una zona dañina del escenario (<c>TagDamager</c>: charcos, nubes de la sala) no le pone su daño a un enemigo que mueve
    /// otro PC: allí su enemigo está en la misma zona y lo recibe; contarlo aquí también lo mandaba al dueño como daño de
    /// este PC (dos veces). Las de Hornet (nubes de sus herramientas) sí, porque solo están en este PC.
    /// </summary>
    private static bool TaggerEnterPrefix(TagDamager __instance, Collider2D __0) {
        try {
            if (_current == null || __instance == null || __0 == null || HeroOwnership.IsOwned(__instance.transform)) {
                return true;
            }

            var health = __0.GetComponentInParent<HealthManager>();
            return health == null || !IsPuppet(health);
        } catch (Exception) {
            return true;
        }
    }

    private static void TagDamagePrefix(HealthManager __instance) => _inTagDamage = IsPuppet(__instance);

    private static void TagDamageFinalizer() => _inTagDamage = false;

    private static void TickerPrefix(DamageEffectTicker __instance) =>
        _inLocalTicker = _current != null && HeroOwnership.IsOwned(__instance.transform);

    private static void TickerFinalizer() => _inLocalTicker = false;

    private static bool IsPuppet(HealthManager health) =>
        _current != null && !_applyingRemote && _current._byHealth.TryGetValue(health, out var enemy) && enemy.Puppet;

    private static void ExtraHitPrefix(HealthManager __instance, out int __state) => __state = Cushion(__instance);

    private static void ExtraHitPostfix(HealthManager __instance, HitInstance hitInstance, int __state) {
        // Lo de aquí: un tick que dejó su golpe o un golpe retardado de una herramienta suya
        var local = _inTagDamage || (hitInstance.Source != null && HeroOwnership.IsOwned(hitInstance.Source.transform));
        AfterExtra(__instance, __state, local, hitInstance.AttackType, hitInstance.NailElement);
    }

    private static void ExtraIntPrefix(HealthManager __instance, out int __state) => __state = Cushion(__instance);

    private static void ExtraIntPostfix(HealthManager __instance, int __state) =>
        AfterExtra(__instance, __state, _inLocalTicker, AttackTypes.Generic, NailElements.None);

    /// <summary>En una marioneta, sube la vida un margen para que el juego no la mate; devuelve la vida de antes.</summary>
    private static int Cushion(HealthManager health) {
        if (!IsPuppet(health)) {
            return int.MinValue;
        }

        var hp = health.hp;
        health.hp = hp + ExtraDamageCushion;
        return hp;
    }

    private static void AfterExtra(HealthManager health, int before, bool local, AttackTypes attack, NailElements element) {
        if (before == int.MinValue) {
            return;
        }

        var damage = before + ExtraDamageCushion - health.hp;
        // La vida de la marioneta la manda el dueño: aquí baja, pero no muere
        health.hp = Math.Max(1, before - Math.Max(0, damage));
        var sync = _current;
        if (!local || damage <= 0 || sync == null || !sync._byHealth.TryGetValue(health, out var enemy)) {
            return;
        }

        try {
            sync.SendExtra(enemy, damage, attack, element);
        } catch (Exception e) {
            Log.Error($"Daño sin golpe a la marioneta {enemy.Path}", e);
        }
    }

    private void SendExtra(Enemy enemy, int damage, AttackTypes attack, NailElements element) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var frame = new EnemyFrame.Hit {
            SceneHash = _sceneHash,
            Id = enemy.Id,
            Controller = enemy.Controller,
            Kind = EnemyFrame.HitKind.Extra,
            Damage = Mathf.Clamp(damage, 0, EnemyFrame.MaxDamage),
            AttackType = (byte) attack,
            NailElement = (byte) element
        };
        frame.Write(_session.Begin(HitMessage));
        _session.End();
        _extraSent++;
        enemy.LastHitter = _session.LocalId;
        enemy.LastHitAt = Time.unscaledTime;
    }

    /// <summary>En el dueño: resta el daño sin golpe como lo haría el juego (sin bloqueo, sin escalado de aquí).</summary>
    private void ApplyExtra(Enemy enemy, ushort from) {
        var hit = new HitInstance {
            Source = RemoteSource(from),
            AttackType = (AttackTypes) _readHit.AttackType,
            NailElement = (NailElements) _readHit.NailElement,
            DamageDealt = _readHit.Damage,
            Multiplier = 1f,
            IsHeroDamage = true
        };
        _applyingRemote = true;
        try {
            enemy.Health.ApplyExtraDamage(hit);
            _hitsApplied++;
        } catch (Exception e) {
            Log.Error($"Daño sin golpe de {from} a {enemy.Path}", e);
        } finally {
            _applyingRemote = false;
        }
    }

    // =====================================================================================================
    // Paradas
    // =====================================================================================================

    private static void ClashPrefix(DamageHero __instance, out bool __state) =>
        __state = _current != null && NailClashRoutine(__instance) == null;

    private static void ClashPostfix(DamageHero __instance, Collider2D collision, bool __state) {
        var sync = _current;
        if (!__state || sync == null || NailClashRoutine(__instance) == null) {
            return;
        }

        try {
            var health = __instance.GetComponentInParent<HealthManager>();
            if (health == null || !sync._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet) {
                return;
            }

            var part = enemy.Parts.IndexOf(__instance.transform);
            sync.SendParried(enemy, part is >= 0 and < byte.MaxValue ? (byte) part : (byte) 0, NailClashDirection(collision));
        } catch (Exception e) {
            Log.Warn($"Parada contra {__instance.name}: {e.Message}");
        }
    }

    /// <summary>
    /// Hacia dónde iba la aguja que chocó, como la lee el juego en <c>TryClashTinkCollider</c>, o null si no fue un tajo
    /// de aguja (solo entonces el juego dispara los <c>ClashEvents</c> del ataque).
    /// </summary>
    private static float? NailClashDirection(Collider2D collision) {
        if (collision == null || !collision.CompareTag(NailAttackTag) || collision.transform.parent == null) {
            return null;
        }

        var nail = collision.transform.parent.GetComponentInChildren<DamageEnemies>();
        return nail != null ? nail.direction : null;
    }

    private const string NailAttackTag = "Nail Attack";

    private void SendParried(Enemy enemy, byte part, float? direction) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var frame = new EnemyFrame.Hit {
            SceneHash = _sceneHash,
            Id = enemy.Id,
            Controller = enemy.Controller,
            Kind = EnemyFrame.HitKind.Parried,
            Part = part,
            // Magnitude 1 = lleva la dirección del tajo, para que el dueño dispare el mismo ClashEvents
            Direction = direction ?? 0f,
            Magnitude = direction.HasValue ? 1f : 0f
        };
        frame.Write(_session.Begin(HitMessage));
        _session.End();
        _parriesSent++;
        Log.Info($"Parada contra {enemy.Root.name} (parte {part}), se avisa a quien lo mueve");
    }

    /// <summary>En el dueño: el enemigo vive la parada como si la hubiera hecho su Hornet («PARRIED» en esa parte).</summary>
    private void ApplyParried(Enemy enemy) {
        var part = _readHit.Part < enemy.Parts.Count ? enemy.Parts[_readHit.Part] : null;
        if (part == null) {
            part = enemy.Transform;
        }

        // Como el juego en NailClash: primero el evento de lado del ataque (el insecto palo rebota con «CLASH LEFT»...),
        // que en la marioneta cayó en una FSM apagada, y luego «PARRIED»
        if (_readHit.Magnitude > 0f && part.GetComponent<DamageHero>() is { ClashEvents: { } clash }) {
            var direction = _readHit.Direction;
            var side = direction < 45f ? clash.OnClashRight
                : direction < 135f ? clash.OnClashUp
                : direction < 225f ? clash.OnClashLeft
                : direction < 360f ? clash.OnClashDown
                : null;
            side?.Invoke();
        }

        FSMUtility.SendEventToGameObject(part.gameObject, "PARRIED");
        if (part.parent != null) {
            FSMUtility.SendEventToGameObject(part.parent.gameObject, "PARRIED");
        }

        Log.Info($"Parada de un compañero contra {enemy.Root.name} (parte {_readHit.Part})");
    }
}
