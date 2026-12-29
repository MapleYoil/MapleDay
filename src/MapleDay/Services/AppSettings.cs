using System.Text.Json;
using System.Text.Json.Serialization;
using MapleDay.Core;

namespace MapleDay.Services;

public sealed class AppSettings
{
    public static event Action<AppSettings>? Saved;
    public bool CloseToTray { get; set; } = true;
    public bool DarkMode { get; set; }
    public bool AutoStartWindows { get; set; } = true;
    public bool WindowsStartupToTray { get; set; } = true;
    public bool AutomaticUpdates { get; set; } = true;
    public bool UpdateNotifications { get; set; }
    public bool SundayNotifications { get; set; }
    public bool AnnouncementNotifications { get; set; } = true;
    public DateTimeOffset? InstalledAt { get; set; }
    [JsonIgnore] public bool InstallationDateNeedsSave { get; private set; }
    public HashSet<long> ReadAnnouncements { get; set; } = [];
    public string NotifiedUpdateVersion { get; set; } = "";
    public Dictionary<int, List<DateOnly>> PublicHolidayDates { get; set; } = [];
    public DateTimeOffset? PublicHolidaysCheckedAt { get; set; }
    public int WebPort { get; set; } = 17831;
    public string IncomeDisplayMode { get; set; } = "meso";
    public DateOnly? IncomeCumulativeStartDate { get; set; }
    public int IncomeMesoDropEok { get; set; } = IncomeMesoRain.DefaultGoldEok;
    public int ValidIncomeMesoDropEok => IncomeMesoDropEok is >= 1 and <= 10000000 ? IncomeMesoDropEok : IncomeMesoRain.DefaultGoldEok;
    public decimal MesoCashRate { get; set; } = 1500;
    public string WebPasswordSalt { get; set; } = "";
    public string WebPasswordHash { get; set; } = "";
    public bool WebHttps { get; set; }
    public string WebCertificatePath { get; set; } = "";
    public string WebPublicHost { get; set; } = "";
    public bool AutomaticErrorReports { get; set; } = true;
    public int WindowWidth { get; set; } = 1200;
    public int WindowHeight { get; set; } = 800;
    public int ValidWindowWidth => WindowWidth is >= 420 and <= 10000 ? WindowWidth : 1200;
    public int ValidWindowHeight => WindowHeight is >= 520 and <= 10000 ? WindowHeight : 800;
    public long NotifiedReplyId { get; set; }
    public Dictionary<string, long> ReadReplies { get; set; } = [];
    public HashSet<string> ReadTickets { get; set; } = [];
    public List<string> SchedulerOcids { get; set; } = [];
    public List<SavedSchedulerCharacter> SchedulerCharacters { get; set; } = [];
    public Dictionary<string, int> BossPartySizes { get; set; } = [];
    public List<ManualWeeklyClear> ManualWeeklyClears { get; set; } = [];
    public List<BossClearChange> BossClearChanges { get; set; } = [];
    public List<BossLootRecord> BossLootRecords { get; set; } = [];
    public List<HuntingIncomeRecord> HuntingIncomeRecords { get; set; } = [];
    public List<IncomeExpenseRecord> IncomeExpenseRecords { get; set; } = [];
    public List<CalendarSchedule> CalendarSchedules { get; set; } = [];
    public List<PartyPreset> Parties { get; set; } = [];
    public List<SharedPartyLink> SharedPartyLinks { get; set; } = [];
    public bool CalendarHideSunday { get; set; }
    public List<SundayNotice> SundayNotices { get; set; } = [];
    public DateTimeOffset? EventNoticesCheckedAt { get; set; }
    public decimal HuntingMesoBonus { get; set; }
    public int HuntingFragmentPriceMan { get; set; } = 1;
    public bool RemindersEnabled { get; set; } = true;
    public bool RemindOnStartup { get; set; }
    public bool UnionQuestReminderEnabled { get; set; }
    public ReminderOptions DailyQuestReminder { get; set; } = new();
    public ReminderOptions WeeklyQuestReminder { get; set; } = new();
    public ReminderOptions WeeklyBossReminder { get; set; } = new();
    public Dictionary<string, DateTimeOffset> CheckedReminders { get; set; } = [];
    public List<ReminderNotice> ReminderNotices { get; set; } = [];
    public string StartPage { get; set; } = "characters";
    public string ValidStartPage => StartPage is "characters" or "character-info" or "scheduler" or "income" or "party" or "calendar" or "level" or "support" or "announcements" or "notifications" or "settings" or "key" ? StartPage : "characters";
    public bool MarkRemindersRead()
    {
        var changed = false;
        foreach (var notice in ReminderNotices.Where(notice => !notice.Read)) { notice.Read = true; changed = true; }
        return changed;
    }
    public bool MarkExpiredBossRemindersRead(DateTimeOffset now)
    {
        var changed = false;
        foreach (var notice in ReminderNotices)
        {
            if (notice.Read || notice.Kind != ReminderKind.WeeklyBoss || notice.AnnouncementTitle is not null
                || notice.Reset == default || notice.Reset > now) continue;
            notice.Read = true;
            changed = true;
        }
        return changed;
    }
    public bool MarkInstalledUpdateNoticesRead(Version currentVersion)
    {
        var changed = false;
        foreach (var notice in ReminderNotices.Where(notice => !notice.Read))
        {
            if (notice.UpdateVersion() is not { } version || version > currentVersion) continue;
            notice.Read = true;
            changed = true;
        }
        return changed;
    }
    public bool MarkUpdateNoticesRead()
    {
        var changed = false;
        foreach (var notice in ReminderNotices.Where(notice => !notice.Read && notice.AnnouncementTitle == "앱 업데이트"))
        {
            notice.Read = true;
            changed = true;
        }
        return changed;
    }
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MapleDay", "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= FilePath;
        AppSettings settings;
        try { settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { settings = new(); }
        var now = DateTimeOffset.UtcNow;
        if (settings.InstalledAt is null || settings.InstalledAt < DateTimeOffset.UnixEpoch || settings.InstalledAt > now.AddMinutes(5))
        {
            settings.InstalledAt = EstimateInstalledAt(path, now);
            settings.InstallationDateNeedsSave = true;
        }
        return settings;
    }

    private static DateTimeOffset EstimateInstalledAt(string path, DateTimeOffset fallback)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                var created = new DateTimeOffset(Directory.GetCreationTimeUtc(folder), TimeSpan.Zero);
                if (created >= DateTimeOffset.UnixEpoch && created <= fallback.AddMinutes(5)) return created;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return fallback;
    }

    public void Save(string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, true);
            InstallationDateNeedsSave = false;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        Saved?.Invoke(this);
    }
}
