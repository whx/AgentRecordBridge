# Antigravity adapter

The application and format conversion are C#. No JavaScript/Python conversion backend
or redistributed Antigravity binary is required. The installed first-party language
server is invoked to decode and validate native history, similarly to Codex app-server.

## Discovery and reading

`ANTIGRAVITY_DATA_DIR` overrides the source root. Otherwise the adapter scans both
`~/.gemini/antigravity` and `~/.gemini/antigravity-ide`. An explicit store directory
is also accepted. Up to 10,000 conversation files are considered, with SQLite `.db`
preferred over the same identity's legacy `.pb`. The summary index supplies titles,
workspace paths, timestamps and archive/subagent flags; a missing/unreadable index
falls back to filenames with a visible notice. Constructors do not scan the machine.

Selected SQLite bodies use a consistent backup that includes committed WAL pages;
cleanly closed Windows stores can be copied under a read-share guard. Legacy `.pb`
files are copied unchanged and decoded only if the installed native reader supports
them. No blanket claim is made for all historical protobuf encodings. Source files,
linked directories and network paths are not followed implicitly.

Preview/export launch a disposable native service against a copy of one selected
body. Its home, Gemini root and config/cache directories are isolated. The child
environment is restricted, telemetry is disabled, model endpoints point to an unused
loopback endpoint, and no user credentials are copied. SSH-session environment flags
select the service's file token storage; its explicit acknowledgement is required
before any history request. An isolated home alone would still allow OS-keyring access.
No SSH connection is made. CSRF secrets are ephemeral and native logs are discarded.

Only `LoadTrajectory`, `GetCascadeTrajectory`, paged `GetCascadeTrajectorySteps`,
`GetAllCascadeTrajectories` and (for an import validation copy) title annotations are
used. No send/start/execute RPC is called. RPC failures and cancellation remain failures.
Help flags, actual returned IDs and typed history are checked; application version
metadata is informational. `ANTIGRAVITY_LANGUAGE_SERVER` supports custom installations.

The reader separates `plannerResponse.thinking` from normal replies; `rawThinking`,
provider signatures and encrypted reasoning are not projected as display text.
Tool records retain tool name, known arguments, output, status and render content.
Unknown step payloads remain separate tool history instead of becoming chat replies.
Native `notifyUser` messages become assistant replies. Source snapshots retain original
bytes. Preview text/entry limits do not truncate full exports. Unexpanded parent
references block full export rather than silently producing an incomplete history.

Recognized file URIs, command argument paths, Markdown references and `brain/<id>`
artifacts enter the selectable file list. Inline media is extracted during full capture.
Only chosen current file bytes are packaged; no original project structure, arbitrary
parent folders, remote media downloads or historical filesystem reconstruction is implied.
Per-record source/decoded-history limits are 256 MiB, native response pages 64 MiB,
and native step count 100,000. Exceeding complete-capture limits fails explicitly.

## Native import

Targets require a compatible `conversation_summaries.db`. When the default parent root
contains both stores, the standalone `antigravity` store is preferred; the import plan
shows the resolved directory and advanced directory selection can choose the IDE store.
Legacy IDE-only proprietary indexes without this SQLite schema are not enabled for writes.

Exit Antigravity before importing and keep it closed until import finishes. The adapter
checks native daemon discovery PIDs and rejects a running target service. It does not
terminate the user's software. This prevents a resident summary cache from overwriting
offline changes. Browsing/exporting does not require exiting the application.

The writer creates a new SQLite trajectory (storage `user_version=1`) and new identities:

| Common entry | Native representation |
| --- | --- |
| User | `USER_INPUT`, `userInput.items[].text` |
| Assistant | `PLANNER_RESPONSE`, `plannerResponse.response` |
| Reasoning summary | `PLANNER_RESPONSE`, `plannerResponse.thinking` |
| Tool | `GENERIC`, terminal display card with `agentrecordbridge_history` metadata |
| Compaction | Terminal archive card with a recoverable compaction marker |

All steps are `DONE`. Archive cards preserve label/body and do not synthesize executable
commands, provider signatures, exit codes or execution success. A native preflight uses
a synthetic tool-ending history. The full candidate is then read by a fresh isolated
native process; item kind/order/body, terminal status, idle conversation, title and
workspace must match before target writes. Imported tool labels and bodies survive
capture/re-export without accumulating migration markers.

Registration updates the new body, title annotation, SQLite summary row and
`agyhub_summaries_proto.pb` summary map. Existing map bytes/unknown fields are preserved.
The cache is atomically replaced after a concurrent-change check; ordinary failures roll
back this import's cache change, index transaction and newly created files. An externally
changed cache is not overwritten during rollback. Application receipts handle unresolved
or interrupted imports; this is not a cross-filesystem/database atomic transaction.

Conversion revision is `antigravity-native-history-v1`; `.agentpack` remains format v1.
Old Codex/WorkBuddy packages with typed history can be imported without re-exporting.

## Evidence and limits

First-party evidence, Windows x64, 2026-12-04: installed desktop package `2.35.2`,
its `resources/app.asar` metadata, embedded generated message descriptors and bundled
`resources/bin/language_server.exe`. The shipped Electron version is not the app version.
Descriptors informed field numbers and schemas; vendor implementation code is not shipped.

Synthetic production-writer imports passed native type/order/body checks. A fresh native
process's actual sidebar stream (`JetboxSubscribeToSummaries`) listed the imported title
before loading its body; native history then returned all four terminal steps and idle
status. The diagnostics RPC `GetAllCascadeTrajectories` only lists resident trajectories
and is not a valid cold-start sidebar check. No model turn or historical command was run.

Manual read-only discovery and preview succeeded for all 12 local records present at the
check; five previews reported display limits. Only aggregate counts were reported, and
no real history was committed as fixtures. Automated tests use synthetic stores exclusively.

Cross-agent synthetic tests cover all nine directions among Codex, WorkBuddy and
Antigravity, including selected assets, native kinds, stable labels/bodies, same-agent
imports, re-export and duplicate import detection. Additional cases cover WAL snapshots,
unknown versions, schema evolution, native failures/cancellation, malformed protobuf,
summary preservation and preview/full-export boundaries. See [compatibility](../compatibility.md).

Production package/import/re-export checks passed both Codex and WorkBuddy round trips
with isolated synthetic stores and matching artifact bytes. Installed Codex native
registration and Antigravity native validation passed; WorkBuddy 5.12.3's first-party
history reader confirmed separate reasoning and completed archive-only tool cards.
The full suite contains 143 passing tests, and VS2022 built the solution in Release.

The full graphical application lifecycle, sending a new model message, historical versions,
cloud-only conversations and native macOS/Linux behavior are not certified. Protocol/schema
checks widen compatibility but do not certify every version or specialized tool UI.
