namespace Limiter.Core.Tests;

public sealed class SettingsVaultTests : IDisposable
{
    private readonly TestEnv _env = new();
    private string FilePath => Path.Combine(Path.GetDirectoryName(_env.DbPath)!, "limits.json");
    private SettingsVault Vault => new(_env.Store, FilePath);
    private static LimitSettings Saved => LimitSettings.Default with { LolPvpMatches = 2, ShortVideoMinutes = 20 };

    public void Dispose() => _env.Dispose();

    [Fact]
    public void A_file_edited_by_hand_has_no_effect_and_is_restored()
    {
        Vault.Save(Saved);
        File.WriteAllText(FilePath, (Saved with { LolPvpMatches = 1000, ShortVideoMinutes = 1440 }).ToJson());

        Assert.Equal(new SettingsSync(Saved, true), Vault.Sync());
        Assert.Equal(Saved.ToJson(), File.ReadAllText(FilePath));
        Assert.Equal(new SettingsSync(Saved, false), Vault.Sync());
    }

    [Fact]
    public void An_edit_made_while_the_service_was_down_has_no_effect_either()
    {
        Vault.Save(Saved);
        File.WriteAllText(FilePath, """{ "lolPvpMatches": 1000 }""");
        _env.Restart();
        Assert.Equal(new SettingsSync(Saved, true), Vault.Sync());
    }

    [Fact]
    public void A_broken_file_is_restored()
    {
        Vault.Save(Saved);
        File.WriteAllText(FilePath, "{ not json");
        Assert.Equal(new SettingsSync(Saved, true), Vault.Sync());
        Assert.Equal(Saved.ToJson(), File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_deleted_file_does_not_bring_back_the_defaults()
    {
        Vault.Save(Saved);
        File.Delete(FilePath);
        Assert.Equal(Saved, Vault.Sync().Settings);
        Assert.Equal(Saved.ToJson(), File.ReadAllText(FilePath));
    }

    [Fact]
    public void The_admin_panel_does_not_load_an_edited_file()
    {
        Vault.Save(Saved);
        File.WriteAllText(FilePath, """{ "lolPvpMatches": 1000 }""");
        Assert.Equal((Saved, (string?)null), Vault.Load());
    }

    [Fact]
    public void Updating_from_an_earlier_version_imports_the_existing_file_once()
    {
        File.WriteAllText(FilePath, """{ "lolPvpMatches": 5, "enforceOnWeekends": true, "lolBannedHours": { "enabled": true, "from": 1, "to": 5 } }""");
        var first = Vault.Sync();
        Assert.False(first.FileDiffered);
        Assert.Equal(5, first.Settings.LolPvpMatches);
        Assert.True(first.Settings.LolBannedDays.Sunday.Enabled);

        File.WriteAllText(FilePath, """{ "lolPvpMatches": 9 }""");
        Assert.Equal(first.Settings, Vault.Sync().Settings);
    }

    [Fact]
    public void Without_a_file_the_first_start_stores_the_defaults()
    {
        Assert.Equal(new SettingsSync(LimitSettings.Default, false), Vault.Sync());
        Assert.True(File.Exists(FilePath));
        Assert.Equal(LimitSettings.Default, Vault.Stored());
    }

    [Fact]
    public void A_save_from_another_process_reaches_the_running_service()
    {
        Vault.Save(Saved);
        // The admin panel opens the same database while the service has it open.
        var changed = Saved with { LolPvpMatches = 4 };
        using (var panel = new UsageStore(_env.DbPath)) new SettingsVault(panel, FilePath).Save(changed);
        Assert.Equal(new SettingsSync(changed, false), Vault.Sync());
    }

    [Fact]
    public void An_invalid_save_changes_nothing()
    {
        Vault.Save(Saved);
        Assert.Throws<ArgumentException>(() => Vault.Save(Saved with { ShortVideoMinutes = 5000 }));
        Assert.Equal(new SettingsSync(Saved, false), Vault.Sync());
    }
}
