# AgentRecordBridge

[简体中文](README.md) | **English**

A local desktop tool for moving selected agent conversations and their files between
computers and agents. Built with **.NET 8 and Avalonia** for **Visual Studio 2022**.

**Current source: Codex, WorkBuddy, Antigravity and dsh browsing and offline transfer.** Startup automatically scans
Codex; selecting another source automatically scans it. Search, message/tool
previews and file-reference status are available. Codex also supports archives and
Zstandard-compressed sessions. dsh reads JSONL/Zstandard histories and the workspace registry. `.agentpack` export/import
and both same-agent and cross-agent writes are implemented. Codex checks its installed
app-server connection and verifies imported history through native reads. WorkBuddy uses
schema compatibility checks. Antigravity validates isolated native reads and compatible
storage. All four report versions without an exact-version whitelist;
WorkBuddy native reads were verified on Windows with 5.11.3 and 5.12.3; see the [compatibility record](docs/compatibility.md) for scope. Continued
model execution and the full desktop experience are not certified. See [transfer details](docs/transfer.md).

No directory selection or account login is needed for the default workflow. The
reader uses `CODEX_HOME` when set, otherwise the current user's `.codex` folder.
Advanced settings allow an explicit override. Refresh picks up new history; the
reader does not watch continuously. See [Codex format and limits](docs/adapters/codex.md).
Multiple rollout segments with the same session ID count as one conversation.
The preview identifies missing prefixes; export reconstructs located history chains using frozen byte boundaries.
Reasoning summaries and tool details are collapsed by default; click a header to
expand them. User messages and assistant replies stay visible. Loading more entries
preserves expansion state. Missing reasoning summaries are identified explicitly.

WorkBuddy uses the current user's `.workbuddy`, combining SQLite session metadata
with JSONL bodies. Deleted sessions and nested subagent logs are excluded; commands
and matching results share a collapsible entry. Missing/unreadable indices trigger
an explicit file-only fallback. See [WorkBuddy format and limits](docs/adapters/workbuddy.md).

Antigravity scans both `~/.gemini/antigravity` and `~/.gemini/antigravity-ide` and reads
SQLite/legacy protobuf histories through the installed native service in an isolated
temporary profile. Display reasoning, tool history, inline media and brain artifacts
are supported. Close Antigravity before importing, then reopen it afterwards. Native
Windows 2.35.2 was checked; see [Antigravity format and limits](docs/adapters/antigravity.md).

dsh scans `DSH_HOME` or `~/.dsh` for JSONL/Zstandard histories, pairing tool calls
with results and retaining separate reasoning and selected attachments. Imports register
a new session and workspace membership. Close dsh before importing and reopen afterwards.
Windows Desktop 0.2.2-rc.5 native history and workspace listings were checked; compatibility
uses storage formats rather than an app-version whitelist. See [dsh details](docs/adapters/dsh.md).

## Screenshot

![AgentRecordBridge conversation browser with collapsed reasoning and tool history](docs/images/app-preview.zh-CN.png)

The actual Avalonia interface rendered with synthetic demonstration records; no personal conversations are shown.

## Transfer workflow

1. Select conversations and files on the source computer.
2. Export a self-contained `.agentpack` containing available selected file bytes,
   conversation history and their relationships.
3. Copy the package to another computer.
4. Select a target agent and workspace, review the plan, and import as a new record.

The importing computer does not need the source agent. No separate WorkBuddy import
wizard is necessary; restart WorkBuddy after writing to refresh its list. All four targets
preserve display reasoning summaries as native reasoning items and tools as terminal native
history cards containing the original display text, without replaying commands or inferring
missing arguments/status. Original records remain archived. Files are
current snapshots restored under a new folder, not a reconstructed runnable project.
Archive completeness, target presentation and continuation are separate outcomes.

## Download

Get the Windows x64 portable ZIP from [GitHub Releases](https://github.com/whx/AgentRecordBridge/releases).
Extract the complete archive and run `AgentRecordBridge.Desktop.exe`. The package
includes the .NET runtime. The current prerelease, [v0.2.0](https://github.com/whx/AgentRecordBridge/releases/tag/v0.2.0),
includes Codex, WorkBuddy, Antigravity and dsh support.
See [cloud builds and release steps](docs/releasing.md).

## Run locally

Open `AgentRecordBridge.sln` with Visual Studio 2022 **17.10 or newer**, with the
**.NET desktop development** workload and the SDK selected by `global.json`
(8.0.302 baseline). Set `AgentRecordBridge.Desktop` as the startup project and press F5.
The classic `.sln` format is intentional; the repository no longer uses `.slnx`.

Install the .NET SDK selected by `global.json`, then run from the repository root:

```sh
dotnet restore AgentRecordBridge.sln
dotnet test AgentRecordBridge.sln --configuration Release
dotnet run --project src/AgentRecordBridge.Desktop
```

On Windows, an optional project-local SDK can be installed without changing the
system SDK. `.tools/` is ignored by Git:

```powershell
pwsh -File eng/bootstrap.ps1
pwsh -File eng/build.ps1 -Task Test -Configuration Release
pwsh -File eng/build.ps1 -Task Run
```

`eng/build.ps1` prefers a compatible system SDK and falls back to the local SDK;
an old local installation cannot override `global.json`. Visual Studio needs a
system SDK; installing into `.tools/` alone does not configure the IDE.

The .NET 8 target is an explicit VS2022 compatibility choice. It reached end of
support on November 10, 2026; the first prerelease retains this baseline pending a runtime upgrade.
See [the compatibility decision](docs/adr/0002-vs2022-compatibility.md).

The first desktop release targets Windows x64. The CI definition also checks the
source on Linux and macOS; this does not certify native agent compatibility there.

## Architecture

Ten production projects separate the UI, model, contracts, orchestration, package
format, infrastructure, shared reader utilities and four adapters. Concrete adapters are registered only
in the desktop composition root. New agents implement the same contracts rather
than adding converters for every pair of agents.

- [Architecture and dependency rules](docs/architecture/README.md)
- [Full design in Chinese](docs/architecture/design.zh-CN.md)
- [Adapter contribution guide](docs/adapters/README.md)
- [Compatibility matrix](docs/compatibility.md)
- [Implementation milestones](docs/roadmap.md)
- [Draft bundle format](docs/formats/agentpack-v1/README.md)

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md). Use synthetic fixtures; do not commit real
agent history, credentials or workspace data. Automated tests use synthetic stores.
The desktop reads Codex history without modifying it. [Security policy](SECURITY.md).

## License

Licensed under the [MIT License](LICENSE). Third-party dependency references are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
