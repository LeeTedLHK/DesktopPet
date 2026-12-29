using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopPet.Models;

namespace DesktopPet.Services;

public sealed class PetProfileService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    private readonly AppLogger _logger;
    private bool _loadFailed;
    public string ProfilePath { get; }
    public PetProfileService(string directory, AppLogger logger)
    {
        ProfilePath = Path.Combine(directory, "profile.json");
        _logger = logger;
    }
    public PetProfile Load()
    {
        _loadFailed = true;
        try
        {
            PetProfile profile;
            try
            {
                using var stream = File.OpenRead(ProfilePath);
                profile = (JsonSerializer.Deserialize<PetProfile>(stream, Options)
                    ?? throw new JsonException("Null profile")).Normalize();
            }
            catch (FileNotFoundException)
            {
                profile = new();
            }
            catch (DirectoryNotFoundException)
            {
                // A missing parent and a parent occupied by a file have the same read error.
                Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
                profile = new();
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                _logger.Error("Invalid pet profile; backing up before restoring defaults", error);
                File.Move(ProfilePath, Path.Combine(Path.GetDirectoryName(ProfilePath)!, $"profile.corrupt.{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json"));
                profile = new();
            }

            _loadFailed = false;
            return profile;
        }
        catch (Exception error) when (FileError(error))
        {
            _logger.Error("Cannot load pet profile safely", error);
            throw;
        }
    }
    public bool Save(PetProfile profile)
    {
        if (_loadFailed)
        {
            _logger.Error("Cannot save pet profile until it has been loaded successfully");
            return false;
        }

        var temporary = Path.Combine(Path.GetDirectoryName(ProfilePath)!, $"profile.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, profile.Normalize(), Options);
                stream.Flush(true);
            }
            File.Move(temporary, ProfilePath, true);
            return true;
        }
        catch (Exception error) when (FileError(error) || error is JsonException or NotSupportedException)
        { _logger.Error("Cannot save pet profile", error); return false; }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (FileError(error)) { _logger.Error("Cannot clean profile temporary file", error); }
        }
    }
    private static bool FileError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
}
