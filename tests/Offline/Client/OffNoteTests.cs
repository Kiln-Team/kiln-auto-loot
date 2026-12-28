// SPDX-License-Identifier: MIT
using KilnAutoLoot.Client;

namespace KilnAutoLoot.Offline.Client;

public class OffNoteTests
{
    private readonly OffNote _note = new();
    private bool Due(uint world = 1, bool answered = true, bool playing = true, bool looting = false, bool keyWorks = true) =>
        _note.Due(world, answered, playing, looting, keyWorks);

    [Fact]
    public void It_comes_once_per_world_when_the_player_can_play()
    {
        Assert.False(Due(answered: false));            // the server has not answered yet
        Assert.False(Due(playing: false));             // still loading, or a window is open
        Assert.True(Due());
        Assert.False(Due());
        Assert.False(Due(looting: true));
        Assert.False(Due());                           // turned off again later: F9 said so
        Assert.True(Due(world: 2));
    }

    [Fact]
    public void A_connection_gap_without_a_world_does_not_rearm_the_note()
    {
        Assert.True(Due());
        Assert.False(Due(world: 0, answered: false, playing: false));
        Assert.False(Due());
        Assert.True(Due(world: 2));
    }

    [Fact]
    public void With_both_keys_unbound_the_note_does_not_point_at_a_nonexistent_key()
    {
        foreach (var german in new[] { false, true })
            Assert.Null(OffNote.Text("None", "None", german));
    }

    [Fact]
    public void Nobody_with_auto_loot_on_sees_it_also_not_later_in_that_world()
    {
        Assert.False(Due(looting: true));
        Assert.False(Due());
    }

    [Fact]
    public void Not_where_the_server_decides_and_the_key_does_nothing() => Assert.False(Due(keyWorks: false));

    [Theory]
    [InlineData("F9", false, "Kiln Auto Loot  Auto loot is off. F9 turns it on.")]
    [InlineData("Ctrl+K", true, "Kiln Auto Loot  Auto-Loot ist aus. Ctrl+K schaltet es ein.")]
    [InlineData("None", false, "Kiln Auto Loot  Auto loot is off. You turn it on in its window (F8).")]
    [InlineData("None", true, "Kiln Auto Loot  Auto-Loot ist aus. Du schaltest es in seinem Fenster ein (F8).")]
    public void It_names_the_players_own_key(string key, bool german, string text) =>
        Assert.Equal(text, OffNote.Text(key, "F8", german));
}
