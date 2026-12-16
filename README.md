# Codex Metrics Extension

给 Windows Codex 桌面客户端增加一个显示生成速度和缓存命中率的透明状态条。提供 Codex 插件卡片、工具入口和 Windows 状态条，支持安装与卸载。

[下载安装包](https://github.com/ershi34/codex-metrics-extension/releases/latest) · [查看源码](https://github.com/ershi34/codex-metrics-extension)

## 安装

1. 解压发布包，双击 `install.cmd`。不需要管理员权限。
2. 安装器会注册 **Codex 指标条** 插件；打开 Codex 左侧 **插件** 可查看卡片。插件页或当前聊天工具没有更新时，重新打开插件页、新建聊天或重启 Codex。
3. Codex 在前台时显示状态条，切换到其他应用或最小化 Codex 时隐藏。托盘菜单可暂停显示或退出。
4. 若看到「最近会话」且读数不属于当前聊天，可在托盘的 **选择统计会话** 中点选聊天。状态条会显示「已选会话」，当前运行期间固定读取这条聊天；选择自动跟随后解除固定。

卸载时双击 `uninstall.cmd`，或运行开始菜单的 **Uninstall Codex Metrics Extension**。安装位置为 `%LOCALAPPDATA%/CodexMetricsExtension`；卸载只清理扩展自己的目录、进程及两个快捷方式。当前版本不添加开机启动。

支持 Windows 10/11 x64、.NET Framework 4.8、Codex 桌面版及 Python 3.10+。插件服务只用 Python 标准库；无需安装 .NET SDK 或 Node.js。

## 数据含义与当前限制

- **tok/s**：本轮官方输出 token 数除以模型生成时间。时间来自 Reasoning / AgentMessage 记录的时间区间并集，排除工具执行时间；输出数已经包含推理 token，不重复相加。每个模型响应写入 usage 后更新，结束后保留读数。它不是逐 token 的实时速率。
- **缓存命中率**：当前统计会话累计 `cached_input_tokens / input_tokens × 100%`。输入为零或数据缺失显示 `—`。
- **最近会话**：未收到 Codex 的当前会话选择广播时，读取最近活跃的非子代理会话，并在状态条明确显示这个前缀。切换到一个旧聊天时，它未必代表屏幕上的聊天。本机测试使用此模式；不要将其视为可靠的当前聊天绑定。
- 当前支持正在写入的普通 `.jsonl` 会话日志；压缩归档 `.jsonl.zst` 显示未知。
- 优先尝试 Windows UI Automation 定位输入框。本机 Codex 版本没有公开编辑框，因此回退为根据窗口位置及 DPI 定位；窗口布局变化可能需要调整 `NativeWindow.FallbackDock`，无法保证所有版本都精确落在输入框内。空间不足时隐藏状态条。

Codex 插件提供显示指标条和查看状态工具；实际文字由 Windows 独立透明窗口绘制，插件入口与托盘后台控制同时存在。它不会修改 Codex 安装文件，只读访问 Codex 的状态数据库和会话日志。没有遥测、网络上传或模型请求，不读取认证配置。`CODEX_HOME` 环境变量可指定 Codex 数据目录。

## 从源码构建

在项目目录用 PowerShell 运行：

```powershell
.\build.ps1 -Test
```

使用 Windows 自带的 Framework C# 编译器，输出 `bin/CodexMetricsExtension.exe`。测试覆盖缓存分母、累计 usage 去重、工具时间排除、重叠生成区间、新轮次重置和损坏记录。

```powershell
# 输出窗口、定位方式和真实指标的 JSON；不会发送模型请求
.\bin\CodexMetricsExtension.exe --diagnose
# 导出纯状态条图像
.\bin\CodexMetricsExtension.exe --snapshot preview.png
```

目录结构：`src/` 为扩展源码，`tests/` 为指标测试，`build.ps1` 构建，`install.ps1` / `uninstall.ps1` 管理安装。源码可直接提交到你自己的 GitHub 仓库。发布前在自己的 Codex 版本验证定位、窗口缩放与聊天切换。

## License

MIT。独立实现；开发时参考了 [CodexStatusbar](https://github.com/dongyue-19/codex-statusbar) 的公开接口调查，未复制其源码。

直接添加 GitHub 插件市场：运行 codex plugin marketplace add ershi34/codex-metrics-extension，再运行 codex plugin add codex-metrics@ershi34-metrics。首次运行前仍需在克隆源码中运行 build.ps1，或使用带有 exe 的发布包安装。
