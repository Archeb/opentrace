using System;
#if NET8_0_OR_GREATER
using System.Buffers.Binary;
#endif
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.IO;
using Resources = OpenTrace.Properties.Resources;
using OpenTrace.Properties;
using System.Collections.Generic;
using OpenTrace.Models;
using OpenTrace.Infrastructure;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading;
using Eto.Forms;

namespace OpenTrace.Services
{
    class ExceptionalOutputEventArgs : EventArgs
    {
        public bool IsErrorOutput { get; set; }
        public string Output { get; set; }
        public ExceptionalOutputEventArgs(bool isErrorOutput, string output)
        {
            IsErrorOutput = isErrorOutput;
            Output = output;
        }
    }
    class AppQuitEventArgs : EventArgs
    {
        public int ExitCode { get; set; }
        public AppQuitEventArgs(int exitCode)
        {
            ExitCode = exitCode;
        }
    }
    class TracerouteResultEventArgs : EventArgs
    {
        public TracerouteResult Result { get; }
        public TracerouteResultEventArgs(TracerouteResult result)
        {
            Result = result;
        }
    }
    enum AppStatus
    {
        Init,
        Start,
        Quit
    }
    internal class NextTraceWrapper
    {
        internal static readonly Version NativeMtrMinimumVersion = new Version(1, 5, 2);
        internal static readonly Version ApiV4MinimumVersion = new Version(1, 7, 0);

        private static readonly Regex RawRowPattern = new Regex(
            @"^\d{1,3}\|",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AnsiEscapePattern = new Regex(
            @"(\x9B|\x1B\[)[0-?]*[ -\/]*[@-~]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex PrivateAddressPattern = new Regex(
            @"^((192\.168\.)|(10\.)|(172\.1[6-9]\.)|(172\.2[0-9]\.)|(172\.3[0-1]\.)|([fF][cCdD][0-9a-fA-F]{2}:))",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex SharedAddressPattern = new Regex(
            @"^((100\.6[4-9]\.)|(100\.[7-9][0-9]\.)|(100\.1[0-1][0-9]\.)|(100\.12[0-7]\.))",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex LinkLocalAddressPattern = new Regex(
            @"^(169\.254\.|[fF][eE][89aAbB][0-9a-fA-F]:)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex LoopbackAddressPattern = new Regex(
            @"^(127\.|::1$)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex NextTraceBannerVersionPattern = new Regex(
            @"NextTrace\s+v?(\d+)\.(\d+)\.(\d+)(?![.\d])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex FallbackVersionPattern = new Regex(
            @"(?<![.\d])v?(\d+)\.(\d+)\.(\d+)(?![.\d])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private Process _process;
        private readonly object processLock = new object();
        private volatile bool stopRequested;
        private bool appStartRaised;
        private int appQuitRaised;
        private Version detectedVersion;
        private bool versionDetectionAttempted;
        public AppStatus Status { get; set; } = AppStatus.Init;
        public event EventHandler AppStart;
        public event EventHandler<AppQuitEventArgs> AppQuit;
        public event EventHandler<ExceptionalOutputEventArgs> ExceptionalOutput;
        public event EventHandler<TracerouteResultEventArgs> ResultReceived;
        private string nexttracePath;
        private int errorOutputCount = 0;
        private PlatformService platformService = new PlatformService();

        public NextTraceWrapper()
        {
            // A user-selected executable always takes precedence over the bundled
            // copy. This remains supported for both portable and Store packages.
            if (!string.IsNullOrWhiteSpace(UserSettings.executablePath))
            {
                string customPath = UserSettings.executablePath.Trim();
                if (File.Exists(customPath))
                {
                    nexttracePath = customPath;
                    return;
                }

                throw new IOException(customPath);
            }

            nexttracePath = TryFindExecutablePath();

            // 未能找到可执行文件
            if (nexttracePath == null)
            {
                throw new FileNotFoundException("nexttrace.exe not found in any location");
            }
        }

        internal static string TryFindExecutablePath()
        {
            if (!string.IsNullOrWhiteSpace(UserSettings.executablePath))
            {
                string customPath = UserSettings.executablePath.Trim();
                try
                {
                    if (File.Exists(customPath))
                        return customPath;
                }
                catch (ArgumentException)
                {
                }
                catch (NotSupportedException)
                {
                }
                catch (PathTooLongException)
                {
                }

                return null;
            }

            string curDir = AppDomain.CurrentDomain.BaseDirectory;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // Prefer the current process architecture. Store packages place
                // the architecture-matched binary at the application root as
                // nexttrace.exe, while portable builds may use an upstream name.
                List<string> winBinaryList;
                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                {
                    winBinaryList = new List<string> { "nexttrace.exe", "nexttrace_windows_arm64.exe" };
                }
                else if (RuntimeInformation.ProcessArchitecture == Architecture.X86)
                {
                    winBinaryList = new List<string> { "nexttrace.exe", "nexttrace_windows_386.exe" };
                }
                else
                {
                    winBinaryList = new List<string> { "nexttrace.exe", "nexttrace_windows_amd64.exe", "nexttrace_windows_386.exe" };
                }

                return FindExecutableInDirectories(new[] { curDir }, winBinaryList) ??
                    FindExecutableInPath(winBinaryList);
            }
            else
            {
                // 检查其他平台可执行文件
                List<string> otherBinaryList = new List<string> { "nexttrace", "nexttrace_android_arm64", "nexttrace_darwin_amd64", "nexttrace_darwin_arm64", "nexttrace_dragonfly_amd64", "nexttrace_freebsd_386", "nexttrace_freebsd_amd64", "nexttrace_freebsd_arm64", "nexttrace_freebsd_armv7", "nexttrace_linux_386", "nexttrace_linux_amd64", "nexttrace_linux_arm64", "nexttrace_linux_armv5", "nexttrace_linux_armv6", "nexttrace_linux_armv7", "nexttrace_linux_mips", "nexttrace_linux_mips64", "nexttrace_linux_mips64le", "nexttrace_linux_mipsle", "nexttrace_linux_ppc64", "nexttrace_linux_ppc64le", "nexttrace_linux_riscv64", "nexttrace_linux_s390x", "nexttrace_openbsd_386", "nexttrace_openbsd_amd64", "nexttrace_openbsd_arm64", "nexttrace_openbsd_armv7" };
                string[] localDirs = new[]
                {
                    Path.Combine(curDir, "OpenTrace.app", "Contents", "MacOS"),
                    curDir
                };

                return FindExecutableInDirectories(localDirs, otherBinaryList) ??
                    FindExecutableInPath(otherBinaryList);
            }
        }

        private static string FindExecutableInPath(IEnumerable<string> candidateNames)
        {
            string pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathVar))
                return null;

            return FindExecutableInDirectories(pathVar.Split(Path.PathSeparator), candidateNames);
        }

        private static string FindExecutableInDirectories(IEnumerable<string> directories, IEnumerable<string> candidateNames)
        {
            char[] invalidPathChars = Path.GetInvalidPathChars();

            foreach (string rawDir in directories)
            {
                if (string.IsNullOrWhiteSpace(rawDir))
                    continue;

                string dir = rawDir.Trim().Trim('"').Trim();
                if (string.IsNullOrWhiteSpace(dir) || dir.IndexOfAny(invalidPathChars) >= 0)
                    continue;

                foreach (string candidateName in candidateNames)
                {
                    try
                    {
                        string candidatePath = Path.Combine(dir, candidateName);
                        if (File.Exists(candidatePath))
                            return candidatePath;
                    }
                    catch (ArgumentException)
                    {
                        break;
                    }
                    catch (NotSupportedException)
                    {
                        break;
                    }
                    catch (PathTooLongException)
                    {
                    }
                }
            }

            return null;
        }

        public void Run(string host, bool MTRMode, string dataProvider, string protocol, int? portOverride = null)
        {
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(dataProvider))
            {
                args.AddRange(dataProvider.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            }

            if (!string.IsNullOrWhiteSpace(protocol))
            {
                args.AddRange(protocol.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            }

            if (portOverride.HasValue &&
                portOverride.Value >= 1 &&
                portOverride.Value <= 65535 &&
                IsTcpOrUdpArgs(args) &&
                !HasExplicitOption(args, "-p", "--port"))
            {
                args.Add("--port");
                args.Add(portOverride.Value.ToString(CultureInfo.InvariantCulture));
            }

            Run(host, MTRMode, args.ToArray());
        }

        private static bool IsTcpOrUdpArgs(IEnumerable<string> args)
        {
            if (args == null)
                return false;

            foreach (string arg in args)
            {
                if (arg == "-T" || arg == "--tcp" || arg == "-U" || arg == "--udp")
                    return true;
            }

            return false;
        }

        internal static bool HasExplicitOption(IEnumerable<string> args, string shortFlag, string longFlag)
        {
            if (args == null)
                return false;

            string shortPrefix = shortFlag + "=";
            string longPrefix = longFlag + "=";
            foreach (string rawArg in args)
            {
                if (string.IsNullOrWhiteSpace(rawArg))
                    continue;

                string arg = rawArg.Trim();
                if (arg == shortFlag ||
                    arg == longFlag ||
                    arg.StartsWith(shortPrefix, StringComparison.Ordinal) ||
                    arg.StartsWith(longPrefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public void Run(string host, bool MTRMode, params string[] extraArgs)
        {
            stopRequested = false;
            appStartRaised = false;
            Interlocked.Exchange(ref appQuitRaised, 0);
            Interlocked.Exchange(ref errorOutputCount, 0);
            Task.Run(() =>
            {
                Console.WriteLine($"Using NextTrace: {nexttracePath}");

#if NET8_0_OR_GREATER
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
                    extraArgs != null &&
                    Array.Exists(extraArgs, e => e == "-T" || e == "--tcp" || e == "-U" || e == "--udp") &&
                    Environment.UserName != "root" &&
                    !HasUnixRawSocketPrivilege(nexttracePath))
                {
                    List<string> restartArgs = BuildRestartArguments(host, MTRMode, extraArgs);
                    App.app.Invoke(() => {
                        DialogResult dr = MessageBox.Show(Resources.MISSING_COMP_PRIV_TEXT, Resources.TCP_UDP_REQUIREMENTS_TITLE, MessageBoxButtons.YesNo);
                        if (dr == DialogResult.Yes)
                        {
                            platformService.RestartAsAdministrator(restartArgs, _ => {
                                MessageBox.Show(Resources.RESTART_AS_ADMIN_FAILED, Resources.TCP_UDP_REQUIREMENTS_TITLE, MessageBoxButtons.OK);
                                Process.Start(new ProcessStartInfo("https://github.com/Archeb/opentrace/wiki/How-to-manually-set-the-required-permissions-for-TCP-UDP-traceroute-on-macOS-and-Linux") { UseShellExecute = true });
                            });
                        }
                        else
                        {
                            Process.Start(new ProcessStartInfo("https://github.com/Archeb/opentrace/wiki/How-to-manually-set-the-required-permissions-for-TCP-UDP-traceroute-on-macOS-and-Linux") { UseShellExecute = true });
                        }
                    });
                    RaiseAppQuit(0);
                    return;
                }
#endif
                if (stopRequested)
                {
                    RaiseAppQuit(0);
                    return;
                }

                bool useNativeMtr = MTRMode && SupportsNativeMtr();
                StartNextTraceProcess(host, MTRMode, extraArgs, useNativeMtr);
            });
        }

        private static List<string> BuildRestartArguments(string host, bool mtrMode, string[] extraArgs)
        {
            var restartArgs = new List<string>();
            if (!string.IsNullOrWhiteSpace(host))
            {
                restartArgs.Add(host.Trim());
            }

            if (mtrMode)
            {
                restartArgs.Add("--mtr");
            }

            if (extraArgs != null)
            {
                foreach (string extraArg in extraArgs)
                {
                    if (!string.IsNullOrEmpty(extraArg) && extraArg != "--mtr")
                    {
                        restartArgs.Add(extraArg);
                    }
                }
            }

            return restartArgs;
        }

#if NET8_0_OR_GREATER
        [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
        private static extern IntPtr GetXattr(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            byte[] value,
            UIntPtr size);

        private static bool HasUnixRawSocketPrivilege(string executablePath)
        {
            if (OperatingSystem.IsWindows())
            {
                return false;
            }

            try
            {
                if ((File.GetUnixFileMode(executablePath) & UnixFileMode.SetUser) != 0)
                {
                    return true;
                }
            }
            catch
            {
            }

            return OperatingSystem.IsLinux() && HasLinuxCapNetRaw(executablePath);
        }

        private static bool HasLinuxCapNetRaw(string executablePath)
        {
            const uint VfsCapRevisionMask = 0xFF000000u;
            const uint VfsCapRevision1 = 0x01000000u;
            const uint VfsCapRevision2 = 0x02000000u;
            const uint VfsCapRevision3 = 0x03000000u;
            const uint VfsCapFlagsEffective = 0x000001u;
            const uint CapNetRawBit = 1u << 13;

            if (string.IsNullOrEmpty(executablePath))
            {
                return false;
            }

            try
            {
                byte[] buffer = new byte[24];
                long bytesRead = GetXattr(executablePath, "security.capability", buffer, (UIntPtr)buffer.Length).ToInt64();
                if (bytesRead < 12)
                {
                    return false;
                }

                uint magicEtc = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(buffer, 0, 4));
                uint revision = magicEtc & VfsCapRevisionMask;

                int requiredLength;
                switch (revision)
                {
                    case VfsCapRevision1:
                        requiredLength = 12;
                        break;
                    case VfsCapRevision2:
                        requiredLength = 20;
                        break;
                    case VfsCapRevision3:
                        requiredLength = 24;
                        break;
                    default:
                        return false;
                }

                if (bytesRead != requiredLength)
                {
                    return false;
                }

                if (revision == VfsCapRevision3 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(buffer, 20, 4)) != 0)
                {
                    return false;
                }

                bool isEffective = (magicEtc & VfsCapFlagsEffective) != 0;
                uint permittedLow = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(buffer, 4, 4));
                return isEffective && (permittedLow & CapNetRawBit) != 0;
            }
            catch
            {
                return false;
            }
        }
#endif

        private void StartNextTraceProcess(string host, bool mtrMode, string[] extraArgs, bool useNativeMtr)
        {
            if (stopRequested)
            {
                RaiseAppQuit(0);
                return;
            }

            string[] safeExtraArgs = extraArgs ?? Array.Empty<string>();
            string arguments;
            if (mtrMode)
            {
                var mtrExtraArgs = new List<string>(safeExtraArgs);
                var ignoredSettings = new List<string> { "queries" };

                if (useNativeMtr)
                {
                    int mtrIntervalMs;
                    if (!HasExplicitOption(safeExtraArgs, "-i", "--ttl-time") &&
                        !string.IsNullOrWhiteSpace(UserSettings.mtr_interval) &&
                        int.TryParse(UserSettings.mtr_interval.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out mtrIntervalMs) &&
                        mtrIntervalMs > 0)
                    {
                        mtrExtraArgs.Add("--ttl-time");
                        mtrExtraArgs.Add(mtrIntervalMs.ToString(CultureInfo.InvariantCulture));
                        ignoredSettings.Add("ttl_time");
                    }

                    // Native MTR raw mode emits the same 12-column stream consumed by
                    // ProcessLine. Ignore the configured query count so the stream
                    // remains continuous until the user stops it.
                    mtrExtraArgs.Add("--mtr");
                }
                else
                {
                    // Compatibility path used by pre-v1.5.2 and by binaries whose
                    // native MTR flavor cannot start. Keep conventional ttl_time
                    // untouched since --ttl-time is an inter-TTL-group delay here.
                    mtrExtraArgs.Add("--queries");
                    mtrExtraArgs.Add("1");
                }

                arguments = ArgumentBuilder(
                    host,
                    mtrExtraArgs.ToArray(),
                    ignoredSettings.ToArray());
            }
            else
            {
                arguments = ArgumentBuilder(host, safeExtraArgs);
            }

            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = nexttracePath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    StandardOutputEncoding = Encoding.GetEncoding(65001),
                    StandardErrorEncoding = Encoding.GetEncoding(65001),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            AddEnvironmentVariable(process, "NEXTTRACE_IPINSIGHT_TOKEN", UserSettings.IPInsightToken);
            AddEnvironmentVariable(process, "NEXTTRACE_IPINFO_TOKEN", UserSettings.IPInfoToken);
            AddEnvironmentVariable(process, "NEXTTRACE_CHUNZHENURL", UserSettings.ChunZhenEndpoint);
            AddEnvironmentVariable(process, "NEXTTRACE_HOSTPORT", UserSettings.NextTrace_HOSTPORT);
            AddEnvironmentVariable(process, "NEXTTRACE_PROXY", UserSettings.NextTraceProxy);
            AddEnvironmentVariable(process, "NEXTTRACE_POWPROVIDER", UserSettings.POWProvider);
            AddEnvironmentVariable(process, "NEXTTRACE_IPAPI_BASE", UserSettings.IPAPI_Base);
            if (SupportsApiV4())
                AddEnvironmentVariable(process, "NEXTTRACE_API_V4_TOKEN", UserSettings.NextTraceAPIV4Token);

            if (mtrMode && !useNativeMtr)
                process.StartInfo.EnvironmentVariables["NEXTTRACE_UNINTERRUPTED"] = "1";

            int nativeOutputSeen = 0;
            int nativeDestinationHop = 0;
            int fallbackStarted = 0;
            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;

                // 去除输出中的控制字符
                string line = AnsiEscapePattern.Replace(e.Data, "");

                Match match1 = RawRowPattern.Match(line);
                if (match1.Success)
                {
                    TracerouteResult result = ProcessLine(line, host);
                    if (result == null)
                    {
                        if (useNativeMtr &&
                            Interlocked.CompareExchange(ref nativeOutputSeen, 0, 0) == 0)
                        {
                            try
                            {
                                process.Kill();
                            }
                            catch
                            {
                            }
                        }
                        else
                        {
                            HandleExceptionalOutput(false, line);
                        }
                        return;
                    }

                    if (useNativeMtr)
                        Interlocked.Exchange(ref nativeOutputSeen, 1);

                    int hopNumber;
                    if (useNativeMtr && int.TryParse(result.No, NumberStyles.Integer, CultureInfo.InvariantCulture, out hopNumber))
                    {
                        if (result.IsDestination)
                        {
                            Interlocked.Exchange(ref nativeDestinationHop, hopNumber);
                        }
                        else
                        {
                            int finalHop = Interlocked.CompareExchange(ref nativeDestinationHop, 0, 0);
                            if (finalHop > 0 && hopNumber > finalHop)
                                return;
                        }
                    }

                    // Results form a stream in MTR mode. Raising an event avoids
                    // retaining every raw row for the lifetime of the process.
                    ResultReceived?.Invoke(this, new TracerouteResultEventArgs(result));
                    return;
                }

                if (line.StartsWith("NextTrace ")) return;
                if (line.IndexOf("hops max") > -1) return;
                if (line.StartsWith("IP Geo Data Provider")) return;
                if (line.StartsWith("[NextTrace API]")) return;

                // Do not expose errors from a failed native-MTR probe. If it exits
                // before producing a raw row, the Exited handler silently starts
                // the compatibility implementation instead.
                if (!useNativeMtr || Interlocked.CompareExchange(ref nativeOutputSeen, 0, 0) != 0)
                    HandleExceptionalOutput(false, line);
            };
            process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data == null) return;
                if (!useNativeMtr || Interlocked.CompareExchange(ref nativeOutputSeen, 0, 0) != 0)
                    HandleExceptionalOutput(true, e.Data);
            };
            process.Exited += (sender, e) =>
            {
                // Wait until Start() and Begin*ReadLine() finish without holding
                // processLock across WaitForExit(), avoiding deadlock if an async
                // output callback calls Kill().
                lock (processLock)
                {
                }

                try
                {
                    // Ensure all asynchronous stdout/stderr callbacks have
                    // completed before AppQuit stops the UI batching timer.
                    process.WaitForExit();
                }
                catch
                {
                }

                int exitCode;
                try
                {
                    exitCode = process.ExitCode;
                }
                catch
                {
                    exitCode = -1;
                }

                bool shouldFallback;
                lock (processLock)
                {
                    if (_process == process)
                        _process = null;

                    shouldFallback = useNativeMtr &&
                        !stopRequested &&
                        Interlocked.CompareExchange(ref nativeOutputSeen, 0, 0) == 0;
                }

                process.Dispose();

                if (shouldFallback)
                {
                    Debug.Print("Native NextTrace MTR unavailable; using compatibility mode.");
                    Interlocked.Exchange(ref errorOutputCount, 0);
                    if (Interlocked.Exchange(ref fallbackStarted, 1) == 0)
                        StartNextTraceProcess(host, mtrMode, safeExtraArgs, false);
                    return;
                }

                Debug.Print("Exited");
                RaiseAppQuit(exitCode);
            };

            process.EnableRaisingEvents = true;

            bool started = false;
            bool processStarted = false;
            bool abortedBeforeStart = false;
            bool raiseAppStart = false;
            Exception startException = null;

            lock (processLock)
            {
                if (stopRequested)
                {
                    abortedBeforeStart = true;
                }
                else
                {
                    try
                    {
                        _process = process;
                        process.Start();
                        processStarted = true;
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        Status = AppStatus.Start;
                        if (!appStartRaised)
                        {
                            appStartRaised = true;
                            raiseAppStart = true;
                        }
                        started = true;
                    }
                    catch (Exception exception)
                    {
                        startException = exception;
                        if (_process == process)
                            _process = null;

                        if (processStarted)
                        {
                            try
                            {
                                if (!process.HasExited)
                                    process.Kill();
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }

            if (abortedBeforeStart)
            {
                process.Dispose();
                RaiseAppQuit(0);
                return;
            }

            if (started)
            {
                if (raiseAppStart)
                    AppStart?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (!processStarted)
                process.Dispose();

            if (useNativeMtr && !stopRequested)
            {
                Debug.Print("Native NextTrace MTR failed to start; using compatibility mode.");
                if (Interlocked.Exchange(ref fallbackStarted, 1) == 0)
                    StartNextTraceProcess(host, mtrMode, safeExtraArgs, false);
                return;
            }

            ExceptionalOutput?.Invoke(this, new ExceptionalOutputEventArgs(true, startException.Message));
            RaiseAppQuit(-1);
        }

        private void RaiseAppQuit(int exitCode)
        {
            if (Interlocked.Exchange(ref appQuitRaised, 1) == 0)
            {
                Status = AppStatus.Quit;
                AppQuit?.Invoke(this, new AppQuitEventArgs(exitCode));
            }
        }

        private static void AddEnvironmentVariable(Process process, string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                process.StartInfo.EnvironmentVariables[name] = value;
        }

        private void HandleExceptionalOutput(bool isErrorOutput, string output)
        {
            ExceptionalOutput?.Invoke(this, new ExceptionalOutputEventArgs(isErrorOutput, output));
            if (Interlocked.Increment(ref errorOutputCount) > 100)
            {
                Kill();
            }
        }

        private bool SupportsNativeMtr()
        {
            Version version = DetectNextTraceVersion();
            return version != null && version.CompareTo(NativeMtrMinimumVersion) >= 0;
        }

        internal static bool TryParseApiV4TokenExpiry(string value, out DateTimeOffset expiresAt)
        {
            const DateTimeStyles styles =
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal;

            if (string.IsNullOrWhiteSpace(value))
            {
                expiresAt = default(DateTimeOffset);
                return false;
            }

            string trimmed = value.Trim();
            if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, styles, out expiresAt) ||
                DateTimeOffset.TryParse(trimmed, CultureInfo.CurrentCulture, styles, out expiresAt))
            {
                expiresAt = expiresAt.ToUniversalTime();
                return true;
            }

            long unixTime;
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out unixTime))
            {
                try
                {
                    expiresAt = unixTime > 100000000000L
                        ? DateTimeOffset.FromUnixTimeMilliseconds(unixTime)
                        : DateTimeOffset.FromUnixTimeSeconds(unixTime);
                    return true;
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }

            expiresAt = default(DateTimeOffset);
            return false;
        }

        private bool SupportsApiV4()
        {
            if (string.IsNullOrWhiteSpace(UserSettings.NextTraceAPIV4Token))
                return false;

            DateTimeOffset expiresAt;
            if (!string.IsNullOrWhiteSpace(UserSettings.NextTraceAPIV4TokenExpiresAt) &&
                TryParseApiV4TokenExpiry(UserSettings.NextTraceAPIV4TokenExpiresAt, out expiresAt) &&
                expiresAt <= DateTimeOffset.UtcNow)
            {
                // Let NextTrace fall back to its v3 provider instead of repeatedly
                // sending a known-expired v4 credential.
                return false;
            }

            Version version = DetectNextTraceVersion();
            return version != null && version.CompareTo(ApiV4MinimumVersion) >= 0;
        }

        private Version DetectNextTraceVersion()
        {
            if (versionDetectionAttempted)
                return detectedVersion;

            versionDetectionAttempted = true;
            var output = new StringBuilder();
            var outputLock = new object();
            try
            {
                using (var versionProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = nexttracePath,
                        Arguments = "--version",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.GetEncoding(65001),
                        StandardErrorEncoding = Encoding.GetEncoding(65001)
                    }
                })
                {
                    versionProcess.OutputDataReceived += (sender, e) =>
                    {
                        if (e.Data != null)
                        {
                            lock (outputLock)
                                output.AppendLine(e.Data);
                        }
                    };
                    versionProcess.ErrorDataReceived += (sender, e) =>
                    {
                        if (e.Data != null)
                        {
                            lock (outputLock)
                                output.AppendLine(e.Data);
                        }
                    };
                    versionProcess.Start();
                    versionProcess.BeginOutputReadLine();
                    versionProcess.BeginErrorReadLine();
                    if (!versionProcess.WaitForExit(3000))
                    {
                        versionProcess.Kill();
                        return null;
                    }
                    versionProcess.WaitForExit();
                }
            }
            catch (Exception exception)
            {
                Debug.Print("Unable to detect NextTrace version: " + exception.Message);
                return null;
            }

            string versionOutput;
            lock (outputLock)
                versionOutput = output.ToString();
            detectedVersion = ParseNextTraceVersion(versionOutput);
            return detectedVersion;
        }

        internal static Version ParseNextTraceVersion(string output)
        {
            if (string.IsNullOrWhiteSpace(output))
                return null;

            Match match = NextTraceBannerVersionPattern.Match(output);
            if (!match.Success)
                match = FallbackVersionPattern.Match(output);
            if (!match.Success)
                return null;

            Version version;
            return Version.TryParse(
                match.Groups[1].Value + "." +
                match.Groups[2].Value + "." +
                match.Groups[3].Value,
                out version)
                ? version
                : null;
        }

        internal static string NormalizeCountryRegionKey(string country, string province)
        {
            string normalizedCountry = (country ?? "").Trim();
            if (string.IsNullOrEmpty(normalizedCountry))
                return "";

            bool isChina =
                string.Equals(normalizedCountry, "中国", StringComparison.Ordinal) ||
                string.Equals(normalizedCountry, "中國", StringComparison.Ordinal) ||
                string.Equals(normalizedCountry, "China", StringComparison.OrdinalIgnoreCase);

            if (!isChina)
                return normalizedCountry;

            string normalizedProvince = StripRegionSuffix(province);
            if (string.IsNullOrEmpty(normalizedProvince))
                return normalizedCountry;

            if (string.Equals(normalizedProvince, "香港", StringComparison.Ordinal) ||
                string.Equals(normalizedProvince, "Hong Kong", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalizedProvince, "HongKong", StringComparison.OrdinalIgnoreCase))
            {
                return "中国/香港";
            }

            if (string.Equals(normalizedProvince, "澳门", StringComparison.Ordinal) ||
                string.Equals(normalizedProvince, "澳門", StringComparison.Ordinal) ||
                string.Equals(normalizedProvince, "Macau", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalizedProvince, "Macao", StringComparison.OrdinalIgnoreCase))
            {
                return "中国/澳门";
            }

            if (string.Equals(normalizedProvince, "台湾", StringComparison.Ordinal) ||
                string.Equals(normalizedProvince, "台灣", StringComparison.Ordinal) ||
                string.Equals(normalizedProvince, "Taiwan", StringComparison.OrdinalIgnoreCase))
            {
                return "中国/台湾";
            }

            return normalizedCountry;
        }

        private static string StripRegionSuffix(string value)
        {
            string trimmed = (value ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed))
                return "";

            string[] suffixes =
            {
                "特别行政区",
                "特別行政區",
                "Special Administrative Region",
                "SAR",
                "省"
            };

            foreach (string suffix in suffixes)
            {
                if (trimmed.Length > suffix.Length &&
                    trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(0, trimmed.Length - suffix.Length).Trim();
                    break;
                }
            }

            return trimmed;
        }

        private static bool IsSameAddress(string ip, string destination)
        {
            if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(destination))
                return false;

            string trimmedIp = ip.Trim();
            string trimmedDestination = destination.Trim();

            IPAddress parsedIp;
            IPAddress parsedDestination;
            if (IPAddress.TryParse(trimmedIp, out parsedIp) &&
                IPAddress.TryParse(trimmedDestination, out parsedDestination))
            {
                if (parsedIp.AddressFamily != parsedDestination.AddressFamily)
                    return false;

                return parsedIp.GetAddressBytes().SequenceEqual(parsedDestination.GetAddressBytes());
            }

            return string.Equals(trimmedIp, trimmedDestination, StringComparison.OrdinalIgnoreCase);
        }

        internal static void ApplyPrivacyMask(TracerouteResult result)
        {
            if (result == null || UserSettings.maskedHops <= 0)
                return;

            int hopNo;
            if (!int.TryParse(result.No, NumberStyles.Integer, CultureInfo.InvariantCulture, out hopNo) ||
                hopNo <= 0 ||
                hopNo > UserSettings.maskedHops)
            {
                return;
            }

            if (string.IsNullOrEmpty(result.IP) || result.IP == "*")
                return;

            switch (UserSettings.maskedHopsMode)
            {
                case "ip_half":
                    if (result.IP.Contains(":"))
                    {
                        // IPv6 全部打码
                        result.IP = "****";
                    }
                    else if (result.IP.Contains("."))
                    {
                        // IPv4 打码后 2 节
                        result.IP = string.Join(".", result.IP.Split('.').Take(2).Concat(new string[] { "xx", "xx" }));
                    }
                    result.Hostname = "";
                    break;
                case "ip_full":
                    result.IP = "****";
                    result.Hostname = "";
                    break;
                case "ip_geo":
                    result.IP = "****";
                    result.Geolocation = "****";
                    result.Country = "";
                    result.IsCountryOnly = false;
                    result.Hostname = "";
                    result.Latitude = "";
                    result.Longitude = "";
                    break;
                case "all":
                    result.IP = "****";
                    result.Geolocation = "****";
                    result.Country = "";
                    result.IsCountryOnly = false;
                    result.Organization = "****";
                    result.AS = "****";
                    result.Hostname = "";
                    result.Latitude = "";
                    result.Longitude = "";
                    break;
            }
        }

        private TracerouteResult ProcessLine(string line, string destination)
        {
            string No = "";
            string IP = "*";
            string Time = "";
            string Geolocation = "";
            string AS = "";
            string Hostname = "";
            string Organization = "";
            string Latitude = "";
            string Longitude = "";
            bool IsDestination = false;
            string Country = "";
            bool IsCountryOnly = false;
            string[] LineData = line.Split('|');
            if (LineData.Length < 2)
                return null;

            No = LineData[0];
            if (LineData[1] == "*")
            {
                // NextTrace intentionally emits compact timeout rows such as
                // "2|*||||||" (8 fields). They are valid raw output even though
                // successful rows carry the full 12 fields.
                if (LineData.Length < 8)
                    return null;
                Time = "*";
            }
            else
            {
                if (LineData.Length < 12)
                    return null;
                IP = LineData[1];
                Time = LineData[3];
                Geolocation = LineData[5] + " " + LineData[6] + " " + LineData[7] + " " + LineData[8];
                AS = LineData[4];
                Hostname = LineData[2];
                Organization = LineData[9];
                Latitude = LineData[10];
                Longitude = LineData[11];
                IsDestination = IsSameAddress(IP, destination);

                string country = LineData[5].Trim();
                string province = LineData[6].Trim();
                string city = LineData[7].Trim();
                string district = LineData[8].Trim();
                Country = NormalizeCountryRegionKey(country, province);
                IsCountryOnly = !string.IsNullOrEmpty(Country) &&
                    string.IsNullOrEmpty(province) &&
                    string.IsNullOrEmpty(city) &&
                    string.IsNullOrEmpty(district);
            }

            // 匹配特定网络地址
            if (PrivateAddressPattern.IsMatch(IP))
            {
                Geolocation = Resources.PRIVATE_ADDR;
                Country = "";
                IsCountryOnly = false;
            }
            else if (SharedAddressPattern.IsMatch(IP))
            {
                Geolocation = Resources.SHARED_ADDR;
                Country = "";
                IsCountryOnly = false;
            }
            else if (LinkLocalAddressPattern.IsMatch(IP))
            {
                Geolocation = Resources.LINKLOCAL_ADDR;
                Country = "";
                IsCountryOnly = false;
            }
            else if (LoopbackAddressPattern.IsMatch(IP))
            {
                Geolocation = Resources.LOOPBACK_ADDR;
                Country = "";
                IsCountryOnly = false;
            }

            return new TracerouteResult(No, IP, Time, Geolocation, AS, Hostname, Organization, Latitude, Longitude, IsDestination, Country, IsCountryOnly);
        }
        private string ArgumentBuilder(string host, string[] extraArgs, string[] ignoreUserArgs = null)
        {
            List<string> finalArgs = new List<string>();
            if (!string.IsNullOrWhiteSpace(host))
                finalArgs.Add(QuoteOptionValue(host.Trim()));

            finalArgs.Add("--raw");
            finalArgs.Add("--map");
            var checkArgsFromConfList = new List<string> { "queries", "port", "parallel_requests", "max_hops", "first", "send_time", "ttl_time", "source", "dev" };
            var effectiveIgnored = new HashSet<string>(ignoreUserArgs ?? Array.Empty<string>(), StringComparer.Ordinal);
            if (HasExplicitOption(extraArgs, "-p", "--port"))
                effectiveIgnored.Add("port");
            if (HasExplicitOption(extraArgs, "-i", "--ttl-time"))
                effectiveIgnored.Add("ttl_time");

            UserSettings userSettings = new UserSettings();
            foreach (var setting in userSettings.GetType().GetProperties())
            {
                if (checkArgsFromConfList.Contains(setting.Name) && !effectiveIgnored.Contains(setting.Name))
                {
                    string val = (string)setting.GetValue(userSettings, null);
                    if (!string.IsNullOrEmpty(val))
                    {
                        val = val.Trim();
                        if (!string.IsNullOrEmpty(val))
                            finalArgs.Add("--" + setting.Name.Replace('_', '-') + " " + QuoteOptionValue(val));
                    }
                }
            }

            if (UserSettings.rdns_mode == "disable") finalArgs.Add("-n");
            if (UserSettings.rdns_mode == "always") finalArgs.Add("-a");
            finalArgs.Add(CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "--language cn" : "--language en");

            if (!string.IsNullOrWhiteSpace(UserSettings.arguments))
                finalArgs.Add(UserSettings.arguments.Trim());

            if (extraArgs != null)
            {
                foreach (string extraArg in extraArgs)
                {
                    if (!string.IsNullOrWhiteSpace(extraArg))
                        finalArgs.Add(QuoteOptionValue(extraArg));
                }
            }

            string builtArgs = String.Join(" ", finalArgs);
            Debug.Print(builtArgs);
            return builtArgs;
        }

        private static string QuoteOptionValue(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "\"\"";

            if (value.IndexOf('"') < 0 && !value.Any(char.IsWhiteSpace))
                return value;

            if (IsValidlyPreQuoted(value))
                return value;

            string escaped = Regex.Replace(value, @"(\\*)" + "\"", @"$1$1\" + "\"");
            escaped = Regex.Replace(escaped, @"(\\+)$", "$1$1");
            return "\"" + escaped + "\"";
        }

        private static bool IsValidlyPreQuoted(string value)
        {
            if (value.Length < 2 ||
                value[0] != '"' ||
                value[value.Length - 1] != '"' ||
                value.IndexOf('"', 1) != value.Length - 1)
            {
                return false;
            }

            int precedingBackslashes = 0;
            for (int i = value.Length - 2; i >= 1 && value[i] == '\\'; i--)
            {
                precedingBackslashes++;
            }

            return (precedingBackslashes & 1) == 0;
        }

        public void Kill()
        {
            lock (processLock)
            {
                stopRequested = true;
                try
                {
                    if (_process != null && !_process.HasExited)
                        _process.Kill();
                }
                catch (Exception ex)
                {
                    Debug.Print(ex.Message);
                }
            }
        }

        // 验证IP有效性，返回处理后的IP（如把IPv6转为缩写形式等）IP无效则返回null。
        private string ValidateIP(string IP)
        {
            return null;
        }
    }
}
