using System.Windows;
using Application = System.Windows.Application;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UmailWorkbench;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 全局异常兜底：任何未捕获异常都不让程序直接崩掉，改为写日志并提示
        DispatcherUnhandledException += (_, ev) =>
        {
            try
            {
                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umail-workbench-error.log");
                System.IO.File.AppendAllText(logPath,
                    System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ev.Exception + Environment.NewLine);
            }
            catch { }
            ev.Handled = true;
            MessageBox.Show("程序遇到异常，已自动忽略，不影响已启动的服务。\n\n" + ev.Exception.Message,
                "U-Mail 工作台", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        // 自替换模式：新版本 exe 负责覆盖旧版本并重启自己（不弹窗、不经 cmd）
        if (e.Args.Length >= 1 && e.Args[0] == "--apply")
        {
            SelfApplier.Run(e.Args);
            Shutdown();
            return;
        }

        // 自测：--selftest 自动跑一遍 释放→启动→检测→停止→检测，结果写文件
        if (e.Args.Length >= 1 && e.Args[0] == "--selftest")
        {
            var win = new MainWindow();
            string result = win.SelfTest();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umail-panel-selftest.txt");
            System.IO.File.WriteAllText(path, result);
            Shutdown();
            return;
        }
        // 自测：--autotest 验证开机自启写入/回读/删除
        if (e.Args.Length >= 1 && e.Args[0] == "--autotest")
        {
            var win = new MainWindow();
            string result = win.AutoStartSelfTest();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umail-autotest.txt");
            System.IO.File.WriteAllText(path, result);
            Shutdown();
            return;
        }
        // 自测：--configtest 验证账号库加解密、配置读写、服务地址解析
        if (e.Args.Length >= 1 && e.Args[0] == "--configtest")
        {
            string result = ConfigSelfTest.Run();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umail-configtest.txt");
            System.IO.File.WriteAllText(path, result);
            Shutdown();
            return;
        }
        // 自测：--uitest 真窗口验证账号库保存/读取与密码框回填
        if (e.Args.Length >= 1 && e.Args[0] == "--uitest")
        {
            string result = ConfigSelfTest.RunUi();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umail-uitest.txt");
            System.IO.File.WriteAllText(path, result);
            Shutdown();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--shot")
        {
            var win = new MainWindow();
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = 0; win.Top = 0;
            // 截图模式：可选宽高 + 状态(running/stopped)
            if (e.Args.Length >= 4 && int.TryParse(e.Args[2], out var w) && int.TryParse(e.Args[3], out var h))
            {
                win.Width = w; win.Height = h;
            }
            if (e.Args.Length >= 5)
            {
                string arg = e.Args[4];
                if (arg.Equals("config", StringComparison.OrdinalIgnoreCase)) win.PreviewPage = "config";
                else if (arg.Equals("settings", StringComparison.OrdinalIgnoreCase)) win.PreviewPage = "settings";
                else if (arg.Equals("update", StringComparison.OrdinalIgnoreCase)) win.PreviewPage = "update";
                else win.PreviewState = arg;
            }
            win.Show();
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                try
                {
                    var rtb = new RenderTargetBitmap((int)win.ActualWidth, (int)win.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(win);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using var fs = System.IO.File.Create(e.Args[1]);
                    enc.Save(fs);
                }
                catch { }
                Shutdown();
            }), DispatcherPriority.Loaded);
            return;
        }
        base.OnStartup(e);
        // 正常启动：手动创建并显示主窗口（App.xaml 未设 StartupUri）
        var main = new MainWindow();
        // 开机自启：自动拉起服务并最小化到任务栏
        if (e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)))
            main.AutoStartMode = true;
        MainWindow = main;
        main.Show();
    }
}
