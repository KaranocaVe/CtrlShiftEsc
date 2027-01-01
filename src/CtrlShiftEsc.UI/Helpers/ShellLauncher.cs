using System.Diagnostics;
using System.Runtime.InteropServices;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Cross-platform OS shell integration helpers (open file location, launch new task,
/// open folders, search online, and open user account settings).
/// </summary>
public static partial class ShellLauncher
{
    public static (bool Ok, string Message) OpenFileProperties(string? filePath)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return (false, loc.GetString("Str.Error.PathUnavailable", "File path is not available for this process."));
        }

        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            return (false, loc.FormatString("Str.Error.PathNotFound", filePath));
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                bool launched;
                unsafe
                {
                    fixed (char* pVerb = "properties")
                    fixed (char* pFile = filePath)
                    {
                        var info = new ShellExecuteInfoW
                        {
                            cbSize = sizeof(ShellExecuteInfoW),
                            fMask = SeeMaskInvokeIdList,
                            lpVerb = pVerb,
                            lpFile = pFile,
                            nShow = SwShow,
                        };
                        launched = ShellExecuteExW(ref info);
                    }
                }

                if (launched)
                {
                    return (true, string.Empty);
                }

                return (false, loc.FormatString("Str.Error.OpenFailed", filePath));
            }

            if (OperatingSystem.IsMacOS())
            {
                string escaped = filePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
                var psi = new ProcessStartInfo("osascript") { UseShellExecute = false };
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add($"tell application \"Finder\" to open information window of (POSIX file \"{escaped}\" as alias)");
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add("tell application \"Finder\" to activate");
                Process.Start(psi);
                return (true, string.Empty);
            }

            return OpenFileLocation(filePath);
        }
        catch (Exception ex)
        {
            return (false, loc.FormatString("Str.Error.StartFailed", filePath, ex.Message));
        }
    }

    private const uint SeeMaskInvokeIdList = 0x0000000C;
    private const int SwShow = 5;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShellExecuteInfoW
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        public char* lpVerb;
        public char* lpFile;
        public char* lpParameters;
        public char* lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;
        public char* lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon;
        public nint hProcess;
    }

    [LibraryImport("shell32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ShellExecuteExW(ref ShellExecuteInfoW lpExecInfo);

    public static (bool Ok, string Message) OpenFileLocation(string? filePath)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return (false, loc.GetString("Str.Error.PathUnavailable", "File path is not available for this process."));
        }

        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            return (false, loc.FormatString("Str.Error.PathNotFound", filePath));
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(filePath);
                Process.Start(psi);
                return (true, string.Empty);
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    UseShellExecute = true,
                });
                return (true, string.Empty);
            }

            string dir = Directory.Exists(filePath)
                ? filePath
                : Path.GetDirectoryName(filePath) ?? "/";
            var linuxPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxPsi.ArgumentList.Add(dir);
            Process.Start(linuxPsi);
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, loc.FormatString("Str.Error.StartFailed", filePath, ex.Message));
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

    public static (bool Ok, string Message) OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (false, "Invalid HTTP/HTTPS URL.");
        }

        string safeUrl = uri.AbsoluteUri;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add(safeUrl);
                Process.Start(psi);
                return (true, safeUrl);
            }

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
                return (true, safeUrl);
            }

            var linuxPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            linuxPsi.ArgumentList.Add(safeUrl);
            Process.Start(linuxPsi);
            return (true, safeUrl);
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

        return OpenUrl($"https://www.bing.com/search?q={Uri.EscapeDataString(query)}");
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

    /// <summary>
    /// Launches or activates an application directly by its executable or bundle path
    /// without shell word-splitting, properly handling paths containing spaces and macOS <c>.app</c> bundles.
    /// </summary>
    public static (bool Ok, string Message) OpenApplication(string? rawPath)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return (false, loc.GetString("Str.Error.PathUnavailable", "File path is not available for this process."));
        }

        string target = StripOuterQuotes(rawPath.Trim());
        if (OperatingSystem.IsMacOS())
        {
            int appIdx = target.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
            if (appIdx > 0)
            {
                target = target[..(appIdx + 4)];
            }
        }

        if (!File.Exists(target) && !Directory.Exists(target))
        {
            return (false, loc.FormatString("Str.Error.PathNotFound", target));
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || Directory.Exists(target) || !IsUnixExecutable(target))
                {
                    var openPsi = new ProcessStartInfo("open")
                    {
                        UseShellExecute = false,
                        RedirectStandardError = true,
                    };
                    openPsi.ArgumentList.Add(target);
                    using Process? proc = Process.Start(openPsi);
                    if (proc is not null && proc.WaitForExit(3000) && proc.ExitCode != 0)
                    {
                        string err = proc.StandardError.ReadToEnd().Trim();
                        return (false, string.IsNullOrEmpty(err) ? loc.FormatString("Str.Error.OpenFailed", target) : err);
                    }

                    return (true, string.Empty);
                }

                var binPsi = new ProcessStartInfo(target)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty,
                };
                Process.Start(binPsi);
                return (true, string.Empty);
            }

            if (OperatingSystem.IsWindows())
            {
                var winPsi = new ProcessStartInfo(target)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Directory.Exists(target) ? target : (Path.GetDirectoryName(target) ?? string.Empty),
                };
                Process.Start(winPsi);
                return (true, string.Empty);
            }

            if (Directory.Exists(target) || target.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) || !IsUnixExecutable(target))
            {
                var xdgPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                xdgPsi.ArgumentList.Add(target);
                Process.Start(xdgPsi);
                return (true, string.Empty);
            }

            var linuxPsi = new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target) ?? string.Empty,
            };
            Process.Start(linuxPsi);
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, loc.FormatString("Str.Error.StartFailed", target, ex.Message));
        }
    }

    public static (bool Ok, string Message) RunNewTask(string commandLine, bool runElevated)
    {
        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return (false, loc.GetString("Str.Error.EnterCommand", "Please enter a command or application path."));
        }

        string trimmed = commandLine.Trim();
        string unquoted = StripOuterQuotes(trimmed);
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (runElevated)
                {
                    string shellCmd = unquoted.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                        ? (unquoted.Contains('/')
                            ? $"open \"{unquoted.Replace("\"", "\\\"")}\""
                            : $"open -a \"{unquoted.Replace("\"", "\\\"")}\"")
                        : trimmed;
                    string escaped = shellCmd.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    var psi = new ProcessStartInfo("osascript")
                    {
                        UseShellExecute = false,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("-e");
                    psi.ArgumentList.Add($"do shell script \"{escaped}\" with administrator privileges");
                    Process.Start(psi);
                    return (true, string.Empty);
                }

                if (unquoted.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    var openPsi = new ProcessStartInfo("open")
                    {
                        UseShellExecute = false,
                        RedirectStandardError = true,
                    };
                    if (!unquoted.Contains('/') && !Directory.Exists(unquoted))
                    {
                        openPsi.ArgumentList.Add("-a");
                    }

                    openPsi.ArgumentList.Add(unquoted);
                    using Process? proc = Process.Start(openPsi);
                    if (proc is not null && proc.WaitForExit(3000) && proc.ExitCode != 0)
                    {
                        string err = proc.StandardError.ReadToEnd().Trim();
                        return (false, string.IsNullOrEmpty(err) ? loc.FormatString("Str.Error.OpenFailed", unquoted) : err);
                    }

                    return (true, string.Empty);
                }

                if (unquoted.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    unquoted.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    Directory.Exists(unquoted) ||
                    File.Exists(unquoted) && !IsUnixExecutable(unquoted))
                {
                    var openPsi = new ProcessStartInfo("open")
                    {
                        UseShellExecute = false,
                        RedirectStandardError = true,
                    };
                    openPsi.ArgumentList.Add(unquoted);
                    using Process? proc = Process.Start(openPsi);
                    if (proc is not null && proc.WaitForExit(3000) && proc.ExitCode != 0)
                    {
                        string err = proc.StandardError.ReadToEnd().Trim();
                        return (false, string.IsNullOrEmpty(err) ? loc.FormatString("Str.Error.OpenFailed", unquoted) : err);
                    }

                    return (true, string.Empty);
                }

                (string cmdToken, _) = SplitCommand(trimmed);
                if (!CanResolveUnixCommand(cmdToken))
                {
                    return (false, loc.FormatString("Str.Error.CannotFindFile", cmdToken));
                }

                var shPsi = new ProcessStartInfo("/bin/zsh") { UseShellExecute = false };
                shPsi.ArgumentList.Add("-lc");
                shPsi.ArgumentList.Add($"({trimmed}) >/dev/null 2>&1 &");
                Process.Start(shPsi);
                return (true, string.Empty);
            }

            if (OperatingSystem.IsWindows())
            {
                (string file, string args) = SplitWindowsCommand(trimmed);
                var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
                if (runElevated)
                {
                    psi.Verb = "runas";
                }

                Process.Start(psi);
                return (true, string.Empty);
            }

            if (unquoted.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                unquoted.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(unquoted))
            {
                var xdgPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                xdgPsi.ArgumentList.Add(unquoted);
                Process.Start(xdgPsi);
                return (true, string.Empty);
            }

            if (runElevated)
            {
                var pkPsi = new ProcessStartInfo("pkexec") { UseShellExecute = false };
                pkPsi.ArgumentList.Add("/bin/sh");
                pkPsi.ArgumentList.Add("-c");
                pkPsi.ArgumentList.Add(trimmed);
                Process.Start(pkPsi);
                return (true, string.Empty);
            }

            (string linuxToken, _) = SplitCommand(trimmed);
            if (!CanResolveUnixCommand(linuxToken))
            {
                return (false, loc.FormatString("Str.Error.CannotFindFile", linuxToken));
            }

            var bashPsi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            bashPsi.ArgumentList.Add("-c");
            bashPsi.ArgumentList.Add($"({trimmed}) >/dev/null 2>&1 &");
            Process.Start(bashPsi);
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, loc.FormatString("Str.Error.StartFailed", trimmed, ex.Message));
        }
    }

    internal static string StripOuterQuotes(string value) =>
        value.Length >= 2 &&
        ((value.StartsWith('"') && value.EndsWith('"')) || (value.StartsWith('\'') && value.EndsWith('\'')))
            ? value[1..^1]
            : value;

    private static bool IsUnixExecutable(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return false;
            }

            UnixFileMode mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool CanResolveUnixCommand(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        string clean = StripOuterQuotes(token);
        if (clean.Contains('/'))
        {
            return File.Exists(clean) || Directory.Exists(clean);
        }

        // Allow shell metacharacters/pipelines through directly.
        if (clean.IndexOfAny(['|', ';', '&', '$', '`', '(']) >= 0)
        {
            return true;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, clean);
                if (File.Exists(candidate))
                {
                    return true;
                }
            }
        }

        // Check macOS/Linux standard shells/builtins quickly.
        return clean is "open" or "cd" or "echo" or "export" or "env";
    }

    internal static (string FileName, string Arguments) SplitWindowsCommand(string input)
    {
        if (input.StartsWith('"'))
        {
            return SplitCommand(input);
        }

        if (File.Exists(input) || Directory.Exists(input))
        {
            return (input, string.Empty);
        }

        // Progressively test space-separated prefixes so unquoted paths with spaces (e.g. C:\Program Files\...) work.
        int searchIdx = 0;
        while ((searchIdx = input.IndexOf(' ', searchIdx)) > 0)
        {
            string candidate = input[..searchIdx];
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return (candidate, input[(searchIdx + 1)..].Trim());
            }

            searchIdx++;
        }

        return SplitCommand(input);
    }

    internal static (string FileName, string Arguments) SplitCommand(string input)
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
