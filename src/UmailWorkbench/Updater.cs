using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UmailWorkbench;

/// <summary>
/// 应用版本信息。集中管理，便于发版时统一修改。
/// </summary>
public static class AppVersion
{
    /// <summary>当前版本号，与 GitHub Release 的 tag（去掉 v 前缀）保持一致。</summary>
    public const string Current = "1.1.4";

    /// <summary>版本发布仓库。</summary>
    public const string RepoOwner = "kaige2019";
    public const string RepoName = "umail-workbench";

    /// <summary>Release 中可下载的客户端文件名（发布时附件需用这个名字）。</summary>
    public const string AssetName = "UmailWorkbench.exe";

    /// <summary>兼容的中文文件名（旧版本发布用过）。</summary>
    public const string AssetNameCn = "Umail工作台.exe";
}

/// <summary>一次更新检查的结果。</summary>
public class UpdateInfo
{
    public bool HasUpdate { get; set; }
    public string LatestVersion { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    /// <summary>GitHub API 附件端点，作为普通下载地址不通时的备用。</summary>
    public string AssetApiUrl { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
}

/// <summary>
/// 检查 GitHub Release 新版本并下载替换自身。
/// </summary>
public static class Updater
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private static string ApiBase =>
        $"https://api.github.com/repos/{AppVersion.RepoOwner}/{AppVersion.RepoName}/releases/latest";

    /// <summary>比较版本号：a &gt; b 返回 true（忽略 v 前缀与构建号）。</summary>
    public static bool IsNewer(string a, string b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        for (int i = 0; i < 3; i++)
        {
            if (pa[i] != pb[i]) return pa[i] > pb[i];
        }
        return false;
    }

    private static int[] Parse(string v)
    {
        var res = new int[3];
        if (string.IsNullOrWhiteSpace(v)) return res;
        string s = v.Trim().TrimStart('v', 'V');
        int dash = s.IndexOfAny(new[] { '-', '+' });
        if (dash > 0) s = s.Substring(0, dash);
        var parts = s.Split('.');
        for (int i = 0; i < 3 && i < parts.Length; i++)
            int.TryParse(parts[i], out res[i]);
        return res;
    }

    /// <summary>从 GitHub 拉取最新 Release，判断是否有更新。</summary>
    public static async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        var info = new UpdateInfo();
        try
        {
            var req = new HttpRequestMessage(HttpMethod.Get, ApiBase);
            req.Headers.Add("User-Agent", "UmailWorkbench");
            req.Headers.Add("Accept", "application/vnd.github+json");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                info.ErrorMessage = $"检查更新失败：GitHub 返回 {(int)resp.StatusCode}";
                return info;
            }
            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            info.LatestVersion = tag.TrimStart('v', 'V');
            info.ReleaseUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            info.ReleaseNotes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string an = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (an.Equals(AppVersion.AssetName, StringComparison.OrdinalIgnoreCase) ||
                        an.Equals(AppVersion.AssetNameCn, StringComparison.OrdinalIgnoreCase))
                    {
                        info.DownloadUrl = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? "" : "";
                        // API 附件端点：public 仓库免鉴权，某些代理只放行 api.github.com
                        info.AssetApiUrl = asset.TryGetProperty("url", out var au) ? au.GetString() ?? "" : "";
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(info.DownloadUrl))
            {
                info.ErrorMessage = $"最新版 v{info.LatestVersion} 里没有 {AppVersion.AssetName} 附件";
                return info;
            }
            info.HasUpdate = IsNewer(info.LatestVersion, AppVersion.Current);
            return info;
        }
        catch (Exception ex)
        {
            info.ErrorMessage = "检查更新失败：" + ex.Message;
            return info;
        }
    }

    /// <summary>下载新版本到临时目录，返回文件路径。</summary>
    public static async Task<string> DownloadAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default)
        => await DownloadAsync(url, "", progress, ct);

    /// <summary>
    /// 下载新版本到临时目录，返回文件路径。
    /// 按顺序尝试三条通道，哪条通走哪条：
    ///   1. 普通下载地址（走系统代理）
    ///   2. 普通下载地址（直连，绕过代理）
    ///   3. GitHub API 附件端点（api.github.com，部分代理只放行这个域名）
    /// </summary>
    public static async Task<string> DownloadAsync(string url, string assetApiUrl, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var errors = new List<string>();

        if (!string.IsNullOrEmpty(url))
        {
            // 通道 1：默认（系统代理）
            try { return await DownloadOnceAsync(url, progress, false, ct); }
            catch (Exception ex) { errors.Add("默认通道：" + ex.Message); }

            // 通道 2：直连
            try { return await DownloadOnceAsync(url, progress, true, ct); }
            catch (Exception ex) { errors.Add("直连通道：" + ex.Message); }
        }

        // 通道 3：GitHub API 附件端点
        if (!string.IsNullOrEmpty(assetApiUrl))
        {
            try { return await DownloadOnceAsync(assetApiUrl, progress, false, ct, apiAsset: true); }
            catch (Exception ex) { errors.Add("API 通道：" + ex.Message); }
        }

        throw new HttpRequestException("所有下载通道都失败：" + string.Join(" | ", errors));
    }

    private static async Task<string> DownloadOnceAsync(string url, IProgress<double>? progress, bool direct, CancellationToken ct, bool apiAsset = false)
    {
        var handler = new HttpClientHandler();
        if (direct)
        {
            // 直连：绕过系统代理（部分环境代理会拦 CDN 域名）
            handler.UseProxy = false;
        }
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };

        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("User-Agent", "UmailWorkbench");
        if (apiAsset)
        {
            // API 附件端点必须带这个 Accept 才会返回二进制而不是 JSON
            req.Headers.Add("Accept", "application/octet-stream");
        }
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long? total = resp.Content.Headers.ContentLength;
        string dir = Path.Combine(Path.GetTempPath(), "umail-update");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, AppVersion.AssetName);

        using var src = await resp.Content.ReadAsStreamAsync(ct);
        using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long read = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, n), ct);
            read += n;
            if (total.HasValue && total.Value > 0)
                progress?.Report(Math.Min(100.0, read * 100.0 / total.Value));
        }
        progress?.Report(100);
        return path;
    }

    /// <summary>
    /// 用新版本替换当前 exe。
    ///
    /// 不再生成 cmd 脚本：cmd.exe 按系统 ANSI 代码页解码脚本文件，
    /// 中文路径会被读成乱码（Umail工作台.exe → Umail宸ヤ繘鍙?exe），导致替换失败，
    /// 而且还会弹出命令窗。改为让新版本 exe 自己执行替换（见 SelfApplier.cs）。
    /// </summary>
    public static void ApplyUpdate(string newExePath)
    {
        string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        if (string.IsNullOrEmpty(currentExe)) throw new InvalidOperationException("无法获取当前程序路径");

        var psi = new ProcessStartInfo(newExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = SafeDir(newExePath)
        };
        // ArgumentList 走 Unicode 命令行，中文路径不会被任何代码页转换
        psi.ArgumentList.Add("--apply");
        psi.ArgumentList.Add("--target");
        psi.ArgumentList.Add(currentExe);
        psi.ArgumentList.Add("--oldpid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());

        Process.Start(psi);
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
}
