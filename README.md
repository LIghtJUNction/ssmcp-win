# SSMCP for Windows

Windows 桌面客户端通过随附的 `cli/ssmcp.exe` 发布本机资源，与 SSMCP CLI 共用配置文件、已保存的授权和可信服务器记录。

## 发布

输入 `user@host` 或选择已有别名，按 Enter 开始发布。首次连接时请核对服务器公钥指纹。授权可以自动选择，也可以指定设备码或浏览器。要启动配置里的多个目标，选择「运行后台配置」。

每条线路显示最近 60 秒内收到的连接事件。上方实线表示已连接，下方折线表示等待重连，开始观察前的时间留空。将鼠标停在线上可查看对应时间的状态。选中一行会筛选所属进程的日志。一个后台进程可以管理多条线路，停止该进程会同时停止这些线路。

### 临时配置

在发布页展开「临时配置」，选择「当前文件」或「独立 TOML」。前者读取主文件及其配置片段。后者把文本通过标准输入交给 `ssmcp -F -`，跳过磁盘上的配置片段和 `ssmcp.env`。独立 TOML 中的相对路径从 Windows 用户主目录解析。

两种来源都可以逐行覆盖字段。以下两行会临时修改设备名和一个目标的端口。

```text
/publisher_name=light
/hosts/alice@example.com/server_port=8443
```

选择「校验启动配置」可以先检查语法和字段。覆盖项按顺序转换为 `--set` 参数，同一键以最后一行为准。私密内容请放在独立 TOML 中，避免出现在进程参数里。收起面板后仍可看到启用的来源和覆盖项数量。点「清除」恢复文件模式。更改仅影响接下来启动的发布进程，退出应用后临时内容丢弃。单独登录、管理信任和保存配置仍使用原有的持久化流程。

## 管理

- **资源**可查看并编辑全局与主机挂载、注册 HTTP 或 stdio MCP 资源、查看配置来源，并按路径、目标和来源筛选。
- **配置**可切换主文件、编辑 TOML、校验主文件与配置片段、从本机 MCP 配置生成导入配置。保存会检查磁盘上的版本，避免覆盖其他进程刚写入的修改。
- **账号与信任**可查看授权、登出、移除登出历史和管理服务器指纹。
- **命令行**可输入任意 SSMCP 参数，查看标准输出、错误和退出码。支持直接输入 `--config-toml`，也可用「校验标准输入」将完整 TOML 放入右侧输入框。上游的 FUSE 挂载和远程 shell 在 Linux 上可用。

## 构建

需要 .NET 10 SDK、Python 3，以及旁边的 [ssmcp](https://github.com/LIghtJUNction/ssmcp) 默认分支源码。Rust 版本以其 `rust-toolchain.toml` 为准。

Windows 使用 Visual Studio Build Tools 的 C++ 工具链。用 Rustup 安装所需的 `x86_64-pc-windows-msvc` 或 `aarch64-pc-windows-msvc` 后运行以下命令。

```powershell
python scripts/build.py
```

Linux 交叉构建 x64 时使用 MinGW-w64，并在上游仓库目录运行 `rustup target add x86_64-pc-windows-gnu`。构建命令相同。目标架构和源码路径可通过 `--arch` 和 `--ssmcp-source` 指定。

运行 `dotnet run --project tests/Checks.csproj -c Release` 检查参数和线路历史逻辑。这组检查在 Linux 和 Windows 上均可执行。

构建完成后运行 `artifacts/win-x64/SSMCP.exe`。复制到另一台电脑时保留整个 `win-x64` 目录，其中包含 .NET 桌面运行时、CLI 和 CLI 源码版本记录。

界面参考 [awesome-winui](https://github.com/scottkuhl/awesome-winui) 和 [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery)，实现使用 WPF Fluent 主题。
