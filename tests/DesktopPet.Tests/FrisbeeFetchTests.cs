using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class FrisbeeFetchTests
{
    [Theory]
    [InlineData(false, 150, 30)]
    [InlineData(true, 150, 60)]
    [InlineData(false, 240, 20)]
    [InlineData(true, 240, 30)]
    public void DogRunsBeforeJumpingAndCatchesTheDiscAwayFromLaunch(bool left, double speed, int fps)
    {
        var start = new PetPoint(left ? -420 : -1370, 150);
        var fetch = new FetchSequence(ToyKind.Frisbee, start, new(168, 168),
            new(-1600, -100, 1600, 900), left, speed);
        var launch = fetch.ToyPosition;
        var direction = left ? -1 : 1;
        var lead = 0d;
        for (var i = 0; i < 2 * fps && !fetch.ToyIsAttached; i++)
        {
            fetch.Advance(1d / fps);
            var disc = fetch.Simulation.Position.X + fetch.Simulation.Diameter / 2;
            lead = Math.Max(lead, direction * (disc - fetch.PetPosition.X - 84));
        }

        Assert.True(lead > 84, "The disc should clear the front of the dog before the catch.");
        Assert.True(fetch.ToyIsAttached);
        Assert.Equal(FetchPhase.Jumping, fetch.Phase);
        Assert.InRange(direction * (fetch.Simulation.Position.X - launch.X), 175, 240);
        Assert.True(direction * (fetch.PetPosition.X - start.X) > 120);
        Assert.True(fetch.PetPosition.Y < start.Y);
        for (var i = 0; i < 10 * fps && !fetch.IsComplete; i++)
            fetch.Advance(1d / fps);

        Assert.True(fetch.IsComplete);
        Assert.Equal(start, fetch.PetPosition);
    }
}
