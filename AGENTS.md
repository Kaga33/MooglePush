# AGENTS.md - MooglePush（莫古力传书）开发规范

## 1. 项目定位
- **项目名称**：`MooglePush`（中文名：**莫古力传书**，作者：`Kaga33`）
- **目标**：《最终幻想14》国服专用卫月（Dalamud）事件监听与免费 Webhook 推送插件。
- **核心需求**：详见根目录 `PLAN.md`。每完成一个模块，请在 `PLAN.md` 中更新进度。

---

## 2. 绝对红线（严禁违反）
1. **严禁底层内存逆向**：绝对禁止使用任何内存特征码（Signature / SigScan）、底层 Hook 或非官方内存指针。所有游戏数据获取必须且只能通过 Dalamud 官方标准服务（`IDalamudPluginInterface`、`IChatGui`、`IGameGui`、`IFramework`、`IDutyState`、`IClientState`、`IPlayerState`、`IDataManager`、`IPartyList`、`IPluginLog`）。
2. **严禁阻塞游戏主线程**：`IFramework.Update` 和事件回调中禁止同步等待网络请求。所有 HTTP 推送必须走单例 `HttpClient`（超时 5 秒）+ 后台异步队列（`Channel<T>` 或 `Task.Run`）。
3. **严禁擅自推送代码**：修改完成后**禁止自动执行 `git push`** 或打 Tag，等待用户本地进游戏实测通过后再手动发布。

---

## 3. 技术栈与环境约束
- **框架**：.NET 10 + 最新 `Dalamud.NET.Sdk/15.0.0`（面向国服当前卫月 15.x，清单 `DalamudApiLevel` 为 `15`）。
- **UI**：`Dalamud.Interface.Windowing` + `Dalamud.Bindings.ImGui`。
- **终端环境**：默认使用 PowerShell 7（`pwsh`）执行命令，文件编码统一使用 `UTF-8`（无 BOM）。
- **状态防抖**：排本弹窗（`ContentsFinderConfirm`）仅在由关变开时触发一次，关闭后重置；聊天/雇员事件必须经过冷却时间过滤。

---

## 4. 小白友好与交互规范
- **全中文大白话**：界面、配置项、日志均使用简体中文，窗口标题可带有“莫古力传书（MooglePush）”，避免生硬英文术语。
- **隐藏技术细节**：`Bark`、`飞书`、`钉钉`、`企业微信`、`OneBot` 等预设渠道界面**严禁暴露 JSON 模板和 Headers 输入框**；仅在 `Custom`（高级自定义）模式下展开。
- **人话报错**：推送失败时必须在日志中将异常/状态码翻译为通俗排查建议（如超时、401/403 密钥错误、404 地址错误），禁止只展示原始堆栈。
- **高 DPI / 200% 缩放适配**：在 `Draw()` 中所有控件宽高、缩进、分栏和表格列宽必须按 `ImGuiHelpers.GlobalScale` / `ImGui.GetFrameHeight()` 动态缩放（按钮优先使用 `ChannelUiHelper.ScaledButton`），长提示文本必须使用 `ChannelUiHelper.TextWrappedColored`，严禁写死未缩放的像素尺寸。

---

## 5. 本地编译与验证规范
- 每次核心代码改动后，必须在终端执行 `dotnet build` 验证编译。
- 必须修复所有编译错误和可避免的警告，确保生成物正常后再向用户汇报。
- 修改已有功能前，先检查相关上下文，避免破坏已通过的新手向导或渠道预设逻辑。