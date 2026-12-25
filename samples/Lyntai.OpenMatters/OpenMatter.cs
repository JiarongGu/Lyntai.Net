using System.Globalization;
using Lyntai.Memory;

namespace Lyntai.OpenMatters;

/// <summary>Something a person or the host SAID is still unsettled.</summary>
/// <param name="Item">The entry that holds it, with the metadata it was written with: what it felt like belongs there, for the host
/// to read when it chooses HOW to raise it.</param>
/// <param name="From">The day it waits for, or null when it may come up at any time.</param>
public sealed record OpenMatter(MemoryItem Item, DateTimeOffset? From)
{
    /// <summary>What is unsettled, exactly as it was written.</summary>
    public string Text => Item.Content ?? Item.Headline;

    /// <summary>When the host last raised it, or null for never.</summary>
    public DateTimeOffset? LastRaised => Item.ConfirmedAt;
}

/// <summary>The re-check text that marks an entry as a matter. The library stores it and never reads it, and any other text belongs to
/// another part of the host.</summary>
internal static class MatterMark
{
    private const string Open = "open-matter";
    private const string Dated = Open + ";from=";

    public static string Write(DateTimeOffset? from) =>
        from is { } day ? Dated + day.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : Open;

    /// <summary>The matter an entry holds, or null where the entry is not one.</summary>
    public static OpenMatter? Read(MemoryItem item)
    {
        if (item.Recheck == Open) return new OpenMatter(item, null);
        return item.Recheck is { } mark && mark.StartsWith(Dated, StringComparison.Ordinal)
            && DateTimeOffset.TryParseExact(mark[Dated.Length..], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var from)
            ? new OpenMatter(item, from)
            : null;
    }
}
