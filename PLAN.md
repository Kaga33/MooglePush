# MooglePush（莫古力传书）开发计划

我要开发一个《最终幻想14》国服专用的卫月（Dalamud）第三方插件，仓库名与插件内部名为 `MooglePush`，中文名为 **莫古力传书**（GitHub 作者：`Kaga33`）。
核心目标：监听游戏内高频事件，通过异步 HTTP Webhook 将消息免费推送到手机或聊天软件，并做到**最普通的小白玩家也能 1 分钟上手**。

请严格遵守 `AGENTS.md` 中的红线规则与技术约束，按以下模块分步完成开发。

---

## 一、核心功能模块

### 1. 配置持久化 (`Configuration.cs`)
- **常规设置**：插件总开关、是否完成新手引导（`HasCompletedWizard`）、“仅游戏在后台时推送”开关（通过 Win32 API 检测 FF14 窗口是否失去焦点）、全局冷却秒数（默认 3 秒）。
- **事件监听配置**：
  - 排本确认弹窗提醒（默认开启）。
  - 悄悄话提醒（默认开启）。
  - 聊天关键词提醒（支持勾选频道：悄悄话、部队、通讯贝、小队；支持多关键词逗号分隔）。
  - 雇员出货提醒（匹配国服系统出售消息，如“雇员……出售了……”）。
  - 副本状态变更（进本、通关、团灭，默认关闭，按需开启）。
- **推送渠道列表（支持添加多个目标）**：
  - 名称、启用开关、渠道类型枚举：`Bark`、`Feishu`（飞书）、`DingTalk`（钉钉）、`WeCom`（企业微信）、`OneBot`（QQ 机器人 / NapCat / AstrBot）、`Custom`（高级自定义）。
  - 对应字段：URL / DeviceKey、Token / Secret、QQ 号或群号（区分私聊/群聊）、自定义 Headers 与 JSON 模板（仅 `Custom` 模式使用）。

### 2. 事件监听器 (`Services/EventMonitor.cs`)
- **排本弹窗**：在 `IFramework.Update` 中轮询 `IGameGui.GetAddonByName("ContentsFinderConfirm")`，仅在窗口状态从“关闭”变为“打开”时触发一次推送，窗口关闭后再重置状态，防止重复刷屏。
- **聊天与雇员**：监听 `IChatGui.ChatMessage`，处理悄悄话、关键词匹配与国服雇员出售系统消息，并做好冷却防抖。
- **副本状态**：监听 `IDutyState` 的开始、通关、团灭事件。
- 所有事件触发前，先检查总开关和“仅后台推送”条件。

### 3. 异步推送调度器 (`Services/WebhookDispatcher.cs`)
- 后台消费队列，按渠道类型自动组装请求体：
  - **Bark**：自动拼接标题与正文 URL 或 JSON POST。
  - **飞书 / 钉钉 / 企业微信**：内置对应平台的标准文本消息 JSON 格式。
  - **OneBot v11 (QQ 机器人)**：支持向 `/send_private_msg` 或 `/send_group_msg` 发送消息，自动携带 `Authorization: Bearer <Token>`（若填写了 Token）。
  - **Custom**：支持变量替换 `{{event}}`、`{{title}}`、`{{message}}`、`{{player}}`、`{{time}}`。
- **人话报错翻译**：捕获异常和 HTTP 状态码，在推送日志中记录通俗排查建议（如超时 → “连接超时：请检查网络或确认机器人是否已启动”；401/403 → “密钥错误：请检查 Token 是否填错或多了空格”；404 → “地址不对：请检查推送链接是否复制完整”）。
- 保留最近 20 条推送日志（时间、事件、渠道、状态、人话详情），并提供“发送测试消息”方法。

---

## 二、小白友好 UI 设计 (`Windows/`)

### 1. 首次启动 3 步新手向导 (`WizardWindow.cs`)
当 `HasCompletedWizard == false` 时自动弹出（也可在主界面随时重新打开）：
- **第 1 步（选渠道）**：用清晰的大按钮展示免费渠道并附带推荐语（苹果用户推荐 Bark、安卓/通用推荐飞书或钉钉、折腾党推荐 QQ 机器人）。
- **第 2 步（填信息）**：只展示该渠道最核心的 1~2 个输入框，**隐藏 JSON 和 Headers**；旁边放一个折叠提示“点我看怎么获取？”，用 3 句话写清获取步骤。
- **第 3 步（点测试）**：提供显眼的“发送测试消息”按钮，实时显示成功或人话报错；测试通过后点“完成并开始使用”。

### 2. 主配置窗口 (`ConfigWindow.cs`)
分 5 个 Tab 页，清爽不拥挤：
1. **常规设置**：总开关、仅后台推送、冷却时间、重新打开新手向导按钮。
2. **事件监听**：勾选要监听的事件、配置关键词和频道。
3. **推送渠道**：管理渠道列表，每个渠道旁带“测试推送”按钮；预设模式下隐藏技术细节，仅 `Custom` 模式展开模板编辑框。
4. **推送日志**：展示最近 20 条推送记录及人话错误提示，支持一键清空。
5. **帮助与排查**：内置简明 FAQ（如：各免费渠道怎么选、切屏收不到怎么办、如何配合 AstrBot / NapCat 使用）。

---

## 三、自定义源与自动发布配置
在仓库中一并生成以下文件：
1. 根目录 `pluginmaster.json`：作者 `Kaga33`，名称 `MooglePush`（莫古力传书），仓库 `https://github.com/Kaga33/MooglePush`，默认配置 `DownloadLink*` 指向 Releases 的 `latest.zip`。
2. `.github/workflows/release.yml`：
   - 触发条件：推送 `v*` 标签。
   - 运行环境：`windows-latest`，使用 `.NET 9`。
   - 流程：Release 编译 → 查找生成的 `latest.zip` → 创建 GitHub Release 并上传附件 → 用 PowerShell 自动更新根目录 `pluginmaster.json` 中的 `AssemblyVersion`、`LastUpdate` 和下载链接（保持 JSON 数组 `[...]` 格式）→ 自动提交回 `main` 分支。
3. `.gitignore` 和面向普通玩家的中文 `README.md`（包含自定义插件源订阅链接、jsDelivr 加速链接和本地编译说明）。

---

## 四、开发进度追踪
- [x] 1. 初始化项目结构、`.csproj`、插件清单 `.json`、`.gitignore` 与 CI/CD 工作流
- [x] 2. 完成 `Configuration.cs` 与核心服务（`EventMonitor.cs`、`WebhookDispatcher.cs`）
- [x] 3. 完成 UI 窗口（`WizardWindow.cs`、`ConfigWindow.cs`）与插件入口注册
- [x] 4. 本地执行 `dotnet build` 修复全部报错与警告
- [x] 5. 编写面向小白的中文 `README.md`