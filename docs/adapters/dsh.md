# dsh adapter

The adapter is implemented in C#/.NET 8. It reads the default DeepSeek Harness
JSONL store directly and writes new JSONL v4 histories. No Node/Python conversion
backend, login data or third-party plugin is required by AgentRecordBridge.

## Discovery and capture

`DSH_HOME` overrides the default `~/.dsh` home. Advanced source selection accepts a
home containing `sessions/`, `storages/` and optional `attachments/`. The adapter
scans project/session directories, selects the highest canonical `session.vN.jsonl`
or `session.vN.jsonl.zstd` generation, and excludes subagent sessions. The legacy
v0 filename is `session.jsonl`. A newer unsupported generation never falls back to
an older copy. Ambiguous physical encodings are refused. The workspace registry
supplies archive flags; it is never included wholesale in a selected-session export.

Recognized v0–v4 text events, settled assistant blocks, legacy packed chunks,
reasoning, tool call/result pairs and compaction summaries are projected separately.
Human transcript entries are retained when a model-only surface replacement occurs;
the replacement does not duplicate the transcript. System configuration, provider
replay state and raw streams remain in the selected original log rather than being
injected as ordinary messages. Display reasoning comes only from visible reasoning
blocks/deltas. Empty or whitespace-only reasoning placeholders are omitted from display
history, while the original log bytes remain intact. The same source-owned projection
corrects previously exported packages before import fingerprinting, without requiring
a dsh installation. Nonempty reasoning and tool items are unchanged.
Unknown required events prevent full export; optional events can
remain separate history cards. Historical layouts outside the project/session
JSONL hierarchy and custom persistence backends are not supported.

Full capture freezes the selected original file and reads beyond the 2,000-entry /
20,000-character preview limits. Broken sequences, malformed/truncated rows,
unsupported required blocks, decompression errors and complete-capture limits fail
explicitly. Limits are 100,000 events, 256 MiB decoded content, 64 MiB compressed
input, and 32 million characters per export row. Original selected bytes are
retained separately from display conversion. No source repair or format upgrade runs.

Files include recognized local paths and Markdown links, known tool path fields,
inline data URLs and content-addressed attachments under `attachments/v1`. Only
selected current bytes are packaged. Credentials, complete workspaces and unrelated
sessions are not exported. Missing and unresolved references remain explicit.

## Native import

The application version is informational. Imports check the known JSONL v4 format,
physical compression mode and workspace schema (unit `workspace`, version 2),
instead of an exact application-version whitelist. Default Desktop installations
are detected automatically; `AGENTRECORD_DSH_EXE` can identify another Desktop
executable. If installation metadata cannot be read, an existing v4 store can
establish the format. Unknown future storage formats are not silently overwritten.
Custom roots/compression should be initialized by dsh before use; a fresh default
root uses Zstandard. Mixed-encoding roots are rejected.

Exit dsh Desktop and CLI before importing and keep them closed until completion.
The Desktop process guard prevents known resident caches from overwriting the
workspace registration. It does not terminate applications; unrecognized/custom
CLI hosts cannot all be detected. The registry also checks for concurrent byte
changes before publication. Browsing and exporting do not require closing dsh.

Each import receives a new identity, newly created body and workspace membership.
The first checksummed Zstandard frame contains only the header line; subsequent
frames contain complete event batches. This is required by native header-only
listing. Plaintext roots retain their encoding.

| Common entry | Native representation |
| --- | --- |
| User | `user/message`, source `user` |
| Assistant | `assistant/message`, `text` block |
| Reasoning summary | `assistant/message`, `reasoning` block |
| Tool | Advertised `tool-call`, paired `tool/call` and `tool/result` |
| Compaction | Terminal archive tool with a recoverable compaction marker |

Imported generic tools use `agentrecordbridge_history`, archive-only arguments and
metadata holding the original label/kind. Original tool text is the result body.
There is no executable historical command, invented exit code, success flag or
pending call. All steps and turns are closed. Assistant source metadata explicitly
identifies `agentrecordbridge/archive`; no original provider replay state is forged.
The empty stream denotes a converted archive, not an invented original model stream.
Original labels and bodies survive capture/re-export.

The staged body is read back and compared by kind/order/body/label before publication.
`storages/workspace.json` is validated and atomically replaced while retaining
unrelated entries and unknown fields. Existing identities are never overwritten.
Ordinary registration failures remove only the newly written body; interrupted
operations remain subject to Application receipts. This is not a cross-file atomic
transaction or an automatic crash-recovery implementation.

Conversion revision: `dsh-native-history-v1`. Archive format: unchanged v1.

## Evidence and limits

The installed Windows Desktop `0.2.2-rc.5` includes first-party source and compiled
packages in `resources/app.asar`. The matching session format catalog, JSONL backend,
workspace registry and attachment backend informed these mappings. Public reference:
[DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness), especially
`packages/session/session-persistence-jsonl` and `packages/session/session-format-v3-to-v4`.
Vendor implementation code is not redistributed with this adapter.

Automated tests use synthetic temporary stores only. The migration matrix includes
all 16 directions among Codex, WorkBuddy, Antigravity and dsh. It checks typed history,
selected artifact bytes, new identities, stable re-export and duplicate detection.
Manual native evidence and final build results are recorded in
[compatibility](../compatibility.md).

Full graphical presentation, sending a new model message, all older versions,
custom storage plugins and native macOS/Linux behavior are not certified. Imported
attachments are restored file references, not a promise of native image/file cards.
