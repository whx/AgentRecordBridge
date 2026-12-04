# Codex local reader

Status: experimental browsing, complete bounded export and readable-history import.
Windows x64 is the manually checked platform. Native continuation is not certified.
The preview behavior below remains bounded; export is a separate capture path.

## Evidence and supported layout

Observed producer: Codex Desktop / CLI `0.171.0-alpha.13.2`, checked 2026-12-02.
The local sample uses `session_meta`, `turn_context`, `event_msg.item_completed`,
`response_item` and `history_mode=paginated`. Local inspection extracted schema
shapes; tests do not contain copied conversation text or user identifiers.

Official upstream reference commit: `badc482b81637799e6e333d295c6fbfcb49e6407`.
This reference does not assert an identical build to the installed desktop:

- [Session-name index and append order](https://github.com/openai/codex/blob/badc482b81637799e6e333d295c6fbfcb49e6407/codex-rs/rollout/src/session_index.rs)
- [Canonical completed-item projection](https://github.com/openai/codex/blob/badc482b81637799e6e333d295c6fbfcb49e6407/codex-rs/app-server-protocol/src/protocol/thread_history_projection.rs)
- [Plain/compressed rollout representations](https://github.com/openai/codex/blob/badc482b81637799e6e333d295c6fbfcb49e6407/codex-rs/rollout/src/compression.rs)
- [Rollout identity versus thread identity and history-base references](https://github.com/openai/codex/blob/21e643d32e5da0639724a24a0a8c9f5fedc67b7a/codex-rs/rollout/src/rollout_reference_index.rs)
- [Completed reasoning summary fields](https://github.com/openai/codex/blob/0d17a47212eeee4ccc6e20830af6100bb3577b5c/codex-rs/protocol/src/items.rs)
- [Legacy display-summary events](https://github.com/openai/codex/blob/0d17a47212eeee4ccc6e20830af6100bb3577b5c/codex-rs/protocol/src/legacy_events.rs)

## Discovery and projection

- Startup uses `CODEX_HOME` or the current user's `.codex`; both active `sessions/`
  and `archived_sessions/` are included by default. Both `.jsonl` and `.jsonl.zst`
  files are scanned. If both representations exist, the plain file takes precedence.
  A locator still works after its plain file is replaced by the compressed sibling.
  A manually edited advanced location takes effect on Refresh.
- Scan reads bounded headers for identity, producer version and working directory.
  Titles come from `session_index.jsonl`; the last valid append wins even if clocks
  moved backwards. Without a readable title, the session ID is displayed.
- Multiple rollouts with the same `session_meta.id` produce one list entry. The
  latest metadata creation timestamp selects the preview segment; compression's
  filesystem timestamp cannot replace a newer segment with an older prefix.
  The list reports the earliest known creation time and aggregate physical bytes.
  Archive filtering follows the selected segment, after grouping both stores.
  This is a file-based selection heuristic, not the SQLite-selected native lineage.
  `history_base` references are not followed: the preview is marked partial with
  an explicit notice. Older segments are not naively concatenated across branches.
- Paginated records use completed items, rather than also displaying transport
  response messages. Repeated snapshots of an item ID replace its prior display.
  Legacy fixtures use response messages, falling back to old message events per
  turn/category. Identical text with distinct entries is not deduplicated by text.
- User/assistant messages, selected tool records and compaction markers are shown.
  Reasoning uses completed-item `summary_text`, legacy response `summary_text`
  blocks, or legacy `agent_reasoning.text` events. Paginated histories use the
  completed-item representation. Missing summaries produce an explicit placeholder.
  Internal instructions, raw reasoning and encrypted reasoning are not projected.
  Unknown completed items produce a warning. Telemetry and status events are omitted.
- Tool records and reasoning summaries are individually collapsed by default.
  Commands show their first line in the collapsed header; expanded text is selectable
  in a height-bounded scrolling area. Expansion state belongs to the entry view model,
  survives list recycling and loading more entries, and resets on a fresh preview.
  User and assistant messages remain expanded. Expanding a tool never executes it.
- Structured image paths, file changes and local Markdown links produce file
  references. Relative paths use the relevant turn's working directory. This is
  not exhaustive command analysis or a workspace snapshot. No files are opened
  for content, hashes are not calculated, and historical bytes are not inferred.

## Bounds and live writers

Files open with `FileAccess.Read` and `FileShare.ReadWrite | FileShare.Delete`.
Preview reads at most the original file length at open (up to 64 MiB of physical
input and 64 MiB of expanded content). ZstdSharp.Port decodes in memory, including
concatenated frames and skippable frames; it never creates a decompressed sibling
or temporary transcript. The decoder's history window is capped at 128 MiB.
Appended content is picked up on Refresh. Size changes, decompression failures
and malformed/incomplete lines are reported. The production reader does not read
API credentials, SQLite databases or global settings.

Limits: 10000 files, 10000 directories per store, 16 MiB title index, 4 MiB header
window, 2 Mi characters per JSONL line, 12000 projection candidates / 4 million
candidate text characters, 2000 visible preview entries, 20000 characters per
entry, and 1000 file references. UI list batches are 50 items, with a visible
displayed/total counter and a load-more button. Limits are reported;
a preview must never be used as an export source.

Record locators are restricted to the chosen session directories and reject
traversal and detected reparse points. Network/remote asset references are not
accessed. Symlinks are not followed while discovering rollout files. These checks
are best-effort against concurrent filesystem changes, not an OS security sandbox.

Missing, unreadable and oversized files are handled without mutating source data.
A changed native record ID is rejected. Cloud-only threads, SQLite-only storage,
attachment database relationships, complete command file discovery and other persistence
layouts are outside the preview's guarantees. Export additionally extracts recognized
base64 attachments and resolves frozen history-base prefixes; see below.

## Validation

Synthetic fixtures cover last-title-wins, missing stores, archives, corrupt and
oversized lines, concurrent open writers, repeated completed snapshots, legacy
fallback, file-reference states, identity replacement, traversal and cancellation.
Additional fixtures cover compressed archives, representation precedence and
changes, concatenated frames, corrupt compressed data, expanded-size limits,
same-thread segment grouping, archive filtering across segments, and partial
history notices. Reasoning fixtures exercise summary-only projection, snapshot
replacement, legacy fallback, missing summaries, and exclusion of raw/encrypted data.
UI tests use fake readers for auto-start, late-response isolation, loading beyond
the first 50 records, collapsed detail visibility and expansion state across paging.

A manual read-only check found 55 physical rollout files (10 plain and 45
compressed), representing 42 distinct sessions, including four archived sessions.
The initial plain-only scanner had incorrectly found only 10 sessions. A separate
read-only comparison against the native index also counted 42 sessions. Three
compressed previews (one archived) were checked; source hashes remained unchanged
and no expanded siblings were created. Only counts and capability diagnostics
were printed, and no real conversation fixtures were added to the repository.

## Complete capture and readable native import

Capture takes stable source snapshots, decodes compressed representations, resolves up
to 64 history-base segments by rollout ID and clips parents at frozen decoded byte offsets.
Only selected ancestry is archived; later parent-branch messages are excluded. Missing,
ambiguous, cyclic or oversized ancestry fails explicitly. Head selection is still the
browser's metadata-time heuristic. The full projection raises its limits independently of
the UI and rejects truncation; raw unknown fields survive in original source artifacts.
Recognized base64 data attachments are also extracted. This is not a model-state replay.

The native writer uses `codex-native-history-v2`: a new paginated rollout with monotonically
increasing ordinals, fresh session/turn/item IDs and canonical `item_completed` events.
Reasoning stores display summaries in `Reasoning.summary_text`, leaving raw content empty.
Tools use terminal `DynamicToolCall` items with opaque text in `content_items`, `success:null`
and archive-only arguments. No source command is reconstructed or registered as a tool.
Paired inert function-call/output response entries preserve context; all turns are closed.
The reader recognizes our namespaced archive marker to recover the original label/body on
re-export, without exposing synthetic metadata or duplicating response rows.

The writer uses the installed app-server's experimental `thread/resume(path)`
registration, sets the name and verifies `thread/read` item count, type, order, body and
completed turn status. Manual verification on 2026-12-03 independently listed and read
synthetic imports in a fresh native process, with reasoning/tool items distinct from replies.
Production re-export also retained tool labels, bodies and reasoning types. The official
[TurnItem definitions](https://github.com/openai/codex/blob/986dc881be1b9c87e23ef45ffdc1fb2c33b2c285/codex-rs/protocol/src/items.rs)
informed the mapping; installed-binary verification, not upstream similarity, supplies evidence.
There is no exact-version gate. Preflight starts app-server with an empty, owned temporary
home and calls `initialize`/`thread/list`; it does not read the target's actual history or
send a model turn. Probe processes are closed and the owned temporary directory is cleaned
up. Missing binaries, protocol errors and timeouts stop import; unreadable version metadata
does not. Caller cancellation remains cancellation. Actual resume/name/read calls and the
full typed-history comparison remain mandatory, since a connection probe alone does not
certify every import method or future history format. The conversion revision is unchanged.
On 2026-12-04, installed CLI `0.173.0-alpha.4.1` passed this connection probe, production
Codex/WorkBuddy imports and re-export, plus fresh-process native list/read checks with
separate reasoning and completed generic tool items. No model continuation was attempted.
Failures after registration starts retain a pending receipt rather than claiming rollback.
See [compatibility](../compatibility.md) and [transfer behavior](../transfer.md).
