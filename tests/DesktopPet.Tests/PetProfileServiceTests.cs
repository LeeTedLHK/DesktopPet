using DesktopPet.Models;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class PetProfileServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"DesktopPet.Tests.{Guid.NewGuid():N}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingFileLoadsDefaultsAndAllowsSave(bool parentDirectoryExists)
    {
        var service = CreateService();
        if (parentDirectoryExists)
        {
            Directory.CreateDirectory(_directory);
        }

        Assert.Equal(new PetProfile(), service.Load());
        Assert.True(service.Save(new PetProfile { Affection = 42 }));
        Assert.Equal(42, service.Load().Affection);
    }

    [Fact]
    public void LockedFileLoadThrowsInsteadOfReturningDefaults()
    {
        var service = CreateService();
        Assert.True(service.Save(new PetProfile { Affection = 42 }));

        using var heldFile = File.Open(service.ProfilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Throws<IOException>(() => service.Load());
    }

    [Fact]
    public void FailedLoadBlocksSaveUntilSuccessfulReload()
    {
        var service = CreateService();
        Assert.True(service.Save(new PetProfile { Affection = 42 }));
        var original = File.ReadAllText(service.ProfilePath);

        using (File.Open(service.ProfilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            _ = Record.Exception(() => service.Load());
        }

        Assert.False(service.Save(new PetProfile { Affection = 5 }));
        Assert.Equal(original, File.ReadAllText(service.ProfilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Assert.Equal(42, service.Load().Affection);
        Assert.True(service.Save(new PetProfile { Affection = 5 }));
        Assert.Equal(5, service.Load().Affection);
    }

    [Fact]
    public void InaccessibleFilePathIsNotTreatedAsMissing()
    {
        var service = CreateService();
        Directory.CreateDirectory(service.ProfilePath);

        Assert.Throws<UnauthorizedAccessException>(() => service.Load());
    }

    [Fact]
    public void ParentPathOccupiedByFileIsNotTreatedAsMissing()
    {
        Directory.CreateDirectory(_directory);
        var occupied = Path.Combine(_directory, "occupied");
        File.WriteAllText(occupied, "file");
        var service = new PetProfileService(occupied, new AppLogger(_directory));

        Assert.ThrowsAny<IOException>(() => service.Load());
        Assert.False(service.Save(new PetProfile()));
        Assert.Equal("file", File.ReadAllText(occupied));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("null")]
    public void InvalidProfileIsBackedUpThenDefaultsAreReturned(string content)
    {
        var service = CreateService();
        Directory.CreateDirectory(_directory);
        File.WriteAllText(service.ProfilePath, content);

        Assert.Equal(new PetProfile(), service.Load());

        Assert.False(File.Exists(service.ProfilePath));
        var backup = Assert.Single(Directory.GetFiles(_directory, "profile.corrupt.*.json"));
        Assert.Equal(content, File.ReadAllText(backup));
        Assert.True(service.Save(new PetProfile { Affection = 42 }));
        Assert.Equal(42, service.Load().Affection);
    }

    [Fact]
    public void InvalidProfileBackupFailureThrows()
    {
        var service = CreateService();
        Directory.CreateDirectory(_directory);
        File.WriteAllText(service.ProfilePath, "{ broken");

        using var heldFile = File.Open(service.ProfilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.Throws<IOException>(() => service.Load());
    }

    [Fact]
    public void FailedBackupBlocksSaveUntilSuccessfulReload()
    {
        var service = CreateService();
        Directory.CreateDirectory(_directory);
        const string content = "{ broken";
        File.WriteAllText(service.ProfilePath, content);

        using (File.Open(service.ProfilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = Record.Exception(() => service.Load());
        }

        Assert.False(service.Save(new PetProfile()));
        Assert.Equal(content, File.ReadAllText(service.ProfilePath));
        Assert.Empty(Directory.GetFiles(_directory, "profile.corrupt.*.json"));
        Assert.Equal(new PetProfile(), service.Load());
        var backup = Assert.Single(Directory.GetFiles(_directory, "profile.corrupt.*.json"));
        Assert.Equal(content, File.ReadAllText(backup));
        Assert.True(service.Save(new PetProfile()));
    }

    private PetProfileService CreateService() => new(_directory, new AppLogger(_directory));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
