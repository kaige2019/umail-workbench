using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace UmailWorkbench;

public partial class MainWindow : Window
{
    private Process? _proc;
    private int Port = 8892;
    private const string ResName = "UmailWorkbench.UmailMcpServer.exe";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UmailWorkbench";
    private readonly DispatcherTimer _timer;
    private readonly ObservableCollection<StaffRow> _staff = new();
    private bool _suppressAutoStartEvent;
    private AppConfig _cfg = new();
    private UpdateInfo _updateInfo = new();
    private bool _aesVisible;
    /// <summary>服务正在启动中（等待端口就绪），此时不刷新成「已停止」。</summary>
    private bool _starting;

    public string PreviewState { get; set; } = "";
    public string PreviewPage { get; set; } = "";
    /// <summary>开机自启启动：自动拉起服务并最小化窗口。</summary>
    public bool AutoStartMode { get; set; }

    public MainWindow()
    {
        InitializeComponent();

        _cfg = AppConfig.Load();
        Port = _cfg.McpPort;

        RefreshServiceAddress();
        TxtServer.Text = CurrentServiceUrl();

        GridStaff.ItemsSource = _staff;
        UpdateCount();

        TxtMailServer.Text = _cfg.MailServer;
        TxtDomain.Text = _cfg.Domain;
        TxtAesKey.Password = _cfg.AesKey;
        TxtServiceUrl.Text = _cfg.ServiceUrl;
        TxtConfigPath.Text = AppConfig.ConfigPath;
        TxtConfigPathHint.Text = "本机用户目录";
        UpdateAccountsHint();
        CurrentVersionText.Text = "v" + AppVersion.Current;

        _suppressAutoStartEvent = true;
        ChkAutoStart.IsChecked = IsAutoStartEnabled();
        _suppressAutoStartEvent = false;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();

        Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(PreviewState))
            {
                try
                {
                    double sw = SystemParameters.PrimaryScreenWidth;
                    double sh = SystemParameters.PrimaryScreenHeight;
                    Left = Math.Max(0, (sw - ActualWidth) / 2);
                    Top = Math.Max(0, (sh - ActualHeight) / 2);
                    WindowStartupLocation = WindowStartupLocation.Manual;
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(PreviewState)) SetUi(PreviewState.Equals("running", StringComparison.OrdinalIgnoreCase));
            else Refresh();

            if (PreviewPage.Equals("config", StringComparison.OrdinalIgnoreCase)) SwitchPage(Page.Config);
            else if (PreviewPage.Equals("settings", StringComparison.OrdinalIgnoreCase)) SwitchPage(Page.Settings);
            else if (PreviewPage.Equals("update", StringComparison.OrdinalIgnoreCase)) SwitchPage(Page.Update);

            if (AutoStartMode)
            {
                if (!IsRunning()) _ = StartServer();
                WindowState = WindowState.Minimized;
            }
        };
        Closing += (_, _) => StopServer();
    }

    // ---------- 导航 ----------
    private enum Page { Service, Config, Settings, Update }

    private void NavService_Click(object sender, RoutedEventArgs e) => SwitchPage(Page.Service);
    private void NavConfig_Click(object sender, RoutedEventArgs e) => SwitchPage(Page.Config);
    private void NavSettings_Click(object sender, RoutedEventArgs e) => SwitchPage(Page.Settings);
    private void NavUpdate_Click(object sender, RoutedEventArgs e) => SwitchPage(Page.Update);

    private void SwitchPage(Page page)
    {
        PageService.Visibility = page == Page.Service ? Visibility.Visible : Visibility.Collapsed;
        PageConfig.Visibility = page == Page.Config ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        PageUpdate.Visibility = page == Page.Update ? Visibility.Visible : Visibility.Collapsed;

        var activeBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EEF1FE"));
        var activeFg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4338CA"));
        var idleBg = new SolidColorBrush(Colors.Transparent);
        var idleFg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6B7688"));

        void Paint(Button btn, bool active)
        {
            btn.Background = active ? activeBg : idleBg;
            btn.Foreground = active ? activeFg : idleFg;
        }
        Paint(NavService, page == Page.Service);
        Paint(NavConfig, page == Page.Config);
        Paint(NavSettings, page == Page.Settings);
        Paint(NavUpdate, page == Page.Update);
    }

    // ---------- 开机自启 ----------
    private static string ExePath()
    {
        string p = Environment.ProcessPath ?? "";
        if (!string.IsNullOrEmpty(p)) return p;
        try { return Process.GetCurrentProcess().MainModule?.FileName ?? ""; }
        catch { return ""; }
    }

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            var v = key?.GetValue(RunValue) as string;
            if (string.IsNullOrEmpty(v)) return false;
            string exe = ExePath();
            if (string.IsNullOrEmpty(exe)) return v.Contains("Umail", StringComparison.OrdinalIgnoreCase);
            return v.Replace("\"", "").Trim().StartsWith(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private bool SetAutoStart(bool enable)
    {
        try
        {
            string exe = ExePath();
            if (string.IsNullOrEmpty(exe)) { FooterText.Text = "无法获取程序路径，开机自启设置失败。"; return false; }
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enable) key.SetValue(RunValue, "\"" + exe + "\" --autostart");
            else key.DeleteValue(RunValue, false);
            return true;
        }
        catch (Exception ex)
        {
            FooterText.Text = "开机自启设置失败：" + ex.Message;
            return false;
        }
    }

    private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoStartEvent) return;
        bool want = ChkAutoStart.IsChecked == true;
        try
        {
            if (SetAutoStart(want))
            {
                FooterText.Text = want
                    ? "已开启开机自启：下次登录系统后会自动运行本程序并启动服务。"
                    : "已关闭开机自启。";
            }
            else
            {
                _suppressAutoStartEvent = true;
                ChkAutoStart.IsChecked = IsAutoStartEnabled();
                _suppressAutoStartEvent = false;
            }
        }
        catch (Exception ex)
        {
            _suppressAutoStartEvent = true;
            ChkAutoStart.IsChecked = IsAutoStartEnabled();
            _suppressAutoStartEvent = false;
            FooterText.Text = "开机自启设置出错：" + ex.Message;
        }
    }

    /// <summary>自启功能命令行自测：写入→回读→删除。</summary>
    public string AutoStartSelfTest()
    {
        var log = new List<string>();
        try
        {
            log.Add("exe=" + ExePath());
            log.Add("before=" + IsAutoStartEnabled());
            log.Add("write=" + SetAutoStart(true));
            log.Add("after_enable=" + IsAutoStartEnabled());
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                log.Add("reg_value=" + (key?.GetValue(RunValue) as string ?? "(null)"));
            log.Add("erase=" + SetAutoStart(false));
            log.Add("after_disable=" + IsAutoStartEnabled());
            log.Add("RESULT=" + (log.Contains("write=True") && log.Contains("after_enable=True")
                && log.Contains("after_disable=False") ? "PASS" : "FAIL"));
        }
        catch (Exception ex) { log.Add("EXCEPTION=" + ex.GetType().Name + " :: " + ex.Message); log.Add("RESULT=FAIL"); }
        return string.Join("\n", log);
    }

    // ---------- 服务面板 ----------
    private static string DetectLanIp()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("192.168.1.221", 80);
            var ip = (s.LocalEndPoint as IPEndPoint)?.Address.ToString();
            if (!string.IsNullOrEmpty(ip) && !ip.StartsWith("127.")) return ip;
        }
        catch { }
        try
        {
            foreach (var a in Dns.GetHostAddresses(Dns.GetHostName()))
                if (a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("127.")) return a.ToString();
        }
        catch { }
        return "未检测到局域网地址";
    }

    /// <summary>当前生效的对外服务地址（配置里固定优先，否则自动探测）。</summary>
    private string CurrentServiceUrl()
    {
        string fixedUrl = (_cfg.ServiceUrl ?? "").Trim();
        if (fixedUrl.Length > 0) return fixedUrl;
        return "http://" + DetectLanIp() + ":" + Port + "/mcp";
    }

    /// <summary>刷新服务面板上的地址显示，并同步到配置生成器页的服务地址输入框。</summary>
    private void RefreshServiceAddress()
    {
        string url = CurrentServiceUrl();
        FullUrlText.Text = url;

        // 拆出主机与端口分别显示
        string host = url, port = Port.ToString();
        try
        {
            var u = new Uri(url);
            host = u.Host;
            if (!string.IsNullOrEmpty(u.Port.ToString()) && u.Port > 0) port = u.Port.ToString();
        }
        catch { }

        AddressText.Text = host;
        PortText.Text = "端口 " + port + " · /mcp";

        bool isFixed = !string.IsNullOrEmpty((_cfg.ServiceUrl ?? "").Trim());
        AddrSourceText.Text = isFixed ? "地址来源：配置文件已固定" : "地址来源：自动探测本机 IP";
        AddrSourceText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isFixed ? "#E08A1E" : "#A5B4FC"));
    }

    /// <summary>把内嵌的 MCP 服务端释放到临时目录并返回 exe 路径。</summary>
    /// <remarks>
    /// 按版本号分目录，升级后自动释放新版本；
    /// 同时避免覆盖「正在运行中」的 exe（Windows 会拒绝覆盖已加载的文件）。
    /// </remarks>
    private string ExtractedExePath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "umail-mcp-panel", "v" + AppVersion.Current);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "UmailMcpServer.exe");
        if (File.Exists(path) && new FileInfo(path).Length > 0) return path;

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResName)
            ?? throw new FileNotFoundException("内嵌的 MCP 服务未找到: " + ResName);
        using var fs = File.Create(path);
        stream.CopyTo(fs);
        return path;
    }

    /// <summary>服务端运行日志路径。</summary>
    private static string ServerLogPath =>
        Path.Combine(Path.GetTempPath(), "umail-mcp-panel", "server.log");

    private void BtnToggle_Click(object sender, RoutedEventArgs e)
    {
        if (IsRunning()) StopServer(); else _ = StartServer();
        Refresh();
    }

    /// <summary>
    /// 启动 MCP 服务（后台隐藏运行，不弹任何命令窗）。
    /// 服务端是 Python 打包程序，冷启动约需 5~6 秒才监听端口，
    /// 因此这里等待端口真正就绪后再刷新界面状态，避免误报「已停止」。
    /// </summary>
    private async Task StartServer()
    {
        string logPath = ServerLogPath;
        try
        {
            string exe = ExtractedExePath();
            string dir = Path.GetDirectoryName(exe)!;

            // 把运行时配置导出到服务端同目录，密钥不写进源码
            _cfg.McpPort = Port;
            _cfg.Save();
            _cfg.ExportTo(dir);

            _starting = true;
            SetUi(false, true);
            FooterText.Text = "正在启动 MCP 服务…";

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,                 // 关键：不弹命令窗
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--host"); psi.ArgumentList.Add("0.0.0.0");
            psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(Port.ToString());
            psi.ArgumentList.Add("--config"); psi.ArgumentList.Add(Path.Combine(dir, "umail-config.json"));

            _proc = Process.Start(psi);
            if (_proc == null) throw new InvalidOperationException("无法启动 MCP 服务进程");

            // 服务端输出写到日志文件，启动失败时能看到原因
            AttachServerLog(_proc, logPath);

            // 等待端口就绪（最多 40 秒）
            bool ready = false;
            for (int i = 0; i < 160; i++)
            {
                await Task.Delay(250);
                try { if (_proc.HasExited) break; } catch { break; }
                if (IsRunning()) { ready = true; break; }
            }

            _starting = false;
            if (ready)
            {
                SetUi(true);
                FooterText.Text = "服务已启动。在「配置生成器」页生成配置发给同事即可。";
            }
            else
            {
                SetUi(false);
                FooterText.Text = "启动失败：" + ReadLogTail(logPath);
            }
        }
        catch (Exception ex)
        {
            _starting = false;
            SetUi(false);
            FooterText.Text = "启动失败：" + ex.Message;
        }
    }

    /// <summary>把服务端的 stdout/stderr 落盘，便于排查启动问题。</summary>
    private void AttachServerLog(Process proc, string logPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            var sw = new StreamWriter(fs, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) WriteLog(sw, e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) WriteLog(sw, e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch { }
    }

    private static void WriteLog(StreamWriter sw, string line)
    {
        try { lock (sw) sw.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line); }
        catch { }
    }

    /// <summary>读取日志末尾几行，用于界面提示。</summary>
    private static string ReadLogTail(string logPath)
    {
        try
        {
            if (!File.Exists(logPath)) return "未产生日志，请检查防火墙或端口占用。";
            var lines = File.ReadAllLines(logPath);
            if (lines.Length == 0) return "服务无输出。";
            var tail = lines.Skip(Math.Max(0, lines.Length - 4)).ToArray();
            return string.Join(" / ", tail).Trim();
        }
        catch (Exception ex) { return ex.Message; }
    }

    private void StopServer()
    {
        try { if (_proc != null && !_proc.HasExited) _proc.Kill(entireProcessTree: true); }
        catch { }
        try
        {
            var outp = Process.Start(new ProcessStartInfo("netstat", "-ano -p TCP")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            string txt = outp.StandardOutput.ReadToEnd();
            outp.WaitForExit();
            foreach (var line in txt.Split('\n'))
            {
                if (!line.Contains(":" + Port) || !line.Contains("LISTENING")) continue;
                var parts = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5 || !int.TryParse(parts[^1], out int pid)) continue;
                try
                {
                    var p = Process.GetProcessById(pid);
                    if (p.ProcessName.Contains("UmailMcpServer", StringComparison.OrdinalIgnoreCase))
                        p.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
        catch { }
        _proc = null;
    }

    private bool IsRunning()
    {
        try
        {
            using var c = new TcpClient();
            var r = c.BeginConnect("127.0.0.1", Port, null, null);
            bool ok = r.AsyncWaitHandle.WaitOne(250);
            if (ok) c.EndConnect(r);
            return ok;
        }
        catch { return false; }
    }

    private void Refresh()
    {
        // 启动过程中不要用「端口还没监听」覆盖掉「启动中」提示
        if (_starting) { SetUi(false, true); return; }
        SetUi(IsRunning());
    }

    /// <summary>更新服务状态显示。starting=true 表示正在启动中。</summary>
    private void SetUi(bool running, bool starting = false)
    {
        if (starting)
        {
            StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0A020"));
            StatusText.Text = "启动中";
            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B4690E"));
            StatusSub.Text = "正在等待服务端口就绪…";
            StatusSub.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C08A3E"));
            BtnToggle.Content = "启动中…";
            BtnToggle.IsEnabled = false;
            BtnToggle.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0A020"));
            BtnToggle.Foreground = Brushes.White;
            return;
        }

        BtnToggle.IsEnabled = true;
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#0E9F6E" : "#C3CBD8"));
        StatusText.Text = running ? "运行中" : "已停止";
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#05794F" : "#97A0B0"));
        StatusSub.Text = running ? "MCP 开 · 端口已监听" : "MCP 关 · 端口未监听";
        StatusSub.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#3E9E7C" : "#97A0B0"));

        BtnToggle.Content = running ? "停止服务" : "启动服务";
        if (running)
        {
            BtnToggle.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF0F0"));
            BtnToggle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C0343A"));
        }
        else
        {
            BtnToggle.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0E9F6E"));
            BtnToggle.Foreground = Brushes.White;
        }
    }

    private void AddressCard_Click(object sender, MouseButtonEventArgs e)
    {
        CopyServerToClipboard();
    }

    private void CopyServerToClipboard()
    {
        try
        {
            Clipboard.SetText(FullUrlText.Text);
            FooterText.Text = "服务地址已复制到剪贴板。";
        }
        catch (Exception ex) { FooterText.Text = "复制失败：" + ex.Message; }
    }

    public string SelfTest()
    {
        var log = new List<string>();
        try
        {
            StopServer();
            if (IsRunning())
            {
                log.Add("before=True");
                log.Add("端口 " + Port + " 已被其他进程占用，无法测试启停（请先释放该端口）");
                log.Add("RESULT=FAIL");
                return string.Join("\n", log);
            }
            log.Add("before=False");
            string exe = ExtractedExePath();
            log.Add("extracted=" + (File.Exists(exe) ? new FileInfo(exe).Length.ToString() : "MISSING"));
            _cfg.ExportTo(Path.GetDirectoryName(exe)!);

            // 与正式启动走完全一样的参数构造方式（后台隐藏运行）
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            };
            psi.ArgumentList.Add("--host"); psi.ArgumentList.Add("0.0.0.0");
            psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(Port.ToString());
            psi.ArgumentList.Add("--config");
            psi.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(exe)!, "umail-config.json"));

            _proc = Process.Start(psi);

            // 等待端口就绪（服务端冷启动约需 6 秒，给 30 秒余量）
            for (int i = 0; i < 60 && !IsRunning(); i++) System.Threading.Thread.Sleep(500);
            log.Add("after_start=" + IsRunning());

            // 检查子进程没有可见窗口（不应弹出命令窗）
            try
            {
                var proc = _proc;
                proc?.Refresh();
                log.Add("no_console_window=" + (proc != null && proc.MainWindowHandle == IntPtr.Zero));
            }
            catch { log.Add("no_console_window=UNKNOWN"); }

            StopServer();
            System.Threading.Thread.Sleep(500);
            log.Add("after_stop=" + IsRunning());
            log.Add("autostart_reg=" + IsAutoStartEnabled());
            bool ok = log.Contains("after_start=True") && log.Contains("after_stop=False")
                      && log.Contains("no_console_window=True");
            log.Add("RESULT=" + (ok ? "PASS" : "FAIL"));
        }
        catch (Exception ex) { log.Add("ERROR=" + ex.Message); log.Add("RESULT=FAIL"); }
        return string.Join("\n", log);
    }

    // ---------- 配置生成器 ----------
    private void UpdateCount() => TxtCount.Text = _staff.Count + " 人";

    /// <summary>账号库条数提示。</summary>
    private void UpdateAccountsHint()
    {
        int n = _cfg.Accounts?.Count ?? 0;
        TxtAccountsHint.Text = n > 0
            ? "账号库：" + n + " 条（密码加密存储在本机配置文件）"
            : "账号库：空（可在「配置生成器」页保存）";
    }

    /// <summary>把当前员工列表写入本地账号库（密码加密落盘）。</summary>
    private void BtnSaveAccounts_Click(object sender, RoutedEventArgs e)
    {
        var staff = ValidStaff();
        if (staff.Count == 0) { TxtStatus.Text = "没有可保存的有效行，请先填写邮箱和密码。"; return; }
        try
        {
            foreach (var (user, pass) in staff) _cfg.UpsertAccount(user, pass);
            _cfg.Save();
            UpdateAccountsHint();
            TxtStatus.Text = "已把 " + staff.Count + " 个账号保存到本地账号库：" + AppConfig.ConfigPath;
        }
        catch (Exception ex) { TxtStatus.Text = "保存账号失败：" + ex.Message; }
    }

    /// <summary>从本地账号库读取员工列表。</summary>
    private void BtnLoadAccounts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _cfg = AppConfig.Load();
            var accounts = _cfg.Accounts ?? new System.Collections.Generic.List<AccountEntry>();
            if (accounts.Count == 0) { TxtStatus.Text = "账号库是空的，先录入并点「保存到账号库」。"; return; }

            _staff.Clear();
            int ok = 0, needPwd = 0;
            foreach (var a in accounts)
            {
                string pwd = SecretBox.Unprotect(a.Pass);
                if (string.IsNullOrEmpty(pwd) && !string.IsNullOrEmpty(a.Pass)) needPwd++;
                else if (!string.IsNullOrEmpty(pwd)) ok++;
                _staff.Add(new StaffRow { Index = _staff.Count + 1, User = a.User, Pass = pwd });
            }
            for (int i = 0; i < _staff.Count; i++) _staff[i].Index = i + 1;
            GridStaff.Items.Refresh();
            UpdateCount();
            UpdateAccountsHint();

            TxtStatus.Text = needPwd > 0
                ? "已读取 " + _staff.Count + " 个账号，其中 " + needPwd + " 个密码无法解密（可能换了电脑或用户），请重新填写。"
                : "已从账号库读取 " + _staff.Count + " 个账号。";
        }
        catch (Exception ex) { TxtStatus.Text = "读取账号库失败：" + ex.Message; }
    }

    /// <summary>清空本地账号库。</summary>
    private void BtnClearAccounts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _cfg.ClearAccounts();
            _cfg.Save();
            UpdateAccountsHint();
            SettingsHint.Text = "账号库已清空。";
            TxtStatus.Text = "账号库已清空。";
        }
        catch (Exception ex) { SettingsHint.Text = "清空账号库失败：" + ex.Message; }
    }

    /// <summary>打开配置文件所在目录。</summary>
    private void BtnOpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.GetDirectoryName(AppConfig.ConfigPath) ?? "";
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { SettingsHint.Text = "打开目录失败：" + ex.Message; }
    }

    /// <summary>把对外服务地址恢复成自动探测。</summary>
    private void AutoServiceUrl_Click(object sender, RoutedEventArgs e)
    {
        TxtServiceUrl.Text = "";
        _cfg.ServiceUrl = "";
        try { _cfg.Save(); } catch { }
        RefreshServiceAddress();
        TxtServer.Text = CurrentServiceUrl();
        SettingsHint.Text = "已切换为自动探测地址，点「保存」生效。";
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        _staff.Add(new StaffRow { Index = _staff.Count + 1 });
        UpdateCount();
    }

    private void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is StaffRow row) _staff.Remove(row);
        for (int i = 0; i < _staff.Count; i++) _staff[i].Index = i + 1;
        GridStaff.Items.Refresh();
        UpdateCount();
    }

    private void PwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb && pb.Tag is StaffRow row) row.Pass = pb.Password;
    }

    private void CopyServer_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(TxtServer.Text); TxtStatus.Text = "已复制服务地址。"; }
        catch (Exception ex) { TxtStatus.Text = "复制失败：" + ex.Message; }
    }

    private void CopyUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.DataContext is StaffRow row && !string.IsNullOrEmpty(row.User))
        {
            try { Clipboard.SetText(row.User); TxtStatus.Text = "已复制邮箱：" + row.User; }
            catch (Exception ex) { TxtStatus.Text = "复制失败：" + ex.Message; }
        }
    }

    private List<(string user, string pass)> ValidStaff()
    {
        var list = new List<(string, string)>();
        foreach (var row in _staff)
        {
            var err = ConfigGenerator.ValidateRow(row.User, row.Pass);
            if (err != null) { TxtStatus.Text = "跳过无效行：" + err; continue; }
            list.Add((row.User.Trim(), row.Pass));
        }
        return list;
    }

    private void BtnGenerate_Click(object sender, RoutedEventArgs e)
    {
        var server = TxtServer.Text.Trim();
        var serr = ConfigGenerator.ValidateServer(server);
        if (serr != null) { TxtStatus.Text = serr; return; }
        var staff = ValidStaff();
        if (staff.Count == 0) { TxtStatus.Text = "没有有效的员工行，请先填写邮箱和密码。"; return; }
        string text = ConfigGenerator.BuildAll(staff, server);
        try { Clipboard.SetText(text); TxtStatus.Text = "已生成 " + staff.Count + " 人的配置并复制到剪贴板，可直接发给同事。"; }
        catch (Exception ex) { TxtStatus.Text = "生成成功但复制失败：" + ex.Message; }
    }

    /// <summary>复制当前账号的连接器配置（WorkBuddy 标准格式 + 豆包纯地址）。</summary>
    private void BtnCopyConnector_Click(object sender, RoutedEventArgs e)
    {
        string server = TxtServer.Text.Trim();
        var serr = ConfigGenerator.ValidateServer(server);
        if (serr != null) { TxtStatus.Text = serr; return; }

        string user = "", pass = "";
        foreach (var acc in _cfg.Accounts)
        {
            if (string.IsNullOrEmpty(acc.User)) continue;
            user = acc.User.Trim();
            pass = SecretBox.Unprotect(acc.Pass);
            break;
        }
        if (string.IsNullOrEmpty(user))
        {
            foreach (var row in _staff)
            {
                if (string.IsNullOrEmpty(row.User)) continue;
                user = row.User.Trim();
                pass = row.Pass;
                break;
            }
        }
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        {
            TxtStatus.Text = "还没有可用账号：先录入邮箱密码，或点「读取账号库」载入。";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("// WorkBuddy / Claude Desktop / Cursor");
        sb.AppendLine(ConfigGenerator.BuildConfig(server, user, pass));
        sb.AppendLine();
        sb.AppendLine("// 豆包：把下面这行粘到 MCP 地址栏");
        sb.AppendLine(ConfigGenerator.InlineUrl(server, user, pass));
        try
        {
            Clipboard.SetText(sb.ToString());
            TxtStatus.Text = "已复制 " + user + " 的连接器配置（两种格式）。";
        }
        catch (Exception ex) { TxtStatus.Text = "复制失败：" + ex.Message; }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var server = TxtServer.Text.Trim();
        var serr = ConfigGenerator.ValidateServer(server);
        if (serr != null) { TxtStatus.Text = serr; return; }
        var staff = ValidStaff();
        if (staff.Count == 0) { TxtStatus.Text = "没有有效的员工行，请先填写邮箱和密码。"; return; }
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dir = Path.Combine(baseDir, "U-Mail配置导出");
        try
        {
            Directory.CreateDirectory(dir);
            int n = 0;
            foreach (var (user, pass) in staff)
            {
                string path = Path.Combine(dir, ConfigGenerator.SafeFileName(user));
                File.WriteAllText(path, ConfigGenerator.BuildConfig(server, user, pass));
                n++;
            }
            TxtStatus.Text = "已导出 " + n + " 个配置文件到：" + dir;
        }
        catch (Exception ex) { TxtStatus.Text = "导出失败：" + ex.Message; }
    }

    // ---------- 服务配置页 ----------
    private void AesKey_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb) _cfg.AesKey = pb.Password;
    }

    private void ToggleAesKey_Click(object sender, RoutedEventArgs e)
    {
        _aesVisible = !_aesVisible;
        var btn = (Button)sender;
        if (_aesVisible)
        {
            TxtAesKeyVisible.Text = _cfg.AesKey;
            TxtAesKeyVisible.Visibility = Visibility.Visible;
            TxtAesKey.Visibility = Visibility.Collapsed;
            btn.Content = "隐藏";
        }
        else
        {
            _cfg.AesKey = TxtAesKeyVisible.Text;
            TxtAesKey.Password = _cfg.AesKey;
            TxtAesKeyVisible.Visibility = Visibility.Collapsed;
            TxtAesKey.Visibility = Visibility.Visible;
            btn.Content = "显示";
        }
    }

    private void AesKeyVisible_Changed(object sender, TextChangedEventArgs e)
    {
        if (_aesVisible) _cfg.AesKey = TxtAesKeyVisible.Text;
    }

    private void ResetServer_Click(object sender, RoutedEventArgs e)
    {
        TxtMailServer.Text = "http://192.168.1.221";
        SettingsHint.Text = "已填回默认地址，点「保存」生效。";
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _cfg.MailServer = TxtMailServer.Text.Trim();
            _cfg.Domain = TxtDomain.Text.Trim();
            if (_aesVisible) _cfg.AesKey = TxtAesKeyVisible.Text;
            else _cfg.AesKey = TxtAesKey.Password;
            _cfg.ServiceUrl = TxtServiceUrl.Text.Trim();
            _cfg.Save();
            RefreshServiceAddress();
            UpdateAccountsHint();
            SettingsHint.Text = "已保存到：" + AppConfig.ConfigPath + "。重启服务后生效。";
        }
        catch (Exception ex)
        {
            SettingsHint.Text = "保存失败：" + ex.Message;
        }
    }

    // ---------- 版本升级页 ----------
    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        UpdateStatusText.Text = "正在检查 GitHub 上的最新版本…";
        BtnDoUpdate.Visibility = Visibility.Collapsed;
        BtnOpenRelease.Visibility = Visibility.Collapsed;
        UpdateNotesText.Text = "";

        try
        {
            _updateInfo = await Updater.CheckAsync();
            if (!string.IsNullOrEmpty(_updateInfo.ErrorMessage))
            {
                UpdateStatusText.Text = _updateInfo.ErrorMessage;
            }
            else if (_updateInfo.HasUpdate)
            {
                UpdateStatusText.Text = "发现新版本 v" + _updateInfo.LatestVersion +
                    "（当前 v" + AppVersion.Current + "）。点击「立即升级」下载并自动替换。";
                BtnDoUpdate.Visibility = Visibility.Visible;
                BtnOpenRelease.Visibility = Visibility.Visible;
                if (!string.IsNullOrWhiteSpace(_updateInfo.ReleaseNotes))
                    UpdateNotesText.Text = "更新说明：" + _updateInfo.ReleaseNotes.Trim();
            }
            else
            {
                UpdateStatusText.Text = "已是最新版本（v" + AppVersion.Current + "）。";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "检查更新失败：" + ex.Message;
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async void BtnDoUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_updateInfo.DownloadUrl)) return;
        BtnDoUpdate.IsEnabled = false;
        BtnCheckUpdate.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        UpdateStatusText.Text = "正在下载 v" + _updateInfo.LatestVersion + "…";

        string? newExe = null;
        try
        {
            var progress = new Progress<double>(p => UpdateProgress.Value = p);
            newExe = await Updater.DownloadAsync(_updateInfo.DownloadUrl, _updateInfo.AssetApiUrl, progress);
            UpdateStatusText.Text = "下载完成，正在替换并重启…";
            Updater.ApplyUpdate(newExe);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "升级失败：" + ex.Message;
            BtnDoUpdate.IsEnabled = true;
            BtnCheckUpdate.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnOpenRelease_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string url = string.IsNullOrEmpty(_updateInfo.ReleaseUrl)
                ? $"https://github.com/{AppVersion.RepoOwner}/{AppVersion.RepoName}/releases"
                : _updateInfo.ReleaseUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "打开发布页失败：" + ex.Message;
        }
    }
}
