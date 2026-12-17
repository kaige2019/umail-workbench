using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace UmailWorkbench;

/// <summary>
/// 自替换执行器：新版本 exe 自己负责把旧版本覆盖掉。
///
/// 为什么不用 cmd 脚本：
///   cmd.exe 读取 .cmd 文件时按系统 ANSI 代码页（中文系统是 GBK/CP936）解码，
///   而文件里若存的是 UTF-8 中文路径，就会被解成乱码，
///   典型报错：「Windows 找不到文件 C:\Users\xx\Desktop\Umail宸ヤ繘鍙?exe」。
///   这里改为把路径作为 Unicode 命令行参数直接传给新 exe（ProcessStartInfo.ArgumentList），
///   全程不经过 cmd 的文本解码，中文路径绝对安全，同时也不会弹出任何命令窗。
///
/// 调用方式：
///   UmailWorkbench.exe --apply --target "&lt;被替换的 exe 路径&gt;" --oldpid &lt;旧进程号&gt;
/// </summary>
public static class SelfApplier
{
    private static readonly string LogPath =
        Path.Combine(Path.GetTempPath(), "umail-update", "apply.log");

    public static int Run(string[] args)
    {
        string target = "";
        int oldPid = 0;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--target" && i + 1 < args.Length) target = args[++i];
            else if (args[i] == "--oldpid" && i + 1 < args.Length)
                int.TryParse(args[++i], out oldPid);
        }

        try
        {
            Log($"[apply] 开始。target={target} oldPid={oldPid} self={Environment.ProcessPath}");

            if (string.IsNullOrWhiteSpace(target))
            {
                Log("[apply] 失败：未提供 --target");
                return 2;
            }

            // 1. 等旧进程彻底退出，文件句柄释放后才能覆盖
            //    正常情况旧程序会自己退出；若它卡住不退（崩溃残留等），
            //    就强制接管，否则旧文件永远被锁着、用户再也升不了级。
            if (!WaitForExit(oldPid, 20))
            {
                Log($"[apply] 旧进程 {oldPid} 20 秒内未退出，尝试强制终止");
                TryKill(oldPid, target);
                if (!WaitForExit(oldPid, 10))
                {
                    Log($"[apply] 失败：旧进程 {oldPid} 无法终止");
                    return 3;
                }
            }
            Log("[apply] 旧进程已退出");

            // 2. 把新 exe 复制到目标位置
            string self = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(self))
            {
                Log("[apply] 失败：无法获取新版本自身路径");
                return 4;
            }

            if (!CopyWithRetry(self, target, 30, 500))
            {
                Log("[apply] 失败：覆盖目标文件失败");
                return 5;
            }
            Log("[apply] 覆盖完成：" + target);

            // 3. 重新拉起新版本
            var psi = new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = SafeDir(target)
            };
            Process.Start(psi);
            Log("[apply] 新版本已启动");
            return 0;
        }
        catch (Exception ex)
        {
            Log("[apply] 异常：" + ex);
            return 1;
        }
    }

    /// <summary>等待指定进程退出。pid 为 0 时直接返回 true。</summary>
    private static bool WaitForExit(int pid, int timeoutSeconds)
    {
        if (pid <= 0) return true;
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return true;
            }
            catch (ArgumentException)
            {
                // 进程已不存在，说明已退出
                return true;
            }
            catch { }
            Thread.Sleep(250);
        }
        return false;
    }

    /// <summary>
    /// 强制结束旧进程。会先核对进程的可执行文件路径确实是被替换的那个，
    /// 避免 pid 复用时误杀无关程序。
    /// </summary>
    private static void TryKill(int pid, string target)
    {
        if (pid <= 0) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            string exe = "";
            try { exe = p.MainModule?.FileName ?? ""; } catch { }
            if (!string.IsNullOrEmpty(exe) && !string.IsNullOrEmpty(target) &&
                !string.Equals(exe, target, StringComparison.OrdinalIgnoreCase))
            {
                Log($"[apply] pid {pid} 的程序路径({exe}) 与目标({target}) 不一致，拒绝终止");
                return;
            }
            p.Kill(entireProcessTree: true);
            Log($"[apply] 已终止旧进程 {pid}");
        }
        catch (Exception ex)
        {
            Log($"[apply] 终止旧进程 {pid} 失败：{ex.Message}");
        }
    }

    /// <summary>带重试地复制文件（Windows 上文件被短暂占用是常态）。</summary>
    private static bool CopyWithRetry(string src, string dst, int attempts, int delayMs)
    {
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                string? dir = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(src, dst, true);
                return true;
            }
            catch (Exception ex)
            {
                Log($"[apply] 第 {i + 1}/{attempts} 次复制失败：{ex.Message}");
                Thread.Sleep(delayMs);
            }
        }
        return false;
    }

    private static string SafeDir(string path)
    {
        try
        {
            var d = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(d) ? Environment.CurrentDirectory : d;
        }
        catch { return Environment.CurrentDirectory; }
    }

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + Environment.NewLine,
                new System.Text.UTF8Encoding(false));
        }
        catch { }
    }
}
