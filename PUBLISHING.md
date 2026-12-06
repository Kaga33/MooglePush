# 莫古力传书（MooglePush）上架官库与 DailyRoutines 源指南

本仓库已按官方 **DIP17（Plogon）** 规范准备好全部本地物料。

## 为什么提交官方库即可同步进入 DailyRoutines 源？

经过核对 `Dalamud-DailyRoutines/PluginDistD17` 的工作流（`.github/workflows/regenerate.yml` 与 `Make-PluginMaster.ps1`）：
- `Dalamud-DailyRoutines/PluginDistD17` 每 **12 小时**自动与官方分发库 `goatcorp/PluginDistD17` 同步，并筛选所有 `DalamudApiLevel == 15` 的插件重新生成 `pluginmaster.json`。
- 因此：**只需要把本插件提交并通过官方主库（`goatcorp/DalamudPluginsD17`）审核，待官库编译发布后，即会自动同步进入**：
  `https://raw.githubusercontent.com/Dalamud-DailyRoutines/PluginDistD17/refs/heads/main/pluginmaster.json`

---

## 本地已备齐的官库合规物料

- [LICENSE](LICENSE)：MIT 开源协议
- [images/icon.png](images/icon.png)：256×256 PNG 格式插件图标（满足官库 `64×64 ~ 512×512` 要求）
- [MooglePush.csproj](MooglePush.csproj)：已启用 `<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>`，生成可复现构建所需的 `packages.lock.json`
- [MooglePush.json](MooglePush.json)：含 `DalamudApiLevel: 15`、`IconUrl`、`AcceptsFeedback` 等官库元数据

---

## 手动发布与提交 PR 步骤（由作者本人确认并执行）

### 第 1 步：推送源码仓库到 GitHub（`Kaga33/MooglePush`）

```powershell
cd d:\Projects\MooglePush
git init -b main
git add .
git commit -m "feat: initial MooglePush plugin release"
gh repo create Kaga33/MooglePush --public --source=. --remote=origin --push
git tag v0.1.0
git push origin v0.1.0
```

> 推送前请确认 `packages.lock.json`、`LICENSE` 与 `images/icon.png` 均已纳入 `git add`（不要被 `.gitignore` 忽略）。

### 第 2 步：记录提交 Commit Hash 并 Fork 官库

1. 获取刚刚推送到 `main` 的完整 40 位 Commit Hash：
   ```powershell
   git rev-parse HEAD
   ```
2. 在 GitHub 上 Fork 官方插件列表仓库：`https://github.com/goatcorp/DalamudPluginsD17`

### 第 3 步：在 Fork 仓库中新增插件清单与图标

在你的 Fork 仓库中新增以下两个文件（建议新插件先投递 `testing/live` 分支渠道，官库审核通过后即可转入 `stable`）：

1. 复制 `d:\Projects\MooglePush\images\icon.png` 到：
   `testing/live/MooglePush/images/icon.png`
2. 新建 `testing/live/MooglePush/manifest.toml`，内容模板如下（请替换 `<你的40位CommitHash>`）：

```toml
[plugin]
repository = "https://github.com/Kaga33/MooglePush.git"
commit = "<你的40位CommitHash>"
owners = ["Kaga33"]
project_path = "."
changelog = "Initial submission of MooglePush (莫古力传书)."

[plugin.ai_disclosure]
# 若保留当前 AI 生成的图标则填 true；若已替换为自己绘制的非 AI 图标则填 false
assets = true
# 如实填报 AI 参与程度（例如 "copilot" / "pair" / "assist"）
code = "copilot"
# 由你本人用英文简要说明设计意图、AI 辅助范围与自测验证情况
context = "I designed the feature set, user workflow, and FF14 CN event rules, and used AI to help implement and iterate the C# / ImGui code, then personally reviewed and tested it in-game."
```

### 第 4 步：遵守官库 AI 使用政策并提交 Pull Request

> [!IMPORTANT]
> **官方 AI 使用政策要求（务必如实申报）**：  
> `goatcorp/DalamudPluginsD17` 要求作者必须充分理解所有提交的代码逻辑，并在 `manifest.toml` 的 `[plugin.ai_disclosure]` 字段与 PR 描述中由**本人亲笔**如实披露 AI 辅助程度（见 `https://dalamud.dev/plugin-publishing/ai-policy`）。  
> **关于图标的重要提示**：官方对 AI 生成图标较敏感（甚至更倾向于简洁的手绘/矢量图标）。如果保留当前 `images/icon.png`，必须在 `assets = true` 及插件描述（`MooglePush.json` 的 `Description`）中明确说明图标由 AI 生成；若想一次过审更稳妥，建议提交前将其替换为自己绘制的简单 SVG/PNG 图标并改为 `assets = false`。  
> **切勿隐瞒 AI 辅助或直接原封不动提交未审阅代码**，请先通读确认核心文件（`Plugin.cs`、`Configuration.cs`、`Services/EventMonitor.cs`、`Services/WebhookDispatcher.cs`、`Windows/`）并进游戏实测后再发起 PR。

PR 提交后，官库机器人 `bleatbot`（Plogon）会自动拉取 `Kaga33/MooglePush` 对应 commit 编译校验；人工审核合入后：
1. 插件会上架至 **Dalamud 官方插件库**；
2. 至多 12 小时内自动同步进入 **DailyRoutines 插件库**（`Dalamud-DailyRoutines/PluginDistD17`）。
