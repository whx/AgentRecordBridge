# Implementation milestones

Current increment: Codex, WorkBuddy, Antigravity and dsh discovery, preview, offline
packages and imports in all 16 directions. Complete capture is distinct from
paged previews; files are selected current snapshots. Schema/protocol checks,
durable receipts and integrity checks are implemented. Automatic recovery/undo,
full native desktop presentation and continuation acceptance remain open.

| Phase | Deliverable | Exit condition |
| --- | --- | --- |
| Skeleton | Solution, shell, adapter registration, dependency tests, docs and CI definition | Builds and local tests pass |
| D0 | Version baselines and synthetic fixtures | Authoritative data sources and registration rules documented |
| D1 | Minimal native imports for all three targets | Target lists and opens records; files work; restart and continuation verified |
| D2 | Common model and bundle protocol | Versioned schema and valid/invalid fixtures; package integrity tests |
| D3 | Record and file readers | Accurate selected-scope export with missing-data reports |
| D4 | Import plans, native writers and recovery | Same-agent and cross-agent matrix plus fault-injection checks |
| D5 | Functional GUI workflows | Complete export/import using GUI only |
| D6 | Windows release | Compatibility report, packaging, license and dependency notices complete |

Before public publication, finalize the repository name and project license, and
reassess the out-of-support .NET 8 runtime selected for VS2022 compatibility. CI
and release definitions are not evidence that hosted GitHub checks have run.
