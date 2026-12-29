using System.Text;
using System.Text.Json;
using DesktopPet.Journal;
using DesktopPet.Models;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class JournalClockAndTextTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestartAfterTimeZoneChange_PreservesRecordedLocalDate(bool enabled)
    {
        var recordedAt = new DateTimeOffset(2026, 10, 11, 0, 30, 0, TimeSpan.FromHours(8));
        var original = new JournalTracker(new PetProfile(), true, recordedAt);
        original.Record(JournalAction.Home, recordedAt);
        var saved = JsonSerializer.Serialize(original.Profile);
        var restoredProfile = JsonSerializer.Deserialize<PetProfile>(saved)!;
        var restartedAt = recordedAt.AddMinutes(10).ToOffset(TimeSpan.FromHours(-7));

        var restarted = new JournalTracker(restoredProfile, enabled, restartedAt);

        Assert.Contains(new DateOnly(2026, 10, 11), restarted.Profile.Journal.VisitedDays);
        Assert.All(original.Entries, entry => Assert.Contains(entry, restarted.Entries));
        Assert.Equal(1, restarted.Profile.Journal.HomeCount);
    }

    [Fact]
    public void RestartAfterClockRollback_PreservesRecordedHistoryAndRepairsCooldown()
    {
        var recordedAt = new DateTimeOffset(2026, 10, 11, 0, 30, 0, TimeSpan.FromHours(8));
        var original = new JournalTracker(new PetProfile(), true, recordedAt);
        original.Record(JournalAction.Petting, recordedAt);
        var restartedAt = recordedAt.AddDays(-1);

        var restarted = new JournalTracker(original.Profile, true, restartedAt);
        restarted.Record(JournalAction.Petting, restartedAt);
        restarted.Record(JournalAction.Petting, restartedAt.AddSeconds(1));

        Assert.All(original.Entries, entry => Assert.Contains(entry, restarted.Entries));
        Assert.Contains(new DateOnly(2026, 10, 11), restarted.Profile.Journal.VisitedDays);
        Assert.Equal(2, restarted.Profile.Journal.PettingCount);
    }

    [Fact]
    public void ExportTextAtUnicodeBoundary_PreservesCompleteEmoji()
    {
        var at = new DateTimeOffset(2026, 10, 11, 0, 30, 0, TimeSpan.FromHours(8));
        var text = new string('a', 159) + "🐶";
        var profile = new PetProfile { Journal = new JournalState
        {
            Entries = [new JournalEntry(at, new DateOnly(2026, 10, 11), JournalEntryKind.Petting, text)]
        } };
        var directory = Path.Combine(Path.GetTempPath(), "DesktopPet-JournalUnicode-" + Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(directory, "journal.txt");
        try
        {
            JournalExportService.Create(destination, "团团", profile, at);

            var exported = File.ReadAllText(destination, new UTF8Encoding(false, true));
            Assert.Contains(text, exported);
            Assert.DoesNotContain("�", exported);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
