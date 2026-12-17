using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UmailWorkbench;

/// <summary>批量生成员工各自的 MCP 配置代码。与配置生成器保持同一实现。</summary>
public static class ConfigGenerator
{
    public static string BuildConfig(string server, string user, string pass)
    {
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["u-mail"] = new JsonObject
                {
                    ["url"] = server,
                    ["headers"] = new JsonObject
                    {
                        ["X-Umail-User"] = user,
                        ["X-Umail-Pass"] = pass
                    }
                }
            }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>豆包格式：凭据放进 URL，供不支持自定义请求头的客户端使用。</summary>
    public static string BuildConfigInline(string server, string user, string pass)
    {
        string url = InlineUrl(server, user, pass);
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["u-mail"] = new JsonObject { ["url"] = url }
            }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>把凭据拼进 URL 查询串。</summary>
    public static string InlineUrl(string server, string user, string pass)
    {
        string sep = server.Contains("?") ? "&" : "?";
        return server + sep + "user=" + Uri.EscapeDataString(user)
             + "&pass=" + Uri.EscapeDataString(pass);
    }

    public static string BuildAll(List<(string user, string pass)> staff, string server)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// U-Mail 邮件助手 MCP 配置 - 共 " + staff.Count + " 人");
        sb.AppendLine("// 服务地址：" + server);
        sb.AppendLine("// 适用：WorkBuddy / Claude Desktop / Cursor 用【标准格式】；");
        sb.AppendLine("//       豆包等不支持自定义请求头的，用【豆包格式】或直接粘【纯地址】。");
        for (int i = 0; i < staff.Count; i++)
        {
            var (user, pass) = staff[i];
            sb.AppendLine();
            sb.AppendLine("// ===== 员工 " + (i + 1) + "：" + user + " =====");
            sb.AppendLine();
            sb.AppendLine("【标准格式】WorkBuddy / Claude Desktop / Cursor");
            sb.AppendLine(BuildConfig(server, user, pass));
            sb.AppendLine();
            sb.AppendLine("【豆包格式】不支持自定义请求头时用");
            sb.AppendLine(BuildConfigInline(server, user, pass));
            sb.AppendLine();
            sb.AppendLine("【纯地址】直接粘到豆包的 MCP 地址栏");
            sb.AppendLine(InlineUrl(server, user, pass));
        }
        return sb.ToString();
    }

    public static string SafeFileName(string email)
    {
        return SafeFileName(email, "");
    }

    public static string SafeFileName(string email, string suffix)
    {
        string name = email.Split('@')[0];
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Replace(' ', '_') + suffix + "_mcp.json";
    }

    public static string? ValidateRow(string user, string pass)
    {
        if (!user.Contains("@")) return "账号格式不正确：" + (string.IsNullOrEmpty(user) ? "(空)" : user);
        if (pass.Length == 0) return "密码不能为空：" + user;
        return null;
    }

    public static string? ValidateServer(string server)
    {
        if (!server.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "服务地址应以 http:// 或 https:// 开头";
        return null;
    }
}
