namespace MatCMS.Plugin.Ablage;

/// <summary>The settings of the store (Admin → Ablage → Einstellungen).</summary>
public static class AblageSettings
{
    public const string Title = "title", MaxMb = "maxMb", TrashDays = "trashDays", TwoFactor = "twoFactor";

    /// <summary>The largest upload a route accepts at all; the setting chooses below it.</summary>
    public const int HardMaxMb = 200;

    public static void Declare(ISettingsBuilder s)
    {
        s.Add(new SettingSpec(Title, "ablage.set.title") { Help = "ablage.set.titleHelp", Group = "ablage.set.group" });
        s.Number(MaxMb, "ablage.set.maxMb", 25, 1, HardMaxMb, "ablage.set.maxMbHelp");
        s.Number(TrashDays, "ablage.set.trashDays", 30, 1, 3650, "ablage.set.trashDaysHelp");
        s.Choice(TwoFactor, "ablage.set.twoFactor", "", new[]
        {
            new FieldOption("", "ablage.set.twoFactorOff"), new FieldOption("write", "ablage.set.twoFactorWrite"), new FieldOption("all", "ablage.set.twoFactorAll")
        }, "ablage.set.twoFactorHelp");
    }

    /// <summary>The area's name: the setting, else "Dokumente"/"Documents".</summary>
    public static string AreaTitle(IPluginContext ctx)
    {
        var t = ctx.Settings.Get(Title).Trim();
        return t.Length > 0 ? t : ctx.T("ablage.area");
    }

    public static long MaxBytes(IPluginContext ctx) => Math.Clamp(ctx.Settings.GetInt(MaxMb, 25), 1, HardMaxMb) * 1024L * 1024L;

    public static int Days(IPluginContext ctx) => (int)Math.Clamp(ctx.Settings.GetInt(TrashDays, 30), 1, 3650);

    public static string TwoFactorRule(IPluginContext ctx) => ctx.Settings.Get(TwoFactor) is "write" or "all" ? ctx.Settings.Get(TwoFactor) : "";
}
