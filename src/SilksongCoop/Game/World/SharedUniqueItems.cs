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

    /// <summary>Los corazones que pide el ritual de Tut_04 (su sí/no de objeto único).</summary>
    private static readonly string[] Hearts = { "CollectedHeartFlower", "CollectedHeartCoral", "CollectedHeartHunter", "CollectedHeartClover" };

    /// <summary>Evento de la pantalla grande de cada corazón (FSM «Msg Control» del mensaje «UI Msg Get Item Heart»).</summary>
    private static readonly Dictionary<string, string> HeartEvents = new() {
        ["CollectedHeartFlower"] = "FLOWER", ["CollectedHeartCoral"] = "CORAL", ["CollectedHeartHunter"] = "HUNTER",
        ["CollectedHeartClover"] = "CLOVER"
    };

    /// <summary>Objeto de la sala que guarda preparada esa pantalla (junto al corazón).</summary>
    private const string HeartScreenObject = "Heart Get Msg";

    /// <summary>Sí/no del mundo que dice que el ritual ya se hizo (la memoria roja terminó).</summary>
    private const string RitualDoneField = "CompletedRedMemory";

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
        RoomIndex.Track(HeartScreenType);
        RoomIndex.Track<CollectableItemPickup>();
        progress.RemoteChanged += OnRemoteChange;
        progress.Loaded += OnLoaded;
        if (UniqueBoolField == null || AddAmount == null) {
            Log.Warn("Objetos únicos: falta uniqueCollectBool o AddAmount; quien no recoja un corazón no lo tendrá");
        }
    }

    public void Detach() {
        if (_progress != null) {
            _progress.RemoteChanged -= OnRemoteChange;
            _progress.Loaded -= OnLoaded;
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

            var inRoom = HidePickups(item);
            if (item.CollectedAmount <= 0) {
                Give(item, field, inRoom);
                Log.Info($"Objetos únicos: {item.name} lo recogió el jugador {origin}; también lo tengo yo " +
                         (inRoom ? "(en la misma sala)" : "(en otra sala)"));
            }
        } catch (Exception e) {
            Log.Warn($"Objetos únicos: al recibir {field}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Al cargar el mundo: los corazones que el mundo ya tiene y a este jugador le faltan (se unió después o no estaba
    /// conectado cuando otro los recogió). Solo antes del ritual (<c>CompletedRedMemory</c>): el ritual se los quita a
    /// quien lo hace y no hay que devolverlos.
    /// </summary>
    private void OnLoaded() {
        var playerData = PlayerData.instance;
        if (_session == null || playerData == null || UniqueBoolField == null || AddAmount == null ||
            playerData.GetBool(RitualDoneField)) {
            return;
        }

        try {
            foreach (var field in Hearts) {
                if (!playerData.GetBool(field) || !ItemsByBool().TryGetValue(field, out var item) || item == null ||
                    item.CollectedAmount > 0) {
                    continue;
                }

                AddAmount.Invoke(item, new object[] { 1 });
                Given++;
                Log.Info($"Objetos únicos: el mundo ya tiene {item.name} y me faltaba; también lo tengo yo");
            }
        } catch (Exception e) {
            Log.Warn($"Objetos únicos: al cargar el mundo: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Da el objeto a este jugador como si lo hubiera recogido. En la misma sala, con la pantalla grande del corazón (el
    /// mensaje que la sala ya tiene preparado, «Heart Get Msg»): nadie se pierde el momento. En otra sala, con el aviso
    /// pequeño del juego, que no interrumpe.
    /// </summary>
    private void Give(CollectableItemBasic item, string field, bool inRoom) {
        Given++;
        if (inRoom && HeartEvents.TryGetValue(field, out var fsmEvent) && ShowHeartScreen(fsmEvent)) {
            AddAmount?.Invoke(item, new object[] { 1 });
            return;
        }

        // Collect no suma con el sí/no puesto: se quita un instante (mismo frame, el mundo no lo ve) y Collect lo vuelve a
        // poner al darlo, con su aviso
        var playerData = PlayerData.instance;
        playerData.SetBool(field, false);
        try {
            item.Collect(1, true);
        } finally {
            if (!playerData.GetBool(field)) {
                playerData.SetBool(field, true);
            }
        }

        if (item.CollectedAmount <= 0) {
            AddAmount?.Invoke(item, new object[] { 1 });
        }
    }

    /// <summary>El script que prepara la pantalla del corazón (solo se conoce por su nombre).</summary>
    private static readonly Type HeartScreenType = AccessTools.TypeByName("PreInstantiateGameObject");

    /// <summary>Abre la pantalla del corazón que la sala tiene preparada. False si en esta sala no hay.</summary>
    private static bool ShowHeartScreen(string fsmEvent) {
        if (HeartScreenType == null) {
            return false;
        }

        foreach (var behaviour in RoomIndex.AllNow(HeartScreenType)) {
            if (behaviour == null || behaviour.gameObject.name != HeartScreenObject) {
                continue;
            }

            var activate = AccessTools.Method(behaviour.GetType(), "ActivateWithFsmEvent", new[] { typeof(string) });
            if (activate == null) {
                return false;
            }

            activate.Invoke(behaviour, new object[] { fsmEvent });
            Log.Info($"Objetos únicos: pantalla del corazón ({fsmEvent}) en {behaviour.gameObject.scene.name}");
            return true;
        }

        return false;
    }

    /// <summary>Apaga en las salas cargadas el objeto del suelo de ese objeto. True si había alguno (misma sala).</summary>
    private static readonly List<CollectableItemPickup> PickupFound = new();

    private bool HidePickups(CollectableItemBasic item) {
        if (PickupItemField == null) {
            return false;
        }

        var found = false;
        foreach (var pickup in RoomIndex.ActiveNow(PickupFound)) {
            if (pickup == null || !ReferenceEquals(PickupItemField.GetValue(pickup), item)) {
                continue;
            }

            pickup.gameObject.SetActive(false);
            found = true;
            Hidden++;
            Log.Info($"Objetos únicos: se quita {item.name} del suelo de {pickup.gameObject.scene.name}");
        }

        return found;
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
