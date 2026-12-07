using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo que se compra para el mundo (mapas que mueven al cartógrafo, muebles y colores de Bellhart) queda comprado para
/// todos. La tienda solo mira qué queda al abrirse: si un compañero compraba lo mismo mientras aquí estaba abierta, se
/// podía pagar otra vez. Antes de cobrar, el juego pregunta si se puede comprar (<c>ShopMenuStock.CanBuy</c>): ahora
/// dice que no si ese artículo ya está comprado. Lo de cada personaje no cambia (un compañero no lo compra por él).
/// </summary>
internal static class ShopSold {
    private static readonly FieldInfo StockField = AccessTools.Field(typeof(ShopMenuStock), "availableStock");
    private static float _noticeAt = float.NegativeInfinity;

    public static void Install(Harmony harmony) {
        var method = AccessTools.Method(typeof(ShopMenuStock), nameof(ShopMenuStock.CanBuy), new[] { typeof(int) });
        if (method == null || StockField == null) {
            Log.Warn("Tiendas: no está ShopMenuStock.CanBuy; con la tienda abierta se podría pagar lo que ya compró un compañero");
            return;
        }

        harmony.Patch(method, postfix: new HarmonyMethod(typeof(ShopSold), nameof(CanBuyPostfix)));
    }

    private static void CanBuyPostfix(ShopMenuStock __instance, int itemNum, ref bool __result) {
        if (!__result || CoopRunner.Instance?.Session == null) {
            return;
        }

        try {
            if (StockField.GetValue(__instance) is not List<ShopItemStats> stock || itemNum < 0 || itemNum >= stock.Count ||
                stock[itemNum] == null || stock[itemNum].Item is not { } item || !item.IsPurchased) {
                return;
            }

            __result = false;
            Log.Info($"Tienda: «{item.name}» ya está comprado (lo compró un compañero con la tienda abierta); no se cobra");
            if (Time.unscaledTime - _noticeAt > 3f) {
                _noticeAt = Time.unscaledTime;
                Notice.Info(Lang.T("Un compañero ya lo compró", "A partner already bought it"), 4f);
            }
        } catch (Exception e) {
            Log.Warn($"Tiendas: no se pudo mirar si ya estaba comprado ({e.GetType().Name}: {e.Message})");
        }
    }
}
