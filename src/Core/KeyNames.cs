// SPDX-License-Identifier: MIT
namespace KilnAutoLoot.Core;

/// <summary>The default keys, as Kiln key binding names; both can be rebound in Kiln's Keys page. Kiln compares the held
/// modifiers exactly: F8 is not Ctrl+F8.</summary>
public static class KeyNames
{
    public const string DefaultMenuKey = "F8";
    public static string DefaultAutoLootKey => InstallDefaults.Current.AutoLootKey;
}
