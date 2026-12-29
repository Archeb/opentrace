using Eto.Drawing;
using Eto.Forms;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Resources = OpenTrace.Properties.Resources;
using OpenTrace.Services;
using OpenTrace.Infrastructure;
using OpenTrace.UI.Dialogs;

namespace OpenTrace.UI
{
    /// <summary>
    /// MainForm 的 UI 构建部分 - 包含菜单、控件创建和布局代码
    /// </summary>
    public partial class MainForm : Form
    {
        /// <summary>
        /// 初始化所有 UI 组件
        /// </summary>
        private void InitializeComponent()
        {
            // 构建 UI
            BuildUI(true);

            // 绑定窗口事件
            BindWindowEvents();
        }

        private void BuildUI(bool IsInitialize = false)
        {
            // 保存当前状态
            string currentHostText = HostInputBox?.Text ?? "";
            string currentDnsResolverKey = dnsResolverSelection?.SelectedKey;
            bool currentMtrChecked = MTRMode?.Checked ?? false;
            bool isRunning = CurrentInstance != null;
            bool wasResolvedIPVisible = ResolvedIPSelection?.Visible ?? false;
            bool savedAutomaticResolvedIP = automaticResolvedIPSelection;
            string savedPendingResolvedIP = pendingResolvedIP;
            var savedResolvedIPs = new List<string>();
            string savedSelectedResolvedIPKey = null;
            if (ResolvedIPSelection != null && ResolvedIPSelection.Items.Count > 1)
            {
                for (int i = 1; i < ResolvedIPSelection.Items.Count; i++)
                {
                    string itemKey = ResolvedIPSelection.Items[i].Key;
                    string itemText = ResolvedIPSelection.Items[i].Text;
                    string ipValue = !string.IsNullOrEmpty(itemKey) ? itemKey : itemText;
                    if (!string.IsNullOrEmpty(ipValue))
                    {
                        savedResolvedIPs.Add(ipValue);
                    }
                }

                if (ResolvedIPSelection.SelectedIndex > 0)
                {
                    savedSelectedResolvedIPKey = ResolvedIPSelection.SelectedKey;
                }
            }

            Control oldContent = Content;
            GridView oldGridView = tracerouteGridView;
            WebView oldMapWebView = mapWebView;

            // 清除旧内容
            if (Menu != null) Menu.Items.Clear();

            if (oldGridView != null)
            {
                oldGridView.MouseUp -= Dragging_MouseUp;
                oldGridView.SelectedRowsChanged -= TracerouteGridView_SelectedRowsChanged;
                oldGridView.DataStore = null;
            }

            Content = null;
            tracerouteGridView = null;
            mapWebView = null;
            hasLinuxDefaultMapUserAgent = false;
            linuxDefaultMapUserAgent = null;

            if (oldMapWebView != null && !oldMapWebView.IsDisposed)
            {
                try
                {
                    oldMapWebView.Stop();
                    oldMapWebView.Dispose();
                }
                catch
                {
                }
            }

            if (oldContent != null && !oldContent.IsDisposed)
            {
                try
                {
                    oldContent.Dispose();
                }
                catch
                {
                }
            }

            Title = Resources.APPTITLE + " v" + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            MinimumSize = new Size(900, 600);

            // 设置窗口图标 (主要用于 Linux GTK 平台)
            try
            {
                var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icon.png");
                if (System.IO.File.Exists(iconPath))
                {
                    Icon = new Icon(iconPath);
                }
            }
            catch { /* 忽略图标加载错误 */ }


            // 创建菜单栏
            CreateMenuBar();

            // 创建控件
            CreateControls(IsInitialize);

            // 恢复状态
            if (HostInputBox != null)
            {
                updatingTraceHistory = true;
                try
                {
                    HostInputBox.Text = currentHostText;
                }
                finally
                {
                    updatingTraceHistory = false;
                }
            }

            bool dnsResolverChanged = !IsInitialize &&
                !string.IsNullOrEmpty(currentDnsResolverKey) &&
                !string.Equals(currentDnsResolverKey, dnsResolverSelection?.SelectedKey, StringComparison.Ordinal);

            if (dnsResolverChanged)
            {
                automaticResolvedIPSelection = false;
                pendingResolvedIP = null;
                UserSettings.selectedDnsResolver = dnsResolverSelection?.SelectedKey ?? "system";
                UserSettings.SaveSettings();
            }
            else if (ResolvedIPSelection != null && wasResolvedIPVisible && savedResolvedIPs.Count > 0)
            {
                updatingResolvedIPSelection = true;
                try
                {
                    ResolvedIPSelection.Items.Clear();
                    ResolvedIPSelection.Items.Add(Resources.SELECT_IP_DROPDOWN);
                    foreach (string resolvedIP in savedResolvedIPs)
                    {
                        ResolvedIPSelection.Items.Add(resolvedIP);
                    }

                    ResolvedIPSelection.SelectedIndex = 0;
                    if (!string.IsNullOrEmpty(savedSelectedResolvedIPKey))
                    {
                        int selectedIdx = savedResolvedIPs.FindIndex(ip =>
                            string.Equals(ip, savedSelectedResolvedIPKey, StringComparison.Ordinal));
                        if (selectedIdx >= 0)
                        {
                            ResolvedIPSelection.SelectedIndex = selectedIdx + 1;
                        }
                    }

                    ResolvedIPSelection.Visible = true;
                    automaticResolvedIPSelection = savedAutomaticResolvedIP;
                    pendingResolvedIP = savedPendingResolvedIP;
                }
                finally
                {
                    updatingResolvedIPSelection = false;
                }
            }

            if (MTRMode != null)
            {
                MTRMode.CheckedChanged -= MTRMode_CheckedChanged;
                MTRMode.Checked = currentMtrChecked;
                MTRMode.CheckedChanged += MTRMode_CheckedChanged;
            }
            if (currentMtrChecked)
            {
                AddGridColumnsMTR();
            }
            if (startTracerouteButton != null && isRunning)
            {
                startTracerouteButton.Text = Resources.STOP;
            }

            // 创建布局
            CreateLayout();

            if (!IsInitialize)
            {
                // 恢复 GridView 高度
                MainForm_SizeChanged(this, EventArgs.Empty);
            }

        }

        /// <summary>
        /// Update the UI language and rebuild the interface
        /// </summary>
        public void UpdateLanguage(string culture)
        {
            if (!string.Equals(UserSettings.language ?? "", culture ?? "", StringComparison.Ordinal))
            {
                UserSettings.language = culture ?? "";
                UserSettings.SaveSettings();

                ApplyUICulture(UserSettings.language);

                BuildUI();
            }
        }

        /// <summary>
        /// 创建菜单栏
        /// </summary>
        private void CreateMenuBar()
        {
            var newWindowCommand = new Command { MenuText = Resources.NEW, ToolBarText = Resources.NEW_WINDOW_TEXT, Shortcut = Application.Instance.CommonModifier | Keys.N };
            newWindowCommand.Executed += (sender, e) =>
            {
                Process.Start(Process.GetCurrentProcess().MainModule.FileName);
            };

            var quitCommand = new Command { MenuText = Resources.QUIT, Shortcut = Application.Instance.CommonModifier | Keys.Q };
            quitCommand.Executed += (sender, e) =>
            {
                pendingResolvedIP = null;
                tracerouteResultTimer?.Stop();
                StopTraceroute();
                Application.Instance.Quit();
            };

            var OTHomePageCommand = new Command { MenuText = "OpenTrace " + Resources.HOMEPAGE };
            OTHomePageCommand.Executed += (sender, e) => Process.Start(new ProcessStartInfo("https://opentrace.app") { UseShellExecute = true });

            var DownloadLatestCommand = new Command { MenuText = Resources.DOWNLOAD_LATEST };
            DownloadLatestCommand.Executed += (sender, e) => Process.Start(new ProcessStartInfo("https://opentrace.app/#downloads") { UseShellExecute = true });

            var NTHomePageCommand = new Command { MenuText = "NextTrace " + Resources.HOMEPAGE };
            NTHomePageCommand.Executed += (sender, e) => Process.Start(new ProcessStartInfo("https://www.nxtrace.org/") { UseShellExecute = true });

            var NTWikiCommand = new Command { MenuText = "NextTrace Wiki" };
            NTWikiCommand.Executed += (sender, e) => Process.Start(new ProcessStartInfo("https://github.com/nxtrace/NTrace-core/wiki") { UseShellExecute = true });

            var preferenceCommand = new Command { MenuText = Resources.PREFERENCES, Shortcut = Application.Instance.CommonModifier | Keys.Comma };
            preferenceCommand.Executed += (sender, e) =>
            {
                // 保存当前设置，用于检测变化
                var oldMapProvider = UserSettings.mapProvider;
                var oldLanguage = UserSettings.language;
                var oldColorTheme = UserSettings.colorTheme;
                var oldHideMapPopup = UserSettings.hideMapPopup;

                using (var dialog = new PreferencesDialog())
                {
                    dialog.ShowModal(this);
                }

                // 检查语言是否变化
                if (!string.Equals(oldLanguage ?? "", UserSettings.language ?? "", StringComparison.Ordinal))
                {
                    ApplyUICulture(UserSettings.language);
                    BuildUI();
                    return;
                }

                // 关闭设置后刷新 DNS 服务器列表
                LoadDNSResolvers();
                // 刷新grid高度大小
                MainForm_SizeChanged(sender, e);

                // 检查地图设置是否发生变化
                if (oldMapProvider != UserSettings.mapProvider)
                {
                    LoadMapProvider();
                }
                else if (oldColorTheme != UserSettings.colorTheme || oldHideMapPopup != UserSettings.hideMapPopup)
                {
                    ResetMap();
                }
            };

            // Language Menu
            var languageMenu = new ButtonMenuItem { Text = Resources.LANGUAGE };
            var languages = new[]
            {
                 new { Name = "English", Code = "en" },
                 new { Name = "简体中文", Code = "zh-CN" },
                 new { Name = "繁體中文", Code = "zh-HK" },
                 new { Name = "正體中文", Code = "zh-TW" },
                 new { Name = "Español", Code = "es" },
                 new { Name = "Français", Code = "fr" },
                 new { Name = "日本語", Code = "ja" },
                 new { Name = "Русский", Code = "ru" }
            };

            foreach (var lang in languages)
            {
                var langItem = new RadioMenuItem { Text = lang.Name, Checked = (UserSettings.language == lang.Code) };
                langItem.Click += (sender, e) => UpdateLanguage(lang.Code);
                languageMenu.Items.Add(langItem);
            }

            // 根据平台构建菜单栏
            // macOS: 使用 ApplicationItems, QuitItem, HelpItems 来利用系统标准菜单
            // Windows/Linux: 使用传统的 Items 菜单结构

#if NET8_0_OR_GREATER
            bool isMac = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX);
#else
            bool isMac = false;
#endif

            if (isMac)
            {
                // macOS: 不添加 File 和 Help 到 Items，避免与系统菜单重复
                // 菜单项会通过 ApplicationItems 和 HelpItems 合并到系统菜单中
                Menu = new MenuBar
                {
                    // macOS 应用程序菜单项（在应用名称下拉菜单中）
                    ApplicationItems =
                    {
                        newWindowCommand,
                        new SeparatorMenuItem(),
                        languageMenu,
                        preferenceCommand
                    },
                    // 退出命令（会自动放入应用程序菜单底部）
                    QuitItem = quitCommand,
                    // Help 菜单项（会合并到系统 Help 菜单）
                    HelpItems =
                    {
                        OTHomePageCommand,
                        DownloadLatestCommand,
                        new SeparatorMenuItem(),
                        NTHomePageCommand,
                        NTWikiCommand
                    }
                };
            }
            else
            {
                // Windows/Linux: 使用传统的菜单结构
                var fileMenu = new SubMenuItem
                {
                    Text = Resources.FILE,
                    Items = {
                    newWindowCommand,
                    new SeparatorMenuItem(),
                    languageMenu,
                    preferenceCommand,
                    new SeparatorMenuItem(),
                    quitCommand
                }
                };

                var helpMenu = new SubMenuItem
                {
                    Text = Resources.HELP,
                    Items = {
                    OTHomePageCommand,
                    DownloadLatestCommand,
                    new SeparatorMenuItem(),
                    NTHomePageCommand,
                    NTWikiCommand
                }
                };

                Menu = new MenuBar
                {
                    Items =
                    {
                        fileMenu,
                        helpMenu
                    }
                };
            }
        }

        /// <summary>
        /// 创建所有控件
        /// </summary>
        private void CreateControls(bool isInitialize)
        {
            // 主机输入框
            HostInputBox = new ComboBox { Text = "" };
            HostInputBox.KeyDown += HostInputBox_KeyDown;
            HostInputBox.KeyUp += HostInputBox_KeyUp;
            HostInputBox.TextChanged += resolveParamChanged;
            if (!string.IsNullOrEmpty(UserSettings.traceHistory))
            {
                foreach (string item in UserSettings.traceHistory.Split('\n'))
                {
                    if (item != "")
                    {
                        HostInputBox.Items.Add(item);
                    }
                }
            }

            // MTR 模式复选框
            MTRMode = new CheckBox { Text = Resources.MTR_MODE };
            MTRMode.CheckedChanged += MTRMode_CheckedChanged;

            // 已解析 IP 选择框
            ResolvedIPSelection = new DropDown { Visible = false };
            ResolvedIPSelection.SelectedKeyChanged += ResolvedIPSelection_SelectedKeyChanged;

            // 开始按钮
            startTracerouteButton = new Button { Text = Resources.START };
            startTracerouteButton.Click += StartTracerouteButton_Click;

            // 协议选择框
            CreateProtocolSelection();

            // 数据提供商选择框
            CreateDataProviderSelection(isInitialize);

            // DNS 解析器选择框
            CreateDnsResolverSelection();

            // 结果表格
            CreateTracerouteGridView();

            // 地图 WebView
            CreateMapWebView();
        }

        /// <summary>
        /// 创建协议选择下拉框
        /// </summary>
        private void CreateProtocolSelection()
        {
            protocolSelection = new DropDown
            {
                SelectedIndex = 0,
                ToolTip = Resources.PROTOCOL_FOR_TRACEROUTING
            };

            protocolSelection.Items.Add(new ListItem { Text = "ICMP", Key = "" });

            if (platformService.IsProtocolSupported("TCP"))
            {
                protocolSelection.Items.Add(new ListItem { Text = "TCP", Key = "-T" });
                protocolSelection.Items.Add(new ListItem { Text = "UDP", Key = "-U" });
                protocolSelection.SelectedKey = UserSettings.selectedProtocol;
                if (protocolSelection.SelectedIndex < 0 && protocolSelection.Items.Count > 0)
                {
                    protocolSelection.SelectedIndex = 0;
                }
            }
            else
            {
                // Do not leave an unavailable mode selected from a previous run.
                protocolSelection.SelectedKey = "";
                UserSettings.selectedProtocol = "";

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                    {
                        protocolSelection.ToolTip = Resources.WINDOWS_TCP_UDP_UNAVAILABLE_ARM64;
                    }
                    else
                    {
                        protocolSelection.ToolTip = !platformService.IsNpcapInstalled()
                            ? Resources.WINDOWS_TCP_UDP_MISSING_NPCAP
                            : Resources.WINDOWS_TCP_UDP_MISSING_WINDIVERT;
                    }
                }
            }

            protocolSelection.SelectedKeyChanged += (sender, e) =>
            {
                UserSettings.selectedProtocol = protocolSelection.SelectedKey ?? "";
                UserSettings.SaveSettings();
            };
        }

        /// <summary>
        /// 创建数据提供商选择下拉框
        /// </summary>
        private void CreateDataProviderSelection(bool isInitialize)
        {
            dataProviderSelection = new DropDown
            {
                Items = {
                    new ListItem{Text = "NextTrace", Key= ""},
                    new ListItem{Text = "IPInfo", Key = "--data-provider IPInfo" },
                    new ListItem{Text = "IP.SB ", Key = "--data-provider IP.SB" },
                    new ListItem{Text = "IP-API.com", Key = "--data-provider IPAPI.com" },
                    new ListItem{Text = Resources.DISABLE_IPGEO, Key = "--data-provider disable-geoip"}
                },
                SelectedIndex = 0,
                ToolTip = Resources.IP_GEO_DATA_PROVIDER
            };

            if (UserSettings.ChunZhenEndpoint != "") dataProviderSelection.Items.Add(new ListItem { Text = "CHUNZHEN", Key = "--data-provider chunzhen" });
            if (UserSettings.IPInsightToken != "") dataProviderSelection.Items.Add(new ListItem { Text = "IPInsight", Key = "--data-provider IPInsight" });
            if (UserSettings.enable_ipinfolocal == true) dataProviderSelection.Items.Add(new ListItem { Text = "IPInfoLocal", Key = "--data-provider IPInfoLocal" });

            dataProviderSelection.SelectedKey = UserSettings.selectedDataProvider;
            if (dataProviderSelection.SelectedIndex < 0 && dataProviderSelection.Items.Count > 0)
            {
                dataProviderSelection.SelectedIndex = 0;
            }
            dataProviderSelection.SelectedKeyChanged += (sender, e) =>
            {
                UserSettings.selectedDataProvider = dataProviderSelection.SelectedKey ?? "";
                UserSettings.SaveSettings();
            };

            if (isInitialize && !string.IsNullOrEmpty(UserSettings.localDBPath))
            {
                IPDBLoader.Load();
            }
        }

        /// <summary>
        /// 创建 DNS 解析器选择下拉框
        /// </summary>
        private void CreateDnsResolverSelection()
        {
            dnsResolverSelection = new DropDown();
            dnsResolverSelection.SelectedKeyChanged += resolveParamChanged;
            LoadDNSResolvers(UserSettings.selectedDnsResolver ?? "system");
            if (dnsResolverSelection.SelectedIndex < 0 && dnsResolverSelection.Items.Count > 0)
            {
                dnsResolverSelection.SelectedIndex = 0;
            }
            dnsResolverSelection.SelectedKeyChanged += (sender, e) =>
            {
                if (updatingDnsResolvers)
                {
                    return;
                }

                UserSettings.selectedDnsResolver = dnsResolverSelection.SelectedKey ?? "system";
                UserSettings.SaveSettings();
            };
        }

        /// <summary>
        /// 创建路由跟踪结果表格
        /// </summary>
        private void CreateTracerouteGridView()
        {
            tracerouteGridView = new GridView { DataStore = tracerouteResultCollection };
            tracerouteGridView.MouseUp += Dragging_MouseUp;
            tracerouteGridView.SelectedRowsChanged += TracerouteGridView_SelectedRowsChanged;

            var copyIPCommand = new Command { MenuText = Resources.COPY + "IP" };
            var copyGeolocationCommand = new Command { MenuText = Resources.COPY + Resources.GEOLOCATION };
            var copyHostnameCommand = new Command { MenuText = Resources.COPY + Resources.HOSTNAME };
            var copyAllResultsCommand = new Command { MenuText = Resources.COPY_ALL_RESULTS };

            tracerouteGridView.ContextMenu = new ContextMenu
            {
                Items = {
                    copyIPCommand,
                    copyGeolocationCommand,
                    copyHostnameCommand,
                    new SeparatorMenuItem(),
                    copyAllResultsCommand
                }
            };

            copyIPCommand.Executed += (sender, e) =>
            {
                int selectedRow = tracerouteGridView.SelectedRow;
                if (selectedRow < 0 || selectedRow >= tracerouteResultCollection.Count)
                {
                    return;
                }

                clipboard.Clear();
                clipboard.Text = tracerouteResultCollection[selectedRow].IP;
            };
            copyGeolocationCommand.Executed += (sender, e) =>
            {
                int selectedRow = tracerouteGridView.SelectedRow;
                if (selectedRow < 0 || selectedRow >= tracerouteResultCollection.Count)
                {
                    return;
                }

                clipboard.Clear();
                clipboard.Text = UserSettings.combineGeoOrg
                    ? tracerouteResultCollection[selectedRow].GeolocationAndOrganization
                    : tracerouteResultCollection[selectedRow].Geolocation;
            };
            copyHostnameCommand.Executed += (sender, e) =>
            {
                int selectedRow = tracerouteGridView.SelectedRow;
                if (selectedRow < 0 || selectedRow >= tracerouteResultCollection.Count)
                {
                    return;
                }

                clipboard.Clear();
                clipboard.Text = tracerouteResultCollection[selectedRow].Hostname;
            };
            copyAllResultsCommand.Executed += (sender, e) =>
            {
                CopyAllResultsToClipboard();
            };

            AddGridColumnsTraceroute();
        }

        /// <summary>
        /// 创建地图 WebView
        /// </summary>
        private void CreateMapWebView()
        {
            var webView = new WebView();
            mapWebView = webView;
            hasLinuxDefaultMapUserAgent = false;
            linuxDefaultMapUserAgent = null;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                ConfigureWindowsMapWebView2(webView);
            }

            webView.DocumentLoaded += (sender, e) =>
            {
                if (!ReferenceEquals(mapWebView, webView) ||
                    IsDisposed ||
                    webView.IsDisposed ||
                    !IsDocumentLoadedForCurrentMapProvider(e?.Uri))
                {
                    return;
                }

                ResetMap();
            };
            LoadMapProvider();
        }

        private static bool IsDocumentLoadedForCurrentMapProvider(Uri loadedUri)
        {
            switch (UserSettings.mapProvider)
            {
                case "baidu":
                    return loadedUri != null &&
                           string.Equals(loadedUri.Host, "lbs.baidu.com", StringComparison.OrdinalIgnoreCase);
                case "google":
                    return loadedUri != null &&
                           string.Equals(loadedUri.Host, "geo-devrel-javascript-samples.web.app", StringComparison.OrdinalIgnoreCase);
                case "openstreetmap":
                default:
                    return true;
            }
        }

        /// <summary>
        /// 根据当前地图提供商设置加载地图页面
        /// </summary>
        private void LoadMapProvider()
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            bool isOpenStreetMap = UserSettings.mapProvider != "baidu" && UserSettings.mapProvider != "google";
            ConfigureNonWindowsMapWebViewUserAgent(isOpenStreetMap);

            switch (UserSettings.mapProvider)
            {
                case "baidu":
                    mapWebView.Url = new Uri("https://lbs.baidu.com/jsdemo/demo/webgl0_0.htm");
                    break;
                case "google":
                    mapWebView.Url = new Uri("https://geo-devrel-javascript-samples.web.app/samples/map-simple/app/dist/");
                    break;
                case "openstreetmap":
                default:
                    // 使用内嵌的 OpenStreetMap HTML 页面
                    mapWebView.LoadHtml(OpenTrace.Properties.Resources.openStreetMapHtml);
                    break;
            }
        }

        private static string GetOpenStreetMapUserAgent()
        {
            return $"OpenTrace/{Assembly.GetExecutingAssembly().GetName().Version.ToString(3)} (+https://opentrace.app)";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ConfigureWindowsMapWebView2(WebView webView)
        {
            if (webView == null || webView.IsDisposed)
            {
                return;
            }

            try
            {
                object webView2Control = FindWebView2Control(webView.ControlObject, 0) ??
                                         FindWebView2Control(webView.Handler, 0);
                if (webView2Control == null)
                {
                    object fallbackCore = FindCoreWebView2(webView.ControlObject, 0) ??
                                          FindCoreWebView2(webView.Handler, 0);
                    if (fallbackCore is CoreWebView2 core)
                    {
                        AttachOpenStreetMapRequestFilter(core);
                    }
                    return;
                }

                if (GetPropertyValue(webView2Control, "CoreWebView2") is CoreWebView2 existingCore)
                {
                    AttachOpenStreetMapRequestFilter(existingCore);
                    return;
                }

                EventInfo initCompletedEvent = webView2Control.GetType().GetEvent(
                    "CoreWebView2InitializationCompleted",
                    BindingFlags.Instance | BindingFlags.Public);
                if (initCompletedEvent == null)
                {
                    return;
                }

                EventHandler<CoreWebView2InitializationCompletedEventArgs> handler = null;
                handler = (sender, args) =>
                {
                    try
                    {
                        initCompletedEvent.RemoveEventHandler(webView2Control, handler);
                        if (IsDisposed ||
                            webView.IsDisposed ||
                            !ReferenceEquals(mapWebView, webView) ||
                            (args != null && !args.IsSuccess))
                        {
                            return;
                        }

                        if (GetPropertyValue(webView2Control, "CoreWebView2") is CoreWebView2 initializedCore)
                        {
                            AttachOpenStreetMapRequestFilter(initializedCore);
                        }
                    }
                    catch
                    {
                    }
                };

                initCompletedEvent.AddEventHandler(webView2Control, handler);
            }
            catch
            {
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void AttachOpenStreetMapRequestFilter(CoreWebView2 coreWebView2)
        {
            if (coreWebView2 == null)
            {
                return;
            }

            string osmUserAgent = GetOpenStreetMapUserAgent();
            coreWebView2.AddWebResourceRequestedFilter(
                "https://tile.openstreetmap.org/*",
                CoreWebView2WebResourceContext.All);
            coreWebView2.AddWebResourceRequestedFilter(
                "https://*.tile.openstreetmap.org/*",
                CoreWebView2WebResourceContext.All);
            coreWebView2.WebResourceRequested += (sender, args) =>
            {
                try
                {
                    var headers = args.Request.Headers;
                    headers.SetHeader("User-Agent", osmUserAgent);
                    if (headers.Contains("Referer"))
                    {
                        headers.RemoveHeader("Referer");
                    }
                }
                catch
                {
                }
            };
        }

        private void ConfigureNonWindowsMapWebViewUserAgent(bool useOpenStreetMapUserAgent)
        {
            if (mapWebView == null || mapWebView.IsDisposed)
            {
                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                ConfigureMacOsMapWebViewUserAgent(useOpenStreetMapUserAgent);
                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                ConfigureLinuxMapWebViewUserAgent(useOpenStreetMapUserAgent);
            }
        }

        private void ConfigureMacOsMapWebViewUserAgent(bool useOpenStreetMapUserAgent)
        {
            try
            {
                object wkWebView = FindObjectWithWritableStringProperty(mapWebView.ControlObject, "CustomUserAgent", 0) ??
                                   FindObjectWithWritableStringProperty(mapWebView.Handler, "CustomUserAgent", 0);

                if (!useOpenStreetMapUserAgent)
                {
#if NET8_0_OR_GREATER
                    IntPtr wkHandle = ResolveNativeHandle(wkWebView, mapWebView);
                    if (wkHandle != IntPtr.Zero)
                    {
                        IntPtr selector = ObjCSelRegisterName("setCustomUserAgent:");
                        if (selector != IntPtr.Zero)
                        {
                            ObjCMsgSendIntPtr(wkHandle, selector, IntPtr.Zero);
                            return;
                        }
                    }
#endif
                    if (wkWebView != null)
                    {
                        PropertyInfo clearProperty = wkWebView.GetType().GetProperty(
                            "CustomUserAgent",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        clearProperty?.SetValue(wkWebView, null, null);
                    }
                    return;
                }

                if (wkWebView == null)
                {
                    return;
                }

                PropertyInfo customUserAgentProperty = wkWebView.GetType().GetProperty(
                    "CustomUserAgent",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                customUserAgentProperty?.SetValue(wkWebView, GetOpenStreetMapUserAgent(), null);
            }
            catch
            {
            }
        }

        private void ConfigureLinuxMapWebViewUserAgent(bool useOpenStreetMapUserAgent)
        {
#if NET8_0_OR_GREATER
            try
            {
                if (TryConfigureNativeLinuxWebKit2UserAgent(mapWebView.NativeHandle, useOpenStreetMapUserAgent))
                {
                    return;
                }
            }
            catch
            {
            }
#endif
            try
            {
                object webKitSettings = FindLinuxWebKitSettings(mapWebView.ControlObject, 0) ??
                                        FindLinuxWebKitSettings(mapWebView.Handler, 0);
                if (webKitSettings == null)
                {
                    return;
                }

                PropertyInfo userAgentProperty = webKitSettings.GetType().GetProperty(
                    "UserAgent",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (userAgentProperty == null || !userAgentProperty.CanWrite || userAgentProperty.PropertyType != typeof(string))
                {
                    return;
                }

                if (!hasLinuxDefaultMapUserAgent)
                {
                    linuxDefaultMapUserAgent = userAgentProperty.GetValue(webKitSettings, null) as string;
                    hasLinuxDefaultMapUserAgent = true;
                }

                userAgentProperty.SetValue(
                    webKitSettings,
                    useOpenStreetMapUserAgent ? GetOpenStreetMapUserAgent() : linuxDefaultMapUserAgent,
                    null);
            }
            catch
            {
            }
        }

#if NET8_0_OR_GREATER
        [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "sel_registerName")]
        private static extern IntPtr ObjCSelRegisterName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
        private static extern void ObjCMsgSendIntPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr WebKitWebViewGetSettingsDelegate(IntPtr webView);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr WebKitSettingsGetUserAgentDelegate(IntPtr settings);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void WebKitSettingsSetUserAgentDelegate(IntPtr settings, IntPtr userAgent);

        private static bool linuxWebKit2Resolved;
        private static WebKitWebViewGetSettingsDelegate linuxWebKitGetSettings;
        private static WebKitSettingsGetUserAgentDelegate linuxWebKitGetUserAgent;
        private static WebKitSettingsSetUserAgentDelegate linuxWebKitSetUserAgent;

        private static IntPtr ResolveNativeHandle(object nativeObject, WebView webView)
        {
            if (nativeObject != null)
            {
                object handleObj = GetPropertyValue(nativeObject, "Handle");
                if (handleObj is IntPtr nativePtr && nativePtr != IntPtr.Zero)
                {
                    return nativePtr;
                }
            }

            return webView != null ? webView.NativeHandle : IntPtr.Zero;
        }

        private static bool EnsureLinuxWebKit2Functions()
        {
            if (linuxWebKit2Resolved)
            {
                return linuxWebKitGetSettings != null && linuxWebKitSetUserAgent != null;
            }

            linuxWebKit2Resolved = true;
            IntPtr libHandle;
            if (!NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out libHandle) &&
                !NativeLibrary.TryLoad("libwebkit2gtk-4.0.so.37", out libHandle))
            {
                return false;
            }

            IntPtr getSettingsPtr;
            IntPtr setUserAgentPtr;
            if (!NativeLibrary.TryGetExport(libHandle, "webkit_web_view_get_settings", out getSettingsPtr) ||
                !NativeLibrary.TryGetExport(libHandle, "webkit_settings_set_user_agent", out setUserAgentPtr))
            {
                return false;
            }

            linuxWebKitGetSettings = Marshal.GetDelegateForFunctionPointer<WebKitWebViewGetSettingsDelegate>(getSettingsPtr);
            linuxWebKitSetUserAgent = Marshal.GetDelegateForFunctionPointer<WebKitSettingsSetUserAgentDelegate>(setUserAgentPtr);

            IntPtr getUserAgentPtr;
            if (NativeLibrary.TryGetExport(libHandle, "webkit_settings_get_user_agent", out getUserAgentPtr))
            {
                linuxWebKitGetUserAgent = Marshal.GetDelegateForFunctionPointer<WebKitSettingsGetUserAgentDelegate>(getUserAgentPtr);
            }

            return true;
        }

        private bool TryConfigureNativeLinuxWebKit2UserAgent(IntPtr webViewHandle, bool useOpenStreetMapUserAgent)
        {
            if (webViewHandle == IntPtr.Zero || !EnsureLinuxWebKit2Functions())
            {
                return false;
            }

            IntPtr settings = linuxWebKitGetSettings(webViewHandle);
            if (settings == IntPtr.Zero)
            {
                return false;
            }

            if (!hasLinuxDefaultMapUserAgent)
            {
                if (linuxWebKitGetUserAgent != null)
                {
                    IntPtr defaultUaPtr = linuxWebKitGetUserAgent(settings);
                    linuxDefaultMapUserAgent = defaultUaPtr != IntPtr.Zero
                        ? Marshal.PtrToStringUTF8(defaultUaPtr)
                        : null;
                }
                hasLinuxDefaultMapUserAgent = true;
            }

            string targetUserAgent = useOpenStreetMapUserAgent
                ? GetOpenStreetMapUserAgent()
                : linuxDefaultMapUserAgent;

            IntPtr uaPtr = IntPtr.Zero;
            try
            {
                if (!string.IsNullOrEmpty(targetUserAgent))
                {
                    uaPtr = Marshal.StringToCoTaskMemUTF8(targetUserAgent);
                }

                linuxWebKitSetUserAgent(settings, uaPtr);
                return true;
            }
            finally
            {
                if (uaPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(uaPtr);
                }
            }
        }
#endif

        private static object FindWebView2Control(object value, int depth)
        {
            if (value == null || depth > 4)
            {
                return null;
            }

            Type type = value.GetType();
            if (type.GetProperty("CoreWebView2", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null &&
                type.GetEvent("CoreWebView2InitializationCompleted", BindingFlags.Instance | BindingFlags.Public) != null)
            {
                return value;
            }

            string[] childProperties = { "Child", "Control", "WebView", "Browser", "Content" };
            foreach (string propertyName in childProperties)
            {
                object child = GetPropertyValue(value, propertyName);
                if (child == null || ReferenceEquals(child, value))
                {
                    continue;
                }

                object found = FindWebView2Control(child, depth + 1);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static object FindCoreWebView2(object value, int depth)
        {
            if (value == null || depth > 4)
            {
                return null;
            }

            object coreWebView2 = GetPropertyValue(value, "CoreWebView2");
            if (coreWebView2 != null)
            {
                return coreWebView2;
            }

            string[] childProperties = { "Child", "Control", "WebView", "Browser", "Content" };
            foreach (string propertyName in childProperties)
            {
                object child = GetPropertyValue(value, propertyName);
                if (child == null || ReferenceEquals(child, value))
                {
                    continue;
                }

                coreWebView2 = FindCoreWebView2(child, depth + 1);
                if (coreWebView2 != null)
                {
                    return coreWebView2;
                }
            }

            return null;
        }

        private static object FindObjectWithWritableStringProperty(object value, string propertyName, int depth)
        {
            if (value == null || depth > 4)
            {
                return null;
            }

            PropertyInfo property = value.GetType().GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property != null && property.CanWrite && property.PropertyType == typeof(string))
            {
                return value;
            }

            string[] childProperties = { "Child", "Control", "WebView", "Browser", "Content" };
            foreach (string childProperty in childProperties)
            {
                object child = GetPropertyValue(value, childProperty);
                if (child == null || ReferenceEquals(child, value))
                {
                    continue;
                }

                object found = FindObjectWithWritableStringProperty(child, propertyName, depth + 1);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static object FindLinuxWebKitSettings(object value, int depth)
        {
            if (value == null || depth > 4)
            {
                return null;
            }

            object settings = GetPropertyValue(value, "Settings");
            if (settings != null)
            {
                PropertyInfo userAgentProperty = settings.GetType().GetProperty(
                    "UserAgent",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (userAgentProperty != null &&
                    userAgentProperty.CanRead &&
                    userAgentProperty.CanWrite &&
                    userAgentProperty.PropertyType == typeof(string))
                {
                    return settings;
                }
            }

            string[] childProperties = { "Child", "Control", "WebView", "Browser", "Content" };
            foreach (string childProperty in childProperties)
            {
                object child = GetPropertyValue(value, childProperty);
                if (child == null || ReferenceEquals(child, value))
                {
                    continue;
                }

                object found = FindLinuxWebKitSettings(child, depth + 1);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static object GetPropertyValue(object value, string propertyName)
        {
            try
            {
                PropertyInfo property = value?.GetType().GetProperty(
                    propertyName,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return property?.GetValue(value, null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 创建主布局
        /// </summary>
        private void CreateLayout()
        {
            var layout = new TableLayout
            {
                Padding = new Padding(10),
                Spacing = new Size(5, 5),
                Rows = {
                    new TableRow {
                        Cells = {
                        new TableLayout {
                            Spacing = new Size(10,10),
                            Rows =
                            {
                                new TableRow
                                {
                                    Cells =
                                    {
                                        new TableCell(HostInputBox,true),
                                        ResolvedIPSelection,
                                        MTRMode,
                                        protocolSelection,
                                        dnsResolverSelection,
                                        dataProviderSelection,
                                        startTracerouteButton
                                    }
                                }
                            }
                        }
                    }
                    },
                    new TableRow {
                        Cells = {tracerouteGridView}
                    },
                    new TableRow{
                        Cells = {mapWebView}
                    },
                }
            };
            Content = layout;
        }

        /// <summary>
        /// 绑定窗口事件
        /// </summary>
        private void BindWindowEvents()
        {
            SizeChanged += MainForm_SizeChanged;
            MouseDown += Dragging_MouseDown;
            MouseUp += Dragging_MouseUp;
            MouseMove += MainForm_MouseMove;
            Closing += MainForm_Closing;
        }

        /// <summary>
        /// 复制所有结果到剪贴板（Tab 分隔格式）
        /// </summary>
        private void CopyAllResultsToClipboard()
        {
            if (tracerouteResultCollection.Count == 0)
            {
                return;
            }

            var sb = new System.Text.StringBuilder();
            bool isMTRMode = (bool)MTRMode.Checked;

            // 构建表头
            if (isMTRMode)
            {
                if (UserSettings.combineGeoOrg)
                {
                    sb.AppendLine(string.Join("\t", "#", "IP", Resources.GEOLOCATION, Resources.LOSS, Resources.SENT, Resources.RECV, Resources.LAST, Resources.WORST, Resources.BEST, Resources.AVRG, Resources.STDEV, "AS", Resources.HOSTNAME));
                }
                else
                {
                    sb.AppendLine(string.Join("\t", "#", "IP", Resources.GEOLOCATION, Resources.ORGANIZATION, Resources.LOSS, Resources.SENT, Resources.RECV, Resources.LAST, Resources.WORST, Resources.BEST, Resources.AVRG, Resources.STDEV, "AS", Resources.HOSTNAME));
                }
            }
            else
            {
                if (UserSettings.combineGeoOrg)
                {
                    sb.AppendLine(string.Join("\t", "#", "IP", Resources.TIME_MS, Resources.GEOLOCATION, "AS", Resources.HOSTNAME));
                }
                else
                {
                    sb.AppendLine(string.Join("\t", "#", "IP", Resources.TIME_MS, Resources.GEOLOCATION, Resources.ORGANIZATION, "AS", Resources.HOSTNAME));
                }
            }

            // 构建数据行
            foreach (var hop in tracerouteResultCollection)
            {
                if (isMTRMode)
                {
                    if (UserSettings.combineGeoOrg)
                    {
                        sb.AppendLine(string.Join("\t",
                            hop.No,
                            hop.IP.Replace(Environment.NewLine, " "),
                            hop.GeolocationAndOrganization.Replace(Environment.NewLine, " "),
                            hop.Loss.ToString(),
                            hop.Sent.ToString(),
                            hop.Recv.ToString(),
                            hop.Last.ToString(),
                            hop.Worst.ToString(),
                            hop.Best.ToString(),
                            hop.Average.ToString("0.##"),
                            hop.StandardDeviation.ToString("0.##"),
                            hop.AS.Replace(Environment.NewLine, " "),
                            hop.Hostname.Replace(Environment.NewLine, " ")));
                    }
                    else
                    {
                        sb.AppendLine(string.Join("\t",
                            hop.No,
                            hop.IP.Replace(Environment.NewLine, " "),
                            hop.Geolocation.Replace(Environment.NewLine, " "),
                            hop.Organization.Replace(Environment.NewLine, " "),
                            hop.Loss.ToString(),
                            hop.Sent.ToString(),
                            hop.Recv.ToString(),
                            hop.Last.ToString(),
                            hop.Worst.ToString(),
                            hop.Best.ToString(),
                            hop.Average.ToString("0.##"),
                            hop.StandardDeviation.ToString("0.##"),
                            hop.AS.Replace(Environment.NewLine, " "),
                            hop.Hostname.Replace(Environment.NewLine, " ")));
                    }
                }
                else
                {
                    if (UserSettings.combineGeoOrg)
                    {
                        sb.AppendLine(string.Join("\t",
                            hop.No,
                            hop.IP.Replace(Environment.NewLine, " "),
                            hop.Time,
                            hop.GeolocationAndOrganization.Replace(Environment.NewLine, " "),
                            hop.AS.Replace(Environment.NewLine, " "),
                            hop.Hostname.Replace(Environment.NewLine, " ")));
                    }
                    else
                    {
                        sb.AppendLine(string.Join("\t",
                            hop.No,
                            hop.IP.Replace(Environment.NewLine, " "),
                            hop.Time,
                            hop.Geolocation.Replace(Environment.NewLine, " "),
                            hop.Organization.Replace(Environment.NewLine, " "),
                            hop.AS.Replace(Environment.NewLine, " "),
                            hop.Hostname.Replace(Environment.NewLine, " ")));
                    }
                }
            }

            clipboard.Clear();
            clipboard.Text = sb.ToString();
        }
    }
}
