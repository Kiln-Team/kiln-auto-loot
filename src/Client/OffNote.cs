// SPDX-License-Identifier: MIT
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Client;

/// <summary>Once per world, when the player can first move in it: a short note if Auto Loot is off (0.2.40). A press of
/// the key long ago, or a key two mods share, otherwise looks like a mod that does nothing. Pure.</summary>
internal sealed class OffNote
{
    private uint? _world;
    private bool _done;

    /// <summary>Whether to show the note in this step.</summary>
    /// <param name="world">the client world's session: another one asks again.</param>
    /// <param name="serverAnswered">the server runs the mod and has the player's settings.</param>
    /// <param name="playing">the player is in the world with no window or loading screen in front.</param>
    /// <param name="keyWorks">the player's own switch decides, not the server's settings.</param>
    public bool Due(uint world, bool serverAnswered, bool playing, bool looting, bool keyWorks)
    {
        if (world != _world) (_world, _done) = (world, false);
        if (_done || !serverAnswered || !playing) return false;
        _done = true;
        return !looting && keyWorks;
    }

    /// <summary>The note, with the key as the player has it; without a key, the way over the window.</summary>
    public static string Text(string toggleKey, string menuKey, bool german) => NoticeText.Compose(ProfileKeys.Normalize(toggleKey) is { } key
        ? Texts.Format("offAtStart", german, key)
        : Texts.Format("offAtStartNoKey", german, menuKey));
}
