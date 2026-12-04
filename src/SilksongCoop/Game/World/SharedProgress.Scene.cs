using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Util;

namespace SilksongCoop.Game.World;

/// <summary>
/// Objetos de las salas: palancas, paredes, puertas, contadores y rocas guardados en <see cref="SceneData"/> por escena e
/// id. Todo lo que el juego guarda ahí pasa por <c>PersistentItemDataCollection.SetValue</c> (los objetos al salir de la
/// sala, las acciones de las FSM, los botines de enemigo), así que el gancho va ahí y no en cada objeto.
/// <list type="bullet">
/// <item>Un sí/no del mundo nunca vuelve atrás: quien guarda la sala tal como la cargó antes de que otro la cambiara no
/// la deshace.</item>
/// <item>Un número: gana el último. Una roca: solo pierde golpes.</item>
/// <item>Los semipersistentes (se reinician al descansar) no se comparten.</item>
/// </list>
/// Lo recibido se escribe en <see cref="SceneData"/>: se ve al cargar la sala. Quien está en la sala ya lo ve por la
/// sincronía de la sala.
/// </summary>
internal sealed partial class SharedProgress {
    private readonly HashSet<string> _knownActivated = new();
    private readonly Dictionary<string, int> _knownInts = new();
    private readonly Dictionary<string, int> _knownRocks = new();

    private static System.Reflection.FieldInfo _geoRocksField;

    /// <summary>Cada cuánto se guarda la sala en <see cref="SceneData"/> mientras se juega (el juego lo hace al salir).</summary>
    private const float RoomSaveInterval = 1f;

    private string _roomScene = string.Empty;
    private float _nextRoomSave;
    private bool _warnedRoomSave;

    /// <summary>
    /// Números de la sala actual que cambiaron en otro PC, con el valor que tenían antes. El objeto de esta sala sigue con
    /// el de antes hasta volver a cargarla: al guardarse la sala lo escribiría otra vez y rebotaría entre los PC.
    /// </summary>
    private readonly Dictionary<string, int> _staleInts = new();

    public static void Install(Harmony harmony) {
        var bools = AccessTools.Method(typeof(SceneData.PersistentItemDataCollection<bool, SceneData.SerializableBoolData>), "SetValue");
        var ints = AccessTools.Method(typeof(SceneData.PersistentItemDataCollection<int, SceneData.SerializableIntData>), "SetValue");
        _geoRocksField = AccessTools.Field(typeof(SceneData), "geoRocks");
        if (bools == null || ints == null) {
            Log.Error("No se encontró PersistentItemDataCollection.SetValue: los objetos de sala no se compartirán en vivo");
            return;
        }

        harmony.Patch(bools, prefix: new HarmonyMethod(typeof(SharedProgress), nameof(SetBoolPrefix)),
            postfix: new HarmonyMethod(typeof(SharedProgress), nameof(SetBoolPostfix)));
        harmony.Patch(ints, prefix: new HarmonyMethod(typeof(SharedProgress), nameof(SetIntPrefix)),
            postfix: new HarmonyMethod(typeof(SharedProgress), nameof(SetIntPostfix)));
        if (_geoRocksField == null) {
            Log.Warn("SceneData no tiene geoRocks: las rocas se tratarán como números");
        }
    }

    /// <summary>
    /// Guarda la sala cada segundo, como hace el juego al salir de ella (<c>SaveLevelState</c>: cada objeto persistente
    /// pasa su estado a <see cref="SceneData"/>). Así una palanca o una pared llegan a los demás al momento y no al salir de
    /// la sala, y quien entra después la encuentra igual. Solo lee los objetos de las salas cargadas; no escribe en disco.
    /// </summary>
    private void SaveRoom(float now) {
        var scene = CoopRunner.CurrentScene();
        if (scene != _roomScene) {
            _roomScene = scene;
            _staleInts.Clear();
            _nextRoomSave = now + RoomSaveInterval;
            return;
        }

        if (scene.Length == 0 || now < _nextRoomSave) {
            return;
        }

        _nextRoomSave = now + RoomSaveInterval;
        try {
            GameManager.instance.SaveLevelState();
        } catch (Exception e) {
            if (!_warnedRoomSave) {
                _warnedRoomSave = true;
                Log.Warn($"Mundo: no se pudo guardar la sala {scene} mientras se juega: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    private static string Key(string scene, string id) => (scene ?? string.Empty) + "|" + id;

    private bool Watching(object item, bool semiPersistent, string id) =>
        !_applying && _active && item != null && !semiPersistent && !CharacterData.IsIndividualItem(id);

    private bool IsRocks(object collection) =>
        _geoRocksField != null && SceneData.instance != null && ReferenceEquals(_geoRocksField.GetValue(SceneData.instance), collection);

    private void TakeSceneSnapshot() {
        _knownActivated.Clear();
        _knownInts.Clear();
        _knownRocks.Clear();
        var scenes = SceneData.instance;
        if (scenes == null) {
            return;
        }

        scenes.PersistentBools.Mutate(item => {
            if (item.Value && !item.IsSemiPersistent) {
                _knownActivated.Add(Key(item.SceneName, item.ID));
            }
        });
        scenes.PersistentInts.Mutate(item => {
            if (!item.IsSemiPersistent) {
                _knownInts[Key(item.SceneName, item.ID)] = item.Value;
            }
        });
        if (_geoRocksField?.GetValue(scenes) is SceneData.PersistentItemDataCollection<int, SceneData.SerializableIntData> rocks) {
            rocks.Mutate(item => _knownRocks[Key(item.SceneName, item.ID)] = item.Value);
        }
    }

    /// <summary>Lo ya activado en el mundo no vuelve atrás al guardar la sala tal como estaba cargada aquí.</summary>
    private static void SetBoolPrefix(PersistentItemData<bool> itemData) {
        var progress = _hooked;
        if (progress == null || itemData == null || itemData.Value ||
            !progress.Watching(itemData, itemData.IsSemiPersistent, itemData.ID)) {
            return;
        }

        if (progress._knownActivated.Contains(Key(itemData.SceneName, itemData.ID))) {
            itemData.Value = true;
        }
    }

    private static void SetBoolPostfix(PersistentItemData<bool> itemData) {
        var progress = _hooked;
        if (progress == null || itemData == null || !itemData.Value ||
            !progress.Watching(itemData, itemData.IsSemiPersistent, itemData.ID)) {
            return;
        }

        if (progress._knownActivated.Add(Key(itemData.SceneName, itemData.ID))) {
            Log.Info($"Mundo: objeto de sala {itemData.SceneName}/{itemData.ID} activado");
            progress.Send(new Change { Kind = Kind.SceneBool, Scene = itemData.SceneName, Id = itemData.ID, Value = 1 });
        }
    }

    /// <summary>Una roca no recupera los golpes que ya recibió en otro PC.</summary>
    private static void SetIntPrefix(SceneData.PersistentItemDataCollection<int, SceneData.SerializableIntData> __instance,
        PersistentItemData<int> itemData) {
        var progress = _hooked;
        if (progress == null || itemData == null || !progress.Watching(itemData, itemData.IsSemiPersistent, itemData.ID)) {
            return;
        }

        if (!progress.IsRocks(__instance)) {
            var key = Key(itemData.SceneName, itemData.ID);
            if (progress._staleInts.TryGetValue(key, out var stale) && itemData.Value == stale &&
                progress._knownInts.TryGetValue(key, out var current)) {
                itemData.Value = current;
            }

            return;
        }

        if (progress._knownRocks.TryGetValue(Key(itemData.SceneName, itemData.ID), out var known) && itemData.Value > known) {
            itemData.Value = known;
        }
    }

    private static void SetIntPostfix(SceneData.PersistentItemDataCollection<int, SceneData.SerializableIntData> __instance,
        PersistentItemData<int> itemData) {
        var progress = _hooked;
        if (progress == null || itemData == null || !progress.Watching(itemData, itemData.IsSemiPersistent, itemData.ID)) {
            return;
        }

        var key = Key(itemData.SceneName, itemData.ID);
        if (progress.IsRocks(__instance)) {
            if (!progress._knownRocks.TryGetValue(key, out var known) || itemData.Value < known) {
                progress._knownRocks[key] = itemData.Value;
                progress.Send(new Change { Kind = Kind.GeoRock, Scene = itemData.SceneName, Id = itemData.ID, Value = itemData.Value });
            }

            return;
        }

        if (!progress._knownInts.TryGetValue(key, out var knownInt) || knownInt != itemData.Value) {
            progress._knownInts[key] = itemData.Value;
            Log.Info($"Mundo: número de sala {itemData.SceneName}/{itemData.ID} = {itemData.Value}");
            progress.Send(new Change { Kind = Kind.SceneInt, Scene = itemData.SceneName, Id = itemData.ID, Value = itemData.Value });
        }
    }

    /// <summary>Escribe en <see cref="SceneData"/> un objeto de sala que cambió en otro PC.</summary>
    private void ApplyScene(in Change change) {
        var scenes = SceneData.instance;
        if (scenes == null || CharacterData.IsIndividualItem(change.Id)) {
            return;
        }

        var key = Key(change.Scene, change.Id);
        switch (change.Kind) {
            case Kind.SceneBool:
                _knownActivated.Add(key);
                scenes.PersistentBools.SetValue(new PersistentItemData<bool> {
                    SceneName = change.Scene, ID = change.Id, Value = true, IsSemiPersistent = false
                });
                break;
            case Kind.SceneInt:
                if (change.Scene == _roomScene && _knownInts.TryGetValue(key, out var before) && before != change.Value) {
                    _staleInts[key] = before;
                }

                _knownInts[key] = change.Value;
                scenes.PersistentInts.SetValue(new PersistentItemData<int> {
                    SceneName = change.Scene, ID = change.Id, Value = change.Value, IsSemiPersistent = false
                });
                break;
            case Kind.GeoRock:
                if (_knownRocks.TryGetValue(key, out var known) && change.Value >= known) {
                    break;
                }

                _knownRocks[key] = change.Value;
                if (_geoRocksField?.GetValue(scenes) is SceneData.PersistentItemDataCollection<int, SceneData.SerializableIntData> rocks) {
                    rocks.SetValue(new PersistentItemData<int> {
                        SceneName = change.Scene, ID = change.Id, Value = change.Value, IsSemiPersistent = false
                    });
                }

                break;
        }
    }
}
