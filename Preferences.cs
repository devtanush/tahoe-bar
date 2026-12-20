using System;
using System.Globalization;
using System.IO;

namespace TahoeBar;

[Flags]
internal enum Quotas { None = 0, Maths = 1, Science = 2 }

internal static class Preferences
{
#if DESKTOP_SMOKE_TEST
    private static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "SmokePreferences");
#else
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TahoeBar");
#endif
    private static readonly string DurationFile = Path.Combine(DirectoryPath, "duration.txt");
    private static readonly string PinFile = Path.Combine(DirectoryPath, "pinned.txt");

    public static bool StartsWithWindows { get => StartupRegistration.Enabled; set => StartupRegistration.Enabled = value; }

    public static bool LoadPinned()
    {
        try { return bool.TryParse(File.ReadAllText(PinFile), out bool pinned) && pinned; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static void SavePinned(bool pinned) => SaveText(PinFile, pinned.ToString());

    public static TimeSpan LoadDuration()
    {
        try
        {
            if (int.TryParse(File.ReadAllText(DurationFile), out int seconds) && seconds is >= 1 and <= 5999)
                return TimeSpan.FromSeconds(seconds);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return TimeSpan.FromMinutes(25);
    }

    public static void SaveDuration(TimeSpan duration)
        => SaveText(DurationFile, ((int)duration.TotalSeconds).ToString(CultureInfo.InvariantCulture));

    public static Quotas LoadQuotas(DateOnly date)
    {
        try
        {
            string record = File.ReadAllText(QuotaFile(date));
            if (int.TryParse(record, NumberStyles.None, CultureInfo.InvariantCulture, out var completed) &&
                completed is >= 0 and <= (int)(Quotas.Maths | Quotas.Science))
                return (Quotas)completed;

            throw new IOException("The daily quota record is invalid.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return Quotas.None;
        }
    }

    public static void SaveQuotas(DateOnly date, Quotas completed)
        => SaveText(QuotaFile(date), ((int)completed).ToString(CultureInfo.InvariantCulture));

    private static string QuotaFile(DateOnly date)
        => Path.Combine(DirectoryPath, "DailyQuotas", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt");

    private static void SaveText(string path, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        File.WriteAllText(pending, value);
        File.Move(pending, path, overwrite: true);
    }
}
