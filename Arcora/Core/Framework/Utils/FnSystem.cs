using Arcora.Core.Application.Profiles;
using Arcora.Core.Application.Profiles.Viewmodel;
using Arcora.Core.Framework.Config;
using Microsoft.Win32;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using UIX.ViewController.Engine.FrameworkElements.Loader;
using UIX.ViewController.Engine.Utils;

namespace Arcora.Core.Framework.Utils
{
    public partial class FnSystem
    {
        // Mutex to ensure single-instance behavior for the whole application process
        private static Mutex? _singleInstanceMutex;

        // Game folders in which IsExeFoundInPath found an executable (for the runtime of the app); read from several threads
        // (the library is built in Task.Run)
        private static readonly ConcurrentDictionary<string, bool> _foldersWithExe = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Tries to acquire a global mutex so only one instance of the application runs.
        /// Returns true if this is the first instance, false if another instance is already running.
        /// With waitForPrevious (restart), waits up to that long for the running instance to end.
        /// </summary>
        public static bool TryAcquireSingleInstance(TimeSpan waitForPrevious = default)
        {
            try
            {
                string mutexName = $"Global\\{AppConfig.Root.ApplicationName}_SingleInstance_Mutex";

                bool createdNew;
                _singleInstanceMutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out createdNew);

                if (createdNew)
                    return true;

                // Another instance holds the mutex; a restarting one releases it when its process ends
                if (waitForPrevious > TimeSpan.Zero && WaitForMutex(_singleInstanceMutex, waitForPrevious))
                    return true;

                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool WaitForMutex(Mutex mutex, TimeSpan timeout)
        {
            try
            {
                return mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                // The previous instance never releases it explicitly, it ends with the process: acquired all the same
                return true;
            }
        }

        public static bool SetAutoStart(bool enabled, bool startMinimized = false)
        {
            try
            {
                const string runKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
                string runValueName = AppConfig.Root.ApplicationName;

                using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(runKeyPath, true) ?? Registry.CurrentUser.CreateSubKey(runKeyPath);
                if (runKey == null)
                    return false;

                if (!enabled)
                {
                    runKey.DeleteValue(runValueName, false);
                    return true;
                }

                string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
                if (FnString.IsNullEmptyOrWhitespace(exePath))
                    exePath = Environment.ProcessPath;

                if (FnString.IsNullEmptyOrWhitespace(exePath) || !File.Exists(exePath))
                    return false;

                string args = startMinimized ? " --minimized" : string.Empty;
                runKey.SetValue(runValueName, $"\"{exePath}\"{args}", RegistryValueKind.String);

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<Executable> FindExecutables(string path)
        {
            List<Executable> foundExecutables = new List<Executable>();

            try
            {
                foreach (var file in Directory.GetFiles(path, "*.exe"))
                {
                    foundExecutables.Add(new Executable()
                    {
                        Name = Path.GetFileName(file),
                        IsSelected = true
                    });
                }

                foreach (var dir in Directory.GetDirectories(path))
                {
                    foundExecutables.AddRange(FindExecutables(dir));
                }
            }
            catch
            {
            }

            return foundExecutables;
        }

        public static List<Executable> SortOutExecutables(List<Executable> executables)
        {
            if (executables == null || executables.Count == 0)
                return new List<Executable>();

            var ratedExecutables = executables
                .Where(e => e != null && !FnString.IsNullEmptyOrWhitespace(e.Name))
                .Select(e => new RatedExecutable
                {
                    Executable = e,
                    NormalizedName = NormalizeName(e.Name),
                    Score = RateExecutable(e.Name)
                })
                .ToList();

            bool hasClearlyPlayableExe = ratedExecutables.Any(x => x.Score >= 40);

            List<Executable> result = ratedExecutables
                .Where(x =>
                {
                    if (FnString.IsNullEmptyOrWhitespace(x.NormalizedName))
                        return false;

                    if (IsHardBlocked(x.NormalizedName))
                        return false;

                    if (x.Score < 0)
                        return false;

                    if (hasClearlyPlayableExe && IsProbablyLauncher(x.NormalizedName) && x.Score < 40)
                        return false;

                    return true;
                })
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Executable.Name.Length)
                .DistinctBy(x => x.NormalizedName)
                .Select(x => x.Executable)
                .ToList();

            if (result.Count == 0)
            {
                result = ratedExecutables
                    .Where(x => !IsHardBlocked(x.NormalizedName))
                    .OrderByDescending(x => x.Score)
                    .ThenBy(x => x.Executable.Name.Length)
                    .DistinctBy(x => x.NormalizedName)
                    .Take(3)
                    .Select(x => x.Executable)
                    .ToList();
            }

            return result;
        }

        /// <summary>
        /// True if the folder or one of its subfolders contains an executable. Stops at the first one found: called for every
        /// tile when the library is built, and walking a whole game folder (thousands of folders) took seconds with a cold
        /// file system cache.
        /// A found executable is remembered for the runtime of the app, so only the first build of the library searches.
        /// Not remembered: whether the folder exists (checked every time, so an uninstalled game is noticed at once) and a
        /// search without result (searched again, so a game whose download finishes meanwhile becomes playable).
        /// </summary>
        public static bool IsExeFoundInPath(string path)
        {
            if (FnString.IsNullEmptyOrWhitespace(path))
                return false;

            if (!Directory.Exists(path))
                return false;

            string key = Path.TrimEndingDirectorySeparator(path.Trim());

            if (_foldersWithExe.ContainsKey(key))
                return true;

            if (!SearchExeInPath(path))
                return false;

            _foldersWithExe[key] = true;
            return true;
        }

        private static bool SearchExeInPath(string path)
        {
            try
            {
                // Same matching as Directory.GetFiles in FindExecutables (no attributes skipped, Win32 wildcards);
                // the files of a folder are returned before its subfolders are entered, so an exe in the game folder is found at once
                EnumerationOptions options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                    MatchType = MatchType.Win32
                };

                return Directory.EnumerateFiles(path, "*.exe", options).Any();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Determines whether the current process is running under a debugger or within a Visual Studio environment.
        /// </summary>
        /// <remarks>This method can be used to enable debug-specific behavior at runtime. It checks both
        /// for an attached debugger and for the presence of Visual Studio processes, which may indicate a development
        /// environment even if a debugger is not directly attached.</remarks>
        /// <returns>true if a debugger is attached or if the process is running inside Visual Studio; otherwise, false.</returns>
        public static bool IsDebug()
        {
#if DEBUG
            try
            {
                if (Debugger.IsAttached)
                    return true;

                var vs = Process.GetProcessesByName("devenv");
                if (vs != null && vs.Length > 0)
                    return true;
            }
            catch
            {
            }
#endif

            return false;
        }

        public static Dictionary<string, List<string>> GetRunningProcessesSnapshot(Dictionary<long, List<string>> executablesToSearch)
        {
            var executableNames = executablesToSearch.Values
                .SelectMany(executables => executables)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => !FnString.IsNullEmptyOrWhitespace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var runningProcesses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    if (!executableNames.Contains(process.ProcessName))
                        continue;

                    string? processPath = TryGetProcessImagePath(process.Id);
                    if (FnString.IsNullEmptyOrWhitespace(processPath))
                        continue;

                    if (!runningProcesses.TryGetValue(process.ProcessName, out List<string>? paths))
                    {
                        paths = new List<string>();
                        runningProcesses.Add(process.ProcessName, paths);
                    }

                    paths.Add(Path.GetFullPath(processPath));
                }
                catch
                {
                    // Some system and elevated processes do not expose MainModule.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return runningProcesses;
        }

        public static bool IsProcessRunningWithPathPart(IReadOnlyDictionary<string, List<string>> runningProcesses, string executable, string partialPath)
        {
            string executableName = Path.GetFileNameWithoutExtension(executable);
            string normalizedPartialPath = NormalizePathPart(partialPath);

            return runningProcesses.TryGetValue(executableName, out List<string>? processPaths) &&
                processPaths.Any(processPath =>
                    processPath.IndexOf(normalizedPartialPath, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// Returns the running processes of the given executables whose path contains partialPath (e.g. the game folder).
        /// The caller disposes the processes.
        /// </summary>
        public static List<Process> GetProcessesWithPathPart(IEnumerable<string> executables, string partialPath)
        {
            List<Process> result = new List<Process>();
            string normalizedPartialPath = NormalizePathPart(partialPath);

            foreach (string executable in executables)
            {
                foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
                {
                    string? processPath = TryGetProcessImagePath(process.Id);

                    if (processPath != null && processPath.IndexOf(normalizedPartialPath, StringComparison.OrdinalIgnoreCase) >= 0)
                        result.Add(process);
                    else
                        process.Dispose();
                }
            }

            return result;
        }

        private static string NormalizePathPart(string partialPath)
        {
            return Path.GetFullPath(partialPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// Stores the given bitmap image in the app data temp cover path and returns the full path and file name
        /// </summary>
        /// <param name="croppedImage"></param>
        /// <returns>Tuple (fullPath, fileName)</returns>
        public static async Task<(string fullpath, string fileName)> SaveCroppedImageTempPath(BitmapImage croppedImage, UIXLoader loader)
        {
            if (loader != null)
                loader.Begin();

            string pathReturn = string.Empty;
            string fileNameReturn = string.Empty;

            try
            {
                await Task.Run(async () =>
                {
                    fileNameReturn = CFProfilesEditApp.GetGUIDCoverName("jpg");

                    pathReturn = System.IO.Path.Join(AppConfig.Temp.ProfileCoversDirectoryPath, fileNameReturn);

                    CFProfilesEditApp.SaveProfileCover(croppedImage, pathReturn);
                });

                if (loader != null)
                    loader.Stop();
            }
            catch (Exception e)
            {
                if (loader != null)
                    loader.Stop();
            }

            return (pathReturn, fileNameReturn);
        }

        public static string? TryGetProcessImagePath(int pid)
        {
            IntPtr handle = WinAPI.OpenProcess(WinAPI.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero)
                return null;

            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return WinAPI.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally
            {
                WinAPI.CloseHandle(handle);
            }
        }

        private static int RateExecutable(string exeName)
        {
            string name = NormalizeName(exeName);
            int score = 0;

            if (FnString.IsNullEmptyOrWhitespace(name))
                return -1000;

            if (IsHardBlocked(name))
                return -1000;

            foreach (string exactName in ExactToolNames)
            {
                if (name == exactName)
                    score -= 500;
            }

            foreach (string token in StrongNegativeTokens)
            {
                if (ContainsToken(name, token))
                    score -= 120;
            }

            foreach (string token in MediumNegativeTokens)
            {
                if (ContainsToken(name, token))
                    score -= 60;
            }

            foreach (string token in SoftNegativeTokens)
            {
                if (ContainsToken(name, token))
                    score -= 15;
            }

            foreach (string token in PositiveTokens)
            {
                if (ContainsToken(name, token))
                    score += 20;
            }

            if (Regex.IsMatch(name, @"\bwin64\b"))
                score += 20;

            if (Regex.IsMatch(name, @"\bx64\b"))
                score += 15;

            if (Regex.IsMatch(name, @"\bshipping\b"))
                score += 35;

            if (Regex.IsMatch(name, @"\bgame\b"))
                score += 20;

            if (Regex.IsMatch(name, @"\bclient\b"))
                score += 10;

            if (Regex.IsMatch(name, @"\bserver\b"))
                score -= 120;

            if (Regex.IsMatch(name, @"\beditor\b"))
                score -= 150;

            if (Regex.IsMatch(name, @"\btool\b"))
                score -= 120;

            if (Regex.IsMatch(name, @"\bviewer\b"))
                score -= 120;

            if (Regex.IsMatch(name, @"\bcompiler\b"))
                score -= 150;

            if (Regex.IsMatch(name, @"\bconvert\b"))
                score -= 100;

            if (Regex.IsMatch(name, @"\bpublish\b"))
                score -= 120;

            if (Regex.IsMatch(name, @"\bdebug\b"))
                score -= 60;

            if (Regex.IsMatch(name, @"\btest\b"))
                score -= 60;

            if (Regex.IsMatch(name, @"\bdemo\b"))
                score -= 40;

            if (IsProbablyLauncher(name))
                score -= 10;

            if (LooksLikePrimaryGameExe(name))
                score += 40;

            return score;
        }

        private static bool IsHardBlocked(string name)
        {
            if (FnString.IsNullEmptyOrWhitespace(name))
                return true;

            if (HardBlockedNames.Any(blocked => name == blocked))
                return true;

            if (ExactToolNames.Any(tool => name == tool))
                return true;

            foreach (string token in HardBlockedTokens)
            {
                if (ContainsToken(name, token))
                    return true;
            }

            return false;
        }

        private static bool IsProbablyLauncher(string name)
        {
            return ContainsToken(name, "launcher")
                || ContainsToken(name, "launch")
                || ContainsToken(name, "start")
                || ContainsToken(name, "bootstrap");
        }

        private static bool LooksLikePrimaryGameExe(string name)
        {
            if (FnString.IsNullEmptyOrWhitespace(name))
                return false;

            if (IsHardBlocked(name))
                return false;

            if (StrongNegativeTokens.Any(t => ContainsToken(name, t)))
                return false;

            if (MediumNegativeTokens.Any(t => ContainsToken(name, t)))
                return false;

            if (HardBlockedTokens.Any(t => ContainsToken(name, t)))
                return false;

            if (Regex.IsMatch(name, @"^[a-z0-9]{2,20}$"))
                return true;

            if (Regex.IsMatch(name, @"^[a-z0-9\s]{2,30}$"))
                return true;

            return false;
        }

        private static string NormalizeName(string name)
        {
            if (FnString.IsNullEmptyOrWhitespace(name))
                return string.Empty;

            name = name.Trim().ToLowerInvariant();

            if (name.EndsWith(".exe"))
                name = name[..^4];

            name = name.Replace("_", " ");
            name = name.Replace("-", " ");
            name = Regex.Replace(name, @"\s+", " ").Trim();

            return name;
        }

        private static bool ContainsToken(string input, string token)
        {
            if (FnString.IsNullEmptyOrWhitespace(input) || FnString.IsNullEmptyOrWhitespace(token))
                return false;

            string escapedToken = Regex.Escape(token).Replace("\\ ", @"\s+");
            string pattern = $@"(?<![a-z0-9]){escapedToken}(?![a-z0-9])";

            if (Regex.IsMatch(input, pattern))
                return true;

            return input.Contains(token, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class RatedExecutable
        {
            public required Executable Executable { get; set; }
            public required string NormalizedName { get; set; }
            public int Score { get; set; }
        }

        private static readonly string[] HardBlockedNames =
        {
            "crashreporter",
            "crashreportclient",
            "crashpad handler",
            "crashpadhandler",
            "unitycrashhandler",
            "unitycrashhandler64",
            "unrealcrashhandler",
            "unrealcrashreporter",
            "werfault",
            "7z",
            "7za",
            "7zr",
            "unins000",
            "vcredist",
            "dxsetup",
            "vc redist",
            "vc_redist",
            "eula",
            "register",
            "install",
            "installer",
            "setup",
            "uninstall"
        };

        private static readonly string[] ExactToolNames =
        {
            "bspzip",
            "captioncompiler",
            "demoinfo",
            "dmxconvert",
            "dmxedit",
            "elementviewer",
            "fixenvmapmasks",
            "glview",
            "hammer",
            "height2normal",
            "height2ssbump",
            "hlfaceposer",
            "hlmv",
            "mdl2legacy",
            "mksheet",
            "motionmapper",
            "normal2ssbump",
            "pfm2tgas",
            "qceyes",
            "shadercompile",
            "splitskybox",
            "studiomdl",
            "vbsp",
            "vbspinfo",
            "vpk",
            "vrad",
            "vtex",
            "vtf2tga",
            "vvis"
        };

        private static readonly string[] HardBlockedTokens =
        {
            "crash",
            "reporter",
            "crashpad",
            "bugreport",
            "updater",
            "patcher",
            "installer",
            "uninstall",
            "redist",
            "redistributable",
            "telemetry",
            "benchmark",
            "diagnostic",
            "configtool",
            "tool",
            "tools",
            "compiler",
            "viewer",
            "editor",
            "convert",
            "converter",
            "publish",
            "faceposer",
            "shadercompile",
            "studiomdl",
            "hammer",
            "vtex",
            "vrad",
            "vbsp",
            "vvis",
            "vpk",
            "qceyes",
            "glview",
            "elementviewer",
            "dmxedit",
            "dmxconvert",
            "captioncompiler",
            "motionmapper",
            "mksheet",
            "pfm2tgas",
            "vtf2tga",
            "height2normal",
            "height2ssbump",
            "normal2ssbump",
            "fixenvmapmasks",
            "demoinfo",
            "hlmv",
            "mdl2legacy"
        };

        private static readonly string[] StrongNegativeTokens =
        {
            "crash",
            "reporter",
            "updater",
            "patcher",
            "installer",
            "uninstall",
            "redist",
            "redistributable",
            "benchmark",
            "telemetry",
            "helper",
            "diagnostic",
            "configtool",
            "compiler",
            "viewer",
            "editor",
            "convert",
            "converter",
            "publish",
            "sdk",
            "modtools",
            "tool",
            "tools"
        };

        private static readonly string[] MediumNegativeTokens =
        {
            "bootstrap",
            "repair",
            "service",
            "assistant",
            "checker",
            "eac",
            "battleye",
            "anticheat",
            "config",
            "settings",
            "dedicated",
            "server",
            "test",
            "debug",
            "demo"
        };

        private static readonly string[] SoftNegativeTokens =
        {
            "launcher",
            "launch",
            "start"
        };

        private static readonly string[] PositiveTokens =
        {
            "game",
            "shipping",
            "win64",
            "x64",
            "client"
        };

        private static class WinAPI
        {
            public const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool CloseHandle(IntPtr hObject);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
        }
    }
}
