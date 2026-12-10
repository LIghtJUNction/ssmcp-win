# SSMCP for Windows

SSMCP 的 Windows 桌面客户端。顶部可切换发布、资源、账号与信任、配置和命令行。应用通过随附的 `cli/ssmcp.exe` 执行操作，共用上游 SSMCP 的配置、登录状态和可信服务器记录。

- **发布**支持同时运行多个发布目标。每条线路在原位置显示连通、断开和重连，选中后可查看所属进程的日志。也可以运行 `[background]` 配置或停止进程。首次连接可核对并保存 TLS 公钥指纹，OAuth 支持设备码及浏览器授权。
- **资源**可查看并编辑全局与主机挂载、注册 HTTP 或 stdio MCP 资源、查看配置来源，并按路径、目标和来源筛选。
- **配置**可切换主文件、编辑 TOML、校验主文件与配置片段、从本机 MCP 配置生成导入配置。保存会检查磁盘上的版本，避免覆盖其他进程刚写入的修改。
- **账号与信任**可查看授权、登出、移除登出历史和管理服务器指纹。
- **命令行**可输入任意 SSMCP 参数，查看标准输出、错误和退出码。Windows 上的命令范围由内置 CLI 决定。上游的 FUSE 挂载和远程 shell 在 Linux 上可用。

## 构建

需要 .NET 10 SDK、Python 3，以及旁边的 [ssmcp](https://github.com/LIghtJUNction/ssmcp) 默认分支源码。Rust 版本以其 `rust-toolchain.toml` 为准。

Windows 使用 Visual Studio Build Tools 的 C++ 工具链。用 Rustup 安装所需的 `x86_64-pc-windows-msvc` 或 `aarch64-pc-windows-msvc` 后运行以下命令。

```powershell
python scripts/build.py
```

Linux 交叉构建 x64 时使用 MinGW-w64，并在上游仓库目录运行 `rustup target add x86_64-pc-windows-gnu`。构建命令相同。目标架构和源码路径可通过 `--arch` 和 `--ssmcp-source` 指定。

运行 `artifacts/win-x64/SSMCP.exe`。复制到另一台电脑时保留整个 `win-x64` 目录，其中包含 .NET 桌面运行时、CLI 和 CLI 源码版本记录。

界面参考 [awesome-winui](https://github.com/scottkuhl/awesome-winui) 和 [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery)，实现使用 WPF Fluent 主题。
