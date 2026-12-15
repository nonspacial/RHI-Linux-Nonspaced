using System.Diagnostics;

namespace RHI.Desktop;

/// <summary>
/// #328 (upstream MainWindow.RestartRhi, 2.9.6.4): Settings › General › Language's Restart now. A small shell waits for
/// this process to end (so the single-instance hand-off and the deployment instance gate never see two RHIs), then starts
/// RHI again the way it was started — the AppImage, the published binary, or <c>dotnet RHI.dll</c> — without this run's
/// arguments (a <c>--launch</c> must not start its game again), and the new RHI opens on Settings › General.
/// </summary>
internal static class AppRestart
{
    /// <summary>Set for the restarted RHI only; it opens Settings on this section and clears the variable at once.</summary>
    internal const string OpenSettingsVariable = "RHI_RESTART_OPEN_SETTINGS";

    /// <summary>What starts RHI again: the AppImage when running from one, the dotnet host with the app's dll, else the
    /// executable. Null when there is nothing to start.</summary>
    internal static (string File, IReadOnlyList<string> Arguments)? Command(string? appImage, string? processPath, IReadOnlyList<string> commandLine)
    {
        if (!string.IsNullOrWhiteSpace(appImage) && File.Exists(appImage)) return (appImage, []);
        if (string.IsNullOrWhiteSpace(processPath)) return null;
        var host = Path.GetFileNameWithoutExtension(processPath);
        if (host.Equals("dotnet", StringComparison.Ordinal))
            return commandLine.Count > 0 && commandLine[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? (processPath, [commandLine[0]]) : null;
        return (processPath, []);
    }

    /// <summary>The shell that waits for <paramref name="pid"/> to end, then runs <paramref name="command"/>.</summary>
    internal static ProcessStartInfo StartInfo(int pid, (string File, IReadOnlyList<string> Arguments) command, string section)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("while kill -0 \"$0\" 2>/dev/null; do sleep 0.2; done; exec \"$@\"");
        start.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(command.File);
        foreach (var argument in command.Arguments) start.ArgumentList.Add(argument);
        start.Environment[OpenSettingsVariable] = section;
        return start;
    }

    /// <summary>Starts the waiting shell; false (logged) when RHI can't be started again, so the caller says so.</summary>
    internal static bool TryStart(string section)
    {
        try
        {
            if (Command(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.ProcessPath, Environment.GetCommandLineArgs()) is not { } command)
                return false;
            using var process = Process.Start(StartInfo(Environment.ProcessId, command, section));
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            RHI.Core.Services.AppLog.Warn("restart", "Could not start RHI again", ex);
            return false;
        }
    }

    /// <summary>The section this RHI was restarted to open (once): read and cleared, so games started later don't inherit it.</summary>
    internal static string? TakeOpenSettingsRequest()
    {
        var section = Environment.GetEnvironmentVariable(OpenSettingsVariable);
        Environment.SetEnvironmentVariable(OpenSettingsVariable, null);
        return string.IsNullOrWhiteSpace(section) ? null : section;
    }
}
