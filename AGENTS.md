# AGENTS.md - MooglePush（莫古力传书）开发规范

## 1. 项目定位与文档阅读顺序
- **项目名称**：`MooglePush`（中文名：**莫古力传书**，作者：`Kaga33`）
- **目标**：《最终幻想14》国服专用卫月（Dalamud）事件监听与免费 Webhook 推送插件。
- **推荐阅读顺序**（每次新会话接手项目时遵循）：
  1. `AGENTS.md`（本规范与绝对红线）
  2. `HANDOFF.md`（最新交接状态、验证记录与遗留事项）
  3. `PLAN.md`（需求规划与迭代进度）
  4. `CHANGELOG.md`（版本变更历史）

---

## 2. 绝对红线（严禁违反）
1. **严禁底层内存逆向**：绝对禁止使用任何内存特征码（Signature / SigScan）、底层 Hook 或非官方内存指针。所有游戏数据获取必须且只能通过 Dalamud 官方标准服务（`IDalamudPluginInterface`、`ICommandManager`、`IChatGui`、`IGameGui`、`IFramework`、`IDutyState`、`IClientState`、`IPlayerState`、`IDataManager`、`IPartyList`、`IPluginLog`）。
2. **严禁阻塞游戏主线程**：`IFramework.Update` 和事件回调中禁止同步等待网络请求。所有 HTTP 推送必须走单例 `HttpClient`（超时 5 秒、`SocketsHttpHandler` 连接生命周期管理）+ 按渠道隔离的后台异步队列（`Channel<T>`），避免单个异常渠道阻塞其他渠道。
3. **严禁擅自推送代码**：修改完成后**禁止自动执行 `git push`** 或打 Tag，等待用户本地进游戏实测通过并明确授权后再发布。

---

## 3. 技术栈、架构与持久化约束
- **框架**：.NET 10 + 最新 `Dalamud.NET.Sdk/15.0.0`（面向国服当前卫月 15.x，清单 `DalamudApiLevel` 为 `15`）。
- **UI**：`Dalamud.Interface.Windowing` + `Dalamud.Bindings.ImGui`。
- **终端与编码**：默认使用 PowerShell，仓库文本文件统一使用 `UTF-8`（无 BOM）。
- **轮询与防抖**：
  - `IFramework.Update` 轮询（如排本确认弹窗 `ContentsFinderConfirm`、非副本态小队人数变化）必须节流（建议 250ms 间隔），并在 `IClientState.Logout` 时重置运行时状态、冷却表与批处理批次号。
  - 排本弹窗仅在由关变开时触发一次，关闭后重置；聊天事件必须经过冷却过滤或短窗口合并（如雇员连续出货合并推送）。
  - 倒计时取消等状态重置类系统消息不得被前后台开关阻断。
- **跨服玩家识别**：聊天日志中提取角色名必须优先解析官方 `SeString` 的 `PlayerPayload`，严禁仅依赖 `@` 分隔符拆分服务器名。
- **品牌前缀兼容**：飞书、钉钉等标准文本推送渠道必须保证消息自动包含“莫古力”标识（如 `莫古力传书` 前缀），以确保玩家使用平台“自定义关键词：莫古力”时真实事件不会被拦截。
- **配置兼容性与并发安全**：新增配置字段必须提供向后兼容的默认值，确保旧版配置文件无损升级；跨线程读写 `Configuration.Channels` 必须通过 `Configuration.SyncRoot` 同步。

---

## 4. 小白友好与隐私交互规范
- **全中文大白话**：界面、配置项、聊天指令反馈、日志均使用简体中文，窗口标题可带有“莫古力传书（MooglePush）”，避免生硬英文术语。
- **隐藏技术细节**：`Bark`、`飞书`、`钉钉`、`企业微信`、`ntfy`、`PushPlus`、`KOOK`、`Discord`、`OneBot` 等所有预设渠道界面**严禁暴露 JSON 模板和 Headers 输入框**；仅在 `Custom`（高级自定义）模式下展开。
- **隐私与防泄露**：
  - 界面中 Webhook 地址、Token、Secret 等敏感字段默认打码隐藏（`ImGuiInputTextFlags.Password`），并提供一键显示/隐藏开关，防止直播或截图泄露。
  - 脱敏规则导出功能**严禁**包含任何推送 URL、密钥、Token 或 QQ 号。
- **事件分流零门槛**：渠道事件路由默认关闭（接收全部已开启事件），避免增加新手理解负担；开启后提供场景预设快捷按钮。
- **人话报错**：推送失败时必须在日志中将异常、HTTP 状态码与各平台业务错误码翻译为通俗排查建议，禁止只展示原始堆栈。
- **高 DPI / 200% 缩放适配**：在 `Draw()` 中所有控件宽高、缩进、分栏和表格列宽必须按 `ImGuiHelpers.GlobalScale` / `ImGui.GetFrameHeight()` 动态缩放（按钮优先使用 `ChannelUiHelper.ScaledButton`），长提示文本必须使用 `ChannelUiHelper.TextWrappedColored`，严禁写死未缩放的像素尺寸。

---

## 5. 本地编译、验证与更新管理规范
- **编译归零**：每次核心代码改动后，必须在终端执行 `dotnet build` 与 `dotnet build -c Release` 验证，修复全部错误与可避免的警告（做到 0 错误 0 警告，不使用过时 API 如 `ExtractText()`）。
- **版本与发布保护**：
  - 使用语义化版本号（`Major.Minor.Patch`，清单与 `.csproj` 使用 4 段 `x.y.z.0`）。
  - 在对应 GitHub Release 尚未发布前，**禁止提前修改根目录 `pluginmaster.json` 的下载链接**指向尚不存在的 Tag，避免线上订阅源 404；`pluginmaster.json` 由 `.github/workflows/release.yml` 在打 Tag 发布时自动更新。
- **变更与交接同步**：每个阶段或版本完成时，同步更新 `CHANGELOG.md`、`PLAN.md` 与 `HANDOFF.md`；文档中必须严格区分“已验证事实”与“待实测/未验证事项”。
