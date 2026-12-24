# SSMCP for Windows

<!-- readmeter:views -->
![README](https://github.com/LIghtJUNction/gh-readmeter/releases/download/portfolio-readmeters/repo-1491110339.gif)![README views (estimated)](https://img.shields.io/github/downloads/LIghtJUNction/gh-readmeter/portfolio-readmeters/repo-1491110339.gif.svg?label=README+%E6%9F%A5%E7%9C%8B%E6%AC%A1%E6%95%B0%EF%BC%88%E4%BC%B0%E7%AE%97%EF%BC%89&style=flat-square&labelColor=24292f&color=087f70&displayAssetName=false)
<!-- /readmeter:views -->

Windows 桌面客户端通过随附的 `cli/ssmcp.exe` 发布本机资源，与 SSMCP CLI 共用配置文件、已保存的授权和可信服务器记录。

## 下载与安装

在 [GitHub Releases](https://github.com/LIghtJUNction/ssmcp-win/releases/latest) 选择 Windows x64 安装方式（文件名中的 VERSION 为发行版本号）：

- **安装版（ssmcp-win-vVERSION-x64.msi）**：双击为当前用户安装，完成后从开始菜单打开 SSMCP。无需管理员权限；可在 Windows「已安装的应用」中卸载。配置、已保存授权和信任记录不会被安装器删除。
- **轻量安装版（ssmcp-win-vVERSION-x64-light.msi）**：功能和内置 CLI 一致，体积更小，需先有 [Microsoft .NET 11 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/11.0)。缺少运行时，图形安装程序会提供微软官方下载入口；也可改用完整版。

图形安装完成时默认勾选「Open SSMCP」；可取消后再点「Finish」。静默安装不会打开应用。
- **便携版（ssmcp-win-vVERSION-x64.zip）**：解压整个目录并运行 SSMCP.exe；不要只复制 EXE，随附的 DLL 和 CLI 都是运行所需文件。

完整版和便携版无需另装 .NET。同一发行版的三种安装包都内置完全相同的 SSMCP CLI；实际 CLI 版本、源提交及校验值见发行说明。安装器不会创建后台服务或添加开机启动。

### 插件管理

新源码中的「插件」页可以搜索官方注册表（p2mcp、Desktop Commander）、查看清单与已安装状态、以禁用状态安装预设或导入本地 JSON 清单，并在审阅后启用、更新、禁用或删除。配置写入所选主配置的 .d 目录；应用不自动安装第三方软件，不把配置启用误报为实际运行。

Desktop Commander 在 Windows 上通常需要自行安装 npm 包并确认 desktop-commander.cmd 在 PATH 中；GUI 可明确选择 Windows npm .cmd 版本并预览变更后的清单，或手工导入其他可用命令路径；不会自动安装依赖。插件特性需要新内置 CLI。支持 SHA-256 清单指纹原子审阅与类型化设置（禁用插件后编辑安全字段、校验旧值）。旧版 0.30.7 CLI 不支持新契约，安装、启用、更新和设置编辑禁用并提示升级；仍可查看、禁用或删除。Android UNIX 环境是平台专属伴侣，不在 Windows 上伪装成可安装插件。

Windows v0.2.17（XAML/UI 调整）绑定 SSMCP 0.30.18 CLI；正式安装包以 GitHub Release 中的构建结果为准。旧版应用的配置及已保存授权会在升级后保留，旧版挂载不会自动转换为插件。

目前未提供代码签名或 ARM64 安装包。可使用 PowerShell 的 `Get-FileHash -Algorithm SHA256` 核对 Release 中的 `SHA256SUMS.txt`。校验和用于检查文件完整性，并不代替发布者签名。

### 在应用内更新

点右上角「更新」检查 GitHub 的最新稳定版。选择「立即更新」后才下载对应安装包，核对 GitHub 提供的 SHA-256 并打开 Windows 安装窗口。已安装的完整版或轻量版默认保持原版型；从便携版更新会另装完整版，不覆盖便携文件。如果同版本要切换版型，请先卸载当前版本（配置和授权会保留）。

## 发布

输入 `user@host` 或选择已有别名后，点击右侧「开始发布」。首次连接时请核对服务器公钥指纹。发布后，点「添加目标」或按 Ctrl+N 可以继续添加线路。

点输入框里的调节图标展开发布选项。授权方式默认为自动，也可以选择设备码、手机确认或浏览器。手机确认会把审批通知发到已登录的 SSMCP Android，在手机上批准后继续连接。要启动配置里的多个目标，选择「后台发布」。

随附 CLI 和本机支持时，发布页会显示 CMD 与 PowerShell。全新配置默认勾选，可分别取消；已有配置不会自动添加，选择会保留。填写完整的 `user@host` 并点击「开始发布」，才会为本人账号开启所选终端。仅支持启用了 Windows 终端的原生中继；旧中继和 Worker 不支持。后台发布、校验和中继登录不会开启它们。已发布的终端可随线路停止。

在另一台已登录同一账号的设备上调用；把 `DEVICE` 换成发布的 Windows 设备名：

```powershell
ssmcp route login USER@RELAY
ssmcp route terminal USER@RELAY DEVICE cmd "echo SSMCP"
ssmcp route terminal USER@RELAY DEVICE powershell "Write-Output SSMCP"
```

命令以当前 Windows 用户权限运行，不会作为普通资源挂载公开。

### 设备码登录

首页有两个入口，分别使用不同的授权：

- **仅作为被控**：输入目标后，发布所选配置中的挂载和勾选的 Windows 命令，使用发布授权。若要使用设备码，先在发布选项选「设备码」，再点击此入口；也可从顶部「发布授权」先单独登录而不启动发布。
- **登录中继**：选择目标，在本机浏览器里保存独立的 MCP 路由访问授权。该入口不使用发布设备码。它只允许访问中继已授权的资源，不自动发布本机，也不授予中继管理权限。两种授权不能互相替代。

发布授权的设备码显示后，可以直接打开授权页面，或复制链接到手机或另一台电脑，在浏览器核对设备码并确认。选择手机确认时，中继会把请求送到已登录的 SSMCP Android 审批通知，手机批准后 Windows 自动继续。设备码和手机确认都需服务器支持；不支持时请改选浏览器授权，或请服务器管理员更新 Meter。

每个目标右侧的横线记录最近 60 秒。实线表示已连接，橙色虚线表示等待重连，记录开始前留空。最右端的圆点表示当前状态。鼠标移到线上或用 Tab 聚焦时会显示时间刻度。沿横线拖动，可以同时回看各个目标在同一时刻的状态。松开鼠标回到现在。也可以用 Tab 聚焦时间轴，用方向键回看，按 End 或 Esc 返回。

每页最多显示四条线路。单击目标名或横线可以在日志入口查看进程号并筛选该进程的日志，点「全部线路」恢复全览。一个后台进程可能管理多条线路。鼠标悬停在停止按钮上或用键盘聚焦按钮时，当前页受影响的线路会一同高亮。停止数量包含其他页的线路，确认后这些线路会一起断开。

### 临时配置

在发布选项中展开「临时配置」，选择「当前文件」或「独立 TOML」。前者读取主文件及其配置片段。后者把文本通过标准输入交给 `ssmcp -F -`，跳过磁盘上的配置片段和 `ssmcp.env`。独立 TOML 中的相对路径从 Windows 用户主目录解析。

两种来源都可以逐行覆盖字段。新版 SSMCP CLI 的默认发布设备名配置为 `publisher_name = "${HOSTNAME}"`，启动时解析本机主机名（需要捆绑支持此占位符的 CLI 版本）；无需保存固定机器名。有需要时可显式指定一个自定义设备名。以下两行仅演示临时覆盖设备名和一个目标的端口，不是默认配置。

```text
/publisher_name=my-desktop
/hosts/alice@example.com/server_port=8443
```

选择「校验启动配置」可以先检查语法和字段。覆盖项按顺序转换为 `--set` 参数，同一键以最后一行为准。私密内容请放在独立 TOML 中，避免出现在进程参数里。收起面板后仍可看到启用的来源和覆盖项数量。点「清除」恢复文件模式和自动授权。更改仅影响接下来启动的发布进程，退出应用后临时内容丢弃。单独登录、管理信任和保存配置仍使用原有的持久化流程。

## 管理

点左上角的 SSMCP 展开导航。配置文件路径、切换入口和 CLI 版本都在「配置」页底部。点左上角的返回箭头或按 Esc 回到发布页。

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

界面基于 WPF，复用 [Android v0.2.9](https://github.com/LIghtJUNction/ssmcp/tree/android-v0.2.9/apps/ssmcp-android) 的官方标志、经典蓝与胶囊导航，并跟随 Windows 的浅色、深色和高对比度。Windows 图标可在安装了 `rsvg-convert` 的环境运行 `python3 scripts/update-android-icon.py` 重建。时间轴来自 CLI 发布事件；关闭 Windows 动画效果后，连接状态直接更新。

## 许可证

[MIT + NO CLAUDE (MITNC-1.0)](LICENSE)
