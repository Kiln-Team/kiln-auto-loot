// SPDX-License-Identifier: MIT
// Two defaults 0.2.40 changed for new installs only: the stack size (the game's own instead of 9999) and the key that
// turns auto loot on and off (Ctrl+F8 instead of F9, which is also ShroudForge's default menu key).
// Who had the mod before keeps the old ones, also where they never changed a setting and nothing says so: a missing or
// unreadable stack size must not become the game's own, or the game cuts the big stacks of that world.
//
// How the two are told apart, before anything of the mod's is written (the first thing at load): every earlier version left
// files of its own in Kiln's config folder or in the mod's data folder. This version leaves the same files, so a new install
// also gets a small mark in both folders at its first start. A folder that holds such files without the mark is from before.
// Each folder answers for itself, as launcher profiles can share one and not the other. In doubt (a folder that cannot be
// read, a mark that cannot be written) the old defaults stay.
namespace KilnAutoLoot.Core;

/// <summary>The defaults that depend on when Kiln Auto Loot came to this install.</summary>
public sealed record InstallDefaults(int MaxStack, string AutoLootKey)
{
    /// <summary>Installs from before 0.2.40.</summary>
    public static InstallDefaults Earlier { get; } = new(9999, "F9");

    /// <summary>Installs since 0.2.40.</summary>
    public static InstallDefaults New { get; } = new(0, "Ctrl+F8");

    /// <summary>This install's (AutoLootMod.OnLoad sets it before the settings and the keys are registered).</summary>
    public static InstallDefaults Current { get; set; } = Earlier;

    /// <summary>The mark of a new install, in Kiln's config folder and in the mod's data folder.</summary>
    public const string MarkFile = "kiln-auto-loot-new-install.txt";

    private const string MarkText =
        "Kiln Auto Loot came here with 0.2.40 or newer: stacks start at the game's own sizes, and Ctrl+F8 turns auto loot on and off.\n" +
        "Leave this file here. Without it Auto Loot takes this for an older install, where they start at 9999 and F9.\n";

    /// <summary>Tells a new install from one from before and marks a new one. Call it before anything of the mod's is written.</summary>
    /// <param name="configDirectory">Kiln's config folder (the launcher profile's, or kiln/config).</param>
    /// <param name="dataDirectory">The mod's data folder.</param>
    /// <param name="log">One line for kiln.log.</param>
    public static InstallDefaults Read(string configDirectory, string dataDirectory, Action<string> log)
    {
        try
        {
            if (FromBefore(configDirectory, ConfigFiles(configDirectory)) || FromBefore(dataDirectory, DataFiles(dataDirectory)))
            {
                log("defaults: Kiln Auto Loot was here before 0.2.40: what you never set stays as it was (stack size 9999, F9)");
                return Earlier;
            }
            Mark(configDirectory);
            Mark(dataDirectory);
            log("defaults: a new install since 0.2.40 (the game's own stack sizes, Ctrl+F8)");
            return New;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log($"defaults: cannot tell whether this is a new install ({e.Message}): stack size 9999 and F9, as before 0.2.40");
            return Earlier;
        }
    }

    private static bool FromBefore(string directory, IEnumerable<string> ownFiles) =>
        !File.Exists(Path.Combine(directory, MarkFile)) && ownFiles.Any();

    /// <summary>The mod's settings files and the schemas Kiln keeps of them.</summary>
    private static IEnumerable<string> ConfigFiles(string directory) =>
        Files(directory).Concat(Files(Path.Combine(directory, ".schema")))
            .Where(f => f.StartsWith("kiln-auto-loot", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    /// <summary>What the mod itself writes there. By name: Kiln unpacks the mod's package into a folder in there before the
    /// mod loads, so "anything at all" would make every install an old one.</summary>
    private static IEnumerable<string> DataFiles(string directory) =>
        Files(directory).Where(f => f is "profiles.json" or "seen-notices.json" ||
            f.StartsWith("game-data-", StringComparison.Ordinal) || (f.StartsWith("kiln-auto-loot", StringComparison.Ordinal) && f != MarkFile));

    private static IEnumerable<string> Files(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory).Select(f => Path.GetFileName(f)) : [];

    private static void Mark(string directory)
    {
        var path = Path.Combine(directory, MarkFile);
        if (File.Exists(path)) return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, MarkText);
    }
}
