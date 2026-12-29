using DesktopPet.Companions;
using DesktopPet.Journal;
using DesktopPet.Models;

namespace DesktopPet.Tests;

public sealed class CareAllocationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CareUpdates_DoNotAllocateInProportionToUnchangedDiary(bool reward)
    {
        var empty = Measure(0, reward);
        var full = Measure(200, reward);
        Assert.True(full - empty < 64 * 1024,
            $"Unchanged diary added {full - empty:N0} allocated bytes across 32 care updates.");
    }

    [Fact]
    public void CareUpdates_PreserveNormalizedDiaryAndBoundValues()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(20000);
        var care = new CareTracker(new PetProfile { Affection = double.NaN, Fullness = 99, Energy = 99,
            Journal = new JournalState { PettingCount = -1, Entries = [new JournalEntry(now, DateOnly.FromDateTime(now.DateTime),
                JournalEntryKind.Petting, "hello\0🐶")] } }, now);
        var diary = care.Profile.Journal;
        Assert.Equal(0, diary.PettingCount);
        Assert.Equal("hello🐶", diary.Entries[0].Text);
        care.Advance(now.AddMinutes(5), true, true);
        care.Feed(now.AddMinutes(6), true);
        care.Pet(now.AddMinutes(7), true);
        Assert.Equal(23, care.Profile.Affection);
        Assert.Equal(100, care.Profile.Fullness);
        Assert.Equal(100, care.Profile.Energy);
        Assert.Equal(diary.Entries, care.Profile.Journal.Entries);
        Assert.Equal(diary.PettingCount, care.Profile.Journal.PettingCount);
    }

    private static long Measure(int entryCount, bool reward)
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(20000);
        var care = new CareTracker(new PetProfile { Journal = new JournalState { Entries = Enumerable.Range(0, entryCount)
            .Select(i => new JournalEntry(now.AddSeconds(i), DateOnly.FromDateTime(now.DateTime), JournalEntryKind.Petting,
                new string('a', 159) + "🐶")).ToArray() } }, now);
        for (var i = 1; i <= 8; i++) Update(care, now.AddMinutes(i), reward);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 9; i <= 40; i++) Update(care, now.AddMinutes(i), reward);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Update(CareTracker care, DateTimeOffset now, bool reward)
    {
        if (reward) { care.Feed(now, true); care.Pet(now.AddSeconds(1), true); }
        else care.Advance(now, true, false);
    }
}
