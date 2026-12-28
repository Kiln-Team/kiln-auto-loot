// SPDX-License-Identifier: MIT
// 0.2.40: new installs start with the game's own stack sizes (Core/InstallDefaults). A world with bigger stacks that is
// copied to a new server or PC without the mod's files looks like a new install too, and the game would cut those stacks:
// a player's at the login, before any mod can read them, a chest's when something is next moved there. So while nobody has
// set a size:
//   - the game cuts no stack: Kiln's stack guard is on from before the save is read (LootServer.Start), when nobody can
//     have joined yet;
//   - a stack above the game's size, in a backpack or in a chest a player opens, shows that there were bigger ones: the
//     size older installs have (9999) is then set for this server, as if somebody had chosen it.
// A size somebody set counts from then on, also when they go back to 0.
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>Looks for a stack the game's own sizes do not allow. Tick thread.</summary>
/// <param name="gameSize">an item's stack size in this world without this mod's change (0 = not known): the game's, or
/// another mod's where that is larger.</param>
/// <param name="items">the item table: a stack within the game's own size needs no question to Kiln.</param>
internal sealed class StackChoice(Func<uint, int> gameSize, ItemTable items)
{
    /// <summary>A stack above the size its item has.</summary>
    public readonly record struct Bigger(uint Item, int Count, int Size);

    /// <summary>The first one seen, until <see cref="Clear"/>.</summary>
    public Bigger? Found { get; private set; }

    /// <summary>Nobody has set a stack size: the default of a new install.</summary>
    public static bool Open(ServerSettings s) => s is { MaxStack: 0, MaxStackSet: false };

    public void Look(uint item, int count)
    {
        if (Found is not null || count <= 1) return;
        if (items.TryGet(item, out var row) && count <= row.OriginalMaxStack) return;
        var size = gameSize(item);
        // single items stay single in every version of this mod, so they say nothing about it
        if (size > 1 && count > size) Found = new Bigger(item, count, size);
    }

    public void Clear() => Found = null;
}
