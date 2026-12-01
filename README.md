# Windows Computer Use · 1.3.0

给能启动本地进程的 Agent，或直接给命令行使用。不依赖 DSH、特定模型、浏览器扩展、技能市场或 API Key。包内是可审查的 C# 源码、安装脚本和操作指南；不预置可执行文件，不联网下载依赖。

## 三步试用：无需接入宿主

在目标 Windows 上**完整解压** ZIP，进入含 `install.ps1` 的目录，确认脚本来源后，在 PowerShell 运行：

```powershell
$json = powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Portable
if ($LASTEXITCODE -ne 0) { throw '安装失败，请查看上方错误' }
$installed = $json | ConvertFrom-Json
$exe = $installed.executable
& $exe doctor
& $exe help
```

`-Portable` 只安装到解压目录下的 `portable\windows-computer-use`，不改宿主配置、PATH 或已安装的技能。`ExecutionPolicy` 参数仅对本次 PowerShell 进程生效，不会解除组织策略。成功安装的状态是 `installed`；原样再运行是 `already-installed`。`doctor` 返回版本、会话号和 `interactiveDesktop`；`help` 列出命令。这两项不截屏、不列窗口、不发送输入。

## 接入你的 Agent

- **有命令执行能力，没有技能列表**：让 Agent 读取安装结果 `skillPath` 下的 `SKILL.md`，再按 `executable` 的绝对路径启动进程。参数按数组传递，例如 `["inspect", windowId, "50"]`，不要把窗口标题或输入文本拼成 shell 脚本。stdout 是 UTF-8 JSON；先看退出码和 `ok`，成功取 `result`，失败读 `error`。需要截图时，宿主还须能打开 `shot` 返回的本地 PNG。
- **能发现 `SKILL.md` 的宿主**：改用以下其中一种安装方式。`-SkillsDir` 是技能**父目录**，脚本在其中创建 `windows-computer-use`。预设只是路径快捷方式，不承诺具体宿主版本会自动发现；安装后按宿主说明刷新技能或开新会话。

```powershell
# 任意自选目录（示例为当前目录下的独立目录）
.\install.ps1 -SkillsDir (Join-Path $PWD 'agent-skills')
# 或经授权安装到对应的用户级技能目录（二选一）
.\install.ps1 -Agent Codex       # 用户目录下 .agents\skills
.\install.ps1 -Agent ClaudeCode  # 用户目录下 .claude\skills
```

若目标已存在且受管理的源码、技能文档或本地编译物校验不一致，安装器报错，不覆盖旧安装。升级可先选新的父目录验证，确认后调整宿主引用。卸载只需核对 `skillPath` 后移除本次安装子目录；不需要卸载系统组件。

## 桌面操作：先观察，再动手

用户授权并指定目标后，用 `windows` 在本地识别窗口，`inspect` 读取 UI Automation 控件；需要截图或发送输入时先确认前台窗口与焦点。`preview` 在目标所在显示器的**整屏外沿**画蓝框，可选虚拟蓝三角和涟漪，不移动系统鼠标。`check-row` 用锚点、目标文本和其左邻文本核验同一局部分组、落点和 UIA 命中；`mark-row` 在复核前后显示三角，不点击也不触发 hover。两者均不把验证传递给后续 `click`。需要实际点击这一行时，用独立命令 `click-row`：鼠标就位后重新定位和核对，拒绝不唯一或变化的目标，不退回旧坐标。移动鼠标本身可能触发 hover，Windows 不提供检查与系统点击的原子保证。新版本保留旧 JSON 字段，增加 `errorCode`（失败时）和 `receipt`；已发送不代表应用已保存，未知结果不要重试。结束或取消操作时用 `end-hint`。详见 [完整命令与操作约束](windows-computer-use/SKILL.md)。

## 运行边界

Windows 10 1703+ 或 Windows 11，需要可用的 Windows PowerShell 5.1+、桌面版 .NET Framework 4.5+ 的 v4 编译器以及 WPF/UI Automation 程序集。不需要管理员权限。实际操作必须在目标用户已解锁的交互式桌面运行；服务会话、仅云端/容器的 Agent、断开的远程桌面、UAC 安全桌面、受保护内容及高权限窗口均可能不可见或无法输入。`interactiveDesktop:true` 不代表能操作所有窗口。沙箱和应用控制策略仍适用；不要为试用而关闭保护。网络上的其他机器不能直接调用本工具；未实现远程传输或认证。macOS/Linux 不能原生执行。

此工具可能读到窗口标题、UI 文本及可见像素；仅在授权范围内读取，不要把截图、令牌、密码、用户记录或配置带入分发包。键鼠命令会改变真实桌面；首次验收只需 `doctor` 与 `help`。

## 重建发行 ZIP

从本目录运行 `.\release.ps1`。脚本只打包白名单中的源码、说明和两个脚本，原子更新同级 `windows-computer-use.zip` 并报告 SHA-256。包内 `tests/run.ps1` 可单独运行无真实输入的回归；不随技能安装到目标宿主。不会递归收集安装目录、日志、截图或本机二进制。接收方在自己的 Windows 上离线编译。可将 [试用指令](发给agent.txt) 与 ZIP 一起转交。
