using System.Drawing;
using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using Limiter.Core;
using Limiter.Protocol;
using Microsoft.Data.Sqlite;

namespace Limiter.Tray;

/// <summary>
/// Admin panel: editing the settings given at install time (reset, limits, weekends, rest-day bonus,
/// banned hours). It only runs with elevated (administrator) rights, because limits.json in the data folder
/// is writable only by administrators. The service picks up the saved values within 30 seconds.
/// </summary>
public sealed class AdminForm : Form
{
    private readonly string _path;

    private readonly RadioButton _rolling = new() { Text = Loc.T("Rolling 24 hours (every use is released exactly 24 hours later)", "Gördülő 24 óra (minden felhasználás 24 órával később szabadul fel)"), AutoSize = true };
    private readonly RadioButton _daily = new() { Text = Loc.T("Reset daily at this hour:", "Naponta nullázás ebben az órában:"), AutoSize = true };
    private readonly ComboBox _resetHour = Hours();

    private readonly NumericUpDown _lolMatches = Number(0, 1000);
    private readonly NumericUpDown _shortMinutes = Number(0, 1440);
    private readonly NumericUpDown _feedMinutes = Number(0, 1440);
    private readonly CheckBox _weekends = new() { Text = Loc.T("The limits also apply on weekends (Saturday and Sunday)", "A korlátok hétvégén (szombaton és vasárnap) is érvényesek"), AutoSize = true };

    private readonly NumericUpDown _lolBonus = Number(0, 10);
    private readonly NumericUpDown _shortBonus = Number(0, 1440);
    private readonly NumericUpDown _feedBonus = Number(0, 1440);

    // Extra allowance for a chosen day.
    private readonly ComboBox _grantDay = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 400, DrawMode = DrawMode.OwnerDrawFixed, MaxDropDownItems = 16 };
    private readonly NumericUpDown _grantLol = Number(0, DayGrant.MaxMatches);
    private readonly NumericUpDown _grantShort = Number(0, DayGrant.MaxMinutes);
    private readonly NumericUpDown _grantFeed = Number(0, DayGrant.MaxMinutes);
    private readonly ListBox _grantList = new() { Width = 540, Height = 84, IntegralHeight = false };
    private readonly Label _grantNote = new() { AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = SystemColors.GrayText };
    private List<DayGrant> _grants = [];
    private int _lastSelectableDay;

    private readonly WeekBanEditor _lolBan = new("LoL");
    private readonly WeekBanEditor _shortBan = new(Loc.T("Short videos", "Rövid videók"));
    private readonly WeekBanEditor _feedBan = new(Loc.T("Facebook feed", "Facebook-hírfolyam"));

    public AdminForm(string path)
    {
        _path = path;
        Text = Loc.T("Admin settings — LoL & Doomscroll Limiter", "Admin beállítások — LoL- és görgetéskorlátozó");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(14);
        ClientSize = new Size(620, Math.Min(760, Screen.PrimaryScreen is { } screen ? screen.WorkingArea.Height - 90 : 700));

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
        };
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

        var info = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = SystemColors.GrayText,
            Text = Loc.T("You are in administrator mode. The service picks up the saved values within 30 seconds at the latest; usage that is already recorded counts under the new rule.",
                         "Rendszergazdai módban vagy. A mentett értékeket a szolgáltatás legkésőbb 30 másodpercen belül átveszi; a már rögzített használat az új szabály szerint számít."),
            Margin = new Padding(0, 0, 0, 8),
        };

        root.Controls.Add(info);
        root.Controls.Add(Group(Loc.T("Resetting the limits", "A keretek visszaállítása"), ResetPanel()));
        root.Controls.Add(Group(Loc.T("Limits", "Keretek"), Grid(
            (Loc.T("Number of LoL PvP matches:", "LoL PvP-meccsek száma:"), _lolMatches, Loc.T("matches", "meccs")),
            (Loc.T("Short videos (Reels, TikTok, Shorts):", "Rövid videók (Reels, TikTok, Shorts):"), _shortMinutes, Loc.T("min", "perc")),
            (Loc.T("Facebook home feed:", "Facebook kezdőlapi hírfolyam:"), _feedMinutes, Loc.T("min", "perc"))), _weekends));
        root.Controls.Add(Group(Loc.T("Rest-day bonus (the next day after an empty day, does not stack; 0 = off)", "Pihenőnap-jutalom (üres nap után másnap, nem halmozódik; 0 = kikapcsolva)"), Grid(
            (Loc.T("LoL PvP matches:", "LoL PvP-meccsek:"), _lolBonus, Loc.T("matches", "meccs")),
            (Loc.T("Short videos:", "Rövid videók:"), _shortBonus, Loc.T("min", "perc")),
            (Loc.T("Facebook home feed:", "Facebook kezdőlapi hírfolyam:"), _feedBonus, Loc.T("min", "perc")))));
        root.Controls.Add(Group(Loc.T("Banned hours per day (cannot be used between the given hours; the limit is not affected)", "Tiltott órák naponként (a megadott órák között nem használható; a keretet nem érinti)"),
            BanTabs(_lolBan, Loc.T("LoL PvP matches", "LoL PvP-meccsek"), _shortBan, Loc.T("Short videos", "Rövid videók"), _feedBan, Loc.T("Facebook feed", "Facebook-hírfolyam")),
            new Label
            {
                AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 0),
                Text = Loc.T("Saturday and Sunday are grey while the limits do not apply on weekends: the weekend is free then, without banned hours too.",
                             "A szombat és a vasárnap szürke, amíg a korlátok hétvégén nem érvényesek: ilyenkor a hétvége szabad, tiltott órák nélkül is."),
            }));
        root.Controls.Add(Group(Loc.T("Extra allowance for a chosen day", "Extra keret egy kiválasztott napra"), GrantPanel()));
        root.Controls.Add(Group(Loc.T("Protection", "Védelem"), ProtectionPanel()));

        var changePassword = new Button { Text = Loc.T("Change password…", "Jelszó módosítása…"), AutoSize = true };
        changePassword.Click += (_, _) => ChangePassword();
        var save = new Button { Text = Loc.T("Save", "Mentés"), AutoSize = true, DialogResult = DialogResult.None, MinimumSize = new Size(90, 0) };
        var cancel = new Button { Text = Loc.T("Cancel", "Mégse"), AutoSize = true, DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 0) };
        save.Click += (_, _) => Save();
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Bottom,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.AddRange([cancel, save, changePassword]);

        scroll.Controls.Add(root);
        Controls.Add(scroll);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;

        _rolling.CheckedChanged += (_, _) => { _resetHour.Enabled = _daily.Checked; RefreshGrantDays(); };
        _daily.CheckedChanged += (_, _) => { _resetHour.Enabled = _daily.Checked; RefreshGrantDays(); };
        _resetHour.SelectedIndexChanged += (_, _) => RefreshGrantDays();
        _weekends.CheckedChanged += (_, _) => { RefreshGrantDays(); SyncWeekendBans(); };
        // Accessible names (screen readers and the automated Windows test look for these).
        _grantDay.AccessibleName = Loc.T("Extra day", "Extra napja");
        _grantLol.AccessibleName = Loc.T("Extra LoL matches", "Extra LoL-meccsek");
        _grantShort.AccessibleName = Loc.T("Extra short-video minutes", "Extra rövid videó percek");
        _grantFeed.AccessibleName = Loc.T("Extra feed minutes", "Extra hírfolyam percek");
        _grantDay.DrawItem += DrawGrantDay;
        _grantDay.SelectionChangeCommitted += (_, _) => OnGrantDayChosen();
        _grantList.SelectedIndexChanged += (_, _) => OnGrantListChosen();

        LoadFromFile();
    }

    // ---------- loading / saving ----------

    private void LoadFromFile()
    {
        LimitSettings s;
        string? warning;
        try
        {
            using var store = new UsageStore(SettingsVault.DatabasePathFor(_path));
            (s, warning) = new SettingsVault(store, _path).Load();
        }
        catch (Exception ex) when (ex is SqliteException or JsonException)
        {
            (s, warning) = (LimitSettings.Default, Loc.T("The saved limits cannot be read, so the editor starts with the defaults: ", "A mentett korlátok nem olvashatók, ezért az alapértékekkel indul a szerkesztő: ") + ex.Message);
        }
        if (warning is not null) MessageBox.Show(this, warning, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

        _rolling.Checked = s.ResetMode == ResetMode.Rolling;
        _daily.Checked = s.ResetMode == ResetMode.Daily;
        _resetHour.SelectedIndex = s.DailyResetHour;
        _resetHour.Enabled = _daily.Checked;

        _lolMatches.Value = s.LolPvpMatches;
        _shortMinutes.Value = s.ShortVideoMinutes;
        _feedMinutes.Value = s.FacebookFeedMinutes;
        _weekends.Checked = s.EnforceOnWeekends;

        _lolBonus.Value = s.LolRestDayBonusMatches;
        _shortBonus.Value = s.ShortVideoRestDayBonusMinutes;
        _feedBonus.Value = s.FacebookFeedRestDayBonusMinutes;

        _lolBan.Set(s.LolBan());
        _shortBan.Set(s.WebBan(WebCategory.ShortVideo));
        _feedBan.Set(s.WebBan(WebCategory.FacebookFeed));
        SyncWeekendBans();

        // Expired (past) extras have no effect, so they are not shown; they disappear from the file when saving.
        _grants = [.. GrantDays.Pruned(s, DateTimeOffset.UtcNow, TimeZoneInfo.Local).ExtraGrants];
        RefreshGrantList();
        RefreshGrantDays();
    }

    private LimitSettings Collect() => new()
    {
        ResetMode = _daily.Checked ? ResetMode.Daily : ResetMode.Rolling,
        DailyResetHour = _resetHour.SelectedIndex < 0 ? 3 : _resetHour.SelectedIndex,
        LolPvpMatches = (int)_lolMatches.Value,
        ShortVideoMinutes = (int)_shortMinutes.Value,
        FacebookFeedMinutes = (int)_feedMinutes.Value,
        EnforceOnWeekends = _weekends.Checked,
        LolRestDayBonusMatches = (int)_lolBonus.Value,
        ShortVideoRestDayBonusMinutes = (int)_shortBonus.Value,
        FacebookFeedRestDayBonusMinutes = (int)_feedBonus.Value,
        LolBannedDays = _lolBan.Get(),
        ShortVideoBannedDays = _shortBan.Get(),
        FacebookFeedBannedDays = _feedBan.Get(),
        ExtraGrants = _grants,
    };

    private void Save()
    {
        var settings = GrantDays.Pruned(Collect(), DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        var errors = SettingsFile.Validate(settings, TimeZoneInfo.Local);
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            using var store = new UsageStore(SettingsVault.DatabasePathFor(_path));
            new SettingsVault(store, _path).Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            MessageBox.Show(this, Loc.T("Saving the settings failed:\n", "A beállítások mentése nem sikerült:\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(this, Loc.T("The settings were saved. The service picks them up within 30 seconds.", "A beállítások mentve. A szolgáltatás 30 másodpercen belül átveszi őket."), Text,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        DialogResult = DialogResult.OK;
        Close();
    }

    private void ChangePassword()
    {
        if (AdminGate.SetNew(this))
            MessageBox.Show(this, Loc.T("The admin password was changed.", "Az admin jelszó megváltozott."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>On a free weekend the Saturday and Sunday banned hours have no effect, so they cannot be edited then.</summary>
    private void SyncWeekendBans()
    {
        foreach (var editor in new[] { _lolBan, _shortBan, _feedBan }) editor.SetWeekendAvailable(_weekends.Checked);
    }

    // ---------- stopping the protection ----------

    private Control ProtectionPanel()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 6),
            Text = Loc.T("The service cannot be stopped with the usual Windows tools, and if it is killed it restarts within a second. Only stop it here, e.g. to find the cause of a problem. It starts again with the button below or at the next Windows start.",
                         "A szolgáltatás a szokásos Windows-eszközökkel nem állítható le, és ha kilövik, egy másodpercen belül újraindul. Csak itt állítsd le, pl. egy hiba okának kereséséhez. A lenti gombbal vagy a Windows következő indításakor újra elindul."),
        });
        var stop = new Button { Text = Loc.T("Stop the protection…", "Védelem leállítása…"), AutoSize = true };
        var start = new Button { Text = Loc.T("Start the protection", "Védelem indítása"), AutoSize = true };
        stop.Click += (_, _) => StopProtection();
        start.Click += (_, _) => StartProtection();
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        row.Controls.AddRange([stop, start]);
        panel.Controls.Add(row);
        return panel;
    }

    private void StopProtection()
    {
        var answer = MessageBox.Show(this, Loc.T("While the protection is stopped, no limit is enforced. Stop it?", "Amíg a védelem le van állítva, semmilyen korlát nem érvényesül. Leállítod?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        // 1062: it is not running.
        var ok = RunSc("sdset", IpcConstants.ServiceName, IpcConstants.ServiceSecurity.Open) == 0
                 && RunSc("stop", IpcConstants.ServiceName) is 0 or 1062;
        ReportProtection(ok, Loc.T("The protection is stopped.", "A védelem leállt."));
    }

    private void StartProtection()
    {
        // 1056: it is already running. At its start the service closes its permissions again.
        var ok = RunSc("start", IpcConstants.ServiceName) is 0 or 1056;
        ReportProtection(ok, Loc.T("The protection is running.", "A védelem fut."));
    }

    private void ReportProtection(bool ok, string success) =>
        MessageBox.Show(this, ok ? success : Loc.T("The operation failed; the service's state did not change as requested.", "A művelet nem sikerült; a szolgáltatás állapota nem a kért módon változott."),
            Text, MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);

    private static int RunSc(params string[] args)
    {
        try
        {
            using var sc = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args) { UseShellExecute = false, CreateNoWindow = true });
            if (sc is null || !sc.WaitForExit(30_000)) return -1;
            return sc.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return -1;
        }
    }

    // ---------- extra allowance for a day ----------

    private Control GrantPanel()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

        panel.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 6),
            Text = Loc.T("The extra is added to the day's base limit and the rest-day bonus, on that one day only. It does not override banned hours. With daily reset a \"day\" lasts from the reset hour to the next one; with rolling 24 hours, from midnight to midnight.",
                         "Az extra a nap alapkeretéhez és a pihenőnap-jutalomhoz adódik, csak azon az egy napon. A tiltott órákat nem írja felül. A „nap” napi nullázásnál a nullázás órájától a következőig tart, gördülő 24 óránál éjféltől éjfélig."),
        });
        panel.Controls.Add(new Label { Text = Loc.T("Day:", "Nap:"), AutoSize = true });
        panel.Controls.Add(_grantDay);
        _grantNote.Margin = new Padding(0, 2, 0, 6);
        panel.Controls.Add(_grantNote);

        panel.Controls.Add(Grid(
            (Loc.T("LoL PvP matches:", "LoL PvP-meccsek:"), _grantLol, Loc.T("extra matches", "extra meccs")),
            (Loc.T("Short videos:", "Rövid videók:"), _grantShort, Loc.T("extra min", "extra perc")),
            (Loc.T("Facebook home feed:", "Facebook kezdőlapi hírfolyam:"), _grantFeed, Loc.T("extra min", "extra perc"))));

        var set = new Button { Text = Loc.T("Save extra for the day", "Extra mentése a napra"), AutoSize = true };
        var remove = new Button { Text = Loc.T("Delete extra from the day", "Extra törlése a napról"), AutoSize = true };
        set.Click += (_, _) => SetGrant();
        remove.Click += (_, _) => RemoveGrant();
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 4, 0, 6) };
        row.Controls.AddRange([set, remove]);
        panel.Controls.Add(row);

        panel.Controls.Add(new Label { Text = Loc.T("Extras given (they take effect with the Save button):", "Megadott extrák (a Mentés gombbal lépnek érvénybe):"), AutoSize = true });
        panel.Controls.Add(_grantList);
        return panel;
    }

    private static string FormatDay(DateOnly day) =>
        day.ToDateTime(TimeOnly.MinValue).ToString(Loc.IsHungarian ? "yyyy. MM. dd., dddd" : "yyyy-MM-dd, dddd", Loc.Culture);

    private sealed record DayItem(GrantDayOption Option)
    {
        public override string ToString()
        {
            var text = FormatDay(Option.Date);
            if (Option.IsToday) text += Loc.T(" — current day", " — most tartó nap");
            if (!Option.Selectable) text += Loc.T(" — not selectable: weekend, no limit", " — nem választható: hétvége, nincs korlát");
            else if (Option.HasGrant) text += Loc.T(" — has an extra", " — van extra");
            return text;
        }
    }

    /// <summary>Rebuilds the list of selectable days from the settings (as the form currently stands).</summary>
    private void RefreshGrantDays()
    {
        var current = _grantDay.SelectedItem is DayItem item ? item.Option.Date : (DateOnly?)null;
        var settings = Collect();
        var options = GrantDays.Options(settings, DateTimeOffset.UtcNow, TimeZoneInfo.Local);

        _grantDay.BeginUpdate();
        _grantDay.Items.Clear();
        foreach (var o in options) _grantDay.Items.Add(new DayItem(o));
        _grantDay.EndUpdate();

        // The earlier day stays if it is still selectable; otherwise the first selectable day.
        var index = options.ToList().FindIndex(o => o.Selectable && o.Date == current);
        if (index < 0) index = options.ToList().FindIndex(o => o.Selectable);
        _grantDay.SelectedIndex = index; // -1 if there is no selectable day
        _lastSelectableDay = index;
        LoadGrantValues();
        RefreshGrantList();

        var weekendGrants = _grants.Count(g => GrantDays.Check(settings, g.Date, TimeZoneInfo.Local) == GrantDayStatus.ExemptWeekend);
        _grantNote.Text = weekendGrants > 0
            ? Loc.T($"Warning: {weekendGrants} extra(s) fall on a weekend, where there is no limit. Delete them or turn on the weekend limit, otherwise saving reports an error.",
                    $"Figyelem: {weekendGrants} extra hétvégére esik, ahol nincs korlát. Töröld őket, vagy kapcsold be a hétvégi korlátot, különben a mentés hibát jelez.")
            : index < 0
                ? Loc.T("There is no selectable day.", "Nincs választható nap.")
                : Loc.T("Grey days cannot be selected: there is no limit on weekends (unless the weekend limit is turned on), so an extra would be pointless there.",
                        "A szürke napok nem választhatók: hétvégén nincs korlát (hacsak a hétvégi korlát nincs bekapcsolva), ezért ott az extra felesleges.");
        _grantNote.ForeColor = weekendGrants > 0 ? Color.Firebrick : SystemColors.GrayText;
    }

    private void DrawGrantDay(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var item = (DayItem)_grantDay.Items[e.Index]!;
        e.DrawBackground();
        var color = item.Option.Selectable ? e.ForeColor : SystemColors.GrayText;
        TextRenderer.DrawText(e.Graphics, item.ToString(), e.Font, e.Bounds, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        e.DrawFocusRectangle();
    }

    private void OnGrantDayChosen()
    {
        if (_grantDay.SelectedItem is DayItem { Option.Selectable: false })
        {
            // A forbidden day: we go back to the previous one.
            _grantDay.SelectedIndex = _lastSelectableDay;
            MessageBox.Show(this, Loc.T("No extra can be given for this day: there is no limit on weekends. Turn on the weekend limit if you need it.", "Erre a napra nem adható extra: hétvégén nincs korlát. Kapcsold be a hétvégi korlátot, ha szükséged van rá."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _lastSelectableDay = _grantDay.SelectedIndex;
        LoadGrantValues();
    }

    /// <summary>Writes the chosen day's existing extra into the fields (zeros if there is none).</summary>
    private void LoadGrantValues()
    {
        var existing = _grantDay.SelectedItem is DayItem item ? _grants.FirstOrDefault(g => g.Date == item.Option.Date) : null;
        _grantLol.Value = existing?.LolMatches ?? 0;
        _grantShort.Value = existing?.ShortVideoMinutes ?? 0;
        _grantFeed.Value = existing?.FacebookFeedMinutes ?? 0;
    }

    private void SetGrant()
    {
        if (_grantDay.SelectedItem is not DayItem { Option.Selectable: true } item)
        {
            MessageBox.Show(this, Loc.T("Choose a day.", "Válassz egy napot."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var grant = new DayGrant
        {
            Date = item.Option.Date,
            LolMatches = (int)_grantLol.Value,
            ShortVideoMinutes = (int)_grantShort.Value,
            FacebookFeedMinutes = (int)_grantFeed.Value,
        };
        if (grant.IsEmpty)
        {
            MessageBox.Show(this, Loc.T("Enter at least one value (matches or minutes). To remove an existing extra, use the delete button.", "Adj meg legalább egy értéket (meccs vagy perc). Meglévő extra eltávolításához használd a törlés gombot."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _grants = [.. _grants.Where(g => g.Date != grant.Date).Append(grant).OrderBy(g => g.Date)];
        RefreshGrantDays();
    }

    private void RemoveGrant()
    {
        if (_grantDay.SelectedItem is not DayItem item || _grants.All(g => g.Date != item.Option.Date))
        {
            MessageBox.Show(this, Loc.T("There is no extra for the selected day.", "A kiválasztott napra nincs extra."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _grants = [.. _grants.Where(g => g.Date != item.Option.Date)];
        RefreshGrantDays();
    }

    private void RefreshGrantList()
    {
        _grantList.BeginUpdate();
        _grantList.Items.Clear();
        foreach (var g in _grants)
        {
            var parts = new List<string>();
            if (g.LolMatches > 0) parts.Add(Loc.T($"LoL +{g.LolMatches} matches", $"LoL +{g.LolMatches} meccs"));
            if (g.ShortVideoMinutes > 0) parts.Add(Loc.T($"short videos +{g.ShortVideoMinutes} min", $"rövid videó +{g.ShortVideoMinutes} perc"));
            if (g.FacebookFeedMinutes > 0) parts.Add(Loc.T($"feed +{g.FacebookFeedMinutes} min", $"hírfolyam +{g.FacebookFeedMinutes} perc"));
            _grantList.Items.Add($"{FormatDay(g.Date)}: {string.Join(", ", parts)}");
        }
        _grantList.EndUpdate();
    }

    /// <summary>Also selects the day of the extra chosen from the list in the day chooser (if that day is selectable).</summary>
    private void OnGrantListChosen()
    {
        var i = _grantList.SelectedIndex;
        if (i < 0 || i >= _grants.Count) return;
        for (var k = 0; k < _grantDay.Items.Count; k++)
        {
            if (_grantDay.Items[k] is DayItem { Option.Selectable: true } item && item.Option.Date == _grants[i].Date)
            {
                _grantDay.SelectedIndex = k;
                _lastSelectableDay = k;
                LoadGrantValues();
                return;
            }
        }
    }

    // ---------- construction ----------

    private Control ResetPanel()
    {
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        row.Controls.AddRange([_daily, _resetHour]);
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.AddRange([_rolling, row]);
        return panel;
    }

    private static GroupBox Group(string title, Control content, Control? extra = null)
    {
        var group = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 6, 10, 8), Margin = new Padding(0, 0, 0, 8), MinimumSize = new Size(560, 0) };
        var inner = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top };
        inner.Controls.Add(content);
        if (extra is not null) inner.Controls.Add(extra);
        group.Controls.Add(inner);
        return group;
    }

    private static TableLayoutPanel Grid(params (string Label, NumericUpDown Input, string Unit)[] rows)
    {
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
        foreach (var (label, input, unit) in rows)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) });
            input.Margin = new Padding(0, 2, 6, 2);
            table.Controls.Add(input);
            table.Controls.Add(new Label { Text = unit, AutoSize = true, Anchor = AnchorStyles.Left });
        }
        return table;
    }

    private static TabControl BanTabs(WeekBanEditor lol, string lolTitle, WeekBanEditor video, string videoTitle, WeekBanEditor feed, string feedTitle)
    {
        var tabs = new TabControl { Size = new Size(540, 322), Margin = new Padding(0) };
        foreach (var (editor, title) in new[] { (lol, lolTitle), (video, videoTitle), (feed, feedTitle) })
        {
            var page = new TabPage(title) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            page.Controls.Add(editor.Build());
            tabs.TabPages.Add(page);
        }
        return tabs;
    }

    private static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, Width = 70, ThousandsSeparator = false };

    private static ComboBox Hours(int last = 23)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
        for (var h = 0; h <= last; h++) box.Items.Add($"{h:00}:00");
        box.SelectedIndex = 3;
        return box;
    }

    /// <summary>The banned hours of one limit: a row for each day of the week.</summary>
    private sealed class WeekBanEditor(string activity)
    {
        private readonly Dictionary<DayOfWeek, BanRow> _rows = WeeklyBan.Days.ToDictionary(d => d, d => new BanRow(activity, d));

        public Control Build()
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Margin = new Padding(0) };
            table.Controls.Add(new Label { Text = "", AutoSize = true });
            table.Controls.Add(new Label { Text = Loc.T("start", "kezdete"), AutoSize = true });
            table.Controls.Add(new Label { Text = "", AutoSize = true });
            table.Controls.Add(new Label { Text = Loc.T("end", "vége"), AutoSize = true });
            foreach (var day in WeeklyBan.Days) _rows[day].AddTo(table);
            panel.Controls.Add(table);

            var copy = new Button { Text = Loc.T("Copy Monday to every day", "Hétfő másolása minden napra"), AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            copy.Click += (_, _) =>
            {
                var monday = _rows[DayOfWeek.Monday].Get();
                foreach (var day in WeeklyBan.Days) _rows[day].Set(monday);
            };
            panel.Controls.Add(copy);
            return panel;
        }

        public void Set(WeeklyBan ban)
        {
            foreach (var day in WeeklyBan.Days) _rows[day].Set(ban.For(day));
        }

        public void SetWeekendAvailable(bool available)
        {
            _rows[DayOfWeek.Saturday].SetAvailable(available);
            _rows[DayOfWeek.Sunday].SetAvailable(available);
        }

        public WeeklyBan Get() => WeeklyBan.Days.Aggregate(WeeklyBan.Disabled, (ban, day) => ban.With(day, _rows[day].Get()));
    }

    /// <summary>One row of a banned period: a checkbox, the start and the end hour.</summary>
    private sealed class BanRow
    {
        private readonly CheckBox _enabled;
        private readonly ComboBox _from = Hours();
        private readonly ComboBox _to = Hours(last: 24);

        public BanRow(string activity, DayOfWeek day)
        {
            var name = Loc.Culture.DateTimeFormat.GetDayName(day);
            _enabled = new CheckBox { Text = char.ToUpper(name[0], Loc.Culture) + name[1..], AutoSize = true, MinimumSize = new Size(190, 0), Anchor = AnchorStyles.Left };
            _enabled.AccessibleName = $"{activity}: {_enabled.Text}";
            _from.AccessibleName = $"{activity}: {_enabled.Text} {Loc.T("start", "kezdete")}";
            _to.AccessibleName = $"{activity}: {_enabled.Text} {Loc.T("end", "vége")}";
            _from.SelectedIndex = 1;
            _to.SelectedIndex = 5;
            _enabled.CheckedChanged += (_, _) => Sync();
            Sync();
        }

        private bool _available = true;

        private void Sync()
        {
            _enabled.Enabled = _available;
            _from.Enabled = _to.Enabled = _available && _enabled.Checked;
        }

        public void SetAvailable(bool available)
        {
            _available = available;
            Sync();
        }

        public void AddTo(TableLayoutPanel table)
        {
            table.Controls.Add(_enabled);
            table.Controls.Add(_from);
            table.Controls.Add(new Label { Text = "–", AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(6, 6, 6, 0) });
            table.Controls.Add(_to);
        }

        public void Set(BannedHours ban)
        {
            _from.SelectedIndex = Math.Clamp(ban.From, 0, 23);
            _to.SelectedIndex = Math.Clamp(ban.To, 0, 24);
            _enabled.Checked = ban.Enabled;
            Sync();
        }

        public BannedHours Get() => new() { Enabled = _enabled.Checked, From = _from.SelectedIndex, To = _to.SelectedIndex };
    }
}
