# Repository instructions

- Keep .NET 8, C# 12 and Avalonia as the baseline for Visual Studio 2022 17.10.
  Versions are centralized in `global.json`
  and `Directory.Packages.props`.
- Follow `docs/architecture/README.md`. The core must not depend on UI or concrete
  adapters. Register concrete adapters in Desktop/Composition only.
- Never read or mutate a developer's real agent stores in automated tests. Use
  synthetic fixtures and temporary directories.
- Do not advertise migration or continuation support without native verification
  for the exact agent version and storage layout.
- WorkBuddy compatibility is based on the target schema, per the user's preference.
  Do not reintroduce an exact installed-version gate. Versions are informational;
  distinguish schema-compatible imports from exact-version native verification.
- Codex also must not use an exact-version whitelist. Check app-server connectivity
  in an isolated temporary home and validate imported typed history with the actual
  native reader. Version lookup is informational; preserve cancellation and real
  protocol errors rather than converting them into successful imports.
- Antigravity uses isolated first-party native reads and target storage checks, never
  an exact-version whitelist. Require acknowledged file token storage; an isolated
  home alone does not isolate the OS keyring. Its offline writer must update both
  SQLite and the protobuf summary cache, preserve unrelated entries/unknown fields,
  and reject imports while the target's native service is running. Keep native
  sidebar-stream verification separate from the loaded-trajectory diagnostics RPC.
- Do not execute commands, SQL or plugins embedded in imported packages.
- dsh import compatibility follows JSONL generation and workspace schema, not an
  application-version whitelist. Its first checksummed Zstandard frame must contain
  exactly the header line. Register workspace membership as well as the body; require
  the app to be closed and preserve unrelated registry data. Native verification must
  assert nonempty expected IDs in cold persistence and workspace listings, not merely
  a successful process exit. Do not ship a JavaScript conversion backend.
- Every supported import direction must preserve reasoning summaries and tool history
  as native typed items, including same-agent imports and re-exports. Declare verified
  `NativeHistorySupport` in target inspection; reject unsupported typed imports before
  writes instead of silently flattening them into assistant messages. Test all supported
  directions and validate native closed turns without replaying tools or inventing success.
- Keep archive format versions separate from application and adapter versions.
- Use C# for application code. Add no Rust, Node or Python conversion backend.
- Document behavior changes and update meaningful tests and the compatibility table.
- Use `AgentRecordBridge.sln` as the only solution. On Windows, `eng/build.ps1`
  selects a system or project-local SDK that satisfies `global.json`.
- Do not commit `.tools/`, real history, exported packages, credentials, local caches
  or build outputs. Fixture exceptions require synthetic provenance documentation.
