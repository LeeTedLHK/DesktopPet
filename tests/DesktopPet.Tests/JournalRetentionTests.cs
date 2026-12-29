using System.Text.Json;
using DesktopPet.Journal;
using DesktopPet.Models;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class JournalRetentionTests
{
    private static readonly DateTimeOffset OriginalTime = new(2026, 10, 11, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FullDiaryAfterClockRollback_RetainsNewActionAndAchievement()
    {
        var correctedTime = OriginalTime.AddDays(-1);
        var profile = FullProfile();
        var tracker = new JournalTracker(profile, true, correctedTime);

        tracker.Record(JournalAction.Home, correctedTime);

        Assert.Equal(1, tracker.Profile.Journal.HomeCount);
        Assert.Equal(200, tracker.Entries.Count);
        var home = Assert.Single(tracker.Entries, entry => entry.Kind == JournalEntryKind.Home);
        var achievement = Assert.Single(tracker.Entries, entry => entry.AchievementId == "first-home");
        Assert.Equal(correctedTime, home.AtUtc);
        Assert.Equal(correctedTime, achievement.AtUtc);
        Assert.DoesNotContain(tracker.Entries, entry => entry.Text is "old-000" or "old-001");
        Assert.Contains(tracker.Entries, entry => entry.Text == "old-002");
        Assert.Equal(home, tracker.Profile.Journal.Entries[198]);
        Assert.Equal(achievement, tracker.Profile.Journal.Entries[199]);

        // Stored append order is independent of the chronological display/export order.
        Assert.Equal(home, tracker.Entries[0]);
        Assert.Equal(achievement, tracker.Entries[1]);
        var queried = JournalQuery.Filter(tracker.Profile.Journal.Entries,
            new JournalFilter("", null, JournalDateRange.All, new DateOnly(2026, 10, 10)));
        Assert.Equal("old-199", queried[0].Text);
        Assert.Equal(home, queried[198]);
        var exported = JournalExportService.BuildText("团团", tracker.Profile, correctedTime);
        Assert.True(exported.IndexOf("[回窝]", StringComparison.Ordinal) < exported.IndexOf("old-002", StringComparison.Ordinal));
        Assert.True(exported.IndexOf("[成长成就]", StringComparison.Ordinal) < exported.IndexOf("old-002", StringComparison.Ordinal));
    }

    [Fact]
    public void RestartBetweenAppends_RetainsLastTwoHundredRecordedEventsAfterRollback()
    {
        var profile = FullProfile();
        profile = profile with { Journal = profile.Journal with { HomeCount = 1 } };
        var correctedTime = OriginalTime.AddDays(-1);
        for (var i = 0; i < 203; i++)
        {
            var at = correctedTime.AddSeconds(i * 10);
            var loaded = JsonSerializer.Deserialize<PetProfile>(JsonSerializer.Serialize(profile))!;
            var tracker = new JournalTracker(loaded, true, at);
            tracker.Record(JournalAction.Home, at);
            profile = tracker.Profile;
        }

        Assert.Equal(204, profile.Journal.HomeCount);
        Assert.Equal(200, profile.Journal.Entries.Count);
        Assert.All(profile.Journal.Entries, entry => Assert.Equal(JournalEntryKind.Home, entry.Kind));
        Assert.Equal(correctedTime.AddSeconds(30), profile.Journal.Entries[0].AtUtc);
        Assert.Equal(correctedTime.AddSeconds(2020), profile.Journal.Entries[199].AtUtc);
    }

    private static PetProfile FullProfile() => new() { Journal = new JournalState
    {
        PettingCount = 200,
        VisitedDays = [new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 11)],
        Entries = Enumerable.Range(0, 200).Select(i => new JournalEntry(OriginalTime.AddSeconds(i),
            new DateOnly(2026, 10, 11), JournalEntryKind.Petting, $"old-{i:D3}")).ToArray()
    } };
}
