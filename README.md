# U-Mail 工作台 (umail-workbench)

集中式 U-Mail MCP 服务的图形化控制台 + 员工配置批量生成器。

一个 exe 同时干两件事：**启停 MCP 服务**、**批量生成同事的配置**。

![服务面板](docs/screenshot-service.png)
![配置生成器](docs/screenshot-config.png)
![服务配置](docs/screenshot-settings.png)
![版本升级](docs/screenshot-update.png)

## 功能

| 模块 | 说明 |
| --- | --- |
| 服务面板 | 启停 MCP 服务、显示本机访问地址（点击即复制）、开机自动启动 |
| 配置生成器 | 录入员工邮箱密码，一键生成 MCP 配置并复制到剪贴板，或导出每人一个文件 |
| 服务配置 | 邮件服务器地址、加密密钥、邮箱域名、对外服务地址，存本地不丢不外传 |
| 账号库 | 把员工邮箱密码存进本地配置文件，下次直接读取，不用重复录入 |
| 版本升级 | 一键检查 GitHub Release 新版本，下载后自动替换并重启 |

## 配置文件

所有配置集中在一个文件里：

```
%APPDATA%\UmailWorkbench\umail-config.json
```

（在「服务配置」页点「打开目录」可直接跳到该位置。也可以用环境变量 `UMAIL_CONFIG_DIR` 指定别的目录，做便携部署。）

```json
{
  "mailServer": "http://192.168.1.221",
  "domain": "szfixedstar.com",
  "aesKey": "dpapi:3q2+7w==",
  "mcpPort": 8892,
  "serviceUrl": "http://192.168.1.202:8892/mcp",
  "accounts": [
    { "user": "zhangsan@szfixedstar.com", "pass": "dpapi:BgC5IGV0…" }
  ]
}
```

| 字段 | 含义 |
| --- | --- |
| `mailServer` | U-Mail API 根地址 |
| `domain` | 邮箱域名 |
| `aesKey` | 密码加密密钥，**DPAPI 密文** |
| `mcpPort` | 本地 MCP 服务端口 |
| `serviceUrl` | 对外服务地址，留空则自动探测本机内网 IP |
| `accounts` | 邮箱账号库，密码为 **DPAPI 密文** |

### 关于密码加密

`aesKey` 和 `accounts[].pass` 都用 **Windows DPAPI（当前用户作用域）** 加密后再落盘，配置文件里看不到明文。

- 只有**本机当前 Windows 账号**能解密
- 换电脑或换用户后解不开，程序会提示「密码无法解密，请重新填写」，重新录入保存即可
- 旧版本写的是明文，升级后首次保存会自动转成密文，读取时两种都兼容

> 账号库是给**部署电脑**用的：管理员在这里录入全员账号密码，一键生成配置发给同事。同事那边拿到的仍是各自的 MCP 配置（里面是各自明文密码），这是 MCP 客户端的约定，无法避免。

## 快速开始

1. 双击 `Umail工作台.exe`
2. 在「服务配置」页填好邮件服务器地址与加密密钥，点保存
3. 回到「服务面板」点「启动服务」
4. 切到「配置生成器」页，录入员工邮箱和密码
5. 点「**保存到账号库**」存进本地配置文件（下次点「读取账号库」直接载入）
6. 点「生成全部配置」
7. 把生成的配置发给同事，同事粘贴到豆包 / WorkBuddy 等工具的 MCP 配置里即可

生成的配置形如：

```json
{
  "mcpServers": {
    "u-mail": {
      "url": "http://192.168.1.208:8892/mcp",
      "headers": {
        "X-Umail-User": "user@szfixedstar.com",
        "X-Umail-Pass": "用户自己的密码"
      }
    }
  }
}
```

每个同事用**自己的**账号密码，服务端按请求头取对应账号去登录 U-Mail，密码只在内存里用一次，不落盘。

## 关于「对外服务地址」

服务面板显示的地址有两种来源：

- **自动探测**（默认）：用本机内网 IP 拼 `http://<IP>:8892/mcp`
- **配置文件已固定**：在「服务配置」页的「对外服务地址」填死一个地址，比如 `http://192.168.1.202:8892/mcp` 或内网域名

机器 IP 变了（换网段、DHCP 续约）导致同事连不上时，固定地址最省事：改配置里的 `serviceUrl` 即可，不用重新生成所有人的配置。

## 目录结构

```
umail-workbench/
├── src/
│   ├── UmailWorkbench/          # WPF 客户端（主程序）
│   │   ├── MainWindow.xaml(.cs)  # 界面
│   │   ├── Updater.cs            # 检查更新 / 下载 / 自替换
│   │   ├── AppConfig.cs          # 本地配置读写 + 账号库
│   │   ├── SecretBox.cs          # DPAPI 加解密（密码、密钥）
│   │   ├── PasswordSync.cs       # PasswordBox 回填附加属性 + StaffRow
│   │   ├── ConfigGenerator.cs    # 配置生成逻辑
│   │   ├── ConfigSelfTest.cs     # 配置与界面自测
│   │   └── UmailMcpServer.exe    # 内嵌的 MCP 服务端（编译产物）
│   └── umail-mcp-server/         # MCP 服务端源码（Python）
│       └── umail_mcp_server.py
├── tools/
│   ├── build-server.ps1          # 打包 MCP 服务端 exe
│   └── build-client.ps1          # 打包主程序 exe
└── docs/
    └── 开发指南.md               # 怎么加新功能
```

## 从源码构建

需要 .NET 10 SDK 和 Python 3.11+。

```powershell
# 1. 打包 MCP 服务端（生成内嵌的 UmailMcpServer.exe）
powershell -ExecutionPolicy Bypass -File tools/build-server.ps1

# 2. 打包主程序
powershell -ExecutionPolicy Bypass -File tools/build-client.ps1
```

产物在 `src/UmailWorkbench/bin/Release/net10.0-windows/win-x64/publish/`。

## 发版流程

1. 改 `src/UmailWorkbench/UmailWorkbench.csproj` 里的 `<Version>`，同步改 `Updater.cs` 里的 `AppVersion.Current`
2. 构建并推送：

```bash
git tag v1.1.0
git push origin main --tags
```

3. 在 GitHub 上创建 Release，附件放 `Umail工作台.exe`（文件名必须一致），tag 用 `v1.1.0`
4. 客户端「版本升级」页点「检查更新」即可看到新版本并一键升级

## 升级机制说明

- 客户端从 GitHub API 读 `releases/latest`，比对版本号
- 下载新的 `Umail工作台.exe` 到临时目录
- Windows 下运行中的 exe 不能直接覆盖，所以客户端写一个小脚本：等当前进程退出后复制新文件，再重新拉起
- 配置文件在 `%APPDATA%\UmailWorkbench\umail-config.json`，**升级不会丢失**
- 下载走三条通道依次尝试，哪条通用哪条：
  1. 普通下载地址（系统代理）
  2. 普通下载地址（直连，绕过代理）
  3. GitHub API 附件端点（`api.github.com`，部分代理只放行这个域名）

  三条都失败才会报错，错误信息里会列出每条通道的具体原因。

## 安全说明

- 加密密钥、账号密码用 DPAPI 加密后存本机用户目录，**不在源码里、不进 Git、不上传仓库**
- 账号库只存在**部署电脑**上；释放到临时目录的 MCP 服务端配置里**不含账号库**（只含 mailServer / domain / aesKey / mcpPort）
- 服务只监听内网地址，不要把 8892 端口映射到公网
- 每位同事的密码通过请求头传递，只在服务端内存中短暂使用
- 生成的 MCP 配置里是同事各自的明文密码（这是 MCP 客户端的约定），发的时候用内部渠道

## License

MIT
