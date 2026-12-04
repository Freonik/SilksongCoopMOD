using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los objetos únicos del mundo los recoge uno y los tienen todos. Un objeto único (<c>CollectableItemBasic</c> con
/// <c>uniqueCollectBool</c>, como los corazones de Flor, Coral, Cazador y Trébol) se da por conseguido con ese sí/no de
/// PlayerData, y el objeto del suelo (<c>CollectableItemPickup</c>) solo sale si aún no lo está. Cuando ese sí/no es del
/// mundo (no del personaje, <see cref="CharacterData"/>), llega cambiado de quien lo recogió (<see cref="SharedProgress"/>):
/// <list type="bullet">
/// <item>a quien no lo tiene se le suma uno al inventario (<c>AddAmount</c>: <c>Collect</c> no suma nada con el sí/no ya
/// puesto). Los corazones los cuenta el ritual de Tut_04 en el inventario de quien se sienta: así puede hacerlo
/// cualquiera;</item>
/// <item>el objeto del suelo se apaga en la sala de cada uno, como si lo hubiera recogido: antes seguía allí hasta volver
/// a entrar (el corazón de la fuente de Shellwood_11b salía en el invitado y no en el anfitrión).</item>
/// </list>
/// Quien se une a un mundo donde ya se recogió recibe el sí/no con el mundo y no ve el objeto, pero no se le da: si el
/// ritual ya se hizo, el juego se lo habría quitado a quien lo hizo.
/// </summary>
internal sealed class SharedUniqueItems {
    private static readonly FieldInfo UniqueBoolField = AccessTools.Field(typeof(CollectableItemBasic), "uniqueCollectBool");
    private static readonly FieldInfo PickupItemField = AccessTools.Field(typeof(CollectableItemPickup), "item");
    private static readonly MethodInfo AddAmount = AccessTools.Method(typeof(CollectableItem), "AddAmount", new[] { typeof(int) });

    /// <summary>Objeto único por el nombre de su sí/no (se llena al primer cambio).</summary>
    private static Dictionary<string, CollectableItemBasic> _byBool;

    private GameSession _session;
    private SharedProgress _progress;

    public int Given { get; private set; }
    public int Hidden { get; private set; }

    public void Attach(GameSession session, SharedProgress progress) {
        Detach();
        _session = session;
        _progress = progress;
        progress.RemoteChanged += OnRemoteChange;
        if (UniqueBoolField == null || AddAmount == null) {
            Log.Warn("Objetos únicos: falta uniqueCollectBool o AddAmount; quien no recoja un corazón no lo tendrá");
        }
    }

    public void Detach() {
        if (_progress != null) {
            _progress.RemoteChanged -= OnRemoteChange;
        }

        _progress = null;
        _session = null;
    }

    private void OnRemoteChange(string field, int before, bool isBool, ushort origin) {
        if (_session == null || !isBool || before != 0 || field == null || origin == _session.LocalId ||
            UniqueBoolField == null || CharacterData.IsCharacterField(field)) {
            return;
        }

        try {
            var playerData = PlayerData.instance;
            if (playerData == null || !playerData.GetBool(field) || !ItemsByBool().TryGetValue(field, out var item) || item == null) {
                return;
            }

            if (item.CollectedAmount <= 0 && AddAmount != null) {
                AddAmount.Invoke(item, new object[] { 1 });
                Given++;
                Log.Info($"Objetos únicos: {item.name} lo recogió el jugador {origin}; también lo tengo yo");
            }

            HidePickups(item);
        } catch (Exception e) {
            Log.Warn($"Objetos únicos: al recibir {field}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Apaga en las salas cargadas el objeto del suelo de ese objeto.</summary>
    private void HidePickups(CollectableItemBasic item) {
        if (PickupItemField == null) {
            return;
        }

        foreach (var pickup in UnityEngine.Object.FindObjectsByType<CollectableItemPickup>(FindObjectsInactive.Exclude,
                     FindObjectsSortMode.None)) {
            if (pickup == null || !ReferenceEquals(PickupItemField.GetValue(pickup), item)) {
                continue;
            }

            pickup.gameObject.SetActive(false);
            Hidden++;
            Log.Info($"Objetos únicos: se quita {item.name} del suelo de {pickup.gameObject.scene.name}");
        }
    }

    private static Dictionary<string, CollectableItemBasic> ItemsByBool() {
        if (_byBool != null) {
            return _byBool;
        }

        _byBool = new Dictionary<string, CollectableItemBasic>();
        foreach (var item in Resources.FindObjectsOfTypeAll<CollectableItemBasic>()) {
            var name = item != null ? UniqueBoolField.GetValue(item)?.ToString() : null;
            if (!string.IsNullOrEmpty(name) && !_byBool.ContainsKey(name)) {
                _byBool[name] = item;
            }
        }

        Log.Info($"Objetos únicos: {_byBool.Count} con sí/no propio " +
                 $"({string.Join(", ", _byBool.Keys.Where(k => !CharacterData.IsCharacterField(k)).Take(12))}…)");
        return _byBool;
    }

    public string Describe() => $"únicos[dados={Given} quitados={Hidden}]";
}
