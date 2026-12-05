using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Las misiones son del grupo (decisión del 02/12): uno las entrega y cada uno recibe la recompensa. El juego da la
/// recompensa a quien entrega (el tablón en C#, las NPC con su FSM: <c>GetQuestReward</c> + <c>SavedItemGet</c>) y marca la
/// misión con <c>FullQuestBase.TryEndQuest</c>, que es por donde pasan todas. Al terminar una misión en un PC se avisa a
/// todos y cada uno recibe en su PC la recompensa de esa misión (<c>RewardItem</c> × <c>RewardCount</c>), salvo que ya no
/// pueda tener más (una herramienta o un objeto único que ya tiene). Lo que gasta la entrega (objetos, rosarios) sale solo
/// del inventario de quien entrega, como en el juego.
/// </summary>
internal sealed class QuestRewardSync {
    /// <summary>Un jugador terminó una misión (jugador → todos): su nombre.</summary>
    public const MessageType Message = (MessageType) 117;

    private const int MaxNameBytes = 128;

    private static QuestRewardSync _active;
    private static bool _applying;
    private static PropertyInfo _rewardItem;
    private static PropertyInfo _rewardCount;
    private static PropertyInfo _isCompleted;
    private static MethodInfo _getMany;
    private static MethodInfo _getOne;
    private static PropertyInfo _canGetMore;

    private GameSession _session;
    private readonly List<string> _pending = new();
    private int _given;

    static QuestRewardSync() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var end = AccessTools.Method(typeof(FullQuestBase), "TryEndQuest");
        _rewardItem = AccessTools.Property(typeof(FullQuestBase), "RewardItem");
        _rewardCount = AccessTools.Property(typeof(FullQuestBase), "RewardCount");
        _isCompleted = AccessTools.Property(typeof(FullQuestBase), "IsCompleted");
        _getMany = AccessTools.Method(typeof(SavedItem), "Get", new[] { typeof(int), typeof(bool) });
        _getOne = AccessTools.Method(typeof(SavedItem), "Get", new[] { typeof(bool) });
        _canGetMore = AccessTools.Property(typeof(SavedItem), "CanGetMore") is { } property ? property : null;
        if (end == null || _rewardItem == null) {
            Log.Warn("Recompensas de misión: no se encontró FullQuestBase.TryEndQuest o RewardItem; solo la recibe quien entrega");
            return;
        }

        harmony.Patch(end, prefix: new HarmonyMethod(typeof(QuestRewardSync), nameof(EndPrefix)),
            postfix: new HarmonyMethod(typeof(QuestRewardSync), nameof(EndPostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _pending.Clear();
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        _pending.Clear();
    }

    private static bool IsCompleted(FullQuestBase quest) {
        try {
            return _isCompleted?.GetValue(quest) is true;
        } catch (Exception) {
            return false;
        }
    }

    private static void EndPrefix(FullQuestBase __instance, out bool __state) => __state = __instance != null && IsCompleted(__instance);

    /// <summary>Si la misión pasó a terminada aquí (y no la terminó el mod), se avisa a los demás.</summary>
    private static void EndPostfix(FullQuestBase __instance, bool __state) {
        var sync = _active;
        if (sync == null || _applying || __instance == null || __state || sync._session == null || !sync._session.CanSend) {
            return;
        }

        try {
            if (_isCompleted != null && !IsCompleted(__instance)) {
                return;
            }

            var name = __instance.name;
            if (string.IsNullOrEmpty(name) || System.Text.Encoding.UTF8.GetByteCount(name) > MaxNameBytes) {
                return;
            }

            var writer = sync._session.Begin(Message);
            writer.WriteString(name);
            sync._session.End();
            Log.Info($"Misión «{name}» terminada aquí: cada uno recibe su recompensa");
        } catch (Exception e) {
            Log.Warn($"Recompensas de misión: al avisar: {e.GetType().Name}: {e.Message}");
        }
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var name = reader.ReadString(MaxNameBytes);
        if (from == null || from.IsLocal || string.IsNullOrEmpty(name) || _pending.Count >= 32) {
            return;
        }

        _pending.Add(name);
    }

    /// <summary>Cada frame: las recompensas pendientes, cuando Hornet está en una sala y con el mando.</summary>
    public void Update() {
        if (_pending.Count == 0) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || gm.IsInSceneTransition || !hero.acceptingInput) {
            return;
        }

        var name = _pending[0];
        _pending.RemoveAt(0);
        Give(name);
    }

    private void Give(string name) {
        FullQuestBase quest = null;
        foreach (var found in Resources.FindObjectsOfTypeAll<FullQuestBase>()) {
            if (found != null && found.name == name) {
                quest = found;
                break;
            }
        }

        if (quest == null) {
            Log.Warn($"Recompensa de la misión «{name}»: no se encontró la misión");
            return;
        }

        _applying = true;
        try {
            if (_rewardItem.GetValue(quest) is not SavedItem item) {
                Log.Info($"La misión «{name}» no tiene recompensa de objeto: nada que dar aquí");
                return;
            }

            if (_canGetMore?.GetValue(item) is false) {
                Log.Info($"Recompensa de «{name}» ({item.name}): ya la tienes (no se puede tener más)");
                return;
            }

            var count = _rewardCount?.GetValue(quest) is int amount ? Math.Max(1, amount) : 1;
            if (_getMany != null) {
                _getMany.Invoke(item, new object[] { count, true });
            } else if (_getOne != null) {
                for (var i = 0; i < count; i++) {
                    _getOne.Invoke(item, new object[] { true });
                }
            }

            _given++;
            Log.Info($"Recompensa de la misión «{name}» que entregó un compañero: {item.name} × {count}");
            SilksongCoop.UI.Notice.Show(SilksongCoop.UI.Lang.F("Recompensa de «{0}»", "Reward for \"{0}\"", QuestTitle(quest, name)), 4f);
        } catch (Exception e) {
            Log.Warn($"Recompensa de la misión «{name}»: {e.GetType().Name}: {e.Message}");
        } finally {
            _applying = false;
        }
    }

    private static string QuestTitle(FullQuestBase quest, string fallback) {
        try {
            var display = AccessTools.Property(quest.GetType(), "DisplayName")?.GetValue(quest);
            var text = display?.ToString();
            return string.IsNullOrEmpty(text) ? fallback : text;
        } catch (Exception) {
            return fallback;
        }
    }

    public string Describe() => $"recompensas[dadas={_given} pendientes={_pending.Count}]";
}
