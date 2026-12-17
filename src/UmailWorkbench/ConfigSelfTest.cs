using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace UmailWorkbench;

/// <summary>账号库 / 配置文件自测。运行：UmailWorkbench.exe --configtest</summary>
public static class ConfigSelfTest
{
    public static string Run()
    {
        var log = new List<string>();
        try
        {
            var asm = typeof(ConfigSelfTest).Assembly;
            var cfgType = asm.GetType("UmailWorkbench.AppConfig")!;
            var entryType = asm.GetType("UmailWorkbench.AccountEntry")!;
            var secretType = asm.GetType("UmailWorkbench.SecretBox")!;

            var protect = secretType.GetMethod("Protect", BindingFlags.Public | BindingFlags.Static)!;
            var unprotect = secretType.GetMethod("Unprotect", BindingFlags.Public | BindingFlags.Static)!;

            // 1. 加解密往返
            string plain = "P@ssw0rd!中文#1";
            string cipher = (string)protect.Invoke(null, new object[] { plain })!;
            string back = (string)unprotect.Invoke(null, new object[] { cipher })!;
            log.Add("cipher_prefix=" + (cipher.StartsWith("dpapi:") ? "OK" : "BAD"));
            log.Add("cipher_leak=" + (cipher.Contains("P@ssw0rd") ? "BAD" : "OK"));
            log.Add("roundtrip=" + (back == plain ? "OK" : "BAD"));

            // 2. 明文兼容
            string legacy = (string)unprotect.Invoke(null, new object[] { "PlainTextKey" })!;
            log.Add("legacy_plain=" + (legacy == "PlainTextKey" ? "OK" : "BAD"));

            // 3. 配置文件往返（写临时目录，避免污染真实配置）
            string tmpDir = Path.Combine(Path.GetTempPath(), "umail-configtest");
            Directory.CreateDirectory(tmpDir);
            string tmpFile = Path.Combine(tmpDir, "test-config.json");
            var cfg = Activator.CreateInstance(cfgType)!;
            cfgType.GetProperty("MailServer")!.SetValue(cfg, "http://192.168.1.221");
            cfgType.GetProperty("Domain")!.SetValue(cfg, "szfixedstar.com");
            cfgType.GetProperty("AesKey")!.SetValue(cfg, "6D9A39C1018F6783E545B0D1A9EB2E98");
            cfgType.GetProperty("McpPort")!.SetValue(cfg, 8892);
            cfgType.GetProperty("ServiceUrl")!.SetValue(cfg, "http://192.168.1.202:8892/mcp");

            var upsert = cfgType.GetMethod("UpsertAccount")!;
            upsert.Invoke(cfg, new object[] { "zhangsan@szfixedstar.com", "ZhangSan#2026" });
            upsert.Invoke(cfg, new object[] { "lisi@szfixedstar.com", "LiSi#2026" });
            upsert.Invoke(cfg, new object[] { "zhangsan@szfixedstar.com", "ZhangSan#2026-new" });

            var accounts = (System.Collections.IEnumerable)cfgType.GetProperty("Accounts")!.GetValue(cfg)!;
            log.Add("accounts_count=" + accounts.Cast<object>().Count());

            // 4. 落盘后文件里不能有明文
            string json = JsonSerializer.Serialize(new
            {
                accounts = cfgType.GetProperty("Accounts")!.GetValue(cfg)
            });
            log.Add("disk_leak=" + (json.Contains("ZhangSan") ? "BAD" : "OK"));

            // 5. 取回密码
            var getPwd = cfgType.GetMethod("GetPassword")!;
            string p1 = (string)getPwd.Invoke(cfg, new object[] { "zhangsan@szfixedstar.com" })!;
            string p2 = (string)getPwd.Invoke(cfg, new object[] { "lisi@szfixedstar.com" })!;
            log.Add("pwd1=" + (p1 == "ZhangSan#2026-new" ? "OK" : "BAD(" + p1 + ")"));
            log.Add("pwd2=" + (p2 == "LiSi#2026" ? "OK" : "BAD(" + p2 + ")"));

            // 6. 服务地址解析
            var resolve = cfgType.GetMethod("ResolveServiceUrl")!;
            string r1 = (string)resolve.Invoke(cfg, new object[] { "192.168.1.202" })!;
            log.Add("fixed_url=" + (r1 == "http://192.168.1.202:8892/mcp" ? "OK" : "BAD(" + r1 + ")"));

            cfgType.GetProperty("ServiceUrl")!.SetValue(cfg, "");
            string r2 = (string)resolve.Invoke(cfg, new object[] { "10.0.0.5" })!;
            log.Add("auto_url=" + (r2 == "http://10.0.0.5:8892/mcp" ? "OK" : "BAD(" + r2 + ")"));

            // 7. 删除账号
            var remove = cfgType.GetMethod("RemoveAccount")!;
            bool removed = (bool)remove.Invoke(cfg, new object[] { "lisi@szfixedstar.com" })!;
            log.Add("remove=" + (removed ? "OK" : "BAD"));

            // 8. 服务端导出不应带账号库
            string exportDir = Path.Combine(tmpDir, "server");
            cfgType.GetMethod("ExportTo")!.Invoke(cfg, new object[] { exportDir });
            string exportJson = File.ReadAllText(Path.Combine(exportDir, "umail-config.json"));
            log.Add("export_has_accounts=" + (exportJson.Contains("accounts") ? "BAD" : "OK"));
            log.Add("export_has_aeskey=" + (exportJson.Contains("6D9A39C1") ? "OK" : "BAD"));

            // 9. 真实 Save / Load 往返（UMAIL_CONFIG_DIR 指向临时目录，不污染真实配置）
            string realCfg = cfgType.GetProperty("ConfigPath")!.GetValue(null) as string ?? "";
            log.Add("cfg_path=" + realCfg);
            cfgType.GetProperty("ServiceUrl")!.SetValue(cfg, "http://192.168.1.202:8892/mcp");
            cfgType.GetMethod("Save")!.Invoke(cfg, null);
            string realJson = File.ReadAllText(realCfg);
            log.Add("real_disk_leak=" + (realJson.Contains("ZhangSan") || realJson.Contains("6D9A39C1") ? "BAD" : "OK"));
            log.Add("real_disk_has_accounts=" + (realJson.Contains("\"accounts\"") ? "OK" : "BAD"));

            var loaded = cfgType.GetMethod("Load")!.Invoke(null, null)!;
            string lpwd = (string)cfgType.GetMethod("GetPassword")!.Invoke(loaded, new object[] { "zhangsan@szfixedstar.com" })!;
            log.Add("real_load_pwd=" + (lpwd == "ZhangSan#2026-new" ? "OK" : "BAD(" + lpwd + ")"));
            string laes = (string)cfgType.GetProperty("AesKey")!.GetValue(loaded)!;
            log.Add("real_load_aes=" + (laes == "6D9A39C1018F6783E545B0D1A9EB2E98" ? "OK" : "BAD"));
            string lurl = (string)cfgType.GetProperty("ServiceUrl")!.GetValue(loaded)!;
            log.Add("real_load_url=" + (lurl == "http://192.168.1.202:8892/mcp" ? "OK" : "BAD(" + lurl + ")"));

            // 10. 旧版明文配置能否平滑升级读取
            File.WriteAllText(realCfg, "{\"mailServer\":\"http://192.168.1.221\",\"domain\":\"szfixedstar.com\",\"aesKey\":\"PLAINTEXT_OLD\",\"mcpPort\":8892}");
            var legacyCfg = cfgType.GetMethod("Load")!.Invoke(null, null)!;
            string legAes = (string)cfgType.GetProperty("AesKey")!.GetValue(legacyCfg)!;
            log.Add("legacy_upgrade=" + (legAes == "PLAINTEXT_OLD" ? "OK" : "BAD(" + legAes + ")"));

            bool allOk = log.All(l => !l.Contains("BAD"));
            log.Add("RESULT=" + (allOk ? "PASS" : "FAIL"));
        }
        catch (Exception ex)
        {
            log.Add("EXCEPTION=" + ex.GetType().Name + " :: " + ex.Message);
            log.Add("RESULT=FAIL");
        }
        return string.Join("\n", log);
    }

    /// <summary>界面级验证：真窗口 + 消息泵，测账号库保存/读取按钮与密码框回填。</summary>
    public static string RunUi()
    {
        var log = new List<string>();
        MainWindow? win = null;
        try
        {
            win = new MainWindow();
            win.Show();
            Pump(600);

            var mi = typeof(MainWindow);
            var staffProp = mi.GetField("_staff", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var staff = (System.Collections.IList)staffProp.GetValue(win)!;

            // 切到「配置生成器」页，让 DataGrid 真正渲染出 PasswordBox
            var pageType = mi.GetNestedType("Page", BindingFlags.NonPublic)!;
            var pageConfig = Enum.Parse(pageType, "Config");
            mi.GetMethod("SwitchPage", BindingFlags.NonPublic | BindingFlags.Instance)!
              .Invoke(win, new object[] { pageConfig });
            Pump(500);

            // 通过界面按钮添加两行
            var addMi = mi.GetMethod("BtnAdd_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
            addMi.Invoke(win, new object?[] { null, null });
            addMi.Invoke(win, new object?[] { null, null });
            Pump(200);

            var rowType = staff.GetType().GetGenericArguments()[0];
            var userProp = rowType.GetProperty("User")!;
            var passProp = rowType.GetProperty("Pass")!;
            userProp.SetValue(staff[0], "zhangsan@szfixedstar.com");
            passProp.SetValue(staff[0], "ZhangSan#2026");
            userProp.SetValue(staff[1], "lisi@szfixedstar.com");
            passProp.SetValue(staff[1], "LiSi#2026");
            Pump(300);

            // 点「保存到账号库」
            var saveMi = mi.GetMethod("BtnSaveAccounts_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
            saveMi.Invoke(win, new object?[] { null, null });
            Pump(400);

            string cfgFile = AppConfig.ConfigPath;
            log.Add("cfg_exists=" + (File.Exists(cfgFile) ? "OK" : "BAD"));
            string raw = File.Exists(cfgFile) ? File.ReadAllText(cfgFile) : "";
            log.Add("disk_no_plain=" + (raw.Contains("ZhangSan#2026") || raw.Contains("LiSi#2026") ? "BAD" : "OK"));
            log.Add("disk_has_accounts=" + (raw.Contains("\"accounts\"") ? "OK" : "BAD"));

            // 清空界面列表，再点「读取账号库」
            staff.Clear();
            Pump(200);
            var loadMi = mi.GetMethod("BtnLoadAccounts_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
            loadMi.Invoke(win, new object?[] { null, null });
            Pump(600);

            log.Add("rows_after_load=" + staff.Count);
            if (staff.Count == 2)
            {
                string u0 = (string)userProp.GetValue(staff[0])!;
                string p0 = (string)passProp.GetValue(staff[0])!;
                log.Add("loaded_user=" + (u0 == "zhangsan@szfixedstar.com" ? "OK" : "BAD(" + u0 + ")"));
                log.Add("loaded_pass=" + (p0 == "ZhangSan#2026" ? "OK" : "BAD(" + p0 + ")"));
            }
            else log.Add("loaded_pass=BAD(行数不对)");

            // 界面上的密码框是否真的回填了密文（DataGrid 已实现行）
            var grid = (System.Windows.Controls.DataGrid)win.FindName("GridStaff")!;
            int boxes = 0, filled = 0;
            var all = FindAll(grid);
            foreach (var pbox in all.OfType<System.Windows.Controls.PasswordBox>())
            {
                boxes++;
                if (!string.IsNullOrEmpty(pbox.Password)) filled++;
            }
            log.Add("pwdboxes=" + boxes);
            log.Add("pwdboxes_filled=" + (boxes > 0 && filled == boxes ? "OK" : "BAD(" + filled + "/" + boxes + ")"));

            bool allOk = log.All(l => !l.Contains("BAD"));
            log.Add("RESULT=" + (allOk ? "PASS" : "FAIL"));
        }
        catch (Exception ex)
        {
            log.Add("EXCEPTION=" + ex.GetType().Name + " :: " + ex.Message);
            log.Add("RESULT=FAIL");
        }
        finally
        {
            try { win?.Close(); } catch { }
        }
        return string.Join("\n", log);
    }

    /// <summary>空转消息泵，让 WPF 完成布局与绑定。</summary>
    private static void Pump(int ms)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.TimeSpan.FromMilliseconds(ms),
            System.Windows.Threading.DispatcherPriority.Background,
            (s, e) => frame.Continue = false,
            System.Windows.Threading.Dispatcher.CurrentDispatcher);
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    /// <summary>递归收集可视树里的所有元素。</summary>
    private static List<System.Windows.DependencyObject> FindAll(System.Windows.DependencyObject root)
    {
        var list = new List<System.Windows.DependencyObject>();
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            list.Add(child);
            list.AddRange(FindAll(child));
        }
        return list;
    }
}
