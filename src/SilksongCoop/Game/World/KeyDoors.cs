using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Events;

namespace SilksongCoop.Game.World;

/// <summary>
/// Puertas y cerraduras que gastan un objeto (<c>ItemReceptacle</c>: la casa de Bellhart, la campana de buceo, el
/// santuario del Arquitecto, las máquinas de llave de la Ciudadela...), como <c>KeyDoors</c> en HK.
/// <list type="bullet">
/// <item>Quien la abre la ve abrirse; el dato del mundo llega a todos, pero la puerta de la sala solo se movía en su PC. Ahora
/// la apertura se repite en los PC que tienen la sala cargada: la animación de la cerradura y de la puerta, sin diálogo, sin
/// tocar a la Hornet de ese PC y sin gastar nada allí.</item>
/// <item>El objeto se gasta a todos (decidido por el usuario el 02/12/2026): si no, cada uno conservaba su llave con la puerta
/// ya abierta. Lo lleva el anfitrión en el mundo (<c>keys.json</c>): cuántos de cada objeto se gastaron y cuántos pagó cada
/// personaje. A quien no lo tiene le queda debido y el siguiente que consiga se gasta solo. Un personaje nuevo en el mundo
/// empieza al día: no paga lo que se abrió antes de llegar.</item>
/// </list>
/// </summary>
internal sealed class KeyDoors {
    /// <summary>Un jugador abrió una cerradura (jugador → host → todos): sala, ruta del objeto, objeto gastado y cuántos.</summary>
    public const MessageType Opened = (MessageType) 84;

    /// <summary>Lo que debe un jugador de un objeto (host → jugador).</summary>
    public const MessageType Debt = (MessageType) 85;

    /// <summary>Lo que pagó un jugador de lo que debía (jugador → host).</summary>
    public const MessageType Paid = (MessageType) 86;

    private const string LedgerName = "keys";

    /// <summary>
    /// Marca de un mensaje de deuda que en realidad es una devolución. Los PC antiguos no la entienden: ven un objeto
    /// desconocido, lo avisan en su registro y no hacen nada.
    /// </summary>
    private const char RefundPrefix = '+';
    private const float ReconcileSeconds = 2f;
    private const float DebtResendSeconds = 10f;
    private const int MaxCount = 99;

    /// <summary>
    /// Lo máximo que pide una cerradura de un objeto (las de las escenas piden 1 o unos pocos; con margen). Un aviso de
    /// apertura con más es falso: el anfitrión lo ignora.
    /// </summary>
    private const int MaxOpenCount = 20;

    /// <summary>Cerraduras abiertas que se apuntan en el libro como mucho (más de las que tiene el juego).</summary>
    private const int MaxOpenedLocks = 2000;
    private const float WatchDelay = 0.5f;

    private static readonly FieldInfo IsActivatedField = AccessTools.Field(typeof(ItemReceptacle), "isActivated");
    private static readonly FieldInfo YesNoOpenedField = AccessTools.Field(typeof(ItemReceptacle), "yesNoOpened");
    private static readonly FieldInfo RequiredItemField = AccessTools.Field(typeof(ItemReceptacle), "requiredItem");
    private static readonly FieldInfo RequiredCountField = AccessTools.Field(typeof(ItemReceptacle), "requiredItemCount");
    private static readonly FieldInfo UnlockField = AccessTools.Field(typeof(ItemReceptacle), "unlock");
    private static readonly FieldInfo PreUnlockField = AccessTools.Field(typeof(ItemReceptacle), "onPreUnlock");
    private static readonly FieldInfo OnUnlockField = AccessTools.Field(typeof(ItemReceptacle), "onUnlock");
    private static readonly FieldInfo OnUnlockEffectField = AccessTools.Field(typeof(ItemReceptacle), "onUnlockEffect");
    private static readonly FieldInfo AnimatorField = AccessTools.Field(typeof(ItemReceptacle), "animator");
    private static readonly int UnlockAnim = Animator.StringToHash("Unlock");
    private static readonly FieldInfo UnlockedEventField = AccessTools.Field(typeof(ItemReceptacle), "Unlocked");
    private static readonly MethodInfo DeactivateMethod = AccessTools.Method(typeof(ItemReceptacle), "Deactivate", new[] { typeof(bool) });

    private GameSession _session;
    private WorldSync _world;
    private string _scene = string.Empty;
    private readonly List<(ItemReceptacle Receptacle, Action Handler)> _watched = new();
    private bool _replaying;

    /// <summary>Cerraduras que abrió un compañero mientras aquí estaba abierto su «¿usar…?»: se abren al cerrarse el cuadro.</summary>
    private readonly List<(string Path, string Who)> _waitingReplays = new();

    /// <summary>
    /// Cuándo se cerró el cuadro para abrir lo que esperaba. Se deja pasar un segundo: el «No» del juego (que vuelve a
    /// permitir usar la cerradura) llega al acabar la animación de cierre, y abrirla antes dejaba la cerradura usable.
    /// </summary>
    private float _replayAt = float.MaxValue;

    private const float ReplayAfterPromptSeconds = 1f;
    private float _watchAt = float.MaxValue;
    private float _nextReconcile;

    // ---- Host: el libro de lo gastado ----
    private JObject _ledger;
    private string _ledgerWorld;
    private readonly Dictionary<(ushort, string), float> _debtSentAt = new();

    /// <summary>Jugadores de los que ya se registró un aviso de apertura inválido (una vez por jugador y sesión).</summary>
    private readonly HashSet<ushort> _rejectedFrom = new();

    static KeyDoors() {
        MessageRoutes.Register(Opened, Route.Server, reliable: true);
        MessageRoutes.Register(Debt, Route.Server, reliable: true);
        MessageRoutes.Register(Paid, Route.Server, reliable: true);
        RoomIndex.Track<ItemReceptacle>();
    }

    public void Attach(GameSession session, WorldSync world) {
        _session = session;
        _world = world;
        _scene = string.Empty;
        _ledger = null;
        _ledgerWorld = null;
        _debtSentAt.Clear();
        _rejectedFrom.Clear();
        session.On(Opened, OnOpened);
        session.On(Debt, OnDebt);
        session.On(Paid, OnPaid);
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Opened, null);
            _session.On(Debt, null);
            _session.On(Paid, null);
        }

        Unwatch();
        _session = null;
        _world = null;
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (scene != _scene) {
            Unwatch();
            _waitingReplays.Clear();
            _scene = scene;
            // Medio segundo después de cargar: cada cerradura ya miró en su Start si estaba abierta
            _watchAt = scene.Length > 0 ? Time.unscaledTime + WatchDelay : float.MaxValue;
        }

        if (Time.unscaledTime >= _watchAt && RoomWork.TryClaim()) {
            _watchAt = float.MaxValue;
            Watch();
        }

        if (_waitingReplays.Count > 0 && !YesNoPrompt.IsOpen() && Time.unscaledTime >= _replayAt) {
            _replayAt = float.MaxValue;
            var waiting = _waitingReplays.ToArray();
            _waitingReplays.Clear();
            foreach (var (path, who) in waiting) {
                Replay(path, who);
            }
        }

        if (_session != null && _session.IsHost && Time.unscaledTime >= _nextReconcile) {
            _nextReconcile = Time.unscaledTime + ReconcileSeconds;
            Reconcile();
        }
    }

    // =====================================================================================================
    // Abrir aquí
    // =====================================================================================================

    private void Watch() {
        foreach (var receptacle in RoomIndex.All<ItemReceptacle>()) {
            if (receptacle == null) {
                continue;
            }

            var scene = receptacle.gameObject.scene;
            if (!scene.IsValid() || scene.name == "DontDestroyOnLoad" || Coop.IsMirrorCopy(receptacle.transform)) {
                continue;
            }

            var target = receptacle;
            Action handler = () => OnLocalUnlocked(target);
            receptacle.Unlocked += handler;
            _watched.Add((receptacle, handler));
            var item = RequiredItemField?.GetValue(receptacle) as CollectableItem;
            Log.Info($"Cerradura en {_scene}: {PathOf(receptacle.transform)} " +
                     $"({(IsActivatedField?.GetValue(receptacle) is true ? "abierta" : "cerrada")}, pide " +
                     $"{(item != null ? $"{RequiredCountField?.GetValue(receptacle)} × {item.name}" : "nada")})");
        }
    }

    private void Unwatch() {
        foreach (var (receptacle, handler) in _watched) {
            if (receptacle != null) {
                receptacle.Unlocked -= handler;
            }
        }

        _watched.Clear();
    }

    /// <summary>Hornet abrió esta cerradura en este PC: se avisa (y el host apunta lo gastado).</summary>
    private void OnLocalUnlocked(ItemReceptacle receptacle) {
        if (_replaying || _session == null || !_session.CanSend) {
            return;
        }

        var item = RequiredItemField?.GetValue(receptacle) as CollectableItem;
        var count = item == null ? 0 : Mathf.Clamp(RequiredCountField?.GetValue(receptacle) is int n ? n : 1, 0, MaxCount);
        var path = PathOf(receptacle.transform);
        var itemName = item != null ? item.name : string.Empty;
        Log.Info($"Cerradura abierta aquí: {_scene}/{path} con {(item != null ? $"{count} × {itemName}" : "nada")}");

        if (_session.IsHost) {
            // Si un jugador ya había abierto esta cerradura (los dos a la vez), no se apunta otro gasto: la llave del
            // anfitrión, que llegó segundo, paga lo que él ya debía por esa apertura, y solo lo que sobre se devuelve
            if (EnsureLedger() && !MarkOpened(_scene, path)) {
                var excess = SettleSecond(_session.LocalId, itemName, count);
                Log.Info($"Cerradura {_scene}/{path}: ya la había abierto otro jugador; la llave de aquí paga lo debido" +
                         (excess > 0 ? $" y se devuelven {excess}" : string.Empty));
                if (excess > 0) {
                    GiveBack(itemName, excess);
                }

                return;
            }

            Record(_session.LocalId, itemName, count);
            Relay(_session.LocalId, _scene, path, itemName, count, null);
            return;
        }

        var writer = _session.Begin(Opened);
        Write(writer, _session.LocalId, _scene, path, itemName, count);
        _session.End();
    }

    private static void Write(PacketWriter writer, ushort origin, string scene, string path, string item, int count) {
        writer.WriteUShort(origin);
        writer.WriteString(scene);
        writer.WriteString(path);
        writer.WriteString(item);
        writer.WriteByte((byte) count);
    }

    private void Relay(ushort origin, string scene, string path, string item, int count, SessionPlayer except) {
        foreach (var player in _session.Players) {
            if (player.IsLocal || player == except) {
                continue;
            }

            var writer = _session.BeginTo(player, Opened);
            Write(writer, origin, scene, path, item, count);
            _session.EndTo();
        }
    }

    // =====================================================================================================
    // Abierta en otro PC
    // =====================================================================================================

    private void OnOpened(SessionPlayer from, PacketReader reader) {
        var origin = reader.ReadUShort();
        var scene = reader.ReadString();
        var path = reader.ReadString(512);
        var item = reader.ReadString();
        var count = reader.ReadByte();
        if (from == null || from.IsLocal || count > MaxCount || scene.Length == 0 || path.Length == 0) {
            return;
        }

        if (_session.IsHost) {
            // Lo que llega de un jugador se valida antes de gastarlo a todos: sala suya, cerradura aún cerrada, cantidad y
            // objeto posibles
            if (!ValidOpened(from, scene, path, item, count, out var duplicate)) {
                if (duplicate && item.Length > 0 && count > 0) {
                    // Dos abrieron la misma cerradura a la vez: el segundo ya gastó su llave en su PC. Esa llave paga lo que
                    // él ya debía por la apertura del primero (cada uno paga la suya) y solo lo que sobre se le devuelve. Así
                    // no se le devuelve para cobrársela otra vez unos segundos después
                    var excess = SettleSecond(from.Id, item, count);
                    Log.Info($"Cerradura {scene}/{path}: el jugador {from.Id} llegó segundo; su llave paga lo debido" +
                             (excess > 0 ? $" y se le devuelven {excess} × {item}" : string.Empty));
                    if (excess > 0) {
                        SendRefund(from, item, excess);
                    }
                }

                return;
            }

            // Quién la abrió lo pone el host
            origin = from.Id;
            Record(origin, item, count);
            Relay(origin, scene, path, item, count, from);
        }

        var who = _session.TryGetPlayer(origin, out var opener) ? opener.Name : Lang.T("Un compañero", "A partner");
        if (item.Length > 0 && count > 0) {
            Notice.Info(Lang.F("{0} abrió una cerradura: lo que gastó se gasta también para ti",
                "{0} opened a lock: what they used is used up for you too", who), 5f);
        }

        if (scene == _scene) {
            Replay(path, who);
        }
    }

    /// <summary>Host: si el aviso de apertura de un jugador es creíble. Si no, se ignora (se registra una vez por jugador).</summary>
    private bool ValidOpened(SessionPlayer from, string scene, string path, string item, int count, out bool duplicate) {
        duplicate = false;
        string reason = null;
        if (from.Scene != scene) {
            reason = "la cerradura es de otra sala que la suya";
        } else if (count > MaxOpenCount) {
            reason = $"pide {count} objetos, más de lo posible";
        } else if (item.Length > 0 && CollectableItemManager.GetItemByName(item) == null) {
            reason = "el objeto no existe";
        } else if (!EnsureLedger()) {
            return true;
        } else if (!MarkOpened(scene, path)) {
            reason = "esa cerradura ya estaba abierta";
            duplicate = true;
        }

        if (reason == null) {
            return true;
        }

        if (_rejectedFrom.Add(from.Id)) {
            Log.Warn($"El jugador {from.Id} avisó de una cerradura abierta ({scene}/{path}) que se ignora: {reason}");
        }

        return false;
    }

    /// <summary>Apunta una cerradura como abierta en el libro del mundo; false si ya lo estaba (o el libro está lleno).</summary>
    private bool MarkOpened(string scene, string path) {
        var opened = (JObject) (_ledger["opened"] ??= new JObject());
        var id = scene + "|" + path;
        if (opened.ContainsKey(id) || opened.Count >= MaxOpenedLocks) {
            return false;
        }

        opened[id] = true;
        SaveLedger();
        return true;
    }

    /// <summary>La misma cerradura en esta sala se abre como en el otro PC, sin diálogo ni gasto.</summary>
    private void Replay(string path, string who) {
        ItemReceptacle receptacle = null;
        foreach (var (watched, _) in _watched) {
            if (watched != null && PathOf(watched.transform) == path) {
                receptacle = watched;
                break;
            }
        }

        if (receptacle == null) {
            Log.Warn($"Cerradura abierta por {who} en {_scene}/{path}: no está en esta sala");
            return;
        }

        if (IsActivatedField?.GetValue(receptacle) is true) {
            return;
        }

        // El jugador de aquí tiene abierto el «¿usar…?» de esta misma cerradura: con un «Sí» gastaría su objeto en una
        // puerta ya abierta. Se cierra como un «No» y se abre cuando el cuadro termina de cerrarse
        if (YesNoOpenedField?.GetValue(receptacle) is true && YesNoPrompt.IsOpen()) {
            YesNoPrompt.CloseAsNo($"Cerradura {_scene}/{path}");
            _replayAt = Time.unscaledTime + ReplayAfterPromptSeconds;
            if (!_waitingReplays.Contains((path, who))) {
                _waitingReplays.Add((path, who));
            }

            return;
        }

        Log.Info($"Cerradura {_scene}/{path}: la abrió {who}, se abre también aquí");
        _replaying = true;
        try {
            IsActivatedField?.SetValue(receptacle, true);
            Step(receptacle, "apagar", () => DeactivateMethod?.Invoke(receptacle, new object[] { false }));
            Step(receptacle, "efecto", () => (OnUnlockEffectField?.GetValue(receptacle) as UnityEvent)?.Invoke());
            Step(receptacle, "animación", () => {
                // El juego deja su Animator apagado en el primer fotograma de «Unlock» y lo enciende al abrirla
                var animator = AnimatorField?.GetValue(receptacle) as Animator ?? receptacle.GetComponent<Animator>();
                if (animator != null) {
                    animator.enabled = true;
                    animator.Play(UnlockAnim, 0, 0f);
                }
            });
            Step(receptacle, "antes de abrir", () => (PreUnlockField?.GetValue(receptacle) as UnityEvent)?.Invoke());
            Step(receptacle, "al abrir", () => (OnUnlockField?.GetValue(receptacle) as UnityEvent)?.Invoke());
            Step(receptacle, "puerta", () => (UnlockField?.GetValue(receptacle) as UnlockablePropBase)?.Open());
            // Lo que espera a la cerradura (los ascensores con llave se desbloquean con su evento)
            Step(receptacle, "aviso", () => (UnlockedEventField?.GetValue(receptacle) as Action)?.Invoke());
        } finally {
            _replaying = false;
        }
    }

    private static void Step(ItemReceptacle receptacle, string what, Action action) {
        try {
            action();
        } catch (Exception e) {
            Log.Warn($"Cerradura {receptacle.name}: falló «{what}» al abrirla como en otro PC: {e.GetType().Name}: {e.Message}");
        }
    }

    private static string PathOf(Transform transform) {
        var parts = new List<string>();
        for (var t = transform; t != null; t = t.parent) {
            parts.Add(t.name);
        }

        parts.Reverse();
        return string.Join("/", parts);
    }

    // =====================================================================================================
    // Lo gastado: el host lleva la cuenta, cada uno paga lo suyo
    // =====================================================================================================

    private string KeyOf(ushort playerId) {
        if (playerId == _session.LocalId) {
            return Settings.Current.PlayerKey;
        }

        return _world != null && _world.TryGetKey(playerId, out var key) ? key : null;
    }

    private bool EnsureLedger() {
        var world = CoopSaves.ActiveWorld;
        if (!CoopSaves.IsHostWorld || world == null || string.IsNullOrEmpty(world.Id)) {
            return false;
        }

        if (_ledger != null && _ledgerWorld == world.Id) {
            return true;
        }

        _ledger = WorldStore.LoadExtra(world.Id, LedgerName) ?? new JObject();
        _ledger["spent"] ??= new JObject();
        _ledger["paid"] ??= new JObject();
        _ledgerWorld = world.Id;
        return true;
    }

    private JObject Spent => (JObject) _ledger["spent"];

    /// <summary>Lo pagado por un personaje; si es la primera vez, empieza al día (no paga lo de antes de llegar).</summary>
    private JObject PaidBy(string key) {
        var paid = (JObject) _ledger["paid"];
        if (paid[key] is JObject existing) {
            return existing;
        }

        var fresh = (JObject) Spent.DeepClone();
        paid[key] = fresh;
        SaveLedger();
        return fresh;
    }

    private void SaveLedger() {
        try {
            WorldStore.SaveExtra(_ledgerWorld, LedgerName, _ledger);
        } catch (Exception e) {
            Log.Warn($"No se pudo guardar lo gastado en cerraduras: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Host: quien abrió segundo una cerradura ya abierta gastó <paramref name="count"/> en su PC. Eso cuenta como pago de
    /// lo que debe de ese objeto; devuelve lo que sobra (todo si no debía nada o no tiene cuenta).
    /// </summary>
    private int SettleSecond(ushort playerId, string item, int count) {
        if (count <= 0 || KeyOf(playerId) is not { } key) {
            return Math.Max(count, 0);
        }

        var paid = PaidBy(key);
        var owed = (Spent.Value<int?>(item) ?? 0) - (paid.Value<int?>(item) ?? 0);
        var used = Mathf.Clamp(owed, 0, count);
        if (used > 0) {
            paid[item] = (paid.Value<int?>(item) ?? 0) + used;
            _debtSentAt.Remove((playerId, item));
            SaveLedger();
        }

        return count - used;
    }

    private void Record(ushort openerId, string item, int count) {
        if (item.Length == 0 || count <= 0 || !EnsureLedger()) {
            return;
        }

        // Los que están en la partida tienen su cuenta antes de apuntar el gasto: si no, al crearse después empezarían al
        // día con este gasto ya incluido y no pagarían su llave
        foreach (var player in _session.Players) {
            if (KeyOf(player.Id) is { } connected) {
                PaidBy(connected);
            }
        }

        var key = KeyOf(openerId);
        var paid = key != null ? PaidBy(key) : null;
        Spent[item] = (Spent.Value<int?>(item) ?? 0) + count;
        if (paid != null) {
            // Quien abre ya lo gastó en su PC
            paid[item] = (paid.Value<int?>(item) ?? 0) + count;
        }

        SaveLedger();
        Log.Info($"Gastado en el mundo: {count} × {item} (total {Spent.Value<int>(item)})");
        _nextReconcile = 0f;
    }

    /// <summary>Host: a cada jugador conectado se le pide lo que debe (y el host paga lo suyo).</summary>
    private void Reconcile() {
        if (!EnsureLedger() || Spent.Count == 0) {
            return;
        }

        foreach (var player in _session.Players) {
            var key = KeyOf(player.Id);
            if (key == null) {
                continue;
            }

            var paid = PaidBy(key);
            foreach (var entry in Spent) {
                var owed = (int) entry.Value - (paid.Value<int?>(entry.Key) ?? 0);
                if (owed <= 0) {
                    continue;
                }

                if (player.IsLocal) {
                    var taken = TakeUpTo(entry.Key, owed);
                    if (taken > 0) {
                        paid[entry.Key] = (paid.Value<int?>(entry.Key) ?? 0) + taken;
                        SaveLedger();
                    }

                    continue;
                }

                var sentKey = (player.Id, entry.Key);
                if (_debtSentAt.TryGetValue(sentKey, out var at) && Time.unscaledTime - at < DebtResendSeconds) {
                    continue;
                }

                _debtSentAt[sentKey] = Time.unscaledTime;
                var writer = _session.BeginTo(player, Debt);
                writer.WriteString(entry.Key);
                writer.WriteByte((byte) Mathf.Min(owed, MaxCount));
                _session.EndTo();
            }
        }
    }

    private void OnDebt(SessionPlayer from, PacketReader reader) {
        var item = reader.ReadString();
        var owed = reader.ReadByte();
        if (_session.IsHost || item.Length == 0 || owed == 0 || owed > MaxCount) {
            return;
        }

        // Una devolución (el mismo mensaje con el nombre marcado): la cerradura ya la había abierto otro y esta llave sobra
        if (item[0] == RefundPrefix) {
            GiveBack(item.Substring(1), owed);
            return;
        }

        var taken = TakeUpTo(item, owed);
        if (taken <= 0) {
            return;
        }

        var writer = _session.Begin(Paid);
        writer.WriteString(item);
        writer.WriteByte((byte) taken);
        _session.End();
    }

    private void OnPaid(SessionPlayer from, PacketReader reader) {
        var item = reader.ReadString();
        var taken = reader.ReadByte();
        if (!_session.IsHost || from == null || !EnsureLedger() || KeyOf(from.Id) is not { } key) {
            return;
        }

        var paid = PaidBy(key);
        var owed = (Spent.Value<int?>(item) ?? 0) - (paid.Value<int?>(item) ?? 0);
        if (taken == 0) {
            return;
        }

        if (taken > owed) {
            // Dos deudas del mismo objeto en vuelo (la deuda se repite cada pocos segundos): el jugador pagó de más. Se
            // acepta lo debido y se le devuelve el resto, que si no se perdía
            var excess = taken - Math.Max(owed, 0);
            Log.Warn($"El jugador {from.Id} pagó {taken} × {item}, pero debía {owed}: se le devuelven {excess}");
            SendRefund(from, item, excess);
            taken = (byte) Math.Max(owed, 0);
            if (taken == 0) {
                return;
            }
        }

        paid[item] = (paid.Value<int?>(item) ?? 0) + taken;
        _debtSentAt.Remove((from.Id, item));
        SaveLedger();
        Log.Info($"El jugador {from.Id} pagó {taken} × {item} gastado en el mundo");
    }

    /// <summary>Host: devuelve a un jugador llaves que gastó de más (el mismo mensaje de deuda, con el nombre marcado).</summary>
    private void SendRefund(SessionPlayer to, string item, int count) {
        var writer = _session.BeginTo(to, Debt);
        writer.WriteString(RefundPrefix + item);
        writer.WriteByte((byte) Mathf.Clamp(count, 1, MaxCount));
        _session.EndTo();
    }

    /// <summary>Devuelve al personaje de este PC llaves que gastó de más.</summary>
    private static void GiveBack(string itemName, int count) {
        var item = CollectableItemManager.GetItemByName(itemName);
        if (item == null || count <= 0) {
            Log.Warn($"Devolución de un objeto desconocido o vacío: {itemName} × {count}");
            return;
        }

        item.Collect(count, false);
        Log.Info($"Devuelto aquí lo gastado de más: {count} × {itemName}");
        Notice.Info(Lang.T("Se te devolvió una llave: un compañero abrió esa cerradura antes",
            "Your key was given back: a partner opened that lock first"), 5f);
    }

    /// <summary>Gasta de este personaje hasta <paramref name="owed"/> de ese objeto; devuelve cuántos.</summary>
    private static int TakeUpTo(string itemName, int owed) {
        var item = CollectableItemManager.GetItemByName(itemName);
        if (item == null) {
            Log.Warn($"Objeto gastado en el mundo desconocido: {itemName}");
            return 0;
        }

        var have = item.CollectedAmount;
        var taken = Mathf.Min(have, owed);
        if (taken <= 0) {
            return 0;
        }

        item.Take(taken, false);
        Log.Info($"Gastado aquí lo que se usó en el mundo: {taken} × {itemName} (tenía {have}, debía {owed})");
        Notice.Info(Lang.T("Se gastó tu llave: un compañero ya abrió esa cerradura",
            "Your key was used up: a partner already opened that lock"), 5f);
        return taken;
    }
}
