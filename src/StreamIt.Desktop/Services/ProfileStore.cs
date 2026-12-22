using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamIt.Desktop.Services;

/// <summary>A named configuration profile: a name and the setup it holds.</summary>
public sealed record ConfigProfile(string Name, AppSettings Settings);

/// <summary>
/// The named configuration profiles between runs, in one file. The active profile's settings are
/// also kept in the usual settings file, so the app opens as it was left; this file holds the
/// others, and which one is active. Stream keys and sign-in tokens are never here; they live in
/// the system's credential store.
/// </summary>
public sealed class ProfileStore
{
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "streamit", "profiles.json");

    /// <summary>The profiles, in the order they show in the picker.</summary>
    public List<ConfigProfile> Profiles { get; private set; } = [];

    /// <summary>The name of the profile the app is using now.</summary>
    public string ActiveProfile { get; private set; } = "Default";

    /// <summary>The profile with a name, or null when there is none.</summary>
    public ConfigProfile? Find(string name) => Profiles.FirstOrDefault(p => p.Name == name);

    /// <summary>Adds or replaces a profile with a name.</summary>
    public void Upsert(ConfigProfile profile)
    {
        var existing = Profiles.FindIndex(p => p.Name == profile.Name);
        if (existing >= 0)
            Profiles[existing] = profile;
        else
            Profiles.Add(profile);
    }

    /// <summary>Removes a profile by name. False when there was none.</summary>
    public bool Remove(string name) => Profiles.RemoveAll(p => p.Name == name) > 0;

    /// <summary>Renames a profile. False when the old name was not there or the new one is taken.</summary>
    public bool Rename(string oldName, string newName)
    {
        if (Find(newName) is not null || Find(oldName) is not { } profile)
            return false;
        Profiles[Profiles.IndexOf(profile)] = profile with { Name = newName };
        if (ActiveProfile == oldName)
            ActiveProfile = newName;
        return true;
    }

    /// <summary>Sets which profile is active.</summary>
    public void SetActive(string name) => ActiveProfile = name;

    /// <summary>The saved profiles, or a fresh store with one Default profile when there are none.</summary>
    public static ProfileStore Load()
    {
        try
        {
            using var file = File.OpenRead(Path);
            var data = JsonSerializer.Deserialize(file, ProfileStoreJsonContext.Default.ProfileStoreData);
            if (data is { Profiles.Length: > 0 })
                return new ProfileStore
                {
                    Profiles = [.. data.Profiles],
                    ActiveProfile = data.ActiveProfile ?? data.Profiles[0].Name,
                };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return new ProfileStore();
    }

    /// <summary>Saves the profiles; a failure is quiet, the app works without them.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using var file = File.Create(Path);
            var data = new ProfileStoreData(ActiveProfile, [.. Profiles]);
            JsonSerializer.Serialize(file, data, ProfileStoreJsonContext.Default.ProfileStoreData);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The file's shape: the active profile's name and every profile with its settings.</summary>
    internal sealed record ProfileStoreData(string? ActiveProfile, ConfigProfile[] Profiles);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ProfileStore.ProfileStoreData))]
internal sealed partial class ProfileStoreJsonContext : JsonSerializerContext;
