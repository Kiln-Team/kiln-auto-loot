// SPDX-License-Identifier: MIT
// 0.2.40's two defaults for new installs (Core/InstallDefaults): the game's own stack sizes and Ctrl+F8. Who had the mod
// before keeps 9999 and F9, whether they ever changed a setting or not. The server's part starts the real mod on real
// files; the key part presses real keys through Kiln's own key handling.
using System.Reflection;
using System.Text.Json;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Offline;

public sealed class InstallDefaultsTests : IDisposable
{
    private const string ServerFile = "kiln-auto-loot-server.json", ClientFile = "kiln-auto-loot-client.json";

    // what 0.2.39 wrote for somebody who never changed anything (the entries that matter here)
    private const string Untouched = """
        // kiln-auto-loot-server: server config of mod "kiln-auto-loot", written by Kiln from the mod's schema.
        {
          "enabled": true,
          "maxStack": 9999,
          "backpackCheat": false,
          "defaults": { "looting": true, "radius": 15, "settingsVersion": 2 }
        }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("kiln-auto-loot-defaults-").FullName;
    private string ConfigFolder => Path.Combine(_folder, "config");
    private string DataFolder => Path.Combine(_folder, "data");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static void Put(string folder, string file, string text)
    {
        var path = Path.Combine(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Copy(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>One start of a server with the mod on this test's folders; the stack size the world came up with.</summary>
    private int ServerStart()
    {
        using var kiln = new KilnHarness();
        var data = Path.Combine(kiln.DataDirectory, "kiln-auto-loot");
        Copy(ConfigFolder, kiln.ConfigDirectory);
        Copy(DataFolder, data);
        kiln.Load<AutoLootMod>();
        kiln.Step(3);
        Copy(kiln.ConfigDirectory, ConfigFolder);
        Copy(data, DataFolder);
        using var log = new StreamReader(new FileStream(Path.Combine(kiln.LogsDirectory, "kiln.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var text = log.ReadToEnd();
        var at = text.IndexOf("maxStack=", StringComparison.Ordinal);
        Assert.True(at >= 0, "no world came up:\n" + text);
        return int.Parse(string.Concat(text[(at + "maxStack=".Length)..].TakeWhile(char.IsAsciiDigit)));
    }

    private int StackInFile()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ConfigFolder, ServerFile)),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return doc.RootElement.GetProperty("maxStack").GetInt32();
    }

    private InstallDefaults Read() => InstallDefaults.Read(ConfigFolder, DataFolder, _ => { });

    // ---------------------------------------------------------------- a server alone

    [Fact]
    public void A_new_server_starts_with_the_games_own_stack_sizes_and_stays_there()
    {
        Assert.Equal(0, ServerStart());
        Assert.Equal(0, StackInFile());
        Assert.Equal(0, ServerStart());   // its own files from the first start do not make it an old one
        File.Delete(Path.Combine(ConfigFolder, ServerFile));
        Assert.Equal(0, ServerStart());
    }

    [Fact]
    public void A_server_from_before_that_never_touched_its_file_keeps_9999()
    {
        Put(ConfigFolder, ServerFile, Untouched);
        Assert.Equal(9999, ServerStart());
        Assert.Equal(9999, StackInFile());
        Assert.Equal(9999, ServerStart());
    }

    [Theory]
    [InlineData(500)]
    [InlineData(0)]
    [InlineData(65535)]
    public void A_server_from_before_keeps_its_own_value(int own)
    {
        Put(ConfigFolder, ServerFile, Untouched.Replace("9999", own.ToString()));
        Assert.Equal(own, ServerStart());
        Assert.Equal(own, StackInFile());
    }

    [Theory]
    [InlineData("""{ "enabled": true }""")]                          // the entry is gone
    [InlineData("""{ "enabled": true, "maxStack": "lots" }""")]      // no number
    [InlineData("""{ "enabled": true, "maxStack": 9999, """)]        // cut off in the middle
    public void A_server_from_before_whose_file_does_not_say_it_keeps_9999(string file)
    {
        Put(ConfigFolder, ServerFile, file);
        Assert.Equal(9999, ServerStart());
    }

    [Fact]
    public void A_server_from_before_whose_settings_file_was_deleted_keeps_9999()
    {
        Put(DataFolder, "kiln-auto-loot.log", "a line");
        Assert.Equal(9999, ServerStart());
        Assert.Equal(9999, StackInFile());
    }

    // ---------------------------------------------------------------- a player's game

    [Fact]
    public void A_new_player_gets_both_new_defaults_also_when_they_first_host_weeks_later()
    {
        Assert.Equal(new InstallDefaults(0, "Ctrl+F8"), Read());
        // the files this version writes in the main menu, long before the world's settings file
        Put(ConfigFolder, ClientFile, "{}");
        Put(DataFolder, "profiles.json", "{}");
        Assert.Equal(InstallDefaults.New, Read());
        Assert.Equal(0, ServerStart());
    }

    [Theory]
    [InlineData("config", ClientFile)]
    [InlineData("config", "kiln-auto-loot-popup-client.json")]
    [InlineData("config", ".schema/kiln-auto-loot-client.json")]
    [InlineData("data", "profiles.json")]                            // another launcher profile, the shared data folder
    [InlineData("data", "seen-notices.json")]
    [InlineData("data", "game-data-v3-1.json")]
    public void A_player_from_before_keeps_both_also_when_they_never_hosted(string folder, string file)
    {
        Put(Path.Combine(_folder, folder), file, "{}");
        Assert.Equal(new InstallDefaults(9999, "F9"), Read());
        Assert.Equal(InstallDefaults.Earlier, Read());   // and at the next start
        Assert.Equal(9999, ServerStart());
    }

    [Fact]
    public void What_Kiln_and_other_mods_put_there_does_not_make_an_install_old()
    {
        Put(DataFolder, ".kiln-content/abc/kiln.mod.json", "{}");   // Kiln unpacks the mod's package here before it loads
        Put(ConfigFolder, "keybinds.json", "{}");
        Put(ConfigFolder, "more-spells-client.json", "{}");
        Put(ConfigFolder, ".schema/more-spells-client.json", "{}");
        Assert.Equal(InstallDefaults.New, Read());
    }

    [Fact]
    public void A_new_launcher_profile_of_a_new_player_is_new_too_and_one_folder_from_before_is_enough_to_be_old()
    {
        Assert.Equal(InstallDefaults.New, Read());
        Put(DataFolder, "profiles.json", "{}");
        Directory.Delete(ConfigFolder, recursive: true);              // another profile: its own config folder, the same data
        Assert.Equal(InstallDefaults.New, Read());
        Directory.Delete(ConfigFolder, recursive: true);
        Put(ConfigFolder, ClientFile, "{}");                          // a profile from before that joins the shared data
        Assert.Equal(InstallDefaults.Earlier, Read());
    }

    [Theory]
    [InlineData("kiln/data/kiln-auto-loot/profiles.json")]
    [InlineData("kiln/config/kiln-auto-loot-server.json")]
    public void A_profile_with_data_of_its_own_is_old_when_the_games_kiln_folder_has_files_from_before(string old)
    {
        // worlds are the same for every launcher profile: a new one must not cut the stacks in them
        var game = Path.Combine(_folder, "game");
        InstallDefaults Start() => InstallDefaults.Read(ConfigFolder, DataFolder, _ => { }, game);
        Put(game, "enshrouded.exe", "");
        Assert.Equal(InstallDefaults.New, Start());
        Put(game, old, "{}");
        Assert.Equal(InstallDefaults.Earlier, Start());
        Put(Path.GetDirectoryName(Path.Combine(game, old))!, InstallDefaults.MarkFile, "");   // written by this version
        Assert.Equal(InstallDefaults.New, Start());
        Assert.Equal(2, Directory.GetFiles(Path.Combine(game, "kiln"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Where_the_mark_cannot_be_written_the_old_defaults_stay_from_the_first_start_on()
    {
        File.WriteAllText(ConfigFolder, "a file where the folder should be");
        Assert.Equal(InstallDefaults.Earlier, Read());
        Assert.Equal(InstallDefaults.Earlier, Read());
    }

    // ---------------------------------------------------------------- joined

    [Fact]
    public void A_new_players_game_shows_what_an_older_server_has_and_sends_it_nothing_about_stacks()
    {
        var older = new ServerInfoMsg("{}", "{}", 9999, false, true, true, LineOfSight: true, FocusItem: 0);
        Assert.Equal("9999", KilnAutoLoot.Client.StackField.Label(older.MaxStack, "Game default"));
        Assert.DoesNotContain("stack", SettingsJson.Write(new PersonalSettings()).Replace("fillCarriedStacks", ""), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- the keys

    [Fact]
    public void F8_and_Ctrl_F8_do_not_reach_each_other()
    {
        using var kiln = new KilnHarness();
        int window = 0, looting = 0;
        kiln.Run(() =>
        {
            using var menu = KeyBindings.Register("kiln-auto-loot.menu", KeyNames.DefaultMenuKey, () => window++);
            using var toggle = KeyBindings.Register("kiln-auto-loot.toggle", InstallDefaults.New.AutoLootKey, () => looting++);
            menu.WhileCapturing = toggle.WhileCapturing = true;
            foreach (var windowOpen in new[] { false, true })
            {
                (window, looting) = (0, 0);
                Press(KeyMods.None, windowOpen);
                Assert.Equal((1, 0), (window, looting));
                Press(KeyMods.Ctrl, windowOpen);
                Assert.Equal((1, 1), (window, looting));
                Press(KeyMods.Ctrl | KeyMods.Shift, windowOpen);
                Press(KeyMods.Shift, windowOpen);
                Press(KeyMods.Alt, windowOpen);
                Assert.Equal((1, 1), (window, looting));
            }
        });
    }

    [Theory]
    [InlineData(null, "F9", "Ctrl+F8")]
    [InlineData("F7", "F7", "F7")]
    public void The_players_own_key_wins_and_Kilns_reset_goes_to_this_installs_default(string? own, string before, string since)
    {
        foreach (var (defaults, expected) in new[] { (InstallDefaults.Earlier, before), (InstallDefaults.New, since) })
        {
            using var kiln = new KilnHarness();
            if (own is not null) Put(kiln.ConfigDirectory, "keybinds.json", $$"""{ "bindings": { "kiln-auto-loot.toggle": "{{own}}" } }""");
            kiln.Run(() =>
            {
                using var toggle = KeyBindings.Register("kiln-auto-loot.toggle", defaults.AutoLootKey, () => { });
                Assert.Equal(expected, toggle.Key.ToString());
                KeyBindings.Reset("kiln-auto-loot.toggle");
                Assert.Equal(defaults.AutoLootKey, toggle.Key.ToString());
            });
        }
    }

    /// <summary>F8 goes down and up with these modifiers held, as Kiln's window thread hands a key to the bindings.</summary>
    private static void Press(KeyMods held, bool windowOpen)
    {
        var ui = typeof(KeyBindings).Assembly;
        var key = ui.GetType("Kiln.UiNative+Key", throwOnError: true)!;
        var handler = ui.GetType("Kiln.UiEngine", throwOnError: true)!.GetMethod("Key", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        foreach (var down in new byte[] { 1, 0 })
        {
            var k = Activator.CreateInstance(key)!;
            key.GetField("Vk")!.SetValue(k, 0x77u);
            key.GetField("Mods")!.SetValue(k, (uint)held);
            key.GetField("Down")!.SetValue(k, down);
            key.GetField("Captured")!.SetValue(k, windowOpen ? (byte)1 : (byte)0);
            handler.Invoke(null, [k]);
        }
    }
}
