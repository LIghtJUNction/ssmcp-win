# SSMCP for Windows

Windows 桌面客户端通过随附的 `cli/ssmcp.exe` 发布本机资源，与 SSMCP CLI 共用配置文件、已保存的授权和可信服务器记录。

## 下载与安装

在 [GitHub Releases](https://github.com/LIghtJUNction/ssmcp-win/releases/latest) 下载 `ssmcp-win-v0.1.0-x64.zip`，解压整个目录并运行 `SSMCP.exe`。适用于 Windows x64，无需额外安装 .NET 运行时。不要仅复制 EXE；随附的 DLL 与 `cli/ssmcp.exe` 都是运行所需的文件。

首版未提供代码签名或 ARM64 安装包。可使用 PowerShell 的 `Get-FileHash -Algorithm SHA256` 核对 Release 中的 `SHA256SUMS.txt`。校验和用于检查文件完整性，并不代替发布者签名。

## 发布

输入 `user@host` 或选择已有别名，按 Enter 开始发布。首次连接时请核对服务器公钥指纹。授权可以自动选择，也可以指定设备码或浏览器。要启动配置里的多个目标，选择「后台发布」。

每条分支对应一个发布目标。连接中断时，对应的分支会断开，目标旁会显示「等待重连」。每页最多显示四条线路。底部时间轴按相同顺序排列，橙色标出了最近 60 秒内的重连时段。按住时间轴拖动，可以同时回看各条线路在那一刻的状态。松开鼠标回到现在。键盘用户可以用方向键回看，按 End 返回。开始记录前的区间留空。

点分支或目标名，可以单独查看该线路并筛选所属进程的日志。点「全部线路」恢复全览。一个后台进程可以管理多条线路。将指针移到停止按钮上，当前页中受影响的端点会一同亮起。按钮上的数量包括其他页的线路。停止该进程会同时断开这些线路。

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

界面基于 WPF。线束由本地代码绘制，连接状态来自 CLI 的发布事件。线条的亮度和密度不表示流量或延迟。关闭 Windows 动画效果后，界面直接显示新状态。
