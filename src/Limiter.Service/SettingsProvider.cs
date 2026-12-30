using System.Text.Json;
using Limiter.Core;
using Microsoft.Data.Sqlite;

namespace Limiter.Service;

/// <summary>
/// The limits in effect, from the service's database (<see cref="SettingsVault"/>). limits.json is only a copy: a change
/// made by hand is reverted and a warning is shown. On an error the last valid (or default) limit stays in effect.
/// </summary>
public sealed class SettingsProvider
{
    private readonly SettingsVault _vault;
    private readonly ILogger<SettingsProvider> _log;
    private LimitSettings? _last;
    private volatile LimitSettings _current = LimitSettings.Default;

    public SettingsProvider(DataPaths paths, UsageStore store, ILogger<SettingsProvider> log)
    {
        _vault = new SettingsVault(store, paths.SettingsPath);
        _log = log;
        Reload();
    }

    public LimitSettings Current => _current;

    public string? Warning { get; private set; }

    public void Reload()
    {
        try
        {
            var (settings, fileDiffered) = _vault.Sync();
            var changed = !settings.Equals(_last);
            // If the stored limits have just changed too, the admin panel is saving at this moment: that is not a change by hand.
            var byHand = fileDiffered && (_last is null || !changed);
            _current = _last = settings;
            if (changed) _log.LogInformation("Limits loaded: {Settings}", settings);
            if (byHand) _log.LogWarning("limits.json was changed by hand; the saved limits were restored.");
            Warning = byHand
                ? Loc.T("limits.json was changed by hand; the saved limits stay in effect. Use the Admin settings to change them.",
                        "A limits.json fájlt kézzel módosították; a mentett korlátok maradnak érvényben. Módosítani az Admin beállításokban lehet.")
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or SqliteException)
        {
            Warning = Loc.T("The limits cannot be read; the previous limits stay in effect.", "A korlátok nem olvashatók, az előző korlátok maradnak érvényben.");
            _log.LogWarning(ex, "Loading the limits failed");
        }
    }
}
