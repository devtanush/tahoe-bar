using System;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace TahoeBar;

[Flags]
internal enum Quotas { None = 0, Maths = 1, Science = 2 }

internal static class Preferences
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "TahoeBar";
#if DESKTOP_SMOKE_TEST
    private static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "SmokePreferences");
#else
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TahoeBar");
#endif
    private static readonly string DurationFile = Path.Combine(DirectoryPath, "duration.txt");

    private static string StartupCommand => $"\"{Environment.ProcessPath}\"";

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string command &&
                command.Equals(StartupCommand, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
            else
                key.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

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
