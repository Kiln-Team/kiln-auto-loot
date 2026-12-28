// SPDX-License-Identifier: MIT
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Client;

/// <summary>Once per world, when the player can first move in it: a short note if Auto Loot is off (0.2.40). A press of
/// the key long ago, or a key two mods share, otherwise looks like a mod that does nothing. Pure.</summary>
internal sealed class OffNote
{
    private uint? _world;

    /// <summary>Whether to show the note in this step.</summary>
    /// <param name="world">the client world's session: another one asks again.</param>
    /// <param name="serverAnswered">the server runs the mod and has the player's settings.</param>
    /// <param name="playing">the player is in the world with no window or loading screen in front.</param>
    /// <param name="keyWorks">the player's own switch decides, not the server's settings.</param>
    public bool Due(uint world, bool serverAnswered, bool playing, bool looting, bool keyWorks)
    {
        // Loading or reconnecting can briefly leave the client without a world. Only remember a playable one.
        if (world == _world || !serverAnswered || !playing) return false;
        _world = world;
        return !looting && keyWorks;
    }

    /// <summary>The note, with the key as the player has it; without a key, the way over the window.</summary>
    public static string? Text(string toggleKey, string menuKey, bool german)
    {
        if (ProfileKeys.Normalize(toggleKey) is { } key) return NoticeText.Compose(Texts.Format("offAtStart", german, key));
        return ProfileKeys.Normalize(menuKey) is { } menu ? NoticeText.Compose(Texts.Format("offAtStartNoKey", german, menu)) : null;
    }
}
