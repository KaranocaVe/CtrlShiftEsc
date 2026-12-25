using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Cross-platform OS shell integration helpers (open file location, launch new task,
/// open folders, search online, and open user account settings).
/// </summary>
public static class ShellLauncher
{
    public static (bool Ok, string Message) OpenFileLocation(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return (false, "Executable path is not available for this process.");
        }

        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            return (false, $"Path does not exist: {filePath}");
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(filePath);
                Process.Start(psi);
                return (true, $"Revealed in Finder: {filePath}");
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    UseShellExecute = true,
                });
                return (true, $"Revealed in Explorer: {filePath}");
            }

            string dir = Directory.Exists(filePath)
                ? filePath
                : Path.GetDirectoryName(filePath) ?? "/";
            var linuxPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxPsi.ArgumentList.Add(dir);
            Process.Start(linuxPsi);
            return (true, $"Opened containing folder: {dir}");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to open file location: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) OpenFolder(string folderPath)
    {
        try
        {
            Directory.CreateDirectory(folderPath);
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(folderPath);
                Process.Start(psi);
                return (true, folderPath);
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"")
                {
                    UseShellExecute = true,
                });
                return (true, folderPath);
            }

            var linuxPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxPsi.ArgumentList.Add(folderPath);
            Process.Start(linuxPsi);
            return (true, folderPath);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string Message) SearchOnline(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return (false, "Empty query.");
        }

        string url = $"https://www.bing.com/search?q={Uri.EscapeDataString(query)}";
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
                Process.Start(psi);
                return (true, url);
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return (true, url);
            }

            var linuxPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxPsi.ArgumentList.Add(url);
            Process.Start(linuxPsi);
            return (true, url);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string Message) OpenManageUserAccounts()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("x-apple.systempreferences:com.apple.Users-Groups-Settings.extension");
                Process.Start(psi);
                return (true, "Opened Users & Groups settings.");
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("ms-settings:otherusers") { UseShellExecute = true });
                return (true, "Opened Accounts settings.");
            }

            return (false, "Opening system user settings is desktop-environment specific on Linux.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string Message) RunNewTask(string commandLine, bool runElevated)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return (false, "Please enter a command or application path.");
        }

        string trimmed = commandLine.Trim();
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (runElevated)
                {
                    string escaped = trimmed.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    var psi = new ProcessStartInfo("osascript") { UseShellExecute = false };
                    psi.ArgumentList.Add("-e");
                    psi.ArgumentList.Add($"do shell script \"{escaped}\" with administrator privileges");
                    Process.Start(psi);
                    return (true, $"Requested elevated launch: {trimmed}");
                }

                if (trimmed.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    Directory.Exists(trimmed))
                {
                    var openPsi = new ProcessStartInfo("open") { UseShellExecute = false };
                    openPsi.ArgumentList.Add(trimmed);
                    Process.Start(openPsi);
                    return (true, $"Opened: {trimmed}");
                }

                var shPsi = new ProcessStartInfo("/bin/zsh") { UseShellExecute = false };
                shPsi.ArgumentList.Add("-lc");
                shPsi.ArgumentList.Add($"({trimmed}) >/dev/null 2>&1 &");
                Process.Start(shPsi);
                return (true, $"Started task: {trimmed}");
            }

            if (OperatingSystem.IsWindows())
            {
                (string file, string args) = SplitCommand(trimmed);
                var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
                if (runElevated)
                {
                    psi.Verb = "runas";
                }

                Process.Start(psi);
                return (true, $"Started task: {trimmed}");
            }

            if (runElevated)
            {
                var pkPsi = new ProcessStartInfo("pkexec") { UseShellExecute = false };
                pkPsi.ArgumentList.Add("/bin/sh");
                pkPsi.ArgumentList.Add("-c");
                pkPsi.ArgumentList.Add(trimmed);
                Process.Start(pkPsi);
                return (true, $"Requested elevated launch: {trimmed}");
            }

            var bashPsi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            bashPsi.ArgumentList.Add("-c");
            bashPsi.ArgumentList.Add($"({trimmed}) >/dev/null 2>&1 &");
            Process.Start(bashPsi);
            return (true, $"Started task: {trimmed}");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to start '{trimmed}': {ex.Message}");
        }
    }

    private static (string FileName, string Arguments) SplitCommand(string input)
    {
        if (input.StartsWith('"'))
        {
            int endQuote = input.IndexOf('"', 1);
            if (endQuote > 1)
            {
                string file = input[1..endQuote];
                string args = input[(endQuote + 1)..].Trim();
                return (file, args);
            }
        }

        int space = input.IndexOf(' ');
        if (space < 0)
        {
            return (input, string.Empty);
        }

        return (input[..space], input[(space + 1)..].Trim());
    }
}
