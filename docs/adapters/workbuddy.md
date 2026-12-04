# WorkBuddy local reader

Status: experimental browsing, export and readable-history import. Windows x64 is
the manually checked platform. Native continuation and restoration of historical
file versions as a runnable project are not certified.

## Evidence

Observed on 2026-12-02: installed desktop `5.11.3` and local agent runtime `2.176.0`.
The format below was verified directly against local metadata and schema shapes;
it is not a published, stable vendor schema. Historical JSONL rows do not reliably
identify their producing version, so list entries say `WorkBuddy JSONL`, not the
currently installed version. Tests use newly authored synthetic stores only.

Observed store:

```text
~/.workbuddy/
  workbuddy.db                       # sessions index (possibly with -wal/-shm)
  projects/<workspace-key>/<id>.jsonl # main conversation body
  projects/<workspace-key>/<id>/subagents/*.jsonl
  artifact-index/<id>.json            # version 1
  changes-index/<id>.json             # version 2
  blobs/                             # image references; contents are not opened
```

`sessions/` contains runtime heartbeat metadata in this installation, not chat
transcripts. File-rollback NDJSON and nested subagent logs are not main chats.
The default root is the current user's `.workbuddy`; the common advanced path
override can point at another existing root. No account login is needed.

## Discovery

The index query selects only `sessions.id`, `cwd`, `title`, `custom_title`,
`created_at`, `updated_at` and `deleted_at`. Titles prefer nonempty custom titles;
timestamps are Unix milliseconds. Rows with a nonnegative `deleted_at` are excluded.
`NULL` or negative deletion sentinels are treated as not deleted.

Main bodies are exactly `projects/<workspace-key>/<id>.jsonl`; body `sessionId`
must match the filename. Bounded headers provide fallback metadata. Multiple
local copies with one session ID produce one entry, using the newest file timestamp
and a notice. Indexed sessions without readable bodies are counted in a notice;
they are not presented as readable chats. The archive capability is disabled for
this adapter: deleted entries are not reclassified as archives.

Missing, busy, damaged or unsupported indices trigger file-only discovery with a
notice that title and deletion state could not be confirmed. That fallback may
include retained files for deleted chats. A missing root is never created.

## Read-only SQLite access

The adapter uses Microsoft.Data.Sqlite 8.0.34 with `Mode=ReadOnly`, private cache,
pooling disabled, a one-second busy timeout, `query_only=ON` and `trusted_schema=OFF`.
It executes fixed metadata queries; it never executes SQL from a conversation or
invokes a checkpoint/migration. See Microsoft's [connection-string documentation](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/connection-strings).

An active WAL database is read with both its WAL and shared-memory files present,
so committed updates in the WAL remain visible. On Windows, a cleanly closed WAL
database with neither auxiliary file is read under a held `FileShare.Read` handle
that excludes writers; only then is SQLite's immutable URI mode used. If either
auxiliary file appears, is missing from an otherwise incomplete pair, or the guard
cannot be obtained, the index is skipped rather than repaired. The cleanly closed
WAL optimization is Windows-only. See SQLite's [read-only WAL rules](https://www.sqlite.org/wal.html).

No login settings, account keys or credentials are read. SQLite's coordination
files are not conversation exports; database and WAL content are never written.

## Projection and file references

- `message`: top-level `role` and `content`; user/assistant text blocks are visible.
  For user text only, recognize a complete envelope of `system-reminder` blocks with
  known `data-role` values (`user-context`, `additional-data`) followed by `user_query`.
  Display only the question, before preview clipping. Raw and Markdown-backslash-escaped
  envelopes are supported; the question itself is not HTML-decoded or globally stripped.
  Quoted code, unknown/partial wrappers and unrelated trailing text remain unchanged.
  Image blocks and their file references are preserved. Original JSONL bytes remain archived.
  The installed 5.11.3 history reader's `stripSystemTags`/persisted-text decoding confirms
  these are producer presentation wrappers; our recognition is deliberately narrower.
- `reasoning`: display `content` only; `rawContent`, signatures and provider metadata
  are excluded. Empty display content produces the same explicit missing-summary
  placeholder as Codex.
- `function_call` and `function_call_result`: join by `callId`, replacing repeated
  result snapshots. Bash/PowerShell command text and output occupy one collapsible
  tool entry. No command, widget, HTML or imported plugin is executed.
- Session metadata, AI/custom titles and credit accounting are not chat messages.
  Unknown row/content types are reported; malformed or incomplete lines are skipped.
- Image `blob_path` references, local Markdown links, structured Write/Edit/Read/
  ViewImage/present_files arguments and file-history tracked paths are recognized.
  Artifact v1 URIs and change-index v2 file paths supplement these references.
  Explicit foreign owners are excluded. Relative paths use the recorded cwd.

Existence checks describe current files only. Asset bytes, backup versions,
rollback ledgers and inline image extraction are not exported. Remote references
are not fetched. Cloud-only sessions and alternate persistence layouts are unsupported.

## Bounds

The shared AdapterSupport library supplies bounded JSONL streaming and file-reference
classification without depending on a concrete adapter or UI. Limits are 10000 main
files / 10000 workspace directories, 10000 indexed rows, 64 header lines within 4 MiB,
64 MiB of body bytes, 2 Mi characters per line, 12000 candidates / 4 million projected
text characters, 2000 preview entries, 20000 characters per entry, 1000 file references
and 8 MiB per optional file index. Preview limits are visible and must never become
silent export limits. Files are shared with live writers and source changes are reported.

Record paths reject traversal, unsafe IDs and detected symlinks/reparse points.
These are best-effort concurrent filesystem checks, not an OS security sandbox.

## Validation

Synthetic tests cover index title precedence, deletion filtering, nested-subagent
exclusion, active WAL visibility, cleanly closed WAL reads on Windows, incomplete
WAL pairs, missing/corrupt/schema-mismatched indices, message and reasoning projection,
tool-result pairing, malformed lines, attachments, owned artifacts, change indices,
unsupported file-index versions, path/identity validation and cancellation. Fake-reader
UI tests cover automatically switching sources and archive capability changes.

Manual read-only check: the native index contained 23 rows, including two deleted
sessions. There were 22 main JSONL files, including one retained deleted body;
the reader listed all 21 not-deleted sessions and successfully previewed all 21.
Long entries and unsupported content were reported. Before/after hashes of the
main/subagent JSONL files, database and WAL matched. Only counts, field shapes and
diagnostic codes were printed; no user transcript was copied into committed fixtures.

## Export and readable native import

Complete capture snapshots the selected main body, its artifact/change indices and owned
subagent/file-history directories. It uses larger explicit limits than preview and fails on
truncation or invalid lines. Related native backup bytes remain raw artifacts; they are not
automatically restored as historical project versions. Selected current files are separate assets.

The native writer follows the installed first-party 5.11.3 `encodeImportedTranscript`
format: session-meta, custom-title and completed message rows with parent IDs and request
IDs. Tool entries become terminal native history cards as described below. Reasoning summaries are emitted as native
`reasoning` rows with the same request ID and parent chain as their surrounding messages.
The installed reader consumes `rawContent: [{type: "reasoning_text", text: summary}]`;
the writer also mirrors that display summary into `content` for safe re-export. The
summary comes exclusively from the standardized display entry, never an encrypted/raw
source field or invented provider signature. A new session row and workspace
row are inserted in one SQLite transaction, using the single existing local target account.
No account identifier or credential is copied from the source. Version detection is
informational: an unknown/newer version or inaccessible install metadata does not block a
compatible existing store. Ambiguous accounts, missing required columns, non-writable
generated columns, required fields without defaults and unknown table triggers prevent
writes. Nullable/defaulted extra fields and unrelated generated columns are accepted.
These checks are repeated on actual import, even if preflight was bypassed.

Before committing, the production C# reader verifies the written history's count, order,
kinds, text and tool labels; the transaction also reads back the session/workspace index.
A failed check rolls back the new index writes and deletes only the new JSONL body.
This is structural and projection verification, not the installed application's native
reader. The UI/result receipt distinguishes the verified 5.11.3 build from versions
being imported based on compatible structure. No additional confirmation is required.

The installed application's `LocalConversationHistorySource.loadPage` read C#-generated
synthetic imports in a fresh isolated process, including converted tools and native reasoning;
pending tool calls were empty. The diagnostic helper is not an application backend.
Production writes do not launch this helper or operate a WorkBuddy import wizard.
Restart WorkBuddy to refresh its cached list after import. Desktop list refresh and continued
model execution still need full-product acceptance. See [compatibility](../compatibility.md).

Source path precedence is WORKBUDDY_CONFIG_DIR, CODEBUDDY_CONFIG_DIR, then ~/.workbuddy.
The Windows installation version is discovered from its process or uninstall registration;
AGENTRECORD_WORKBUDDY_EXE can identify a nonstandard installation.

Current conversion revision `workbuddy-native-tools-v3` participates in local
deduplication and receipts. Reimporting an original v1 package creates a new correctly
typed conversation rather than skipping it because a v1 text or v2 reasoning import exists.
It does not overwrite old conversations. Package v1 and its typed entries are unchanged.

## Native historical tool cards

Each standardized Tool entry produces a paired `function_call` / `function_call_result`
with new unique call and message IDs, a shared request ID, parent linkage and terminal
`completed` status. The title is `历史 · <source label>`. Arguments contain only archive
metadata; the result contains the complete original display text. No source command
is used as a runnable target argument, and no missing call/result boundary is guessed.
Card completion describes archiving, not original execution success; the input note
and `originalStatusKnown: false` provenance state that distinction explicitly.

Provider metadata identifies `importedContentKind: tool-history-v1` and the source label.
On re-export, this exact marker restores the original label and result text without
repeating synthetic archive metadata. Unknown markers keep the ordinary reader path.
`acp-terminal-state` with a completed end-turn marker closes each imported request,
including tool-only and reasoning-only turns. The reader treats it as control data.

The 5.11.3 native reader verified multiple tool cards per turn, paired results, no pending
tools, and closed tool-only turns. Production C# imports and subsequent WorkBuddy
re-exports read back as `type: tool` blocks with intact text, separate reasoning and
answers; no tool text was duplicated into ordinary messages. Specialized tool widgets,
model continuation and full desktop visual acceptance remain unverified.
