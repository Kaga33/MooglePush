# HANDOFF.md - MooglePush（莫古力传书）项目交接文档

> **最后更新**：2026-12-25  
> **当前分支**：`main`  
> **当前版本**：`v0.2.0`（`MooglePush.csproj` 与 `MooglePush.json` 为 `0.2.0.0`，推送 `v0.2.0` Tag 后由 GitHub Actions 自动发布 Release 并更新 `pluginmaster.json`）

---

## 1. 当前项目状态总览

- **项目健康度**：Debug / Release 双构建 **0 错误、0 警告**；全部文本文件为 UTF-8 无 BOM；已在国服卫月（Dalamud API 15）本地开发者模式加载验证通过。
- **发布状态**：已获得用户明确授权，执行 `main` 推送与 `v0.2.0` 打标发版流程（由 `.github/workflows/release.yml` 自动打包 `latest.zip`、创建 Release 并回写 `pluginmaster.json`）。
- **文档体系**：
  - [AGENTS.md](AGENTS.md)：项目开发规范、红线、架构与更新管理规则（已同步更新）。
  - [PLAN.md](PLAN.md)：功能规划与进度追踪（全部 6 项已完成）。
  - [CHANGELOG.md](CHANGELOG.md)：语义化更新日志（含 `0.2.0` 与 `0.1.0`）。
  - [README.md](README.md)：面向国服普通玩家的中文安装、使用与指令说明（已同步更新）。

---

## 2. 本次迭代已完成事项（v0.2.0）

| 模块 | 文件 | 核心变更 |
| --- | --- | --- |
| 配置模型 | `Configuration.cs` | 升级配置至 `Version = 2`（向后兼容旧版 JSON）；新增 `PushEventKind`、按渠道事件路由（`FilterEvents`/`AllowedEvents`）、Bark 紧急参数、勿扰时段、招募/社交/提及/雇员合并/跨贝全量转发/排除词配置、`SyncRoot` 并发锁、脱敏规则导出导入（`ExportRulesJson`/`TryImportRulesJson`）；扩展 `ChannelType` 新增 `Ntfy`/`Kook`/`Discord`/`PushPlus`。 |
| 推送调度器 | `Services/WebhookDispatcher.cs` | 重构为按渠道独立队列并发派发；修复飞书/钉钉不含“莫古力”关键词被拦截问题；新增 `SocketsHttpHandler`、紧急事件自动重试 1 次、Bark 链接清洗与紧急响铃、ntfy/PushPlus/KOOK/Discord 协议与人话错误翻译、今日统计与 `RemoveChannelWorker` 清理；`Custom` 按 `Content-Type` 智能转义并支持 `{{urgent}}`。 |
| 事件监听器 | `Services/EventMonitor.cs` | 轮询节流至 250ms；`Logout` 重置状态与雇员批次号；修复跨服阵亡识别（优先 `PlayerPayload`）与前台取消倒计时冷却残留；清理 3 处 `ExtractText()` 过时警告；新增雇员出货窗口合并推送、雇员探险归来、非副本态小队/招募满员与进出监听、招募超时、提及自己/外号、社交（组队邀请/交易/邮件/AFK）、跨贝全量转发、全局排除词及规则试测接口。 |
| 入口与指令 | `Plugin.cs` | 新增 `/mpush on|off|toggle|bg|status|test|help` 快捷指令及聊天框中文反馈，支持游戏内热键宏绑定。 |
| 界面与向导 | `Windows/ChannelUiHelper.cs`、`Windows/ConfigWindow.cs`、`Windows/WizardWindow.cs` | 敏感字段默认打码防直播泄露；常规设置顶部实时状态卡片、勿扰时段与脱敏规则分享；事件页分组优化（含规则试测框与高 DPI 防挤压列宽）；渠道页事件分流与一键预设、复制渠道、删除清理；新手向导支持 9 大预设渠道滚动选择与第 2 步前置校验。 |
| 发布与文档 | `.github/workflows/release.yml`、`MooglePush.csproj`、`MooglePush.json`、`README.md`、`PLAN.md`、`AGENTS.md`、`CHANGELOG.md`、`HANDOFF.md` | 发版 CI 同步回写 `.csproj` 版本号；补全全套规范、更新日志与交接文档。 |

---

## 3. 验证结果（严格区分已验证与未验证）

### 已验证事实
1. **编译与打包验证**：
   - `dotnet build`（Debug）：0 警告、0 错误。
   - `dotnet build -c Release`（Release）：0 警告、0 错误，正常产出 `bin/Release/MooglePush/latest.zip` 与 `MooglePush.json`。
   - 全仓库 `.cs/.md/.json/.yml/.csproj` 文件检查确认均为 UTF-8 无 BOM。
2. **自动化核心逻辑验证（23 项断言全部通过）**：
   - Bark URL 清洗（带示例路径、纯 Key、自建带端口）与紧急/普通推送的 `timeSensitive` / `call=1` 开关行为。
   - ntfy 链接与纯主题名解析、空主题拒收、根路径 JSON POST 与紧急 `priority=5`。
   - 飞书 / 钉钉真实事件请求体自动包含“莫古力传书”前缀。
   - KOOK `Bot` 前缀自动去重与 `target_id` 组装；PushPlus 链接提取 Token；`Custom` 非 JSON 模式不错误转义及 `{{urgent}}` 替换。
   - 跨午夜勿扰时段判定（23:00–08:00）；渠道事件分流（允许指定事件、拦截隐私事件、始终放行 `Test`）；脱敏规则导出不含任何密钥与渠道 ID，且导入不覆盖现有渠道。
3. **游戏内基础实测（国服卫月 API 15）**：
   - 通过开发者模式加载 `bin/Debug/MooglePush.dll` 成功，无加载异常。
   - 用户进入游戏实测插件界面与基本功能反馈正常；同步监控 `dalamud.log` 全程确认 `MooglePush` 0 异常、0 警告。

### 尚未在真实环境逐项端到端触发的事项（待后续观察）
- 4 个新增平台（`ntfy`、`PushPlus`、`KOOK`、`Discord`）尚未全部使用真实线上账号/Bot Token 进行实网端到端收信验证（仅验证了 HTTP 请求构造与协议规范对齐）。
- 新增的国服系统消息关键词匹配（雇员探险归来、招募超时结束、组队邀请、交易申请、新莫古力邮件、自动离开 AFK、高难跨服野队队员阵亡）尚未在真实游戏内逐条触发并比对国服最新版本原文，如遇个别系统提示措辞差异需按实际聊天原文微调关键字。
- 雇员连续多笔出货的短时间窗口合并效果尚未在实际板子连卖场景下实测。

---

## 4. 遗留风险与注意事项

1. **国服系统消息文本变动风险**：FF14 国服大版本更新时，个别系统提示措辞可能微调；若后续收到玩家反馈某项系统事件未触发，只需获取完整聊天原文并补充匹配短语即可。
2. **网络环境差异**：Discord 通道在国内网络环境下依赖用户本地代理；PushPlus 免费版存在官方每日推送条数上限，建议在 FAQ 或用户答疑时说明。
3. **自定义插件源保护**：切勿在 GitHub Release 上传 `v0.2.0/latest.zip` 之前手动修改 `pluginmaster.json` 的下载 URL；务必通过推送 `v0.2.0` 标签让 `.github/workflows/release.yml` 自动完成打包、发版与 `pluginmaster.json` 回写。

---

## 5. 下一步建议

### 发布后核验建议
- 确认 GitHub Actions `Release MooglePush` 工作流顺利完成，且仓库 Releases 页出现 `v0.2.0` 与附件 `latest.zip`。
- 确认根目录 `pluginmaster.json` 已由工作流自动更新为 `0.2.0.0` 并回提交至 `main`；后续在本地开发前先执行 `git pull origin main` 同步该提交。

### 后续演进建议（未获授权，供未来版本参考）
- 根据玩家实测反馈微调国服系统聊天消息关键词（如雇员探险、招募结束、跨服阵亡、交易/邮件提示）。
- 视需求补充 Server酱 / WxPusher 或自定义消息前缀文案设置。
- 为核心纯逻辑抽离独立单元测试项目（如 `MooglePush.Tests`），接入 GitHub Actions 实现 PR/Push 自动回归测试。
