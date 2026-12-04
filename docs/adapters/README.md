# Adding an agent

1. Add `AgentRecordBridge.Adapters.<Name>` referencing Domain and Abstractions;
   opt into AdapterSupport for shared bounded reads and file-reference discovery.
   Extend its internal friend-assembly list for the new adapter when needed.
2. Implement `IAgentAdapter` with a unique, stable ID. Start with capabilities set
   to `None` and maturity `Planned`.
3. Register it in `Desktop/Composition/Bootstrapper.cs` and add the project reference.
4. Extend the architecture allowlist for the new project; preserve inward dependencies.
5. Add synthetic fixtures and a format note with exact producer versions and evidence.
6. Implement `IAgentRecordReader` for discovery, listing and preview, and register
   the implementation through `IAgentAdapter`. Keep construction free of I/O.
   File-reference discovery and actual asset-byte reads are separate capabilities.
7. Implement `IRecordTransferAdapter` after isolated native validation. Its capture
   must read complete bounded sources, never serialize the UI preview. Inspect
   target versions/schema before writing; native import accepts a regenerated local
   request. Keep original source artifacts and report conversion limits.
   Declare verified `NativeHistorySupport` for reasoning and tools in `ImportTarget`.
   Preserve their kinds, order and display body as native items for every supported
   direction, including same-agent imports. A generic archive tool card is acceptable;
   plain assistant fallback is not. Unsupported kinds must fail before writes. Do not
   infer missing command arguments or execution success. Test re-export stability,
   closed tool/reasoning-only turns, and native fresh-process reads before enabling.
   WorkBuddy's user-authorized policy uses compatible target schemas rather than an exact
   version whitelist. Keep this separate from evidence of exact-version native verification;
   unknown versions must be identified in the result without requiring confirmation.
   Codex likewise uses isolated app-server connection checks and actual native-history
   verification rather than a version whitelist. Version detection failures must not
   block a working native connection; missing programs/protocol failures still stop writes.
   If older packages include producer-only message wrappers, optionally implement
   `IRecordHistoryNormalizer` as a pure source-side projection. Recognize exact envelopes,
   preserve unrelated user text and original archives, and test old-package reimport.
8. Update `docs/compatibility.md` with the actual test results and limitations.

The common export/import orchestration and existing adapters should not need agent
name conditionals. A new semantic requirement should be proposed explicitly rather
than hidden in a source/target special case.

## Initial adapter evidence

- Codex: official `openai/codex` protocol, rollout and SQLite migration sources;
  verify against the installed version and distinguish CLI from desktop behavior.
- WorkBuddy: installed first-party import writer and history-reader modules plus
  observed SQLite/JSONL shapes; this remains an internal, version-specific format.
- dsh: official `deepseek-ai/deepseek-harness` JSONL persistence and version catalog;
  account for Zstandard framing and backend selection.
- Antigravity: installed first-party generated descriptors and native language-server
  reads in an isolated profile. Check storage schema and protocol capabilities, not
  exact versions. Verify the actual `JetboxSubscribeToSummaries` sidebar stream on
  restart; `GetAllCascadeTrajectories` reports resident trajectories, not the sidebar.
  Keep credential storage isolated and update both summary indexes when writing offline.

Each implementation must distinguish registration metadata from actual installation
detection and exact-version operational capabilities.

Current dsh evidence: [dsh format and native checks](dsh.md) records the installed
0.2.2-rc.5 JSONL v4/workspace v2 layout, checksummed header-frame requirement and
cold native persistence/workspace enumeration. Conversion remains C#; first-party
JavaScript was used only in an ignored isolated diagnostic harness, not shipped.
