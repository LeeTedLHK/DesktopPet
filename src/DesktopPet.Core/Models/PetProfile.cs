using DesktopPet.Journal;

namespace DesktopPet.Models;

public sealed record PetProfile
{
    public double Affection { get; init; } = 20;
    public double Fullness { get; init; } = 70;
    public double Mood { get; init; } = 75;
    public double Energy { get; init; } = 80;
    public DateTimeOffset UpdatedUtc { get; init; }
    public DateTimeOffset? LastBondUtc { get; init; }
    public JournalState Journal { get; init; } = new();

    public PetProfile Normalize() => NormalizeCareValues() with
    {
        Journal = (Journal ?? new JournalState()).Normalize()
    };

    // Care updates operate on an already-normalized diary; Normalize still validates the full profile.
    internal PetProfile NormalizeCareValues() => this with
    {
        Affection = Value(Affection, 20), Fullness = Value(Fullness, 70), Energy = Value(Energy, 80),
        Mood = Value(Mood, 75)
    };
    private static double Value(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : fallback;
}
