using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UmailWorkbench;

/// <summary>账号库里的一条记录：邮箱账号 + 密码（密码密文存放）。</summary>
public class AccountEntry
{
    /// <summary>邮箱账号，如 zhangsan@szfixedstar.com。</summary>
    [JsonPropertyName("user")]
    public string User { get; set; } = "";

    /// <summary>密码密文（DPAPI 加密后 Base64），非明文。</summary>
    [JsonPropertyName("pass")]
    public string Pass { get; set; } = "";
}

/// <summary>
/// 运行时配置。保存在 %APPDATA%\UmailWorkbench\umail-config.json，
/// 不随程序目录走，升级替换 exe 后配置依然保留，也不会被提交到 Git。
///
/// 文件内容：
///   mailServer  U-Mail API 根地址
///   domain      邮箱域名
///   aesKey      密码加密密钥（DPAPI 密文）
///   mcpPort     本地 MCP 服务端口
///   serviceUrl  对外服务地址（固定后不再随 IP 漂移，空=自动探测）
///   accounts    邮箱账号库（密码 DPAPI 密文）
/// </summary>
public class AppConfig
{
    /// <summary>U-Mail API 根地址。</summary>
    [JsonPropertyName("mailServer")]
    public string MailServer { get; set; } = "http://192.168.1.221";

    /// <summary>邮箱域名。</summary>
    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "szfixedstar.com";

    /// <summary>密码加密密钥（U-Mail API 专用，DPAPI 密文，不入库）。</summary>
    [JsonPropertyName("aesKey")]
    // 默认与 U-Mail webvue settings.AES_SECRET_KEY 一致；为空会导致后端 AES 密钥长度 0
    public string AesKey { get; set; } = "6D9A39C1018F6783E545B0D1A9EB2E98";

    /// <summary>本地 MCP 服务端口。</summary>
    [JsonPropertyName("mcpPort")]
    public int McpPort { get; set; } = 8892;

    /// <summary>对外服务地址。留空表示按本机内网 IP 自动探测。</summary>
    [JsonPropertyName("serviceUrl")]
    public string ServiceUrl { get; set; } = "";

    /// <summary>邮箱账号库：批量生成同事配置用的账号密码。</summary>
    [JsonPropertyName("accounts")]
    public List<AccountEntry> Accounts { get; set; } = new();

    /// <summary>
    /// 配置目录。默认在 %APPDATA%\UmailWorkbench\，
    /// 也可用环境变量 UMAIL_CONFIG_DIR 覆盖（便携部署 / 自动化测试用）。
    /// </summary>
    private static string ConfigDir
    {
        get
        {
            string custom = (Environment.GetEnvironmentVariable("UMAIL_CONFIG_DIR") ?? "").Trim();
            if (custom.Length > 0) return custom;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UmailWorkbench");
        }
    }

    /// <summary>配置文件完整路径。</summary>
    public static string ConfigPath => Path.Combine(ConfigDir, "umail-config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>读取配置，文件不存在或损坏时返回默认配置。</summary>
    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);
                if (cfg != null)
                {
                    cfg.Accounts ??= new List<AccountEntry>();
                    // 加密密钥在磁盘上是密文，内存里用明文
                    cfg.AesKey = SecretBox.Unprotect(cfg.AesKey);
                    // 旧配置里 aesKey 为空 → 回退到与后端一致的默认值，避免 AES 密钥长度 0
                    if (string.IsNullOrWhiteSpace(cfg.AesKey))
                        cfg.AesKey = "6D9A39C1018F6783E545B0D1A9EB2E98";
                    return cfg;
                }
            }
        }
        catch { }
        return new AppConfig();
    }

    /// <summary>保存配置到本地文件（密码、密钥均以密文落盘）。</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var disk = new
            {
                mailServer = MailServer,
                domain = Domain,
                aesKey = SecretBox.Protect(AesKey),
                mcpPort = McpPort,
                serviceUrl = ServiceUrl,
                accounts = Accounts
            };
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(disk, JsonOpts));
        }
        catch (Exception ex)
        {
            throw new IOException("保存配置失败：" + ex.Message, ex);
        }
    }

    /// <summary>
    /// 把服务端需要的配置写入到指定目录（给解压出来的 MCP 服务端用）。
    /// 只写服务端用得到的字段，账号库不会外泄到临时目录。
    /// </summary>
    public void ExportTo(string directory)
    {
        Directory.CreateDirectory(directory);
        var serverCfg = new
        {
            mailServer = MailServer,
            domain = Domain,
            aesKey = AesKey,
            mcpPort = McpPort
        };
        File.WriteAllText(Path.Combine(directory, "umail-config.json"),
            JsonSerializer.Serialize(serverCfg, JsonOpts));
    }

    // ---------- 账号库 ----------

    /// <summary>把账号密码写进账号库（密码加密存储）。已存在的账号会被覆盖。</summary>
    public void UpsertAccount(string user, string pass)
    {
        user = (user ?? "").Trim();
        if (user.Length == 0) return;
        Accounts ??= new List<AccountEntry>();
        var item = Accounts.FirstOrDefault(a => string.Equals(a.User, user, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            item = new AccountEntry { User = user };
            Accounts.Add(item);
        }
        item.Pass = SecretBox.Protect(pass);
    }

    /// <summary>从账号库删除一个账号。</summary>
    public bool RemoveAccount(string user)
    {
        if (Accounts == null) return false;
        int n = Accounts.RemoveAll(a => string.Equals(a.User, user, StringComparison.OrdinalIgnoreCase));
        return n > 0;
    }

    /// <summary>读取账号库里的明文密码；解不开（换机器/换用户）时返回空串。</summary>
    public string GetPassword(string user)
    {
        if (Accounts == null) return "";
        var item = Accounts.FirstOrDefault(a => string.Equals(a.User, user, StringComparison.OrdinalIgnoreCase));
        return item == null ? "" : SecretBox.Unprotect(item.Pass);
    }

    /// <summary>账号库里是否已经有这个账号。</summary>
    public bool HasAccount(string user) =>
        Accounts != null && Accounts.Any(a => string.Equals(a.User, (user ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>清空账号库。</summary>
    public void ClearAccounts() => Accounts = new List<AccountEntry>();

    /// <summary>
    /// 对外服务地址：优先用配置里固定的地址；没固定就用本机内网 IP 自动拼。
    /// </summary>
    public string ResolveServiceUrl(string detectedIp)
    {
        string url = (ServiceUrl ?? "").Trim();
        if (url.Length > 0) return url;
        return "http://" + detectedIp + ":" + McpPort + "/mcp";
    }
}
