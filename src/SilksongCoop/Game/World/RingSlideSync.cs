using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los aros que se deslizan cuando Hornet se cuelga, igual en todas las pantallas:
/// <list type="bullet">
/// <item><c>HarpoonRingSlideLock</c> (aro que abre una reja: Library_07, Hang_08, Cog_Dancers): al colgarse, tras una espera,
/// el aro baja con su curva, la cámara tiembla y se abren las rejas que tiene asignadas. Solo pasaba en el PC de quien se
/// colgaba; el otro recibía el valor guardado de la sala y la reja aparecía abierta de golpe, con el aro ya abajo. Ahora, en
/// el momento en que empieza a bajar, los demás repiten la misma bajada y abren la reja con su animación.</item>
/// <item><c>HarpoonRingSlider</c> (aro ascensor, atajo de Cog_Dancers): sube mientras alguien cuelga y vuelve a bajar al
/// soltarse. En el PC del compañero el aro se quedaba abajo y la marioneta subía sola. Ahora subir y bajar se repiten.</item>
/// </list>
/// Lo que se repite nunca toca a la Hornet de este PC: el juego le manda «RING DROP IMPACT» al llegar, y aquí solo se le manda
/// si está colgada de ese mismo aro. Tampoco se enciende el bloqueo de cámara del ascensor.
/// </summary>
internal sealed class RingSlideSync {
    /// <summary>Un aro deslizante empieza a moverse en un PC (PC → su sala).</summary>
    public const MessageType Message = (MessageType) 124;

    private const byte KindLockDrop = 0;
    private const byte KindSliderOn = 1;
    private const byte KindSliderOff = 2;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    /// <summary>Hasta esta distancia del aro se toma a la Hornet local como colgada de él.</summary>
    private const float HangDistance = 2.5f;

    private const string HeroImpactEvent = "RING DROP IMPACT";

    private static RingSlideSync _active;
    private static bool _applying;
    private static int _sent;
    private static int _applied;

    // HarpoonRingSlideLock
    private static FieldInfo _lockRing;
    private static FieldInfo _lockDropOffset;
    private static FieldInfo _lockDropCurve;
    private static FieldInfo _lockDropDuration;
    private static FieldInfo _lockShake;
    private static FieldInfo _lockUnlockDelay;
    private static FieldInfo _lockUnlockables;
    private static FieldInfo _lockPersistent;
    private static FieldInfo _lockComplete;
    private static FieldInfo _lockInitialPos;
    private static FieldInfo _lockRoutine;
    private static bool _lockReady;

    // HarpoonRingSlider
    private static FieldInfo _sliderRing;
    private static FieldInfo _sliderTarget;
    private static FieldInfo _sliderUpObject;
    private static FieldInfo _sliderDownObject;
    private static FieldInfo _sliderUpSound;
    private static FieldInfo _sliderDownSound;
    private static FieldInfo _sliderMoveDelay;
    private static FieldInfo _sliderMoveSpeed;
    private static FieldInfo _sliderReturnDelay;
    private static FieldInfo _sliderReturnSpeed;
    private static FieldInfo _sliderAccel;
    private static FieldInfo _sliderSpawned;
    private static FieldInfo _sliderRoutine;
    private static FieldInfo _sliderActivated;
    private static FieldInfo _sliderOnRing;
    private static FieldInfo _sliderInDelay;
    private static FieldInfo _sliderCamLock;
    private static FieldInfo _sliderOnUpStart;
    private static FieldInfo _sliderOnDownStart;
    private static FieldInfo _sliderOnStop;
    private static bool _sliderReady;

    /// <summary>Ascensores con un compañero colgado (en su PC).</summary>
    private static readonly Dictionary<HarpoonRingSlider, HashSet<ushort>> RemoteRiders = new();

    private GameSession _session;

    static RingSlideSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
        RoomIndex.Track<HarpoonRingSlideLock>();
        RoomIndex.Track<HarpoonRingSlider>();
    }

    public static void Install(Harmony harmony) {
        var lockType = typeof(HarpoonRingSlideLock);
        _lockRing = AccessTools.Field(lockType, "ring");
        _lockDropOffset = AccessTools.Field(lockType, "dropOffset");
        _lockDropCurve = AccessTools.Field(lockType, "dropCurve");
        _lockDropDuration = AccessTools.Field(lockType, "dropDuration");
        _lockShake = AccessTools.Field(lockType, "dropImpactShake");
        _lockUnlockDelay = AccessTools.Field(lockType, "unlockDelay");
        _lockUnlockables = AccessTools.Field(lockType, "unlockables");
        _lockPersistent = AccessTools.Field(lockType, "persistent");
        _lockComplete = AccessTools.Field(lockType, "isComplete");
        _lockInitialPos = AccessTools.Field(lockType, "initialRingPos");
        _lockRoutine = AccessTools.Field(lockType, "dropRoutine");
        var lockAwake = AccessTools.Method(lockType, "Awake", Type.EmptyTypes);
        _lockReady = lockAwake != null && _lockRing != null && _lockDropOffset != null && _lockDropCurve != null &&
                     _lockDropDuration != null && _lockShake != null && _lockUnlockDelay != null && _lockUnlockables != null &&
                     _lockPersistent != null && _lockComplete != null && _lockInitialPos != null && _lockRoutine != null;
        if (_lockReady) {
            harmony.Patch(lockAwake, postfix: new HarmonyMethod(typeof(RingSlideSync), nameof(LockAwakePostfix)));
            Log.Info("Aros que abren rejas compartidos en la sala");
        } else {
            Log.Warn("Aros que abren rejas: HarpoonRingSlideLock no es como se esperaba; el otro PC verá la reja abierta sin animación");
        }

        var sliderType = typeof(HarpoonRingSlider);
        _sliderRing = AccessTools.Field(sliderType, "ring");
        _sliderTarget = AccessTools.Field(sliderType, "ringTarget");
        _sliderUpObject = AccessTools.Field(sliderType, "activeMovingUp");
        _sliderDownObject = AccessTools.Field(sliderType, "activeMovingDown");
        _sliderUpSound = AccessTools.Field(sliderType, "impactUpSound");
        _sliderDownSound = AccessTools.Field(sliderType, "impactDownSound");
        _sliderMoveDelay = AccessTools.Field(sliderType, "moveDelay");
        _sliderMoveSpeed = AccessTools.Field(sliderType, "moveSpeed");
        _sliderReturnDelay = AccessTools.Field(sliderType, "returnDelay");
        _sliderReturnSpeed = AccessTools.Field(sliderType, "returnSpeed");
        _sliderAccel = AccessTools.Field(sliderType, "accelTime");
        _sliderSpawned = AccessTools.Field(sliderType, "spawnedRing");
        _sliderRoutine = AccessTools.Field(sliderType, "moveRoutine");
        _sliderActivated = AccessTools.Field(sliderType, "isRingActivated");
        _sliderOnRing = AccessTools.Field(sliderType, "isOnRing");
        _sliderInDelay = AccessTools.Field(sliderType, "isInDelay");
        _sliderCamLock = AccessTools.Field(sliderType, "camLockOnRing");
        // Desde la 1.1.33404 (en la 1.1.33339 no existen: se dejan en null y no se avisan)
        _sliderOnUpStart = AccessTools.Field(sliderType, "OnMoveUpStart");
        _sliderOnDownStart = AccessTools.Field(sliderType, "OnMoveDownStart");
        _sliderOnStop = AccessTools.Field(sliderType, "OnMoveStop");
        var heroOn = AccessTools.Method(sliderType, nameof(HarpoonRingSlider.HeroOnRing), Type.EmptyTypes);
        var heroOff = AccessTools.Method(sliderType, nameof(HarpoonRingSlider.HeroOffRing), Type.EmptyTypes);
        _sliderReady = heroOn != null && heroOff != null && _sliderRing != null && _sliderTarget != null && _sliderUpObject != null &&
                       _sliderDownObject != null && _sliderUpSound != null && _sliderDownSound != null && _sliderMoveDelay != null &&
                       _sliderMoveSpeed != null && _sliderReturnDelay != null && _sliderReturnSpeed != null && _sliderAccel != null &&
                       _sliderSpawned != null && _sliderRoutine != null && _sliderActivated != null && _sliderOnRing != null &&
                       _sliderInDelay != null && _sliderCamLock != null;
        if (_sliderReady) {
            harmony.Patch(heroOn, postfix: new HarmonyMethod(typeof(RingSlideSync), nameof(SliderHeroOnPostfix)));
            harmony.Patch(heroOff, prefix: new HarmonyMethod(typeof(RingSlideSync), nameof(SliderHeroOffPrefix)),
                postfix: new HarmonyMethod(typeof(RingSlideSync), nameof(SliderHeroOffPostfix)));
            Log.Info("Aros ascensor compartidos en la sala");
        } else {
            Log.Warn("Aros ascensor: HarpoonRingSlider no es como se esperaba; cada PC moverá el suyo");
        }
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _sent = _applied = 0;
        RemoteRiders.Clear();
        session.On(Message, OnMessage);
        session.PlayerLeft += OnPlayerLeft;
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerLeft -= OnPlayerLeft;
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
        _applying = false;
        RemoteRiders.Clear();
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() => $"aros deslizantes: enviados={_sent} repetidos={_applied} compañeros colgados={RemoteRiders.Count}";

    // ---------------------------------------------------------------- Aro que abre una reja

    /// <summary>
    /// El juego avisa con <c>BeforeDrop</c> justo cuando el aro empieza a bajar (tras la espera, ya sin vuelta atrás): ese es el
    /// momento que se manda. Soltarse antes lo cancela en el juego y no se manda nada.
    /// </summary>
    private static void LockAwakePostfix(HarpoonRingSlideLock __instance) {
        if (__instance == null || __instance.BeforeDrop == null) {
            return;
        }

        var target = __instance;
        __instance.BeforeDrop.AddListener(() => OnLocalLockDrop(target));
    }

    private static void OnLocalLockDrop(HarpoonRingSlideLock slideLock) {
        var sync = _active;
        if (sync == null || _applying || slideLock == null || Coop.IsMirrorCopy(slideLock.transform)) {
            return;
        }

        try {
            sync.Send(slideLock.transform, KindLockDrop, "aro que abre una reja: empieza a bajar aquí");
        } catch (Exception e) {
            Log.Warn($"Aros que abren rejas: no se pudo avisar de {slideLock.name} ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>True si el aro ya bajó o está bajando en este PC.</summary>
    private static bool LockStarted(HarpoonRingSlideLock slideLock) =>
        _lockComplete.GetValue(slideLock) is true || _lockRoutine.GetValue(slideLock) != null;

    /// <summary>
    /// Baja el aro como lo hace el juego (<c>DropSequence</c> sin la espera inicial, que ya pasó en el otro PC) y abre sus rejas
    /// con su animación.
    /// </summary>
    /// <returns>False si el aro ya bajó o está bajando aquí.</returns>
    private static bool StartLockDrop(HarpoonRingSlideLock slideLock, string why) {
        if (_lockComplete.GetValue(slideLock) is true) {
            return false;
        }

        if (_lockRoutine.GetValue(slideLock) is Coroutine waiting) {
            // La Hornet de este PC también se colgó y su espera sigue: la bajada empieza ya, al ritmo del otro PC
            slideLock.StopCoroutine(waiting);
            _lockRoutine.SetValue(slideLock, null);
        }

        if (!slideLock.isActiveAndEnabled) {
            return false;
        }

        _lockComplete.SetValue(slideLock, true);
        _lockRoutine.SetValue(slideLock, slideLock.StartCoroutine(LockDropRoutine(slideLock)));
        Log.Info($"Aro que abre una reja {slideLock.name}: baja y abre su reja ({why})");
        return true;
    }

    private static IEnumerator LockDropRoutine(HarpoonRingSlideLock slideLock) {
        var ring = (Transform) _lockRing.GetValue(slideLock);
        var initial = (Vector3) _lockInitialPos.GetValue(slideLock);
        var target = initial + (Vector3) (Vector2) _lockDropOffset.GetValue(slideLock);
        var curve = (AnimationCurve) _lockDropCurve.GetValue(slideLock);
        var duration = (float) _lockDropDuration.GetValue(slideLock);

        Invoke(slideLock.BeforeDrop, slideLock.name);
        for (var elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime) {
            if (ring != null) {
                var t = curve != null ? curve.Evaluate(elapsed / duration) : elapsed / duration;
                ring.localPosition = Vector3.Lerp(initial, target, t);
            }

            yield return null;
        }

        if (ring != null) {
            ring.localPosition = target;
        }

        try {
            (_lockShake.GetValue(slideLock) as CameraShakeTarget)?.DoShake(slideLock);
        } catch (Exception e) {
            Log.Warn($"Aro que abre una reja {slideLock.name}: sin temblor ({e.GetType().Name}: {e.Message})");
        }

        Invoke(slideLock.Dropped, slideLock.name);
        if (ring != null && LocalHeroNear(ring.position)) {
            // Solo si la Hornet de este PC cuelga de este aro (también puede estar colgada de otro de la sala)
            SendHeroImpact();
        }

        yield return new WaitForSeconds((float) _lockUnlockDelay.GetValue(slideLock));
        if (_lockUnlockables.GetValue(slideLock) is UnlockablePropBase[] unlockables) {
            foreach (var unlockable in unlockables) {
                if (unlockable == null) {
                    continue;
                }

                try {
                    unlockable.Open();
                } catch (Exception e) {
                    Log.Warn($"Aro que abre una reja {slideLock.name}: no se pudo abrir {unlockable.name} ({e.GetType().Name}: {e.Message})");
                }
            }
        }

        _lockRoutine.SetValue(slideLock, null);
    }

    /// <summary>
    /// Para <see cref="RoomRecheck"/>: el valor guardado de la sala dice que un compañero bajó este aro y aquí no llegó el aviso en
    /// vivo (por ejemplo, entró en la sala justo después). Se baja con su animación en vez de ponerlo abajo de golpe.
    /// </summary>
    /// <param name="item">El objeto guardado que cambió.</param>
    /// <param name="how">Qué se hizo, para el registro.</param>
    /// <returns>True si el objeto es el de un aro que abre una reja (hecho o ya en marcha).</returns>
    private static readonly List<HarpoonRingSlideLock> LockFound = new();

    public static bool ApplySaved(PersistentBoolItem item, out string how) {
        how = null;
        if (!_lockReady || item == null) {
            return false;
        }

        foreach (var slideLock in RoomIndex.ActiveNow(LockFound)) {
            if (slideLock == null || !ReferenceEquals(_lockPersistent.GetValue(slideLock), item)) {
                continue;
            }

            if (LockStarted(slideLock)) {
                how = null;
                return true;
            }

            _applying = true;
            try {
                how = StartLockDrop(slideLock, "valor guardado de un compañero") ? "el aro baja y abre su reja con su animación" : null;
            } finally {
                _applying = false;
            }

            return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- Aro ascensor

    private static void SliderHeroOnPostfix(HarpoonRingSlider __instance) {
        if (_applying || __instance == null || _sliderActivated.GetValue(__instance) is not true) {
            return;
        }

        _active?.SendSafe(__instance.transform, KindSliderOn, "aro ascensor: Hornet se cuelga aquí");
    }

    /// <summary>
    /// La Hornet de este PC se suelta mientras un compañero sigue colgado: el aro se queda arriba, como en el PC del compañero.
    /// </summary>
    private static bool SliderHeroOffPrefix(HarpoonRingSlider __instance) {
        if (_applying || __instance == null || !RemoteRiders.ContainsKey(__instance) || _sliderActivated.GetValue(__instance) is not true) {
            return true;
        }

        _sliderOnRing.SetValue(__instance, false);
        if (_sliderCamLock.GetValue(__instance) is GameObject camLock && camLock != null) {
            camLock.SetActive(false);
        }

        return false;
    }

    private static void SliderHeroOffPostfix(HarpoonRingSlider __instance) {
        if (_applying || __instance == null || _sliderActivated.GetValue(__instance) is not true) {
            return;
        }

        _active?.SendSafe(__instance.transform, KindSliderOff, "aro ascensor: Hornet se suelta aquí");
    }

    /// <summary>Un compañero se cuelga o se suelta del ascensor en su PC.</summary>
    private static void ApplySlider(HarpoonRingSlider slider, bool on, ushort playerId) {
        if (!slider.isActiveAndEnabled) {
            RemoveRider(slider, playerId);
            return;
        }

        if (on) {
            if (!RemoteRiders.TryGetValue(slider, out var riders)) {
                riders = new HashSet<ushort>();
                RemoteRiders[slider] = riders;
            }

            riders.Add(playerId);
        } else if (RemoveRider(slider, playerId) > 0) {
            // Otro compañero sigue colgado en su PC: el aro se queda arriba
            return;
        }

        var localOn = _sliderOnRing.GetValue(slider) is true;
        if (!on && localOn) {
            // La Hornet de este PC sigue colgada: el aro se queda arriba
            return;
        }

        // Lo que estuviera haciendo (también la rutina del juego, que solo mira a la Hornet de este PC) se cambia por la
        // nuestra; a medio camino sigue desde donde está, sin la espera inicial
        var midway = false;
        if (_sliderRoutine.GetValue(slider) is Coroutine running) {
            midway = _sliderInDelay.GetValue(slider) is not true;
            slider.StopCoroutine(running);
            _sliderRoutine.SetValue(slider, null);
            _sliderInDelay.SetValue(slider, false);
        }

        StartSliderMove(slider, on, midway);
        Log.Info($"Aro ascensor {slider.name}: {(on ? "sube con el compañero colgado" : "baja: el compañero se soltó")}");
    }

    /// <summary>Quita a un jugador de los que cuelgan de un aro y devuelve cuántos quedan.</summary>
    private static int RemoveRider(HarpoonRingSlider slider, ushort id) {
        if (!RemoteRiders.TryGetValue(slider, out var riders)) {
            return 0;
        }

        riders.Remove(id);
        if (riders.Count == 0) {
            RemoteRiders.Remove(slider);
        }

        return riders.Count;
    }

    private void OnPlayerLeft(SessionPlayer player) => ReleaseRidersOf(player);

    private void OnPlayerSceneChanged(SessionPlayer player) {
        if (player == null) {
            return;
        }

        if (player.IsLocal) {
            // Sala nueva en este PC: los aros de la anterior ya no existen
            RemoteRiders.Clear();
            return;
        }

        if (player.Scene != _session?.LocalPlayer?.Scene) {
            ReleaseRidersOf(player);
        }
    }

    /// <summary>Un compañero se fue o cambió de sala colgado: nadie manda su suelta, así que se baja el aro aquí si no queda nadie.</summary>
    private static void ReleaseRidersOf(SessionPlayer player) {
        if (player == null || player.IsLocal || RemoteRiders.Count == 0 || !_sliderReady) {
            return;
        }

        List<HarpoonRingSlider> held = null;
        foreach (var pair in RemoteRiders) {
            if (pair.Value.Contains(player.Id)) {
                (held ??= new List<HarpoonRingSlider>()).Add(pair.Key);
            }
        }

        if (held == null) {
            return;
        }

        foreach (var slider in held) {
            if (slider == null) {
                RemoteRiders.Remove(slider);
                continue;
            }

            var wasApplying = _applying;
            _applying = true;
            try {
                Log.Info($"Aro ascensor {slider.name}: se suelta porque {player.Id} se fue o cambió de sala colgado");
                ApplySlider(slider, false, player.Id);
            } catch (Exception e) {
                Log.Warn($"Aro ascensor: no se pudo soltar tras irse {player.Id} ({e.GetType().Name}: {e.Message})");
            } finally {
                _applying = wasApplying;
            }
        }
    }

    private static bool AnyoneOn(HarpoonRingSlider slider) => _sliderOnRing.GetValue(slider) is true || RemoteRiders.ContainsKey(slider);

    private static void StartSliderMove(HarpoonRingSlider slider, bool up, bool noDelay = false) {
        var show = (GameObject) (up ? _sliderUpObject : _sliderDownObject).GetValue(slider);
        var hide = (GameObject) (up ? _sliderDownObject : _sliderUpObject).GetValue(slider);
        if (hide != null) {
            hide.SetActive(false);
        }

        if (show != null) {
            show.SetActive(true);
        }

        var to = up ? ((Transform) _sliderTarget.GetValue(slider)).position : ((Transform) _sliderRing.GetValue(slider)).position;
        var speed = (float) (up ? _sliderMoveSpeed : _sliderReturnSpeed).GetValue(slider);
        var delay = noDelay ? 0f : (float) (up ? _sliderMoveDelay : _sliderReturnDelay).GetValue(slider);
        _sliderRoutine.SetValue(slider, slider.StartCoroutine(SliderMoveRoutine(slider, to, speed, delay, up)));
    }

    /// <summary>Los avisos de arranque y parada del aro (<c>UnityEvent</c> públicos de la 1.1.33404), si este juego los tiene.</summary>
    private static void InvokeSliderEvent(HarpoonRingSlider slider, FieldInfo field) {
        try {
            (field?.GetValue(slider) as UnityEngine.Events.UnityEvent)?.Invoke();
        } catch (Exception e) {
            Log.Warn($"Aro ascensor {slider.name}: el aviso {field?.Name} falló ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Como <c>MoveRoutine</c> del juego, contando también a los compañeros colgados.</summary>
    private static IEnumerator SliderMoveRoutine(HarpoonRingSlider slider, Vector2 to, float speed, float delay, bool up) {
        var wasOn = AnyoneOn(slider);
        var spawned = (Transform) _sliderSpawned.GetValue(slider);
        _sliderInDelay.SetValue(slider, true);
        yield return new WaitForSeconds(delay);
        _sliderInDelay.SetValue(slider, false);
        if (spawned == null) {
            _sliderRoutine.SetValue(slider, null);
            yield break;
        }

        var accel = (float) _sliderAccel.GetValue(slider);
        Vector2 from = spawned.position;
        // Como el juego: lo que la sala engancha al arranque (sonidos, engranajes) suena también cuando lo mueve un compañero
        InvokeSliderEvent(slider, to.y > from.y ? _sliderOnUpStart : _sliderOnDownStart);
        var time = speed > 0f ? Vector2.Distance(from, to) / speed : 0f;
        var multiplier = 0f;
        var elapsed = 0f;
        var unscaled = 0f;
        while (elapsed < time) {
            spawned.SetPosition2D(Vector2.Lerp(from, to, elapsed / time));
            yield return null;
            elapsed += Time.deltaTime * multiplier;
            unscaled += Time.deltaTime;
            multiplier = accel > 0f ? Mathf.Clamp01(unscaled / accel) : 1f;
        }

        spawned.SetPosition2D(to);
        if (up && _sliderOnRing.GetValue(slider) is true) {
            // La Hornet de este PC cuelga de este aro
            SendHeroImpact();
        } else {
            FSMUtility.SendEventToGameObject(spawned.gameObject, "IMPACT");
        }

        foreach (var field in new[] { _sliderUpObject, _sliderDownObject }) {
            if (field.GetValue(slider) is GameObject active && active != null) {
                active.SetActive(false);
            }
        }

        InvokeSliderEvent(slider, _sliderOnStop);

        try {
            if ((up ? _sliderUpSound : _sliderDownSound).GetValue(slider) is AudioEvent sound) {
                sound.SpawnAndPlayOneShot(spawned.position);
            }
        } catch (Exception e) {
            Log.Warn($"Aro ascensor {slider.name}: sin sonido de llegada ({e.GetType().Name}: {e.Message})");
        }

        _sliderRoutine.SetValue(slider, null);
        var nowOn = AnyoneOn(slider);
        if (wasOn && !nowOn) {
            StartSliderMove(slider, false);
        } else if (!wasOn && nowOn) {
            StartSliderMove(slider, true);
        }
    }

    // ---------------------------------------------------------------- Red

    private void SendSafe(Transform transform, byte kind, string what) {
        try {
            Send(transform, kind, what);
        } catch (Exception e) {
            Log.Warn($"Aros deslizantes: no se pudo avisar ({e.GetType().Name}: {e.Message})");
        }
    }

    private void Send(Transform transform, byte kind, string what) {
        if (_session == null || !_session.CanSend || transform == null || Coop.IsMirrorCopy(transform)) {
            return;
        }

        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(transform);
        if (scene.Length == 0 || path.Length == 0 || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes ||
            Encoding.UTF8.GetByteCount(path) > MaxPathBytes) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteString(scene);
        writer.WriteString(path);
        _session.End();
        _sent++;
        Log.Info($"{scene}/{transform.name}: {what}; se repite en la sala");
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        if (from == null || from.IsLocal || kind > KindSliderOff || path.Length == 0 || scene != LootSeeds.SceneName()) {
            return;
        }

        _applying = true;
        try {
            if (kind == KindLockDrop) {
                if (_lockReady && Find<HarpoonRingSlideLock>(path) is { } slideLock && StartLockDrop(slideLock, $"como en el PC de {from.Id}")) {
                    _applied++;
                }
            } else if (_sliderReady && Find<HarpoonRingSlider>(path) is { } slider) {
                ApplySlider(slider, kind == KindSliderOn, from.Id);
                _applied++;
            }
        } catch (Exception e) {
            Log.Warn($"Aros deslizantes: no se pudo repetir lo de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    /// <summary>Una lista por tipo para <see cref="Find{T}"/> (no se comparte con otro sitio).</summary>
    private static class FindFound<T> where T : Component {
        public static readonly List<T> List = new();
    }

    private static T Find<T>(string path) where T : Component {
        foreach (var obj in RoomIndex.ActiveNow(FindFound<T>.List)) {
            if (obj != null && !Coop.IsMirrorCopy(obj.transform) && LootSeeds.RoomPath(obj.transform) == path) {
                return obj;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- Ayudas

    private static bool LocalHeroNear(Vector3 position) {
        var hero = HeroController.instance;
        return hero != null && Vector2.Distance(hero.transform.position, position) < HangDistance;
    }

    private static void SendHeroImpact() {
        var hero = HeroController.instance;
        if (hero != null) {
            FSMUtility.SendEventToGameObject(hero.gameObject, HeroImpactEvent);
        }
    }

    private static void Invoke(UnityEvent unityEvent, string name) {
        if (unityEvent == null) {
            return;
        }

        var wasApplying = _applying;
        _applying = true;
        try {
            unityEvent.Invoke();
        } catch (Exception e) {
            Log.Warn($"Aro que abre una reja {name}: {e.GetType().Name}: {e.Message}");
        } finally {
            _applying = wasApplying;
        }
    }
}
