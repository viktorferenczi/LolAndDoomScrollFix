using System.Text.Json;

namespace Limiter.Core;

/// <param name="Settings">The limits in effect.</param>
/// <param name="FileDiffered">limits.json was changed (or broken) by something other than the admin panel or the installer.</param>
public sealed record SettingsSync(LimitSettings Settings, bool FileDiffered);

/// <summary>
/// The limits in effect are kept in the service's database; limits.json is only a readable copy of them. Editing the file
/// by hand would get around the admin password, so its contents are only accepted once, when the database has no limits
/// yet (update from a version before 1.8.3). After that a differing file is overwritten with the stored limits.
/// </summary>
public sealed class SettingsVault(UsageStore store, string filePath)
{
    private const string Key = "limit_settings";

    /// <summary>The database belonging to the given limits.json (they are in the same folder).</summary>
    public static string DatabasePathFor(string filePath) => Path.Combine(Path.GetDirectoryName(filePath)!, "limiter.db");

    /// <summary>The stored limits, or null if there are none yet.</summary>
    public LimitSettings? Stored() => store.GetMeta(Key) is { } json ? LimitSettings.Parse(json) : null;

    /// <summary>For the admin panel: the stored limits; before the first import, the contents of limits.json.</summary>
    public (LimitSettings Settings, string? Warning) Load() =>
        Stored() is { } stored ? (stored, null) : SettingsFile.Load(filePath);

    /// <summary>Stores new limits (admin panel, installer). For an invalid value it throws and changes nothing.</summary>
    public void Save(LimitSettings settings)
    {
        var errors = SettingsFile.Validate(settings);
        if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors), nameof(settings));

        settings = settings.Sanitized();
        store.SetMeta(Key, settings.ToJson());
        TryWriteCopy(settings);
    }

    /// <summary>
    /// The limits in effect, for the service. Also restores limits.json if it differs from them. A file that cannot be
    /// read or written has no influence on the result, except at the first import, where the error is passed on.
    /// </summary>
    public SettingsSync Sync()
    {
        if (Stored() is not { } stored)
        {
            var imported = File.Exists(filePath) ? LimitSettings.Parse(File.ReadAllText(filePath)) : LimitSettings.Default;
            store.SetMeta(Key, imported.ToJson());
            TryWriteCopy(imported);
            return new SettingsSync(imported, false);
        }

        var differed = false;
        try
        {
            var text = File.Exists(filePath) ? File.ReadAllText(filePath) : null;
            if (text != stored.ToJson())
            {
                differed = text is not null && !SameLimits(text, stored);
                TryWriteCopy(stored);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the copy is unavailable; the next round tries again.
        }
        return new SettingsSync(stored, differed);
    }

    private static bool SameLimits(string text, LimitSettings stored)
    {
        try { return LimitSettings.Parse(text).Equals(stored); }
        catch (JsonException) { return false; }
    }

    private void TryWriteCopy(LimitSettings settings)
    {
        try { SettingsFile.Write(filePath, settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
