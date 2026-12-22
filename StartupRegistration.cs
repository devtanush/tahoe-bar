using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;

namespace TahoeBar;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "TahoeBar";
    private static readonly object Gate = new();
    private static string TaskName => "Tahoe Bar - " + Environment.UserName;
    private static string Executable => Environment.ProcessPath ?? throw new IOException("Tahoe Bar's executable path is unavailable.");
    private static string StartupCommand => $"\"{Executable}\"";

    internal static bool Enabled
    {
        get { lock (Gate) return LegacyEnabled() || ScheduledEnabled(); }
        set
        {
            lock (Gate)
            {
                if (value) Enable();
                else Disable();
            }
        }
    }

    internal static void Migrate()
    {
        lock (Gate)
        {
            // Existing users retain their preference, while new users remain opted out.
            if (LegacyEnabled() || ScheduledEnabled(needsUpgrade: true)) Enable();
        }
    }

    private static bool LegacyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string command && command.Equals(StartupCommand, StringComparison.OrdinalIgnoreCase);
    }

    private static void Enable()
    {
        bool scheduled = false;
        try
        {
            WithFolder((service, folder) =>
            {
                using var identity = WindowsIdentity.GetCurrent();
                string user = identity.User?.Value ?? identity.Name;
                var xml = TaskXml(user);
                object registered = folder.RegisterTask(TaskName, xml, 6, user, null, 3, null);
                try { scheduled = IsEnabledTask(registered); }
                finally { Release(registered); }
            });
        }
        catch (Exception error) when (SchedulerUnavailable(error))
        {
            scheduled = ScheduledEnabled();
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (scheduled)
            key.DeleteValue(RunName, throwOnMissingValue: false);
        else
            key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
    }

    private static void Disable()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            key.DeleteValue(RunName, throwOnMissingValue: false);
        try
        {
            WithFolder((_, folder) =>
            {
                var task = FindTask(folder);
                if (task is null) return;
                try
                {
                    if (OwnsTask(task)) folder.DeleteTask(TaskName, 0);
                }
                finally { Release(task); }
            });
        }
        catch (Exception error) when (SchedulerUnavailable(error))
        {
            throw new IOException("Windows could not remove the Tahoe Bar logon task.", error);
        }
    }

    private static bool ScheduledEnabled(bool needsUpgrade = false)
    {
        bool enabled = false;
        try
        {
            WithFolder((_, folder) =>
            {
                var task = FindTask(folder);
                if (task is null) return;
                try
                {
                    enabled = IsEnabledTask(task);
                    if (enabled && needsUpgrade)
                    {
                        var xml = XDocument.Parse((string)((dynamic)task).Xml);
                        XNamespace ns = xml.Root!.Name.Namespace;
                        enabled = (string?)xml.Root.Element(ns + "Settings")?.Element(ns + "Priority") != "4";
                    }
                }
                finally { Release(task); }
            });
        }
        catch (Exception error) when (SchedulerUnavailable(error)) { }
        return enabled;
    }

    private static bool IsEnabledTask(object task) => (bool)((dynamic)task).Enabled && OwnsTask(task);

    private static bool OwnsTask(object task)
    {
        var xml = XDocument.Parse((string)((dynamic)task).Xml);
        string? command = xml.Descendants().FirstOrDefault(element => element.Name.LocalName == "Command")?.Value;
        return command?.Equals(Executable, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static object? FindTask(dynamic folder)
    {
        try { return folder.GetTask(TaskName); }
        catch (COMException error) when (error.HResult == unchecked((int)0x80070002)) { return null; }
    }

    private static void WithFolder(Action<dynamic, dynamic> action)
    {
        object? service = null, folder = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new IOException("Task Scheduler is unavailable.");
            service = Activator.CreateInstance(type) ?? throw new IOException("Task Scheduler could not be opened.");
            ((dynamic)service).Connect();
            folder = ((dynamic)service).GetFolder(@"\");
            action(service, folder);
        }
        finally
        {
            Release(folder);
            Release(service);
        }
    }

    private static string TaskXml(string user)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement Element(string name, object? value = null) => new(ns + name, value);
        return new XElement(ns + "Task", new XAttribute("version", "1.2"),
            Element("RegistrationInfo", Element("Description", "Start Tahoe Bar at Windows sign-in")),
            Element("Triggers", Element("LogonTrigger", new object[] { Element("Enabled", true), Element("UserId", user), Element("Delay", "PT0S") })),
            Element("Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"),
                Element("UserId", user), Element("LogonType", "InteractiveToken"), Element("RunLevel", "LeastPrivilege"))),
            Element("Settings", new object[] { Element("MultipleInstancesPolicy", "IgnoreNew"),
                Element("DisallowStartIfOnBatteries", false), Element("StopIfGoingOnBatteries", false),
                Element("StartWhenAvailable", true), Element("ExecutionTimeLimit", "PT0S"),
                Element("RunOnlyIfNetworkAvailable", false), Element("RunOnlyIfIdle", false),
                Element("Enabled", true), Element("Priority", 4) }),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                Element("Exec", new object[] { Element("Command", Executable), Element("WorkingDirectory", Path.GetDirectoryName(Executable)) })))
            .ToString(SaveOptions.DisableFormatting);
    }

    private static bool SchedulerUnavailable(Exception error) => error is COMException or IOException or
        UnauthorizedAccessException or SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }
}
