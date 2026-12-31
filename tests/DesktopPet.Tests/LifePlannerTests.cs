using DesktopPet.Behaviors;
using DesktopPet.Companions;
using DesktopPet.Models;

namespace DesktopPet.Tests;

public sealed class LifePlannerTests
{
    private static readonly AppSettings Active = new() { NightSleepEnabled = false };
    private static readonly PetProfile Well = new() { Mood = 80 };
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(10);

    [Fact]
    public void NewMoodSurvivesOldSavesAndOnlyChangesWhileEnabled()
    {
        var now = DateTimeOffset.UtcNow;
        var care = new CareTracker(new() { Mood = double.NaN }, now);
        Assert.Equal(75, care.Profile.Mood);
        care.Advance(now.AddDays(1), false, false);
        Assert.Equal(75, care.Profile.Mood);
        care.Advance(now.AddDays(1).AddMinutes(5), true, false);
        var bored = care.Profile.Mood;
        Assert.InRange(bored, 74, 74.99);
        care.Pet(now.AddDays(1).AddMinutes(5), true);
        var happier = care.Profile.Mood;
        Assert.True(happier > bored);
        care.Pet(now.AddDays(1).AddMinutes(5.5), true);
        Assert.Equal(happier, care.Profile.Mood);
        Assert.Equal(100, new PetProfile { Mood = 120 }.Normalize().Mood);
    }

    [Fact]
    public void NoFakeArrivalOnLaunchAndOneWelcomePerAbsence()
    {
        var life = new LifePlanner();
        life.ObserveInput(TimeSpan.Zero, TimeSpan.Zero);
        Assert.Null(life.Welcome(TimeSpan.Zero));
        life.ObserveInput(Later, TimeSpan.FromMinutes(4));
        Assert.Null(life.Welcome(Later));
        life.ObserveInput(Later + TimeSpan.FromSeconds(1), TimeSpan.Zero);
        Assert.Equal(LifeAction.Welcome, life.Welcome(Later + TimeSpan.FromSeconds(1)));
        life.Started(LifeAction.Welcome, Later + TimeSpan.FromSeconds(1));
        life.ObserveInput(Later + TimeSpan.FromSeconds(3), TimeSpan.Zero);
        Assert.Null(life.Welcome(Later + TimeSpan.FromSeconds(3)));
        life.ObserveInput(Later * 2, Later);
        life.ObserveInput(Later * 2, TimeSpan.Zero);
        Assert.Null(life.Welcome(Later * 2 + TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void NeedsOverridePlayAndDoNotLeakThroughDisabledCare()
    {
        var life = new LifePlanner();
        var hungry = Well with { Fullness = 12 };
        Assert.Equal(LifeAction.Hungry, life.Choose(Later, Active, hungry, true));
        Assert.Equal(LifeAction.Lie, life.Choose(Later, Active, hungry with { Energy = 10 }, true));
        Assert.Equal(LifeAction.Cuddle, life.Choose(Later, Active, Well with { Mood = 20 }, true));
        Assert.Equal(LifeAction.Invite, life.Choose(Later, Active with { GrowthEnabled = false }, hungry, true));
        Assert.Null(life.Choose(Later, Active, Well, false));
        Assert.Null(life.Choose(Later, Active with { ToysEnabled = false }, Well, false));
        Assert.Null(life.Choose(Later, Active with { ProactiveEnabled = false }, Well, true));
        Assert.Null(life.Choose(Later, Active with { AutoBehaviorEnabled = false }, Well, true));
    }

    [Fact]
    public void NoImmediateRepeatOrPromptAfterPlayingTogether()
    {
        var life = new LifePlanner();
        Assert.Null(life.Choose(TimeSpan.Zero, Active, Well, true));
        life.Started(LifeAction.Invite, Later);
        Assert.Null(life.Choose(Later + TimeSpan.FromSeconds(20), Active, Well, true));
        Assert.Equal(LifeAction.Cuddle, life.Choose(Later + TimeSpan.FromMinutes(5), Active, Well, true));
        life.Touched(Later + TimeSpan.FromMinutes(6));
        Assert.Null(life.Choose(Later + TimeSpan.FromMinutes(7), Active, Well, true));
        life.ObserveInput(Later * 3, Later);
        Assert.Null(life.Choose(Later * 3, Active, Well, true));
    }
}
