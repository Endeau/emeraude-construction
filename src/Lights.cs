// Lumières au charbon, qu'on peut éteindre.
//
// Les torches, appliques, braseros et lanternes sont des Fireplace : chacune a son combustible (m_fuelItem : résine,
// guck, charbon…) et un état allumé/éteint dans le ZDO (ZDOVars.s_state, 1 = allumée, 2 = éteinte). Le jeu sait déjà
// éteindre (RPC_ToggleOn) et, éteinte, une lumière ne consomme rien : UpdateFireplace avance l'heure de dernière mise à
// jour sans retirer de combustible, donc rien n'est rattrapé au rallumage. Seules quelques pièces le proposent
// (m_canTurnOff). Ici, toutes les lumières du marteau prennent du charbon, et une touche (Q) éteint ou rallume tous
// les feux du marteau, feux de camp et âtres compris.
//
// « Lumière » = pièce du marteau avec un Fireplace à combustible, sauf les feux de cuisine et de chauffage de la liste
// Exclude (feu de camp, âtre…), qui gardent leur bois. Le combustible n'est vérifié que chez le joueur qui interagit : chaque joueur doit
// avoir le mod, le serveur n'en a pas besoin.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace EmeraudeConstruction
{
    static class Lights
    {
        const string Coal = "Coal";
        const int On = 1;
        const int Off = 2;

        static HashSet<string> lightPieces;
        static HashSet<string> firePieces;
        static ItemDrop coal;

        internal static bool IsLight(Fireplace fire)
        {
            if (fire.m_infiniteFuel || ObjectDB.instance == null) return false;
            if (lightPieces == null && !Load()) return false;
            return lightPieces.Contains(Utils.GetPrefabName(fire.gameObject));
        }

        internal static bool CanToggle(Fireplace fire)
        {
            if (fire.m_infiniteFuel || ObjectDB.instance == null) return false;
            if (firePieces == null && !Load()) return false;
            return firePieces.Contains(Utils.GetPrefabName(fire.gameObject));
        }

        static bool Load()
        {
            var hammer = ObjectDB.instance.GetItemPrefab("Hammer")?.GetComponent<ItemDrop>();
            coal = ObjectDB.instance.GetItemPrefab(Coal)?.GetComponent<ItemDrop>();
            var pieces = hammer?.m_itemData.m_shared.m_buildPieces?.m_pieces;
            if (pieces == null || coal == null) return false;
            var exclude = new HashSet<string>(Plugin.LightExclude.Value.Split(',').Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
            firePieces = new HashSet<string>(pieces
                .Where(p => p != null && p.GetComponent<Fireplace>() is Fireplace f && !f.m_infiniteFuel && f.m_fuelItem != null)
                .Select(p => p.name));
            lightPieces = new HashSet<string>(firePieces.Where(n => !exclude.Contains(n)));
            Plugin.Log.LogInfo($"Lumières au charbon : {string.Join(", ", lightPieces.OrderBy(n => n))}");
            return true;
        }

        internal static void UseCoal(Fireplace fire)
        {
            if (Plugin.LightsUseCoal.Value && IsLight(fire)) fire.m_fuelItem = coal;
        }

        internal static bool IsOff(ZNetView view) => view.GetZDO().GetInt(ZDOVars.s_state, On) == Off;
    }

    [HarmonyPatch(typeof(Fireplace), "Awake")]
    static class LightFuelPatch
    {
        static void Prefix(Fireplace __instance) => Lights.UseCoal(__instance);
    }

    // Touche dédiée (Q par défaut) en visant un feu : l'éteindre ou le rallumer. E garde son rôle (remettre du
    // combustible) et ne passe pas par Fireplace.Interact, que CraftFromContainers et ValheimPlus patchent aussi.
    [HarmonyPatch(typeof(Player), "Update")]
    static class LightTogglePatch
    {
        static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer || __instance.InPlaceMode() || !Plugin.ToggleKey.Value.IsDown()) return;
            if (Console.IsVisible() || TextInput.IsVisible() || InventoryGui.IsVisible() || Menu.IsVisible() ||
                (Chat.instance != null && Chat.instance.HasFocus())) return;
            var fire = __instance.GetHoverObject()?.GetComponentInParent<Fireplace>();
            var view = fire?.GetComponent<ZNetView>();
            if (fire == null || view == null || !view.IsValid() || !Lights.CanToggle(fire)) return;
            if (!view.HasOwner()) view.ClaimOwnership();
            view.InvokeRPC("RPC_ToggleOn");
        }
    }

    [HarmonyPatch(typeof(Fireplace), nameof(Fireplace.UseItem))]
    // Le charbon se met dans tous les feux du marteau : les lumières n'acceptent que lui, les feux de camp, âtres et feux
    // de joie le prennent en plus de leur bois (depuis la barre d'objets ; E remet toujours du bois).
    static class LightUseItemPatch
    {
        static bool Prefix(Fireplace __instance, Humanoid user, ItemDrop.ItemData item, ZNetView ___m_nview, ref bool __result)
        {
            Lights.UseCoal(__instance);
            if (!__instance.m_canRefill || item?.m_dropPrefab == null || item.m_dropPrefab.name != "Coal" ||
                !___m_nview.IsValid() || !Lights.CanToggle(__instance)) return true;
            string name = item.m_shared.m_name;
            if (!___m_nview.HasOwner()) ___m_nview.ClaimOwnership();
            if (Mathf.CeilToInt(___m_nview.GetZDO().GetFloat(ZDOVars.s_fuel)) >= __instance.m_maxFuel)
                user.Message(MessageHud.MessageType.Center, Localization.instance.Localize("$msg_cantaddmore", name));
            else
            {
                user.Message(MessageHud.MessageType.Center, Localization.instance.Localize("$msg_fireadding", name));
                user.GetInventory().RemoveItem(item, 1);
                ___m_nview.InvokeRPC("RPC_AddFuel");
            }
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Fireplace), nameof(Fireplace.GetHoverText))]
    static class LightHoverPatch
    {
        static void Prefix(Fireplace __instance) => Lights.UseCoal(__instance);

        static void Postfix(Fireplace __instance, ZNetView ___m_nview, ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || !___m_nview.IsValid() || !Lights.CanToggle(__instance)) return;
            string key = Plugin.ToggleKey.Value.ToString();
            __result += Lights.IsOff(___m_nview)
                ? $"\n<color=#9a9a9a>Éteint</color>\n[<color=yellow><b>{key}</b></color>] Allumer"
                : $"\n[<color=yellow><b>{key}</b></color>] Éteindre";
        }
    }
}
