using Eto.Forms;
using System.Collections.ObjectModel;
using System;
using System.Diagnostics;
using System.IO;
using Resources = OpenTrace.Properties.Resources;
using OpenTrace.Services;
using OpenTrace.Models;
using OpenTrace.Infrastructure;
using OpenTrace.UI.Forms;
using System.Net;
using Newtonsoft.Json;
using System.Runtime.InteropServices;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using System.Threading;
using OpenTrace.UI.Dialogs;

namespace OpenTrace.UI
{
    public partial class MainForm : Form
    {
        private const int MaxPendingTracerouteResults = 8192;
        private const int MaxResultsPerUiTick = 512;

        private ObservableCollection<TracerouteHop> tracerouteResultCollection = new ObservableCollection<TracerouteHop>();
        private readonly ConcurrentQueue<TracerouteResult> pendingTracerouteResults = new ConcurrentQueue<TracerouteResult>();
        private readonly Dictionary<int, string> mapHopSignatures = new Dictionary<int, string>();
        private readonly Dictionary<int, string> mapHopTimes = new Dictionary<int, string>();
        private readonly UITimer tracerouteResultTimer;
        private static NextTraceWrapper CurrentInstance { get; set; }
        private ComboBox HostInputBox;
        private GridView tracerouteGridView;
        private CheckBox MTRMode;
        private WebView mapWebView;
        private DropDown ResolvedIPSelection;
        private DropDown dataProviderSelection;
        private DropDown protocolSelection;
        private DropDown dnsResolverSelection;
        private Button startTracerouteButton;
        private bool gridResizing = false;
        private bool appForceExiting = false;
        private bool enterPressed = false;
        private bool commandLineMode = false; // 命令行模式：直接使用命令行参数调用 nexttrace
        private bool updatingTraceHistory = false;
        private bool updatingResolvedIPSelection = false;
        private bool automaticResolvedIPSelection = false;
        private string pendingResolvedIP;
        private bool updatingDnsResolvers = false;
        private bool currentRunMtrMode;
        private int pendingTracerouteResultCount;
        private int? currentDestinationHop;
        private bool hasLinuxDefaultMapUserAgent;
        private string linuxDefaultMapUserAgent;

        private ExceptionalOutputForm exceptionalOutputForm;
        private Clipboard clipboard = new Clipboard();
        private DnsResolverService dnsResolverService = new DnsResolverService();
        private UpdateService updateService = new UpdateService();
        private PlatformService platformService = new PlatformService();

        public MainForm()
        {
            // 初始化 UI 组件
            InitializeComponent();

            tracerouteResultTimer = new UITimer
            {
                // Coalesce the continuous MTR stream into at most ten UI
                // updates per second so input and window messages stay responsive.
                Interval = 0.1
            };
            tracerouteResultTimer.Elapsed += TracerouteResultTimer_Elapsed;

            // 平台特定检查
            platformChecks();

            // 异步检查更新
            CheckUpdateAsync();

            // Check only after the main window is visible so the reminder and
            // token browser are correctly owned and focused on every platform.
            Shown += MainForm_Shown;

            // 处理命令行参数
            ProcessCommandLineArgs();

            // 自动聚焦输入框
            HostInputBox.Focus();
        }

        private void MainForm_Shown(object sender, EventArgs e)
        {
            Shown -= MainForm_Shown;
            CheckNextTraceApiV4TokenExpiry();
        }

        private void CheckNextTraceApiV4TokenExpiry()
        {
            if (IsDisposed)
            {
                return;
            }

            string token = (UserSettings.NextTraceAPIV4Token ?? "").Trim();
            string expiresAtValue = (UserSettings.NextTraceAPIV4TokenExpiresAt ?? "").Trim();
            if (token.Length == 0 ||
                expiresAtValue.Length == 0 ||
                string.Equals(
                    UserSettings.NextTraceAPIV4TokenExpiryReminderDismissedFor,
                    expiresAtValue,
                    StringComparison.Ordinal) ||
                !NextTraceWrapper.TryParseApiV4TokenExpiry(expiresAtValue, out DateTimeOffset expiresAt) ||
                expiresAt > DateTimeOffset.UtcNow)
            {
                return;
            }

            string localExpiry = expiresAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            DialogResult response = MessageBox.Show(
                this,
                string.Format(Resources.NEXTTRACE_API_V4_TOKEN_EXPIRED_MESSAGE, localExpiry),
                Resources.NEXTTRACE_API_V4_TOKEN_EXPIRED_TITLE,
                MessageBoxButtons.YesNo,
                MessageBoxType.Warning);

            if (response == DialogResult.Yes)
            {
                if (IsDisposed)
                {
                    return;
                }

                AcquireNextTraceApiV4Token();
                return;
            }

            // Suppress reminders only for this token expiry. Acquiring or
            // manually entering another token clears this marker.
            UserSettings.NextTraceAPIV4TokenExpiryReminderDismissedFor = expiresAtValue;
            UserSettings.SaveSettings();
        }

        private void AcquireNextTraceApiV4Token()
        {
            if (IsDisposed)
            {
                return;
            }

            try
            {
                using (var tokenDialog = new NextTraceApiV4TokenDialog())
                {
                    NextTraceApiV4TokenResult result = tokenDialog.ShowModal(this);
                    if (result == null || string.IsNullOrWhiteSpace(result.Token))
                        return;

                    UserSettings.NextTraceAPIV4Token = result.Token.Trim();
                    UserSettings.NextTraceAPIV4TokenExpiresAt = (result.ExpiresAt ?? "").Trim();
                    UserSettings.NextTraceAPIV4TokenExpiryReminderDismissedFor = "";
                    UserSettings.SaveSettings();
                }
            }
            catch (Exception exception)
            {
                if (!IsDisposed)
                {
                    MessageBox.Show(
                        this,
                        string.Format(Resources.NEXTTRACE_API_V4_ERROR_OPEN_PAGE, exception.Message),
                        Resources.NEXTTRACE_API_V4_DIALOG_TITLE,
                        MessageBoxButtons.OK,
                        MessageBoxType.Warning);
                }
            }
        }

        /// <summary>
        /// 处理命令行参数，支持快速 traceroute
        /// 使用方式: opentrace 1.1.1.1 [其他 nexttrace 参数]
        /// 例如: opentrace 1.1.1.1 -T --port 443
        /// </summary>
        private void ProcessCommandLineArgs()
        {
            if (App.CommandLineMtrMode && MTRMode != null)
            {
                MTRMode.Checked = true;
            }

            // 检查是否有命令行目标地址
            if (!string.IsNullOrWhiteSpace(App.CommandLineTarget))
            {
                // 将目标地址填入输入框
                HostInputBox.Text = App.CommandLineTarget;
                
                // 启用命令行模式
                commandLineMode = true;
                
                // 使用 Shown 事件确保窗口完全加载后再开始 traceroute
                // 这样可以确保地图等组件已经初始化
                EventHandler<EventArgs> onShown = null;
                onShown = (sender, e) =>
                {
                    Shown -= onShown;

                    // 使用异步调用确保 UI 完全准备好
                    Application.Instance.AsyncInvoke(() =>
                    {
                        if (IsDisposed)
                        {
                            return;
                        }

                        StartTracerouteButton_Click(sender, e);
                        if (!IsDisposed)
                        {
                            ActivateSelf();
                        }
                    });
                };
                Shown += onShown;
            }
        }

        private void ApplyUICulture(string culture)
        {
            if (string.IsNullOrWhiteSpace(culture))
            {
                CultureInfo.CurrentUICulture = App.SystemUICulture ?? CultureInfo.InstalledUICulture;
                return;
            }

            try
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
            }
            catch (CultureNotFoundException)
            {
                CultureInfo.CurrentUICulture = App.SystemUICulture ?? CultureInfo.InstalledUICulture;
            }
        }

        private async void CheckUpdateAsync()
        {
            string currentVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            string latestVersion = await updateService.CheckForUpdateAsync(currentVersion);
            if (latestVersion != null && !IsDisposed)
            {
                Application.Instance.AsyncInvoke(() =>
                {
                    if (!IsDisposed)
                    {
                        this.Title += " " + string.Format(Resources.UPDATE_AVAILABLE, latestVersion);
                    }
                });
            }
        }

        private void LoadDNSResolvers(string selectedKey = null)
        {
            string previousSelectedKey = dnsResolverSelection.SelectedKey;
            string keyToRestore = selectedKey ?? previousSelectedKey ?? UserSettings.selectedDnsResolver;
            updatingDnsResolvers = true;
            try
            {
                dnsResolverSelection.Items.Clear();
                var resolvers = dnsResolverService.GetResolverList();
                foreach (var resolver in resolvers)
                {
                    dnsResolverSelection.Items.Add(new ListItem { Text = resolver.Text, Key = resolver.Key });
                }

                if (!string.IsNullOrEmpty(keyToRestore))
                {
                    dnsResolverSelection.SelectedKey = keyToRestore;
                }

                if (dnsResolverSelection.SelectedIndex < 0 && dnsResolverSelection.Items.Count > 0)
                {
                    dnsResolverSelection.SelectedIndex = 0;
                }
            }
            finally
            {
                updatingDnsResolvers = false;
            }

            string currentSelectedKey = dnsResolverSelection.SelectedKey;
            if (selectedKey == null &&
                !string.Equals(previousSelectedKey ?? "", currentSelectedKey ?? "", StringComparison.Ordinal))
            {
                UserSettings.selectedDnsResolver = currentSelectedKey ?? "system";
                UserSettings.SaveSettings();

                automaticResolvedIPSelection = false;
                pendingResolvedIP = null;
                if (ResolvedIPSelection != null && ResolvedIPSelection.Visible)
                {
                    ResolvedIPSelection.Items.Clear();
                    ResolvedIPSelection.Visible = false;
                }
            }
        }

        // 初始化期间进行平台特定检查
        private void platformChecks()
        {
            platformService.RunPlatformChecks();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
                RuntimeInformation.ProcessArchitecture != Architecture.Arm64 &&
                !platformService.IsNpcapInstalled())
            {
                MessageBox.Show(
                    Resources.WINDOWS_TCP_UDP_MISSING_NPCAP + Environment.NewLine +
                    Environment.NewLine + "https://npcap.com/#download",
                    Resources.TCP_UDP_REQUIREMENTS_TITLE,
                    MessageBoxButtons.OK,
                    MessageBoxType.Information);
            }
        }

        private void resolveParamChanged(object sender, EventArgs e)
        {
            if (updatingTraceHistory || updatingDnsResolvers)
            {
                return;
            }

            // 如果输入或 DNS 解析器被修改，则隐藏 IP 选择框并取消待重启的追踪。
            commandLineMode = false;
            automaticResolvedIPSelection = false;
            pendingResolvedIP = null;
            if (ResolvedIPSelection.Visible)
            {
                ResolvedIPSelection.Items.Clear();
                ResolvedIPSelection.Visible = false;
            }
        }

        private void PopulateResolvedIPSelection(IPAddress[] resolvedAddresses, IPAddress selectedAddress = null)
        {
            updatingResolvedIPSelection = true;
            try
            {
                ResolvedIPSelection.Items.Clear();
                ResolvedIPSelection.Items.Add(Resources.SELECT_IP_DROPDOWN);
                foreach (IPAddress resolvedAddress in resolvedAddresses)
                {
                    ResolvedIPSelection.Items.Add(resolvedAddress.ToString());
                }

                ResolvedIPSelection.SelectedIndex = 0;
                if (selectedAddress != null)
                {
                    for (int index = 0; index < resolvedAddresses.Length; index++)
                    {
                        if (resolvedAddresses[index].Equals(selectedAddress))
                        {
                            ResolvedIPSelection.SelectedIndex = index + 1;
                            break;
                        }
                    }
                }
                ResolvedIPSelection.Visible = true;
            }
            finally
            {
                updatingResolvedIPSelection = false;
            }
        }

        private void ResolvedIPSelection_SelectedKeyChanged(object sender, EventArgs e)
        {
            if (updatingResolvedIPSelection ||
                !automaticResolvedIPSelection ||
                !ResolvedIPSelection.Visible ||
                ResolvedIPSelection.SelectedIndex <= 0)
            {
                return;
            }

            if (CurrentInstance != null)
            {
                pendingResolvedIP = ResolvedIPSelection.SelectedKey;
                StopTraceroute();
                return;
            }

            StartTracerouteButton_Click(sender, e);
        }

        private void MTRMode_CheckedChanged(object sender, EventArgs e)
        {
            if ((bool)MTRMode.Checked)
            {
                AddGridColumnsMTR();
            }
            else
            {
                AddGridColumnsTraceroute();
            }
        }

        private void HostInputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Keys.Enter && !enterPressed)
            {
                enterPressed = true;
            }
        }
        private void HostInputBox_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Keys.Enter && enterPressed)
            {
                enterPressed = false;
                StartTracerouteButton_Click(sender, e);
            } else if (e.Key == Keys.Enter && RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                // 似乎是上游兼容性问题
                StartTracerouteButton_Click(sender, e);
            }
        }

        private void TracerouteGridView_SelectedRowsChanged(object sender, EventArgs e)
        {
            if (tracerouteGridView == null)
            {
                return;
            }

            FocusMapPoint(tracerouteGridView.SelectedRow);
        }

        private List<string> BuildRestartArguments()
        {
            var args = new List<string>();
            string host = (HostInputBox.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(host))
            {
                args.Add(host);
            }

            if (MTRMode?.Checked == true)
            {
                args.Add("--mtr");
            }

            if (commandLineMode && App.CommandLineExtraArgs != null && App.CommandLineExtraArgs.Length > 0)
            {
                foreach (string extraArg in App.CommandLineExtraArgs)
                {
                    if (!string.IsNullOrEmpty(extraArg) && extraArg != "--mtr")
                    {
                        args.Add(extraArg);
                    }
                }
            }

            return args;
        }

        private void StartTracerouteButton_Click(object sender, EventArgs e)
        {
            if (CurrentInstance != null)
            {
                // A normal Start/Stop click cancels a queued restart after an IP change.
                pendingResolvedIP = null;
                StopTraceroute();
                return;
            }

            bool commandLineTcpUdp = commandLineMode &&
                App.CommandLineExtraArgs != null &&
                App.CommandLineExtraArgs.Any(arg => arg == "-T" || arg == "--tcp" || arg == "-U" || arg == "--udp");
            bool tcpUdpRequested = protocolSelection.SelectedKey == "-T" ||
                protocolSelection.SelectedKey == "-U" ||
                commandLineTcpUdp;

            if (tcpUdpRequested && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // Missing dependencies are a hard stop. Do not offer a
                // "continue anyway" path because the mode cannot work reliably.
                if (!platformService.IsProtocolSupported("TCP"))
                {
                    var checkRequirement = platformService.CheckWindowsTcpUdpRequirements();
                    var statusLines = new System.Text.StringBuilder();

                    statusLines.AppendLine(checkRequirement.HasNpcap
                        ? Resources.WINDOWS_TCP_UDP_HAS_NPCAP
                        : Resources.WINDOWS_TCP_UDP_MISSING_NPCAP);

                    if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                    {
                        statusLines.AppendLine(Resources.WINDOWS_TCP_UDP_UNAVAILABLE_ARM64);
                    }
                    else
                    {
                        statusLines.AppendLine(checkRequirement.HasWinDivert
                            ? Resources.WINDOWS_TCP_UDP_HAS_WINDIVERT
                            : Resources.WINDOWS_TCP_UDP_MISSING_WINDIVERT);
                    }

                    string helpUrl = !checkRequirement.HasNpcap
                        ? Environment.NewLine + Environment.NewLine + "https://npcap.com/#download"
                        : "";

                    MessageBox.Show(
                        this,
                        statusLines.ToString().TrimEnd() + helpUrl,
                        Resources.TCP_UDP_REQUIREMENTS_TITLE,
                        MessageBoxButtons.OK,
                        MessageBoxType.Warning);
                    commandLineMode = false;
                    return;
                }

                // 管理员权限状态
                if (!platformService.IsAdministrator())
                {
                    DialogResult UACResult = MessageBox.Show(
                        this,
                        Resources.WINDOWS_TCP_UDP_MISSING_ADMIN,
                        Resources.TCP_UDP_REQUIREMENTS_TITLE,
                        MessageBoxButtons.YesNo,
                        MessageBoxType.Warning);

                    if (UACResult == DialogResult.Yes)
                    {
                        List<string> restartArgs = BuildRestartArguments();
                        commandLineMode = false;
                        platformService.RestartAsAdministrator(restartArgs);
                    }
                    else
                    {
                        commandLineMode = false;
                    }

                    return;
                }
            }
            try
            {
                CurrentInstance = new NextTraceWrapper();
            }
            catch (FileNotFoundException)
            {
                // 未能在默认搜寻目录中找到NextTrace，询问是否下载 NextTrace
                DialogResult dr = MessageBox.Show(
                    this,
                    RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? Resources.MISSING_COMP_TEXT_MACOS : Resources.MISSING_COMP_TEXT,
                    Resources.MISSING_COMP,
                    MessageBoxButtons.YesNo);
                if (dr == DialogResult.Yes)
                {
                    Process.Start(new ProcessStartInfo("https://github.com/nxtrace/Ntrace-V1/releases/") { UseShellExecute = true });
                }
                commandLineMode = false;
                CurrentInstance = null;
                return;
            }
            catch (IOException exception)
            {
                // 未能在指定的位置找到 NextTrace
                MessageBox.Show(
                    this,
                    string.Format(Resources.MISSING_SPECIFIED_COMP, exception.Message),
                    Resources.MISSING_COMP);

                commandLineMode = false;
                CurrentInstance = null;
                return;
            }
            if (string.IsNullOrWhiteSpace(HostInputBox.Text))
            {
                MessageBox.Show(this, Resources.EMPTY_HOSTNAME_MSGBOX);
                commandLineMode = false;
                CurrentInstance = null;
                return;
            }

            tracerouteResultCollection.Clear(); // 清空原有GridView
            tracerouteResultTimer.Stop();
            ClearPendingTracerouteResults();
            mapHopSignatures.Clear();
            mapHopTimes.Clear();
            currentDestinationHop = null;
            ResetMap(); // 重置地图
            Title = Resources.APPTITLE;
            // 处理文本框输入
            string readyToUseIP;
            int? inlinePort = null;
            if (ResolvedIPSelection.Visible && ResolvedIPSelection.SelectedIndex > 0)
            {
                string _;
                string __;
                ParseTargetHostAndPort(HostInputBox.Text, out _, out inlinePort, out __);
                readyToUseIP = ResolvedIPSelection.SelectedKey;
                Title = Resources.APPTITLE + ": " + HostInputBox.Text + " (" + readyToUseIP + ")";
            }
            else if (ResolvedIPSelection.Visible)
            {
                MessageBox.Show(this, Resources.SELECT_IP_MSGBOX);
                CurrentInstance = null;
                return;
            }
            else
            {
                ResolvedIPSelection.Visible = false; // 隐藏 IP 选择框
                IPAddress userInputAddress;
                string normalizedHost;
                string normalizedDisplay;
                ParseTargetHostAndPort(HostInputBox.Text, out normalizedHost, out inlinePort, out normalizedDisplay);

                if (string.IsNullOrWhiteSpace(normalizedHost))
                {
                    MessageBox.Show(this, Resources.EMPTY_HOSTNAME_MSGBOX);
                    Title = Resources.APPTITLE;
                    commandLineMode = false;
                    CurrentInstance = null;
                    return;
                }

                bool isValidIP = IPAddress.TryParse(normalizedHost, out userInputAddress);
                if (isValidIP)
                {
                    normalizedHost = userInputAddress.ToString();
                    if (inlinePort.HasValue)
                    {
                        normalizedDisplay = userInputAddress.AddressFamily == AddressFamily.InterNetworkV6
                            ? "[" + normalizedHost + "]:" + inlinePort.Value.ToString(CultureInfo.InvariantCulture)
                            : normalizedHost + ":" + inlinePort.Value.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        normalizedDisplay = normalizedHost;
                    }
                }

                if (!string.Equals(HostInputBox.Text, normalizedDisplay, StringComparison.Ordinal))
                {
                    updatingTraceHistory = true;
                    try
                    {
                        HostInputBox.Text = normalizedDisplay;
                    }
                    finally
                    {
                        updatingTraceHistory = false;
                    }
                }

                if (isValidIP)
                {
                    // 是合法的 IPv4 / IPv6，把程序处理后的地址放回文本框
                    readyToUseIP = normalizedHost;
                    Title = Resources.APPTITLE + ": " + normalizedDisplay;
                }
                else
                {
                    try
                    {
                        // 需要域名解析
                        Title = Resources.APPTITLE + ": " + normalizedDisplay;
                        IPAddress[] resolvedAddresses = ResolveHost(normalizedHost);
                        if (resolvedAddresses == null || resolvedAddresses.Length == 0)
                        {
                            throw new SocketException();
                        }
                        if (resolvedAddresses.Length > 1)
                        {
                            if (UserSettings.autoIPSelection == "manual")
                            {
                                // 手动选择 IP
                                automaticResolvedIPSelection = false;
                                PopulateResolvedIPSelection(resolvedAddresses);
                                CurrentInstance = null;
                                return;
                            }
                            else
                            {
                                IPAddress selectedIP = null;

                                if (UserSettings.autoIPSelection == "first_ipv4")
                                {
                                    selectedIP = resolvedAddresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork);
                                }
                                else if (UserSettings.autoIPSelection == "first_ipv6")
                                {
                                    selectedIP = resolvedAddresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetworkV6);
                                }

                                // 回退到第一个可用的 IP
                                if (selectedIP == null)
                                {
                                    selectedIP = resolvedAddresses[0];
                                }

                                readyToUseIP = selectedIP.ToString();
                                bool hasCommandLineExtraArgs = commandLineMode &&
                                    App.CommandLineExtraArgs != null &&
                                    App.CommandLineExtraArgs.Length > 0;
                                if (!hasCommandLineExtraArgs)
                                {
                                    automaticResolvedIPSelection = true;
                                    PopulateResolvedIPSelection(resolvedAddresses, selectedIP);
                                }
                            }
                        }
                        else
                        {
                            automaticResolvedIPSelection = false;
                            readyToUseIP = resolvedAddresses[0].ToString();
                        }
                        Title = Resources.APPTITLE + ": " + normalizedDisplay + " (" + readyToUseIP + ")";
                    }
                    catch (System.Net.Sockets.SocketException)
                    {
                        MessageBox.Show(this, string.Format(Resources.NAME_NOT_RESOLVED, normalizedHost), MessageBoxType.Warning);
                        Title = Resources.APPTITLE;
                        commandLineMode = false;
                        CurrentInstance = null;
                        return;
                    }
                    catch (Exception exception)
                    {
                        MessageBox.Show(this, exception.Message, MessageBoxType.Error);
                        Title = Resources.APPTITLE;
                        commandLineMode = false;
                        CurrentInstance = null;
                        return;
                    }
                }
            }

            string newText = HostInputBox.Text;
            updatingTraceHistory = true;
            try
            {
                // 清理重复记录
                IList<IListItem> clone = HostInputBox.Items.ToList();
                foreach (var toRemove in clone.Where(s => s.Text == newText))
                {
                    HostInputBox.Items.Remove(toRemove); // 不知道为什么清理掉 ComboBox 的 Item 会把同名文本框的内容一起清掉
                }
                HostInputBox.Text = newText; // 所以得在这里重新放回去
                HostInputBox.Items.Insert(0, new ListItem { Text = newText });
                while (HostInputBox.Items.Count > 20) // 清理20条以上记录
                {
                    HostInputBox.Items.RemoveAt(HostInputBox.Items.Count - 1);
                }
            }
            finally
            {
                updatingTraceHistory = false;
            }

            UserSettings.traceHistory = String.Join("\n", HostInputBox.Items.Select(item => item.Text));
            UserSettings.SaveSettings();

            startTracerouteButton.Text = Resources.STOP;
            currentRunMtrMode = (bool)MTRMode.Checked;

            // 处理NextTrace实例发回的结果
            CurrentInstance.ResultReceived += Instance_ResultReceived;
            CurrentInstance.ExceptionalOutput += Instance_ExceptionalOutput;
            CurrentInstance.AppQuit += Instance_AppQuit;
            tracerouteResultTimer.Start();
            
            // 命令行模式：直接传递命令行参数给 nexttrace，忽略 GUI 设置
            if (commandLineMode && App.CommandLineExtraArgs != null && App.CommandLineExtraArgs.Length > 0)
            {
                var cliArgs = new List<string>(App.CommandLineExtraArgs);
                if (inlinePort.HasValue &&
                    commandLineTcpUdp &&
                    !NextTraceWrapper.HasExplicitOption(cliArgs, "-p", "--port"))
                {
                    cliArgs.Add("--port");
                    cliArgs.Add(inlinePort.Value.ToString(CultureInfo.InvariantCulture));
                }
                CurrentInstance.Run(readyToUseIP, currentRunMtrMode, cliArgs.ToArray());
                // 命令行模式只在第一次启动时使用，之后恢复正常模式
                commandLineMode = false;
            }
            else
            {
                commandLineMode = false;
                CurrentInstance.Run(
                    readyToUseIP,
                    currentRunMtrMode,
                    dataProviderSelection.SelectedKey,
                    protocolSelection.SelectedKey,
                    inlinePort);
            }
            
        }

        private static void ParseTargetHostAndPort(
            string rawInput,
            out string host,
            out int? port,
            out string displayText)
        {
            string trimmed = (rawInput ?? "").Trim();
            host = "";
            port = null;
            displayText = "";

            if (string.IsNullOrEmpty(trimmed))
                return;

            if (trimmed.IndexOf("://", StringComparison.Ordinal) > 0 &&
                Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri) &&
                !string.IsNullOrEmpty(uri.Host))
            {
                host = uri.Host.Trim('[', ']');
                if (HasExplicitUriPort(trimmed) && uri.Port >= 1 && uri.Port <= 65535)
                {
                    port = uri.Port;
                }

                displayText = FormatHostAndPort(host, port);
                return;
            }

            if (trimmed[0] == '[')
            {
                int closeBracket = trimmed.IndexOf(']');
                if (closeBracket > 1)
                {
                    string bracketHost = trimmed.Substring(1, closeBracket - 1).Trim();
                    string remainder = trimmed.Substring(closeBracket + 1).Trim();
                    if (remainder.Length == 0)
                    {
                        host = bracketHost;
                        displayText = host;
                        return;
                    }

                    if (remainder[0] == ':')
                    {
                        int parsedBracketPort;
                        if (TryParsePort(remainder.Substring(1), out parsedBracketPort))
                        {
                            host = bracketHost;
                            port = parsedBracketPort;
                            displayText = FormatHostAndPort(host, port);
                            return;
                        }
                    }
                }
            }

            IPAddress directAddress;
            if (IPAddress.TryParse(trimmed, out directAddress))
            {
                host = directAddress.ToString();
                displayText = host;
                return;
            }

            int colonIndex = trimmed.IndexOf(':');
            if (colonIndex >= 0 && trimmed.LastIndexOf(':') == colonIndex)
            {
                string candidateHost = trimmed.Substring(0, colonIndex).Trim();
                string candidatePort = trimmed.Substring(colonIndex + 1).Trim();
                int parsedPort;
                if (TryParsePort(candidatePort, out parsedPort))
                {
                    host = candidateHost;
                    port = parsedPort;
                    displayText = FormatHostAndPort(host, port);
                    return;
                }

                if (candidatePort.Length == 0)
                {
                    host = candidateHost;
                    displayText = host;
                    return;
                }
            }

            host = trimmed;
            displayText = host;
        }

        private static bool HasExplicitUriPort(string uriText)
        {
            int schemeEnd = uriText.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0)
                return false;

            int authorityStart = schemeEnd + 3;
            int authorityEnd = uriText.IndexOfAny(new[] { '/', '?', '#' }, authorityStart);
            string authority = authorityEnd >= 0
                ? uriText.Substring(authorityStart, authorityEnd - authorityStart)
                : uriText.Substring(authorityStart);

            int atIndex = authority.LastIndexOf('@');
            if (atIndex >= 0)
                authority = authority.Substring(atIndex + 1);

            if (authority.StartsWith("[", StringComparison.Ordinal))
            {
                int closeBracket = authority.IndexOf(']');
                return closeBracket >= 0 &&
                    closeBracket + 2 < authority.Length &&
                    authority[closeBracket + 1] == ':';
            }

            int colonIndex = authority.LastIndexOf(':');
            return colonIndex >= 0 && colonIndex + 1 < authority.Length;
        }

        private static bool TryParsePort(string text, out int port)
        {
            port = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            int value;
            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return false;

            if (value < 1 || value > 65535)
                return false;

            port = value;
            return true;
        }

        private static string FormatHostAndPort(string host, int? port)
        {
            if (string.IsNullOrEmpty(host))
                return "";

            if (!port.HasValue)
                return host;

            string portText = port.Value.ToString(CultureInfo.InvariantCulture);
            return host.IndexOf(':') >= 0
                ? "[" + host + "]:" + portText
                : host + ":" + portText;
        }

        private IPAddress[] ResolveHost(string host)
        {
            string resolver = dnsResolverSelection.SelectedKey;
            return dnsResolverService.ResolveHost(host, resolver);
        }

        private void Instance_AppQuit(object sender, AppQuitEventArgs e)
        {
            Application.Instance.InvokeAsync(() =>
            {
                if (IsDisposed)
                {
                    CurrentInstance = null;
                    appForceExiting = false;
                    pendingResolvedIP = null;
                    return;
                }

                ProcessPendingTracerouteResults(MaxPendingTracerouteResults);
                tracerouteResultTimer.Stop();
                CurrentInstance = null;
                startTracerouteButton.Text = Resources.START;

                bool wasForceExiting = appForceExiting;
                appForceExiting = false;
                string nextIP = pendingResolvedIP;
                pendingResolvedIP = null;

                if (!wasForceExiting && e.ExitCode != 0)
                {
                    // 主动结束，退出代码不为 0 则证明有异常
                    MessageBox.Show(this, Resources.EXCEPTIONAL_EXIT_MSG + e.ExitCode, MessageBoxType.Warning);
                }

                if (IsDisposed || !Visible)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(nextIP) &&
                    automaticResolvedIPSelection &&
                    ResolvedIPSelection.Visible &&
                    ResolvedIPSelection.SelectedIndex > 0 &&
                    string.Equals(ResolvedIPSelection.SelectedKey, nextIP, StringComparison.Ordinal))
                {
                    Application.Instance.AsyncInvoke(() =>
                    {
                        if (IsDisposed || !Visible || CurrentInstance != null)
                        {
                            return;
                        }

                        StartTracerouteButton_Click(this, EventArgs.Empty);
                    });
                }
            });
        }

        private void Instance_ExceptionalOutput(object sender, ExceptionalOutputEventArgs e)
        {
            Application.Instance.InvokeAsync(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                if (exceptionalOutputForm == null || exceptionalOutputForm.IsDisposed)
                {
                    exceptionalOutputForm = new ExceptionalOutputForm();
                }

                exceptionalOutputForm.Show();
                if (!exceptionalOutputForm.Visible)
                {
                    exceptionalOutputForm.Visible = true;
                }
                exceptionalOutputForm.AppendOutput(e.Output);
            });
        }

        private void Instance_ResultReceived(object sender, TracerouteResultEventArgs e)
        {
            if (e.Result == null)
                return;

            // Local MMDB/template rewriting can involve file-backed lookups. Do
            // it on the process callback thread so it cannot block the UI timer.
            TracerouteResult rewrittenResult;
            try
            {
                rewrittenResult = IPDBLoader.Rewrite(e.Result);
            }
            catch
            {
                rewrittenResult = e.Result;
            }

            if (rewrittenResult == null)
            {
                rewrittenResult = e.Result;
            }

            NextTraceWrapper.ApplyPrivacyMask(rewrittenResult);

            pendingTracerouteResults.Enqueue(rewrittenResult);
            Interlocked.Increment(ref pendingTracerouteResultCount);

            // A broken or unexpectedly noisy NextTrace process must not be able
            // to grow the pending UI queue without bound. Under normal MTR rates
            // the queue stays far below this limit.
            TracerouteResult discarded;
            while (Volatile.Read(ref pendingTracerouteResultCount) > MaxPendingTracerouteResults &&
                   pendingTracerouteResults.TryDequeue(out discarded))
            {
                Interlocked.Decrement(ref pendingTracerouteResultCount);
            }
        }

        private void TracerouteResultTimer_Elapsed(object sender, EventArgs e)
        {
            ProcessPendingTracerouteResults();
        }

        private void ProcessPendingTracerouteResults(int maxResults = MaxResultsPerUiTick)
        {
            var dirtyHopIndexes = new HashSet<int>();
            var mapUpdates = new Dictionary<int, TracerouteResult>();
            var mapTimeUpdates = new Dictionary<int, string>();
            bool rebuildMap = false;
            bool rowsAdded = false;
            int lastVisibleHopIndex = -1;
            int processed = 0;

            try
            {
                TracerouteResult result;
                while (processed < maxResults &&
                       pendingTracerouteResults.TryDequeue(out result))
                {
                    Interlocked.Decrement(ref pendingTracerouteResultCount);
                    processed++;

                    int hopNo;
                    if (result == null ||
                        !int.TryParse(result.No, out hopNo) ||
                        hopNo <= 0)
                    {
                        continue;
                    }

                    if (result.IsDestination)
                    {
                        if (!currentDestinationHop.HasValue || hopNo != currentDestinationHop.Value)
                        {
                            currentDestinationHop = hopNo;
                        }
                    }
                    else if (currentDestinationHop.HasValue && hopNo > currentDestinationHop.Value)
                    {
                        continue;
                    }

                    while (tracerouteResultCollection.Count < hopNo)
                    {
                        int placeholderIndex = tracerouteResultCollection.Count;
                        string placeholderHopNo = (placeholderIndex + 1).ToString(CultureInfo.InvariantCulture);
                        int historyLimit = currentRunMtrMode
                            ? TracerouteHop.MtrHistoryLimit
                            : int.MaxValue;
                        tracerouteResultCollection.Add(
                            new TracerouteHop(placeholderHopNo, historyLimit));
                        rowsAdded = true;
                    }

                    int hopIndex = hopNo - 1;
                    tracerouteResultCollection[hopIndex].AddResult(result);
                    dirtyHopIndexes.Add(hopIndex);
                    lastVisibleHopIndex = hopIndex;

                    if (HasValidCoordinates(result))
                    {
                        QueueMapUpdate(mapUpdates, mapTimeUpdates, hopIndex, result);
                    }

                    if (result.IsDestination && tracerouteResultCollection.Count > hopNo)
                    {
                        while (tracerouteResultCollection.Count > hopNo)
                        {
                            tracerouteResultCollection.RemoveAt(tracerouteResultCollection.Count - 1);
                            rebuildMap = true;
                        }
                    }
                }

                if (rebuildMap)
                {
                    RebuildMap();
                }
                else
                {
                    foreach (KeyValuePair<int, TracerouteResult> update in mapUpdates.OrderBy(item => item.Key))
                    {
                        UpdateMap(update.Value, update.Key);
                    }

                    foreach (KeyValuePair<int, string> timeUpdate in mapTimeUpdates.OrderBy(item => item.Key))
                    {
                        UpdateMapHopTime(timeUpdate.Key, timeUpdate.Value);
                    }
                }

                if (dirtyHopIndexes.Count > 0)
                {
                    tracerouteGridView.ReloadData(
                        dirtyHopIndexes.Where(hopIndex =>
                            hopIndex < tracerouteResultCollection.Count));
                }

                if (rowsAdded &&
                    lastVisibleHopIndex >= 0 &&
                    lastVisibleHopIndex < tracerouteResultCollection.Count)
                {
                    tracerouteGridView.ScrollToRow(lastVisibleHopIndex);
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    this,
                    $"Message: {exception.Message} \nSource: {exception.Source} \nStackTrace: {exception.StackTrace}",
                    "Exception Occurred");
            }
        }

        private static bool HasValidCoordinates(TracerouteResult result)
        {
            return TracerouteHop.HasValidLocation(result);
        }

        private void ClearPendingTracerouteResults()
        {
            TracerouteResult discarded;
            while (pendingTracerouteResults.TryDequeue(out discarded))
            {
            }
            Interlocked.Exchange(ref pendingTracerouteResultCount, 0);
        }

        private void QueueMapUpdate(
            IDictionary<int, TracerouteResult> mapUpdates,
            IDictionary<int, string> mapTimeUpdates,
            int hopIndex,
            TracerouteResult result)
        {
            string signature = string.Join(
                "\u001f",
                result.IP ?? "",
                result.Geolocation ?? "",
                result.Country ?? "",
                result.IsCountryOnly ? "1" : "0",
                result.Organization ?? "",
                result.AS ?? "",
                result.Hostname ?? "",
                result.Latitude ?? "",
                result.Longitude ?? "");
            string time = result.Time ?? "";

            string previousSignature;
            if (mapHopSignatures.TryGetValue(hopIndex, out previousSignature) &&
                string.Equals(previousSignature, signature, StringComparison.Ordinal))
            {
                if (mapUpdates.ContainsKey(hopIndex))
                {
                    mapUpdates[hopIndex] = result;
                    mapHopTimes[hopIndex] = time;
                    return;
                }

                string previousTime;
                if (mapTimeUpdates != null &&
                    (!mapHopTimes.TryGetValue(hopIndex, out previousTime) ||
                     !string.Equals(previousTime, time, StringComparison.Ordinal)))
                {
                    mapHopTimes[hopIndex] = time;
                    mapTimeUpdates[hopIndex] = time;
                }
                return;
            }

            mapHopSignatures[hopIndex] = signature;
            mapHopTimes[hopIndex] = time;
            mapUpdates[hopIndex] = result;
            mapTimeUpdates?.Remove(hopIndex);
        }

        private void MainForm_Closing(object sender, CancelEventArgs e)
        {
            pendingResolvedIP = null;
            tracerouteResultTimer?.Stop();
            StopTraceroute();
            if (exceptionalOutputForm != null && !exceptionalOutputForm.IsDisposed)
            {
                exceptionalOutputForm.Visible = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (tracerouteResultTimer != null)
                {
                    tracerouteResultTimer.Stop();
                    tracerouteResultTimer.Elapsed -= TracerouteResultTimer_Elapsed;
                    tracerouteResultTimer.Dispose();
                }

                if (exceptionalOutputForm != null && !exceptionalOutputForm.IsDisposed)
                {
                    exceptionalOutputForm.Visible = false;
                    exceptionalOutputForm.Dispose();
                }
                exceptionalOutputForm = null;

                if (clipboard != null)
                {
                    clipboard.Dispose();
                    clipboard = null;
                }
            }

            base.Dispose(disposing);
        }

        private void StopTraceroute()
        {
            if (CurrentInstance != null && !appForceExiting) {
                appForceExiting = true;
                CurrentInstance.Kill();
            }
        }

        /*
         * 处理拖拽调整 GridView 大小
         */
        private void Dragging_MouseUp(object sender, MouseEventArgs e)
        {
            if (!gridResizing)
            {
                return;
            }

            gridResizing = false;
            if (mapWebView != null && !mapWebView.IsDisposed)
            {
                mapWebView.Enabled = true;
            }
            // save grid size percentage
            UserSettings.SaveSettings();
        }

        private void Dragging_MouseDown(object sender, MouseEventArgs e)
        {
            if (tracerouteGridView == null || mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            if (e.Location.Y >= tracerouteGridView.Bounds.Bottom + 15 && e.Location.Y <= tracerouteGridView.Bounds.Bottom + 20)
            {
                gridResizing = true;
                mapWebView.Enabled = false;
            }

        }

        private void MainForm_MouseMove(object sender, MouseEventArgs e)
        {
            if (tracerouteGridView == null)
            {
                return;
            }

            // 设置鼠标指针
            if (e.Location.Y >= tracerouteGridView.Bounds.Bottom + 15 && e.Location.Y <= tracerouteGridView.Bounds.Bottom + 20)
            {
                this.Cursor = Cursors.SizeBottom;
            }
            else
            {
                this.Cursor = Cursors.Default;
            }

            if (e.Buttons == MouseButtons.Primary && gridResizing)
            {
                int totalHeight = this.Height - 75;
                if (totalHeight <= 0)
                {
                    return;
                }

                if ((int)e.Location.Y > (tracerouteGridView.Bounds.Top + 100)) // 最小调整为100px
                {
                    int requestedHeight = (int)e.Location.Y - tracerouteGridView.Bounds.Top - 15;
                    double percentage = (double)requestedHeight / totalHeight;
                    percentage = Math.Max(0.1, Math.Min(0.9, percentage));
                    UserSettings.gridSizePercentage = percentage; // 保存比例
                    tracerouteGridView.Height = Math.Max(0, Math.Min(totalHeight, (int)(totalHeight * percentage)));
                }
            }
        }

        private void MainForm_SizeChanged(object sender, EventArgs e)
        {
            if (tracerouteGridView == null)
            {
                return;
            }

            int totalHeight = this.Height - 75; // 减去边距和上面的文本框的75px
            if (totalHeight <= 0)
            {
                return;
            }

            double percentage = UserSettings.gridSizePercentage;
            if (double.IsNaN(percentage) || double.IsInfinity(percentage))
            {
                percentage = 0.5;
            }
            percentage = Math.Max(0.1, Math.Min(0.9, percentage));

            int gridHeight = Math.Max(0, Math.Min(totalHeight, (int)(totalHeight * percentage)));
            tracerouteGridView.Height = gridHeight; // 按比例还原高度
        }
        private void UpdateMap(TracerouteResult result, int hopNo)
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            try
            {
                // 把 Result 转换为 JSON，再序列化为安全的 JS 字符串字面量
                string resultJson = JsonConvert.SerializeObject(result);
                string jsStringLiteral = JsonConvert.SerializeObject(resultJson)
                    .Replace("\u2028", "\\u2028")
                    .Replace("\u2029", "\\u2029");
                // 通过 ExecuteScript 把结果传进去
                mapWebView.ExecuteScriptAsync(
                    "window.opentrace.updateHop(" + jsStringLiteral + ", " +
                    hopNo.ToString(CultureInfo.InvariantCulture) + ");");
            }
            catch (Exception e)
            {
                MessageBox.Show(
                    Visible ? (Control)this : null,
                    $"Message: {e.Message} \nSource: {e.Source} \nStackTrace: {e.StackTrace}",
                    "Exception Occurred");
            }
        }
        private void UpdateMapHopTime(int hopIndex, string time)
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            try
            {
                string jsTimeLiteral = JsonConvert.SerializeObject(time ?? "")
                    .Replace("\u2028", "\\u2028")
                    .Replace("\u2029", "\\u2029");
                mapWebView.ExecuteScriptAsync(
                    "window.opentrace.updateHopTime(" +
                    hopIndex.ToString(CultureInfo.InvariantCulture) + ", " +
                    jsTimeLiteral + ");");
            }
            catch (Exception e)
            {
                MessageBox.Show(
                    Visible ? (Control)this : null,
                    $"Message: {e.Message} \nSource: {e.Source} \nStackTrace: {e.StackTrace}",
                    "Exception Occurred");
            }
        }
        private void RebuildMap()
        {
            ResetMap();
        }
        private void FocusMapPoint(int hopNo)
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            try
            {
                mapWebView.ExecuteScriptAsync(
                    "window.opentrace.focusHop(" + hopNo.ToString(CultureInfo.InvariantCulture) + ");");
            }
            catch (Exception e)
            {
                MessageBox.Show(
                    Visible ? (Control)this : null,
                    $"Message: {e.Message} \nSource: {e.Source} \nStackTrace: {e.StackTrace}",
                    "Exception Occurred");
            }
        }
        private void ResetMap()
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            try
            {
                // 重置或者初始化地图
                switch (UserSettings.mapProvider)
                {
                    case "google":
                        mapWebView.ExecuteScriptAsync(OpenTrace.Properties.Resources.googleMap);
                        break;
                    case "baidu":
                        mapWebView.ExecuteScriptAsync(OpenTrace.Properties.Resources.baiduMap);
                        break;
                    case "openstreetmap":
                    default:
                        mapWebView.ExecuteScriptAsync(OpenTrace.Properties.Resources.openStreetMap);
                        break;
                }
                
                // 确定暗色模式状态
                bool darkMode = false;
                switch (UserSettings.colorTheme)
                {
                    case "dark":
                        darkMode = true;
                        break;
                    case "light":
                        darkMode = false;
                        break;
                    case "auto":
                    default:
                        // 自动模式：检测系统主题
                        darkMode = platformService.IsSystemDarkModeEnabled();
                        break;
                }
                
                mapWebView.ExecuteScriptAsync("window.opentrace.reset(" + UserSettings.hideMapPopup.ToString().ToLower() + ", " + darkMode.ToString().ToLower() + ")");

                // Restore a correctly indexed map from one bounded snapshot per
                // hop. This also keeps a route visible when its located sample
                // has already rotated out of the MTR history window.
                mapHopSignatures.Clear();
                mapHopTimes.Clear();
                var restoreUpdates = new Dictionary<int, TracerouteResult>();
                for (int hopIndex = 0; hopIndex < tracerouteResultCollection.Count; hopIndex++)
                {
                    TracerouteHop hop = tracerouteResultCollection[hopIndex];
                    if (hop.LatestLocatedResult == null)
                    {
                        continue;
                    }

                    QueueMapUpdate(restoreUpdates, null, hopIndex, hop.LatestLocatedResult);
                }
                foreach (KeyValuePair<int, TracerouteResult> update in restoreUpdates.OrderBy(item => item.Key))
                {
                    UpdateMap(update.Value, update.Key);
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(
                    Visible ? (Control)this : null,
                    $"Message: {e.Message} \nSource: {e.Source} \nStackTrace: {e.StackTrace}",
                    "Exception Occurred");
            }
        }
        private void AddGridColumnsTraceroute()
        {
            tracerouteGridView.Columns.Clear();
            // 指定栏位数据源
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.No) },
                HeaderText = "#"
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.IP) },
                HeaderText = "IP"
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Time) },
                HeaderText = Resources.TIME_MS
            });
            // 合并位置和运营商
            if (UserSettings.combineGeoOrg == true)
            {
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.GeolocationAndOrganization) },
                    HeaderText = Resources.GEOLOCATION
                });
            }
            else
            {
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Geolocation) },
                    HeaderText = Resources.GEOLOCATION
                });
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Organization) },
                    HeaderText = Resources.ORGANIZATION
                });
            }
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.AS) },
                HeaderText = "AS"
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Hostname) },
                HeaderText = Resources.HOSTNAME
            });
        }
        private void AddGridColumnsMTR()
        {
            tracerouteGridView.Columns.Clear();
            // 指定栏位数据源
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.No) },
                HeaderText = "#"
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.IP) },
                HeaderText = "IP"
            });
            // 合并位置和运营商
            if (UserSettings.combineGeoOrg == true)
            {
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.GeolocationAndOrganization) },
                    HeaderText = Resources.GEOLOCATION
                });
            }
            else
            {
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Geolocation) },
                    HeaderText = Resources.GEOLOCATION
                });
                tracerouteGridView.Columns.Add(new GridColumn
                {
                    DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Organization) },
                    HeaderText = Resources.ORGANIZATION
                });
            }
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Loss.ToString()) },
                HeaderText = Resources.LOSS
            });

            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Sent.ToString()) },
                HeaderText = Resources.SENT
            });

            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Recv.ToString()) },
                HeaderText = Resources.RECV
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Last.ToString()) },
                HeaderText = Resources.LAST
            });

            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Worst.ToString()) },
                HeaderText = Resources.WORST
            });

            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Best.ToString()) },
                HeaderText = Resources.BEST
            });

            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Average.ToString("0.##")) },
                HeaderText = Resources.AVRG
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.StandardDeviation.ToString("0.##")) },
                HeaderText = Resources.STDEV
            });
            /* TODO
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => "TODO") },
                HeaderText = Resources.HISTORY
            }); */
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.AS) },
                HeaderText = "AS"
            });
            tracerouteGridView.Columns.Add(new GridColumn
            {
                DataCell = new TextBoxCell { Binding = Binding.Property<TracerouteHop, string>(r => r.Hostname) },
                HeaderText = Resources.HOSTNAME
            });
        }
        private void ActivateSelf()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
#if NET8_0_OR_GREATER
                try
                {
                    int currentPid = Process.GetCurrentProcess().Id;
                    string script = $"tell application \"System Events\" to set frontmost of every process whose unix id is {currentPid} to true";
                    var psi = new ProcessStartInfo
                    {
                        FileName = "/usr/bin/osascript",
                        ArgumentList = { "-e", script },
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    using (var process = Process.Start(psi))
                    {
                        process.WaitForExit(1000); 
                    }
                }
                catch (Exception)
                {
                    
                }
#endif
            } else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                this.BringToFront();
                this.Focus();

                if (this.WindowState == WindowState.Minimized)
                {
                    this.WindowState = WindowState.Normal;
                }
            }
        }
    }
}
