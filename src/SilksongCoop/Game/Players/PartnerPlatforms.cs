using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Plataformas que se inclinan o se hunden bajo los compañeros, sin red: en cada PC, la plataforma donde está de pie la
/// marioneta de otro jugador hace lo mismo que con Hornet local encima.
/// <para>
/// <see cref="TiltPlat"/> se hunde al aterrizar y se inclina siguiendo la X de quien tiene encima (<c>heroTrans</c>); como
/// la marioneta no choca con nada, se le pone la marioneta como «quien está encima» y se arrancan sus mismas rutinas, y al
/// irse se levanta. Si ya tiene a alguien (Hornet local u otro compañero), manda ese: no se le quita.
/// </para>
/// <para>
/// La FSM <c>tilt_plat</c> (otra versión, que solo se hunde) recibe la colisión con la normal hacia abajo y su
/// <c>UNCOLLIDE</c> al irse, salvo que Hornet local siga encima.
/// </para>
/// <para>
/// Las plataformas polvorientas (<see cref="DustyPlatform"/>) sueltan polvo, un chorro y a veces rocas cuando algo las
/// golpea desde abajo: si la cabeza de la marioneta sube hasta su borde de abajo, se hace aquí lo mismo que hace el juego
/// al chocar (sin <c>Collision2D</c>, que no se puede crear), con su misma espera entre efectos. Si salen rocas se sortea
/// con la misma semilla que en el PC de quien saltó (<see cref="World.SceneryRandom"/>).
/// </para>
/// </summary>
internal sealed class PartnerPlatforms {
    private const float CheckInterval = 0.05f;
    private const float ScanDelay = 0.5f;

    /// <summary>Distancia vertical entre los pies y la parte de arriba de la plataforma para contar como «encima».</summary>
    private const float FootTolerance = 0.35f;

    private const string TiltFsm = "tilt_plat";

    private static readonly FieldInfo HeroTrans = AccessTools.Field(typeof(TiltPlat), "heroTrans");
    private static readonly FieldInfo DropRoutine = AccessTools.Field(typeof(TiltPlat), "dropRoutine");
    private static readonly FieldInfo TiltRoutine = AccessTools.Field(typeof(TiltPlat), "tiltRoutine");
    private static readonly MethodInfo StopMoves = AccessTools.Method(typeof(TiltPlat), "StopMoveRoutines");
    private static readonly MethodInfo ArtDrop = AccessTools.Method(typeof(TiltPlat), "ArtDrop");
    private static readonly MethodInfo ArtRaise = AccessTools.Method(typeof(TiltPlat), "ArtRaise");
    private static readonly MethodInfo ArtTilt = AccessTools.Method(typeof(TiltPlat), "ArtTilt");

    private static readonly FieldInfo DustRunning = AccessTools.Field(typeof(DustyPlatform), "isRunning");
    private static readonly FieldInfo DustCooldown = AccessTools.Field(typeof(DustyPlatform), "cooldownTimer");
    private static readonly FieldInfo DustCooldownDuration = AccessTools.Field(typeof(DustyPlatform), "cooldownDuration");
    private static readonly FieldInfo DustInset = AccessTools.Field(typeof(DustyPlatform), "inset");
    private static readonly FieldInfo DustClips = AccessTools.Field(typeof(DustyPlatform), "dustFallClips");
    private static readonly FieldInfo DustSource = AccessTools.Field(typeof(DustyPlatform), "dustFallSourcePrefab");
    private static readonly FieldInfo DustPrefab = AccessTools.Field(typeof(DustyPlatform), "dustPrefab");
    private static readonly FieldInfo DustRocks = AccessTools.Field(typeof(DustyPlatform), "rocksPrefab");
    private static readonly FieldInfo DustAreaFactor = AccessTools.Field(typeof(DustyPlatform), "dustRateAreaFactor");
    private static readonly FieldInfo DustConstant = AccessTools.Field(typeof(DustyPlatform), "dustRateConstant");
    private static readonly FieldInfo DustStream = AccessTools.Field(typeof(DustyPlatform), "streamPrefab");
    private static readonly FieldInfo DustStreamOffset = AccessTools.Field(typeof(DustyPlatform), "streamOffset");
    private static readonly FieldInfo DustRocksChance = AccessTools.Field(typeof(DustyPlatform), "rocksChance");

    private static bool DustReady => DustRunning != null && DustCooldown != null && DustCooldownDuration != null &&
                                     DustInset != null && DustClips != null && DustSource != null && DustPrefab != null &&
                                     DustRocks != null && DustAreaFactor != null && DustConstant != null && DustStream != null &&
                                     DustStreamOffset != null && DustRocksChance != null;

    /// <summary>Distancia entre la cabeza y el borde de abajo de una plataforma polvorienta para contar como golpe.</summary>
    private const float HeadTolerance = 0.3f;

    private static bool Ready => HeroTrans != null && DropRoutine != null && TiltRoutine != null && StopMoves != null &&
                                 ArtDrop != null && ArtRaise != null && ArtTilt != null;

    private sealed class Plat {
        public TiltPlat Tilt;
        public PlayMakerFSM Fsm;
        public Collider2D Collider;

        /// <summary>Si la FSM se hundió por un compañero (solo esas se levantan desde aquí).</summary>
        public bool PushedFsm;
    }

    private readonly List<Plat> _plats = new();
    private readonly List<TiltPlat> _tiltFound = new();
    private readonly List<DustyPlatform> _dustyFound = new();
    private readonly List<PlayMakerFSM> _fsmFound = new();

    static PartnerPlatforms() {
        RoomIndex.Track<TiltPlat>();
        RoomIndex.Track<DustyPlatform>();
        RoomIndex.Track<PlayMakerFSM>();
    }

    private readonly List<(DustyPlatform Platform, BoxCollider2D Box)> _dusty = new();
    private readonly Dictionary<ushort, float> _lastHead = new();
    private readonly Dictionary<ushort, Plat> _on = new();
    private readonly Dictionary<ushort, float> _nextCheck = new();
    private string _scene = string.Empty;
    private float _scanAt = -1f;
    private Vector2 _size = new(0.5f, 1.3f);
    private Vector2 _offset;
    private bool _warned;

    public int Count => _plats.Count + _dusty.Count;

    /// <summary>Veces que la marioneta de un compañero hizo soltar polvo a una plataforma.</summary>
    public int Dusts { get; private set; }

    public void SetScene(string scene) {
        if (scene == _scene) {
            return;
        }

        _scene = scene;
        _plats.Clear();
        _dusty.Clear();
        _on.Clear();
        _lastHead.Clear();
        _scanAt = scene.Length > 0 ? Time.unscaledTime + ScanDelay : -1f;
    }

    /// <summary>La marioneta de un jugador está en <paramref name="root"/>: se mira si pisa o deja una plataforma.</summary>
    public void Touch(ushort playerId, Transform root) {
        var now = Time.unscaledTime;
        // Una búsqueda grande de la sala por frame (Util.RoomWork): al llegar la marioneta coincidía con las demás
        if (_scanAt >= 0f && now >= _scanAt && Util.RoomWork.TryClaim()) {
            Scan();
        }

        if ((_plats.Count == 0 && _dusty.Count == 0) || root == null) {
            return;
        }

        if (_nextCheck.TryGetValue(playerId, out var next) && now < next) {
            return;
        }

        _nextCheck[playerId] = now + CheckInterval;
        if (_dusty.Count > 0) {
            Head(playerId, root.position);
        }

        if (_plats.Count == 0) {
            return;
        }

        var found = Under(root.position);
        _on.TryGetValue(playerId, out var previous);
        try {
            if (found == previous) {
                // Sigue encima: si quien la inclinaba se fue (Hornet local u otro), ahora la inclina este
                if (found?.Tilt != null && !(Object) (HeroTrans.GetValue(found.Tilt) as Transform)) {
                    Land(found, root);
                }

                return;
            }

            if (previous != null) {
                Leave(previous, root, playerId);
            }

            if (found != null) {
                Land(found, root);
            }
        } catch (System.Exception e) {
            if (!_warned) {
                _warned = true;
                Util.Log.Warn($"Plataformas del compañero: no se pudo mover una plataforma ({e.InnerException?.Message ?? e.Message})");
            }
        }

        if (found != null) {
            _on[playerId] = found;
        } else {
            _on.Remove(playerId);
        }
    }

    /// <summary>La marioneta de un jugador se va (dejó la sala o el juego): lo que pisaba se levanta.</summary>
    public void Forget(ushort playerId, Transform root) {
        if (_on.TryGetValue(playerId, out var plat)) {
            try {
                Leave(plat, root, playerId);
            } catch (System.Exception) {
                // La plataforma pudo destruirse con la sala
            }
        }

        _on.Remove(playerId);
        _nextCheck.Remove(playerId);
        _lastHead.Remove(playerId);
    }

    /// <summary>La cabeza de la marioneta sube: si llega al borde de abajo de una plataforma polvorienta, la golpea.</summary>
    private void Head(ushort playerId, Vector3 position) {
        var head = (Vector2) position + _offset + new Vector2(0f, _size.y * 0.5f);
        var rising = _lastHead.TryGetValue(playerId, out var last) && head.y > last + 0.01f;
        _lastHead[playerId] = head.y;
        if (!rising) {
            return;
        }

        foreach (var (platform, box) in _dusty) {
            if (platform == null || box == null || !platform.isActiveAndEnabled || !box.enabled) {
                continue;
            }

            var bounds = box.bounds;
            if (head.x < bounds.min.x || head.x > bounds.max.x || Mathf.Abs(head.y - bounds.min.y) > HeadTolerance) {
                continue;
            }

            try {
                Dust(platform, box);
            } catch (System.Exception e) {
                if (!_warned) {
                    _warned = true;
                    Util.Log.Warn($"Plataformas del compañero: no salió el polvo de {platform.name} ({e.InnerException?.Message ?? e.Message})");
                }
            }
        }
    }

    /// <summary>Lo mismo que hace el juego cuando algo choca desde abajo con una plataforma polvorienta.</summary>
    private void Dust(DustyPlatform platform, BoxCollider2D box) {
        if ((bool) DustRunning.GetValue(platform)) {
            return;
        }

        var position = platform.transform.position;
        if (DustClips.GetValue(platform) is RandomAudioClipTable clips && DustSource.GetValue(platform) is AudioSource source) {
            // El polvo suena en la plataforma, no en Hornet: no llega con sus sonidos y suena aquí
            clips.SpawnAndPlayOneShot(source, position);
        }

        var inset = (float) DustInset.GetValue(platform);
        var area = box.size - new Vector2(inset, inset);
        var at = position;
        at.z = -0.1f;
        if (DustPrefab.GetValue(platform) is ParticleSystem dustPrefab && dustPrefab != null) {
            var dust = dustPrefab.Spawn(at);
            var emission = dust.emission;
            emission.rateOverTime = area.x * area.y * (float) DustAreaFactor.GetValue(platform) + (float) DustConstant.GetValue(platform);
            dust.transform.localScale = new Vector3(area.x, area.y, dust.transform.localScale.z);
        }

        if (DustStream.GetValue(platform) is GameObject streamPrefab && streamPrefab != null) {
            var stream = streamPrefab.Spawn(at + new Vector3(0f, -box.size.y * 0.5f, 0.01f) + (Vector3) DustStreamOffset.GetValue(platform));
            var scale = stream.transform.localScale;
            stream.transform.localScale = new Vector3(area.x, scale.y, scale.z);
        }

        // Las rocas se sortean con la semilla del toque, como en el PC de quien saltó
        bool rocks;
        using (World.LootSeeds.Begin("prop|DustyPlatform|OnCollisionEnter2D|" + World.LootSeeds.RoomPath(platform.transform))) {
            rocks = Random.value < (float) DustRocksChance.GetValue(platform);
        }

        if (rocks && DustRocks.GetValue(platform) is ParticleSystem rocksPrefab && rocksPrefab != null) {
            var stones = rocksPrefab.Spawn(at).transform;
            stones.position = new Vector3(stones.position.x, stones.position.y, 0.003f);
            stones.localScale = new Vector3(area.x, area.y, stones.localScale.z);
        }

        DustCooldown.SetValue(platform, DustCooldownDuration.GetValue(platform));
        DustRunning.SetValue(platform, true);
        Dusts++;
    }

    private Plat Under(Vector3 position) {
        var feet = (Vector2) position + _offset - new Vector2(0f, _size.y * 0.5f);
        foreach (var plat in _plats) {
            if (plat.Collider == null || !plat.Collider.enabled || !plat.Collider.gameObject.activeInHierarchy) {
                continue;
            }

            var bounds = plat.Collider.bounds;
            if (feet.x >= bounds.min.x - 0.1f && feet.x <= bounds.max.x + 0.1f && Mathf.Abs(feet.y - bounds.max.y) <= FootTolerance) {
                return plat;
            }
        }

        return null;
    }

    private void Land(Plat plat, Transform root) {
        if (plat.Tilt != null) {
            if (!plat.Tilt.isActiveAndEnabled || (Object) (HeroTrans.GetValue(plat.Tilt) as Transform)) {
                return;
            }

            HeroTrans.SetValue(plat.Tilt, root);
            StopMoves.Invoke(plat.Tilt, null);
            DropRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtDrop.Invoke(plat.Tilt, null)));
            if (TiltRoutine.GetValue(plat.Tilt) == null) {
                TiltRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtTilt.Invoke(plat.Tilt, null)));
            }

            return;
        }

        if (plat.Fsm != null && plat.Fsm.ActiveStateName == "Idle") {
            var normal = plat.Fsm.FsmVariables.FindFsmVector3("Normal");
            if (normal != null) {
                normal.Value = new Vector3(0f, -1f, 0f);
            }

            plat.PushedFsm = true;
            plat.Fsm.SendEvent("COLLIDE");
        }
    }

    private void Leave(Plat plat, Transform root, ushort playerId) {
        if (plat.Tilt != null) {
            if (HeroTrans.GetValue(plat.Tilt) as Transform != root || root == null) {
                return;
            }

            HeroTrans.SetValue(plat.Tilt, null);
            StopMoves.Invoke(plat.Tilt, null);
            if (plat.Tilt.isActiveAndEnabled) {
                DropRoutine.SetValue(plat.Tilt, plat.Tilt.StartCoroutine((IEnumerator) ArtRaise.Invoke(plat.Tilt, null)));
            }

            return;
        }

        if (plat.Fsm == null || !plat.PushedFsm) {
            return;
        }

        // Si Hornet local sigue encima, la FSM ya la tiene: se queda abajo
        var hero = HeroController.instance;
        if (hero != null && Under(hero.transform.position) == plat) {
            return;
        }

        // Otro compañero sigue encima: se queda abajo
        foreach (var pair in _on) {
            if (pair.Key != playerId && pair.Value == plat) {
                return;
            }
        }

        plat.PushedFsm = false;
        if (plat.Fsm.ActiveStateName is "Down" or "Stay Down") {
            plat.Fsm.SendEvent("UNCOLLIDE");
        }
    }

    private void Scan() {
        _scanAt = -1f;
        _plats.Clear();
        var hero = HeroController.instance;
        var box = hero != null ? hero.GetComponent<BoxCollider2D>() : null;
        if (box != null) {
            _size = box.size;
            _offset = box.offset;
        }

        if (Ready) {
            foreach (var tilt in RoomIndex.Active(_tiltFound)) {
                var collider = tilt.GetComponent<Collider2D>();
                if (collider != null && !Coop.IsMirrorCopy(tilt.transform)) {
                    _plats.Add(new Plat { Tilt = tilt, Collider = collider });
                }
            }
        }

        _dusty.Clear();
        if (DustReady) {
            foreach (var platform in RoomIndex.Active(_dustyFound)) {
                var collider = platform.GetComponent<BoxCollider2D>();
                if (collider != null && !Coop.IsMirrorCopy(platform.transform)) {
                    _dusty.Add((platform, collider));
                }
            }
        }

        foreach (var fsm in RoomIndex.Active(_fsmFound)) {
            if (fsm.FsmName != TiltFsm || Coop.IsMirrorCopy(fsm.transform)) {
                continue;
            }

            var collider = fsm.GetComponent<Collider2D>();
            if (collider != null) {
                _plats.Add(new Plat { Fsm = fsm, Collider = collider });
            }
        }

        if (_plats.Count > 0 || _dusty.Count > 0) {
            Util.Log.Info($"Plataformas para los compañeros: {_plats.Count} que se inclinan, {_dusty.Count} polvorientas");
        }
    }
}
