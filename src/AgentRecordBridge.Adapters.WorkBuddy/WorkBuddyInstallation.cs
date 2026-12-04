using System.Diagnostics;
using System.ComponentModel;
using Microsoft.Win32;
using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.WorkBuddy;

public interface IWorkBuddyInstallation
{
    /// <summary>Best-effort diagnostic version, not authorization to write a target store.</summary>
    string? Version();
}

public sealed class WorkBuddyInstallation : IWorkBuddyInstallation
{
    public string? Version()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var configured = Environment.GetEnvironmentVariable("AGENTRECORD_WORKBUDDY_EXE");
        if (!string.IsNullOrWhiteSpace(configured)) return ReadVersion(configured);
        foreach (var process in Process.GetProcessesByName("WorkBuddy"))
        {
            using (process)
            {
                try { if (process.MainModule?.FileName is { } path) return ReadVersion(path); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (var subkey in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var uninstall = hive.OpenSubKey(subkey);
                if (uninstall is null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var item = uninstall.OpenSubKey(name);
                    if (item?.GetValue("DisplayName") is not string title || !title.StartsWith("WorkBuddy", StringComparison.OrdinalIgnoreCase)) continue;
                    if (item.GetValue("DisplayIcon") is string icon)
                    {
                        var path = icon.Trim().Trim('"');
                        if (path.LastIndexOf(',') is var comma && comma > 0) path = path[..comma].Trim('"');
                        if (ReadVersion(path) is { } version) return version;
                    }
                }
            }
        return null;
    }
    private static string? ReadVersion(string path)
    {
        if (!File.Exists(path)) return null;
        SnapshotFiles.AssertLocalFile(path);
        return FileVersionInfo.GetVersionInfo(path).FileVersion;
    }
}
