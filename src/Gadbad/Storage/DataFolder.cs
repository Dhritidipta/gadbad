using System.Text.Json;
using System.Text.Json.Serialization;
using Gadbad.Tape;

namespace Gadbad.Storage;

/// <summary>
/// Reads and writes the settings and the tape. They live in the user's profile, outside any repository,
/// because a tape can hold real data from an API.
/// </summary>
public sealed class DataFolder(string path, ILogger<DataFolder> logger)
{
    /// <summary>How rules, settings and the tape look in a file.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Path { get; } = path;

    private string SettingsFile => System.IO.Path.Combine(Path, "settings.json");

    private string TapeFile => System.IO.Path.Combine(Path, "tape.json");

    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "Gadbad");

    public Settings? LoadSettings() => Load<Settings>(SettingsFile);

    public IReadOnlyList<TapeEntry> LoadTape() => Load<List<TapeEntry>>(TapeFile) ?? [];

    public void SaveSettings(Settings settings) => Save(SettingsFile, settings);

    public void SaveTape(IReadOnlyList<TapeEntry> entries) => Save(TapeFile, entries);

    private T? Load<T>(string file) where T : class
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<T>(stream, Json);
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            // Keep the unreadable file for the user, and start fresh.
            logger.LogWarning("Could not read {File}: {Reason}. Starting without it; the old file is kept as .unreadable.", file, error.Message);
            File.Copy(file, file + ".unreadable", overwrite: true);
            return null;
        }
    }

    /// <summary>On Windows the user's profile is private already. Elsewhere others could read a new folder.</summary>
    private static void CreatePrivately(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private void Save<T>(string file, T value)
    {
        try
        {
            CreatePrivately(Path);
            // Write beside the file, then swap, so that a crash can't leave half a file.
            var temporary = file + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(value, Json));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not save {File}: {Reason}", file, error.Message);
        }
    }
}
