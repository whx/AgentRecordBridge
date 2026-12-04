# AgentRecordBridge

**简体中文** | [English](README.en.md)

在 **Codex、WorkBuddy、Antigravity 与 dsh** 之间迁移选定的工作记录、思考摘要、工具历史和文件。
支持离线导出：在家打包，拷到公司，再导入到目标软件。

[下载 Windows x64 v0.2.0](https://github.com/whx/AgentRecordBridge/releases/tag/v0.2.0) · [操作说明](docs/transfer.md) · [发布记录](https://github.com/whx/AgentRecordBridge/releases)

## 运行截图

![AgentRecordBridge 运行界面：会话列表、消息预览与折叠的思考和工具记录](docs/images/app-preview.zh-CN.png)

实际 Avalonia 界面，使用人工编写的演示记录渲染；图中不含真实聊天记录或个人文件。

## 当前能力

**当前源码：支持 Codex、WorkBuddy、Antigravity、dsh 本地浏览与离线迁移。** 启动后自动扫描 Codex，
点击左侧其他来源会自动切换并扫描，无需选择目录。支持搜索、消息与工具记录预览，
以及文件引用状态；Codex、Antigravity 和 dsh 支持归档筛选。
已接通 `.agentpack` 导入导出，以及四者互相、各自同平台导入。
Codex 检查本机 app-server 连接并在写入后核验原生历史；WorkBuddy 按目标数据结构判断兼容性。
Antigravity 使用隔离的原生服务检查历史，并检查目标索引结构。四者都不限制精确版本号，版本信息仅用于提示。
WorkBuddy `5.11.3`、`5.12.3` 已通过 Windows 原生读取验证；具体范围见[兼容性记录](docs/compatibility.md)。
未验证发送新消息后的续聊行为。详见[操作说明与限制](docs/transfer.md)。

## 下载运行

在 [GitHub Releases](https://github.com/whx/AgentRecordBridge/releases) 下载 Windows x64 ZIP，
完整解压后运行 `AgentRecordBridge.Desktop.exe`，无需安装 .NET 或 Visual Studio。
当前版本 `v0.2.0` 包含 Codex、WorkBuddy、Antigravity 和 dsh 支持，标记为预发布。
构建和发布均在 GitHub Actions 上完成，详见[发布流程](docs/releasing.md)与[本版更新](docs/releases/v0.2.0.md)。

## 浏览本机记录

1. 启动应用，等待自动扫描，无需选择目录或登录账号。
2. 左侧选择 Codex、WorkBuddy、Antigravity 或 dsh，再选择会话；搜索框可按标题、目录或会话 ID 筛选。
3. 右侧切换“消息与工具”和“文件引用”。点击“刷新”读取所选来源的新变化。

消息预览中的思考摘要、命令执行和工具结果默认折叠，点击标题展开；用户消息和
AI 回复直接显示。加载更多消息会保留已有条目的展开状态。思考只展示记录中保存的
摘要，没有摘要时会显示说明。

Codex 默认优先使用 `CODEX_HOME`，否则使用当前用户的 `.codex` 目录。仅在数据位于别处时，
展开“高级：数据目录”修改路径并刷新。默认包含归档，长列表和消息分批展示。
同时识别 `.jsonl` 和 `.jsonl.zst` 压缩记录，同一会话的多个片段合并计数。
列表显示“已显示 / 总数”，超过 50 条可继续加载。分段会话目前预览最新片段，
尚未拼接更早的历史链，界面会明确提示。
界面说明损坏行、预览截断及暂不支持的事件；文件存在只代表当前磁盘状态，
不表示已经提取附件或保存历史版本。详见 [Codex 格式与验证说明](docs/adapters/codex.md)。

WorkBuddy 优先读取 `WORKBUDDY_CONFIG_DIR`、`CODEBUDDY_CONFIG_DIR`，否则读取当前用户的 `.workbuddy`，结合 SQLite 标题索引和 JSONL 正文，
排除索引中已删除的记录和嵌套子任务日志。命令和对应结果合并折叠，文件引用包含图片、
产物和文件变更。索引暂不可读时会回退到正文扫描并提示。详见 [WorkBuddy 格式与验证说明](docs/adapters/workbuddy.md)。

Antigravity 自动合并扫描 `~/.gemini/antigravity` 和 `~/.gemini/antigravity-ide`，识别 `.db`、`.pb` 会话；
预览和导出调用已安装软件自带的原生服务，在临时副本中读取，保留思考摘要、工具历史、内嵌附件和 `brain` 产物引用。
导入前请退出 Antigravity，完成后重新打开。已验证 Windows 上的 `2.35.2`，其他版本按接口和结构检查，
不按版本号拦截。详见 [Antigravity 格式与验证说明](docs/adapters/antigravity.md)。

dsh 使用 `DSH_HOME` 或 `~/.dsh` 自动扫描 JSONL/Zstandard 日志，读取思考摘要、配对的工具历史、
附件和文件引用。导入会创建新会话并登记工作区；请先退出 dsh，完成后重新打开。
已通过 Windows `0.2.2-rc.5` 原生读取和工作区列表验证，按数据格式检查兼容性。
详见 [dsh 格式与验证说明](docs/adapters/dsh.md)。

## 主要使用场景

1. 勾选会话，点击“导出所选记录”。没有勾选时导出当前预览的会话。
2. 核对文件清单，取消不需要的文件，然后保存 `.agentpack`。
3. 将包复制到另一台电脑，点击“打开迁移包”。
4. 选择目标软件和恢复目录，点击“开始导入”。WorkBuddy 导入后重启刷新列表，**无需再操作其内置导入功能**。

导出时不必确定目标 Agent，导入电脑也不必安装来源 Agent。目标 WorkBuddy 需已有登录账户和本地会话。

迁移包保存原始记录、完整读取所得的标准消息和勾选文件字节。导出不受预览页 2000 条上限影响，
会按冻结字节边界展开可定位的 Codex 历史链；无法完整读取则停止导出。文件是导出时的磁盘快照，
缺失文件明确列出。导入 Codex、WorkBuddy、Antigravity 或 dsh 时，思考摘要保留为原生思考项，
工具记录保留为已结束的原生历史工具卡片，不额外生成普通助手消息，也不重跑历史命令。
以后新增适配器也必须满足这一约束，未验证原生支持时会在写入前阻止导入。
文件放在新目录 `files/`，原始记录保存在 `archive/`。
工程结构、运行环境、登录信息与工具状态不自动恢复。

## 构建与运行

使用 **Visual Studio 2022 17.10 或更新版本**，安装“.NET 桌面开发”工作负载和
`global.json` 指定的 SDK（基线 8.0.302）。打开仓库根目录的 **`AgentRecordBridge.sln`**，
将 `AgentRecordBridge.Desktop` 设为启动项目，再按 F5。项目已改用传统 `.sln`，不再使用 `.slnx`。

使用 `global.json` 指定的 .NET SDK，在仓库根目录执行：

```sh
dotnet test AgentRecordBridge.sln --configuration Release
dotnet run --project src/AgentRecordBridge.Desktop
```

Windows 可以使用独立 SDK，不影响系统已安装的版本：

```powershell
pwsh -File eng/bootstrap.ps1
pwsh -File eng/build.ps1 -Task Test -Configuration Release
pwsh -File eng/build.ps1 -Task Run
```

`eng/build.ps1` 优先使用满足 `global.json` 的系统 SDK，再尝试 `.tools/dotnet/`。
旧的本地 SDK 不会覆盖版本约束。Visual Studio 需要系统安装的 SDK；仅运行 bootstrap
安装到 `.tools/` 不等于配置好 IDE。
首次运行需要从 NuGet 还原依赖。首发目标为 Windows x64。

当前选择 .NET 8 是为了兼容 VS2022。它已于 2026 年 11 月 10 日结束官方支持，
首个预览版保留这一基线，后续需要升级运行时，详见[兼容性决策](docs/adr/0002-vs2022-compatibility.md)。

## 文档

- [完整设计方案](docs/architecture/design.zh-CN.md)
- [项目边界与依赖关系](docs/architecture/README.md)
- [新增 Agent 指南](docs/adapters/README.md)
- [兼容矩阵](docs/compatibility.md)
- [开发步骤](docs/roadmap.md)
- [迁移包 v1 协议](docs/formats/agentpack-v1/README.md)

## 开源与贡献

项目采用 [MIT 开源许可证](LICENSE)，欢迎按[贡献指南](CONTRIBUTING.md)参与开发。
第三方依赖见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
仓库包含问题与 PR 模板及 CI 定义；原生桌面呈现与续聊尚未完成完整认证。
