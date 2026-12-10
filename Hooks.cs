using System.Reflection;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;

namespace ChargeSheet;

/// <summary>One Harmony patch and the game members it needs.</summary>
internal sealed record Hook(string Name, string Wanted, Func<MethodBase?> Find, HarmonyMethod? Prefix = null, HarmonyMethod? Postfix = null,
    Func<string?>? Also = null);

/// <summary>
/// Everything the mod patches, found BY NAME in one place. A by-name lookup that finds nothing fails silently, so Initialize turns a missing member into
/// an "off" part with a log line and ChargeSheetCheck resolves and applies every hook offline.
/// </summary>
internal static class Hooks
{
    internal static readonly Hook[] All =
    [
        new("dialogue lines", "Meitou.Simulation.Dialogue.DialogueSystem.RunEffects(World, Conversation, DialogueNode, CharacterId) (private)",
            Lines.RunEffectsTarget, Postfix: new HarmonyMethod(typeof(Lines), nameof(Lines.AfterEffects)), Also: Lines.Missing),
        new("dialogue words", "Meitou.Simulation.Dialogue.DialogueSystem.Line(World, Conversation, DialogueNode, CharacterId, CharacterId, CharacterId) (private)",
            Lines.WordsTarget, Postfix: new HarmonyMethod(typeof(Lines), nameof(Lines.AfterWords))),
        new("slaver strip keeps the paper", "Meitou.Simulation.Kidnap.CaptiveSystem.Strip(World, Vector3, Inventory, CharacterCold, StolenMark, string[]) (private)",
            StripPatch.Target, Prefix: new HarmonyMethod(typeof(StripPatch), nameof(StripPatch.Prefix)),
            Postfix: new HarmonyMethod(typeof(StripPatch), nameof(StripPatch.Postfix))),
        new("NPC looting skips the paper", "Meitou.Simulation.Carrying.CarrySystem.Take(CharacterCold, CharacterCold, List<ItemInstance>) (private)",
            TakePatch.Target, Prefix: new HarmonyMethod(typeof(TakePatch), nameof(TakePatch.Prefix))),
    ];

    /// <summary>Why a hook cannot be applied in this game, or null when it can.</summary>
    internal static string? Problem(Hook hook)
    {
        try
        {
            if (hook.Find() is null) return $"not in this game: {hook.Wanted}";
            return hook.Also?.Invoke() is { } missing ? $"not in this game: {missing}" : null;
        }
        catch (Exception e)
        {
            // An ambiguous match (a future game with an overload) switches this part off instead of stopping the mod.
            return $"cannot find it in this game ({e.GetType().Name}): {hook.Wanted}";
        }
    }
}

/// <summary>
/// Slaver processing strips every ITEM from the top of the inventory (spec 4.4): the prefix takes the papers out and keeps them, the postfix puts the
/// same items back in the same inventory (in their own places: Strip only takes things out).
/// </summary>
internal static class StripPatch
{
    internal static MethodBase? Target() => AccessTools.Method(typeof(CaptiveSystem), "Strip");

    public static void Prefix(Inventory inv, out List<ItemInstance>? __state)
    {
        __state = null;
        try
        {
            foreach (var item in inv.Items)
                if (item.Record == SheetSystem.Paper) (__state ??= []).Add(item);
            if (__state is not null) foreach (var item in __state) inv.Items.Remove(item);
        }
        catch (Exception e)
        {
            ChargeSheetMod.Fault("slaver strip", e);
        }
    }

    public static void Postfix(Inventory inv, List<ItemInstance>? __state)
    {
        if (__state is null) return;
        try
        {
            foreach (var item in __state)
                if (!inv.Items.Contains(item)) inv.Items.Add(item);
        }
        catch (Exception e)
        {
            ChargeSheetMod.Fault("slaver strip", e);
        }
    }
}

/// <summary>NPCs looting the dead or the downed take a list of items made for the purpose: the prefix takes the papers off that list.</summary>
internal static class TakePatch
{
    internal static MethodBase? Target() => AccessTools.Method(typeof(CarrySystem), "Take", [typeof(Meitou.Simulation.CharacterCold), typeof(Meitou.Simulation.CharacterCold),
        typeof(List<ItemInstance>)]);

    public static void Prefix(List<ItemInstance> items)
    {
        try
        {
            items.RemoveAll(i => i.Record == SheetSystem.Paper);
        }
        catch (Exception e)
        {
            ChargeSheetMod.Fault("NPC looting", e);
        }
    }
}
