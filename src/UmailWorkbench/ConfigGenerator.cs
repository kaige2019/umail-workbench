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

    public static string BuildAll(List<(string user, string pass)> staff, string server)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// U-Mail 邮件助手 MCP 配置 - 共 " + staff.Count + " 人");
        sb.AppendLine("// 服务地址：" + server);
        for (int i = 0; i < staff.Count; i++)
        {
            var (user, pass) = staff[i];
            sb.AppendLine();
            sb.AppendLine("// ===== 员工 " + (i + 1) + "：" + user + " =====");
            sb.AppendLine(BuildConfig(server, user, pass));
        }
        return sb.ToString();
    }

    public static string SafeFileName(string email)
    {
        string name = email.Split('@')[0];
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Replace(' ', '_') + "_mcp.json";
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
