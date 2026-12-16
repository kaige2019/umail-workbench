using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UmailWorkbench;

/// <summary>
/// 运行时配置。保存在 %APPDATA%\UmailWorkbench\umail-config.json，
/// 不随程序目录走，升级替换 exe 后配置依然保留，也不会被提交到 Git。
/// </summary>
public class AppConfig
{
    /// <summary>U-Mail API 根地址。</summary>
    [JsonPropertyName("mailServer")]
    public string MailServer { get; set; } = "http://192.168.1.221";

    /// <summary>邮箱域名。</summary>
    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "szfixedstar.com";

    /// <summary>密码加密密钥（U-Mail API 专用，不入库）。</summary>
    [JsonPropertyName("aesKey")]
    public string AesKey { get; set; } = "";

    /// <summary>本地 MCP 服务端口。</summary>
    [JsonPropertyName("mcpPort")]
    public int McpPort { get; set; } = 8892;

    private static string ConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UmailWorkbench");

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
                if (cfg != null) return cfg;
            }
        }
        catch { }
        return new AppConfig();
    }

    /// <summary>保存配置到本地文件。</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch (Exception ex)
        {
            throw new IOException("保存配置失败：" + ex.Message, ex);
        }
    }

    /// <summary>把配置写入到指定目录（给解压出来的 MCP 服务端用）。</summary>
    public void ExportTo(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "umail-config.json"),
            JsonSerializer.Serialize(this, JsonOpts));
    }
}
