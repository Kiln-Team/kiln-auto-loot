// SPDX-License-Identifier: MIT
// 0.2.40: a new install starts with the game's own stack sizes. A world with bigger stacks that came there without the
// mod's files must not lose any: the server part on real settings files, players and backpacks, in the game's order (the
// data is ready, the save is read, the world runs, a player logs in). The game itself is GameContent's stand-in: at a login
// it cuts every stack above the size in effect, unless Kiln's stack guard is on.
using System.Reflection;
using System.Text.Json;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Client;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;
using WorldData = KilnAutoLoot.Server.WorldData;

namespace KilnAutoLoot.Offline.LootServerTests;

/// <summary>Alone: they switch this process between a new install and one from before.</summary>
[CollectionDefinition(nameof(StackChoiceTests), DisableParallelization = true)]
public sealed class StackChoiceCollection;

/// <summary>An empty mod for the test's own copy of the server part to run as.</summary>
public sealed class StackChoiceMod : Mod
{
    public override void OnLoad() { }
}

[Collection(nameof(StackChoiceTests))]
public sealed class StackChoiceTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const string ServerFile = "kiln-auto-loot-server.json";
    private const string Said = "stacks: this world already has bigger ones";
    private readonly string _folder = Directory.CreateTempSubdirectory("kiln-auto-loot-stacks-").FullName;
    private string ConfigFolder => Path.Combine(_folder, "config");

    public void Dispose()
    {
        InstallDefaults.Current = InstallDefaults.Earlier;
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>One run of the server on this test's folders.</summary>
    private sealed class Run : IDisposable
    {
        private readonly string _folder;
        private readonly KilnHarness _kiln = new(new KilnHarnessOptions { WaitForWorldRunning = true });
        private readonly ModHandle _mod;
        private readonly LootServer _server = new(new Data());
        private readonly FakeWorldContent _content;
        private readonly ItemId _wood;

        /// <param name="wood">another mod's stack size for wood (the game's is 250).</param>
        public Run(string folder, int? wood = null, bool guard = true)
        {
            _folder = folder;
            Copy(folder, Path.GetDirectoryName(_kiln.ConfigDirectory)!, _kiln);
            _wood = _kiln.Items.AddItem("Material_T1_Wood_Logs", 65535);   // what is cut is this class's to say, not the kit's
            _content = new FakeWorldContent { CanKeepStacks = guard };
            _content.Table.Add(new FakeWorldContent.Item { Id = _wood.Value, Original = 250, Other = wood });
            _mod = _kiln.Load<StackChoiceMod>(new ModManifest(AutoLootMod.Id));
            _kiln.Step();
            As(() =>
            {
                var context = _mod.Instance.GetType().GetProperty("Context", Any)!.GetValue(_mod.Instance);
                typeof(AutoLootMod).GetProperty("ModContext", Any)!.SetValue(null, context);
                InstallDefaults.Current = InstallDefaults.Read(Config.Directory, ((ModContext)context!).DataDirectory, _ => { });
                WorldData.Use(_content);
                _server.Start();
                _content.FireAll();
            });
            GuardAtTheSave = _content.StackGuard;
            _kiln.ReportWorldRunning();
            _kiln.Step(2);
            As(_content.FireAll);   // the world part's own handler: content was ready already
        }

        /// <summary>Whether the game was kept from cutting stacks when it read the save.</summary>
        public bool GuardAtTheSave { get; }

        /// <summary>The stack size of wood in the game now.</summary>
        public int WoodSize => _content.Table[0].Effective;

        public ServerSettings Settings => As(() => _server.ServerConfig!.Value);

        /// <summary>A player logs in with this much wood in one stack.</summary>
        public FakePlayer Join(int wood)
        {
            var player = _kiln.Players.Join("Player" + (_kiln.Players.All.Count + 1), isAdmin: true);
            _kiln.Step();
            player.Inventory.Put(_wood, AfterTheGame(wood));
            return player;
        }

        public int Wood(FakePlayer player) => player.Inventory.Count(_wood);

        /// <summary>A chest with this much wood in one stack; a player opens it.</summary>
        public void OpenChest(int wood)
        {
            var chest = _kiln.Entities.Create();
            _kiln.Items.AddContainer(chest).Put(_wood, AfterTheGame(wood));
            As(() => typeof(LootServer).GetMethod("LookForBiggerStacks", Any)!.Invoke(_server, [chest]));
        }

        private int AfterTheGame(int count) => _content.StackGuard ? count : Math.Min(count, WoodSize);

        /// <summary>The window's World page.</summary>
        public void Choose(int size) => As(() => Assert.True(_server.ServerConfig!.TrySet("maxStack", size, out _)));

        public void Seconds(int s) => _kiln.Step(s * 25);

        public bool NoteWaits => (bool)typeof(LootServer).GetField("_stackNote", Any)!.GetValue(_server)!;

        public string Log()
        {
            using var log = new StreamReader(new FileStream(Path.Combine(_kiln.LogsDirectory, "kiln.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return log.ReadToEnd();
        }

        private void As(Action a) => _kiln.As(_mod, a);
        private T As<T>(Func<T> f) => _kiln.As(_mod, f);

        private static void Copy(string from, string to, KilnHarness kiln)
        {
            foreach (var (mine, its) in new[] { ("config", kiln.ConfigDirectory), ("data", kiln.DataDirectory) })
                if (Directory.Exists(Path.Combine(from, mine)))
                    foreach (var file in Directory.EnumerateFiles(Path.Combine(from, mine), "*", SearchOption.AllDirectories))
                    {
                        var target = Path.Combine(its, Path.GetRelativePath(Path.Combine(from, mine), file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target, overwrite: true);
                    }
        }

        public void Dispose()
        {
            As(_server.Stop);
            foreach (var (mine, its) in new[] { ("config", _kiln.ConfigDirectory), ("data", _kiln.DataDirectory) })
                foreach (var file in Directory.EnumerateFiles(its, "*", SearchOption.AllDirectories))
                    if (Path.GetFileName(file).StartsWith("kiln-auto-loot", StringComparison.Ordinal))
                    {
                        var target = Path.Combine(_folder, mine, Path.GetRelativePath(its, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target, overwrite: true);
                    }
            WorldData.Use(new KilnWorldContent());
            typeof(AutoLootMod).GetProperty("ModContext", Any)!.SetValue(null, null);
            _kiln.Dispose();
        }
    }

    private Run Start(int? wood = null, bool guard = true) => new(_folder, wood, guard);

    private (int Size, bool Chosen) InTheFile()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ConfigFolder, ServerFile)),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return (doc.RootElement.GetProperty("maxStack").GetInt32(), doc.RootElement.GetProperty("maxStackSet").GetBoolean());
    }

    private void Write(string settings)
    {
        Directory.CreateDirectory(ConfigFolder);
        File.WriteAllText(Path.Combine(ConfigFolder, ServerFile), settings);
    }

    [Fact]
    public void A_world_with_big_stacks_copied_to_a_new_server_loses_nothing_and_gets_the_old_size()
    {
        using (var first = Start())
        {
            Assert.True(first.GuardAtTheSave);   // before the save is read, so also before anybody can log in
            Assert.Equal((0, 250), (first.Settings.MaxStack, first.WoodSize));
            var player = first.Join(5000);
            Assert.Equal(5000, first.Wood(player));
            first.Seconds(6);
            Assert.Equal(5000, first.Wood(player));
            Assert.Equal((9999, true), (first.Settings.MaxStack, first.Settings.MaxStackSet));
            Assert.Equal(9999, first.WoodSize);   // at once, in this world
            Assert.Contains(Said + " (5000 item", first.Log());
            Assert.Contains("the size here is 250", first.Log());
            Assert.True(first.NoteWaits);         // for an admin who has the mod: nobody here has
        }
        Assert.Equal((9999, true), InTheFile());

        using var second = Start();
        Assert.True(second.GuardAtTheSave);
        Assert.Equal(9999, second.WoodSize);
        Assert.Equal(5000, second.Wood(second.Join(5000)));
        second.Seconds(6);
        Assert.DoesNotContain(Said, second.Log());
        Assert.False(second.NoteWaits);
    }

    [Fact]
    public void Big_stacks_in_a_chest_are_noticed_when_a_player_opens_it()
    {
        using var run = Start();
        run.OpenChest(4000);
        run.Seconds(1);
        Assert.Equal((9999, true), (run.Settings.MaxStack, run.Settings.MaxStackSet));
    }

    [Fact]
    public void A_fresh_world_keeps_the_games_own_sizes_also_at_the_next_start()
    {
        for (var start = 0; start < 2; start++)
        {
            using var run = Start();
            run.Join(250);
            run.OpenChest(250);
            run.Seconds(30);
            Assert.Equal((0, 250), (run.Settings.MaxStack, run.WoodSize));
            Assert.DoesNotContain(Said, run.Log());
        }
        Assert.Equal((0, false), InTheFile());
    }

    [Theory]
    [InlineData(1000, 1000, 0)]      // another mod allows 1000: a full stack of its own
    [InlineData(1000, 1001, 9999)]   // above what that mod allows
    [InlineData(50, 250, 0)]         // another mod allows less than the game: a stack from before it
    [InlineData(50, 251, 9999)]
    public void Another_mods_stack_size_counts_as_the_worlds_own(int other, int stack, int expected)
    {
        using var run = Start(wood: other);
        run.Join(stack);
        run.Seconds(6);
        Assert.Equal(expected, run.Settings.MaxStack);
        if (expected == 0) Assert.Equal(other, run.WoodSize);
    }

    [Fact]
    public void A_size_somebody_set_always_wins()
    {
        using (var run = Start())
        {
            run.Choose(500);
            run.Join(5000);
            run.Seconds(6);
            Assert.Equal((500, 500), (run.Settings.MaxStack, run.WoodSize));
            run.Choose(0);          // back to the game's own: their choice now, no longer the default
            run.Seconds(6);
            Assert.Equal((0, 250), (run.Settings.MaxStack, run.WoodSize));
        }
        Assert.Equal((0, true), InTheFile());

        using var next = Start();
        Assert.False(next.GuardAtTheSave);   // the game cuts, as the README says of a size taken back
        next.OpenChest(4000);
        next.Join(5000);
        next.Seconds(6);
        Assert.Equal((0, 250), (next.Settings.MaxStack, next.WoodSize));
        Assert.DoesNotContain(Said, next.Log());
    }

    [Fact]
    public void A_size_written_into_the_file_while_the_server_was_off_is_somebodys_choice_too()
    {
        using (Start()) { }
        var file = Path.Combine(ConfigFolder, ServerFile);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"maxStack\": 0", "\"maxStack\": 500"));
        using (var run = Start())
        {
            Assert.True(run.GuardAtTheSave);
            run.Join(5000);
            run.Seconds(6);
            Assert.Equal(500, run.Settings.MaxStack);
        }
        Assert.Equal((500, true), InTheFile());
    }

    [Theory]
    [InlineData("""{ "enabled": true, "maxStack": 9999 }""", 9999, true)]
    [InlineData("""{ "enabled": true }""", 9999, true)]
    [InlineData("""{ "enabled": true, "maxStack": 0 }""", 0, false)]
    public void An_install_from_before_keeps_what_it_has(string file, int size, bool guarded)
    {
        Write(file);
        using (var run = Start())
        {
            Assert.False(run.GuardAtTheSave);   // as before 0.2.40: with the sizes, when the world starts
            Assert.Equal(size, run.Settings.MaxStack);
            var player = run.Join(5000);
            Assert.Equal(guarded ? 5000 : 250, run.Wood(player));
            run.Seconds(6);
            Assert.Equal(size, run.Settings.MaxStack);
            Assert.DoesNotContain(Said, run.Log());
        }
        Assert.Equal((size, true), InTheFile());
    }

    [Fact]
    public void Where_Kiln_cannot_keep_stacks_whole_the_world_runs_with_the_old_size_until_it_can()
    {
        using (var run = Start(guard: false))
        {
            Assert.Equal((0, 9999), (run.Settings.MaxStack, run.WoodSize));
            Assert.Equal(5000, run.Wood(run.Join(5000)));
            run.Seconds(6);
            Assert.Equal(0, run.Settings.MaxStack);
        }
        Assert.Equal((0, false), InTheFile());
        using var later = Start();
        Assert.Equal((0, 250), (later.Settings.MaxStack, later.WoodSize));
    }

    [Fact]
    public void With_the_mod_off_for_the_world_nothing_is_touched()
    {
        using (Start()) { }
        var file = Path.Combine(ConfigFolder, ServerFile);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"enabled\": true", "\"enabled\": false"));
        using var run = Start();
        Assert.False(run.GuardAtTheSave);
        run.Join(250);
        run.Seconds(6);
        Assert.Equal((0, 250), (run.Settings.MaxStack, run.WoodSize));
    }

    [Theory]
    [InlineData(1u, 250, false)]     // the game's own size, no question to Kiln
    [InlineData(1u, 251, true)]
    [InlineData(2u, 40, false)]      // single items stay single in every version
    [InlineData(3u, 5000, false)]    // an item Kiln does not know
    public void What_counts_as_a_bigger_stack(uint item, int count, bool bigger)
    {
        var asked = 0;
        var items = ItemTable.Parse(new StringReader("1\tMaterial_T1_Wood_Logs\tWood Logs\tHolz\t1\tMaterial\t\t\t250\n"));
        var look = new StackChoice(id => { asked++; return id switch { 1 => 250, 2 => 1, _ => 0 }; }, items);
        look.Look(item, count);
        Assert.Equal(bigger, look.Found is not null);
        if (item == 1 && !bigger) Assert.Equal(0, asked);
        look.Clear();
        Assert.Null(look.Found);
    }

    [Fact]
    public void The_note_tells_the_host_and_an_admin_where_to_change_it_and_an_older_game_shows_nothing()
    {
        Assert.Equal("Kiln Auto Loot  This world already has bigger stacks, so they stay on: up to 9999.\nTo change it: F8 > World > Stack size",
            NoticeText.BiggerStacks(9999, hosting: true, "F8", german: false));
        Assert.Equal("Kiln Auto Loot  In dieser Welt gibt es schon größere Stapel, deshalb bleiben sie an: bis 9999.\nÄndern: F8 > Welt > Stapelgröße",
            NoticeText.BiggerStacks(9999, hosting: true, "F8", german: true));
        Assert.EndsWith("maxStack in the server's kiln-auto-loot-server.json", NoticeText.BiggerStacks(9999, hosting: false, "F8", german: false));
        var m = NoticeMsg.ForSmash(SmashNotice.BiggerStacks);
        Assert.Equal(SmashNotice.BiggerStacks, NoticeMsg.SmashNoticeOf(m));
        Assert.Equal(NoticeKind.LeftBehind, m.Kind);                       // a kind every older game decodes
        Assert.True(m.ItemId > 0xFFFE5E6Eu);                               // and no item of the game's
    }
}
