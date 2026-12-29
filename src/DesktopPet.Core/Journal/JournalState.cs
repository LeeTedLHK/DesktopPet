using System.Text;
using System.Text.Json.Serialization;

namespace DesktopPet.Journal;

[JsonConverter(typeof(JournalStateJsonConverter))]
public sealed record JournalState
{
    public const int MaximumEntries = 200;
    public const int MaximumVisitedDays = 36600;
    public const int MaximumCounter = 1_000_000;
    internal static readonly DateOnly EarliestDate = new(1970, 1, 1);
    public IReadOnlyList<DateOnly> VisitedDays { get; init; } = Array.Empty<DateOnly>();
    public int PettingCount { get; init; }
    public int FeedingCount { get; init; }
    public int PlayCount { get; init; }
    public int HomeCount { get; init; }
    public int FocusCompletedCount { get; init; }
    // Persist recording order so clock corrections cannot change which records expire first.
    public IReadOnlyList<JournalEntry> Entries { get; init; } = Array.Empty<JournalEntry>();
    public IReadOnlyList<JournalActionStamp> LastActions { get; init; } = Array.Empty<JournalActionStamp>();

    public JournalState Normalize() => this with
    {
        PettingCount = Counter(PettingCount), FeedingCount = Counter(FeedingCount),
        PlayCount = Counter(PlayCount), HomeCount = Counter(HomeCount), FocusCompletedCount = Counter(FocusCompletedCount),
        VisitedDays = BoundDays(VisitedDays ?? Array.Empty<DateOnly>()),
        Entries = BoundEntries(Entries ?? Array.Empty<JournalEntry>()),
        LastActions = BoundActions(LastActions ?? Array.Empty<JournalActionStamp>())
    };

    internal static int Counter(int value) => Math.Clamp(value, 0, MaximumCounter);
    internal static bool ValidTime(DateTimeOffset value) => value >= DateTimeOffset.UnixEpoch;

    internal static IReadOnlyList<DateOnly> BoundDays(IEnumerable<DateOnly> values)
    {
        var days = new SortedSet<DateOnly>();
        foreach (var day in values)
        {
            if (day < EarliestDate) continue;
            days.Add(day);
            if (days.Count > MaximumVisitedDays) days.Remove(days.Min);
        }
        return Array.AsReadOnly(days.ToArray());
    }

    internal static IReadOnlyList<JournalEntry> BoundEntries(IEnumerable<JournalEntry> values)
    {
        var entries = new Queue<JournalEntry>(MaximumEntries);
        foreach (var entry in values)
        {
            if (entry is null || !ValidTime(entry.AtUtc) || entry.LocalDate < EarliestDate
                || !Enum.IsDefined(entry.Kind)) continue;
            if (entry.Kind == JournalEntryKind.Achievement && !JournalPolicy.IsAchievement(entry.AchievementId)) continue;
            var safe = entry with
            {
                AtUtc = entry.AtUtc.ToUniversalTime(), Text = SafeText(entry.Text, entry.Kind),
                AchievementId = entry.Kind == JournalEntryKind.Achievement ? entry.AchievementId : null
            };
            // Capacity follows append order, independently of the wall-clock timestamp.
            if (entries.Count == MaximumEntries) entries.Dequeue();
            entries.Enqueue(safe);
        }
        return Array.AsReadOnly(entries.ToArray());
    }

    internal static IReadOnlyList<JournalActionStamp> BoundActions(IEnumerable<JournalActionStamp> values, DateTimeOffset? now = null)
    {
        var actions = new Dictionary<JournalAction, DateTimeOffset>();
        foreach (var stamp in values)
        {
            if (stamp is null || !Enum.IsDefined(stamp.Action) || !ValidTime(stamp.AtUtc)
                || (now is { } latest && stamp.AtUtc > latest)) continue;
            if (!actions.TryGetValue(stamp.Action, out var previous) || stamp.AtUtc > previous)
                actions[stamp.Action] = stamp.AtUtc.ToUniversalTime();
        }
        return Array.AsReadOnly(actions.OrderBy(pair => pair.Key).Select(pair => new JournalActionStamp(pair.Key, pair.Value)).ToArray());
    }

    private static string SafeText(string? value, JournalEntryKind kind)
    {
        var builder = new StringBuilder();
        Span<char> characters = stackalloc char[2];
        var count = 0;
        foreach (var rune in (value ?? "").EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            if (count++ == 160) break;
            builder.Append(characters[..rune.EncodeToUtf16(characters)]);
        }
        var text = builder.ToString().Trim();
        return text.Length > 0 ? text : JournalPolicy.EntryText(kind);
    }
}
