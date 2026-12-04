AgentRecordBridge - Windows x64 预览版

1. 将 ZIP 完整解压到一个本地目录。
2. 双击 AgentRecordBridge.Desktop.exe 启动。
3. 左侧选择 Codex 或 WorkBuddy，勾选记录后导出，或打开已有 .agentpack 导入。

本包包含 .NET 运行时，无需另行安装 .NET SDK 或 Visual Studio。
升级时请解压到新的目录。迁移包与工作文件请保存在程序目录之外。
原生 Agent 需要由你自行安装；WorkBuddy 导入目标需已有登录账户和本地会话。

当前支持 Codex 与 WorkBuddy；dsh 尚未接通。
思考摘要和工具历史保留为原生历史项，但不会恢复正在运行的工具或自动续聊。
文件是导出时仍存在的所选文件快照，不会自动重建完整工程及运行环境。

详细说明：README.zh-CN.md、docs/transfer.md、docs/compatibility.md。
版本与构建来源：build-info.json。
许可证：LICENSE、THIRD-PARTY-NOTICES.md、licenses/。
项目地址：https://github.com/whx/AgentRecordBridge
