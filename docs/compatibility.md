# Compatibility

Codex, WorkBuddy, Antigravity and dsh support browsing and transfer. Native history reading
has been checked for the versions below; full desktop migration and continuation
have not been certified.

## Development tools

The current baseline is .NET 8 (SDK 8.0.302), C# 12, Avalonia 11.3.23 and Visual
Studio 2022 17.10. Open `AgentRecordBridge.sln`. This is a tooling baseline, not a
native migration certification. See [ADR 0002](adr/0002-vs2022-compatibility.md)
for the runtime support limitation and the IDE verification requirements.

Verified on Windows x64, 2026-12-04:

- Visual Studio 2022 17.10's own MSBuild 17.10.0 rebuilt the full `.sln` in Debug
  and Release; the current Release rebuild includes Antigravity and dsh and the shared reader library.
  Its project evaluation selected SDK 8.0.302, `net8.0` and C# 12.
- The .NET 8 CLI built Release and passed all 177 tests, including compressed-reader
  and reasoning-summary fixtures, automatic startup, UI binding, collapsed detail
  visibility, expansion state across paging and stale-result isolation. These checks do not
  certify the Avalonia IDE previewer or hosted CI. WorkBuddy fixtures additionally
  cover SQLite/WAL reads, deletion filtering, tool-result pairing, file indices
  and automatic source switching.

## Agent adapters

| Adapter | Registration | Record read | Files | Native import | Native continuation |
| --- | --- | --- | --- | --- | --- |
| Codex | Present | Local JSONL / JSONL.ZST | Selected current bytes + recognized embedded attachments | App-server connection and native-history checks, no version whitelist | Not verified |
| WorkBuddy | Present | SQLite index + JSONL | Selected current bytes; related raw history retained | Schema-compatible import; native reader checked on 5.11.3 and 5.12.3, other versions reported as unverified | Not verified |
| Antigravity | Present | SQLite / legacy protobuf via installed native service | Selected current bytes, inline media and brain artifacts | Offline SQLite + protobuf summary registration; schema/protocol checks, native 2.35.2 evidence | Not verified |
| dsh | Present | JSONL v0–v4 / Zstandard | Selected current bytes + recognized content-addressed/embedded attachments | JSONL v4 + workspace registry v2; no application-version whitelist | Not verified |

Future entries must record source version, target version, OS, backend/schema
fingerprint, fixture revision, conversions and native validation date. Keep archive
integrity, presentation fidelity and continuation validation separate.

## Antigravity addition, 2026-12-04

Windows x64, installed desktop 2.35.2. Synthetic C# SQLite/protobuf histories were read
through the bundled native language server in an isolated file-token-storage profile.
Preflight and full import verify kind/order/body, terminal steps, idle state, title and
workspace. A fresh native process listed a production import through the actual sidebar
stream (`JetboxSubscribeToSummaries`) before loading it; all four steps subsequently
read correctly. The loaded-trajectory diagnostics RPC is not a sidebar enumeration test.
Both SQLite summaries and the protobuf summary cache are maintained. Import requires
the target application to be closed to avoid overwriting offline index changes.

Source scanning and previews also succeeded for all 12 local records present during a
manual read-only check; five previews reported display limits. No real content was
committed, no model request was sent and no historical command was replayed. Native
macOS/Linux, historical versions, full GUI behavior and continuation remain unverified.
Unknown app versions are accepted when protocol/storage checks pass, not whitelisted.
The automated synthetic matrix covers all nine directions among Codex, WorkBuddy and
Antigravity, including typed histories, files, duplicate imports and re-export. See
[format, isolation, registration and limits](adapters/antigravity.md).

Production C# package/import/re-export checks also passed Antigravity → Codex →
Antigravity and Antigravity → WorkBuddy → Antigravity using isolated synthetic stores.
Entry kinds, bodies, tool labels and selected artifact bytes matched. Codex registration
used its installed native app-server; Antigravity validated each candidate with its
installed service. A separate fresh process using WorkBuddy 5.12.3's installed
`LocalConversationHistorySource` read the Antigravity import as one native reasoning
block and one completed archive-only tool card, with no pending tools, duplicate tool
text in replies or open turns. This verifies the history reader, not the full WorkBuddy
UI or continuation. The 143-test suite and VS2022 full-solution Release build passed.

## Earlier adapter checks

Manual read-only check on 2026-12-02, Windows x64: detected 42 distinct sessions
(38 active, four archived) from 55 physical files, including 45 compressed files.
Ten selected segments are plain and 32 are compressed. This fixes the original
plain-only scan's count of 10. The native index also had 42 sessions.
Compressed previews from producers `0.166.0-alpha.6` and `0.167.0-alpha.3.2`, plus
the earlier plain preview from `0.171.0-alpha.13.2`, reported their truncation and
unsupported events. Three compressed source hashes were unchanged after reading.
No transcript contents were saved into the repository. This check covers metadata
enumeration and sampled previews, not every historical version, cloud-only thread
or full linked history. See [Codex reader details](adapters/codex.md).

WorkBuddy manual read-only check on the same date and OS: desktop `5.11.3`, local
runtime `2.176.0`; 21 not-deleted sessions detected and all 21 previewed. Index rows
marked deleted and nested subagent logs were excluded. Before/after JSONL, database
and WAL hashes matched. This is local reader validation, not native migration or
historical-version certification. See [WorkBuddy reader details](adapters/workbuddy.md).

## Transfer validation, 2026-12-03

Windows x64; source fixtures were authored specifically for this test. They contain
one text attachment, user/assistant messages, a synthetic command and a display reasoning
summary. No real conversations or account stores were modified.

| Direction | Archive/bytes | Native result | Still unverified |
| --- | --- | --- | --- |
| Codex → WorkBuddy | Production C# capture/package/write; attachment matched | 5.11.3 native history reader opened new session in fresh process; no pending tool calls | Desktop sidebar and continuation |
| WorkBuddy → Codex | Production C# re-export/package/write | 0.171.0-alpha.13.2 app-server registered; fresh process listed/read separate reasoning and closed tool items | Full desktop presentation and continuation |
| Codex → Codex | Production C# package/write | Same typed-item checks, persisted across process restart | Specialized tool-panel fidelity and continuation |
| WorkBuddy → WorkBuddy | Production C# package/write | Same native history-reader check in fresh process | Desktop sidebar and continuation |

The WorkBuddy native parser came directly from the installed 5.11.3 application,
`main/node.js` (`LocalConversationHistorySource`), invoked only in an ignored manual
diagnostic harness with isolated config paths. Registration was tested against a synthetic
SQLite sessions/workspaces schema matching required fields. This does not certify the
complete application lifecycle or all tables of a logged-in native profile.
The app ships no Node/Python backend. Codex uses its installed first-party executable;
registration does not send turn/start or a model request.

Both directions use readable conversion, even when source and target match. Both targets
preserve tools as terminal generic history cards and display reasoning summaries as
native reasoning items, without flattening either into normal replies. Original sources are retained separately.
Codex checks native app-server connectivity and imported history; WorkBuddy checks compatible
schemas. Neither rejects solely on version. Exact-version native evidence remains separate
from compatibility checks and full desktop/continuation acceptance.

The 123 synthetic tests additionally cover package integrity and hostile paths, original
file preservation, frozen parent-prefix privacy, export beyond preview bounds, missing
files, duplicate imports, cancellation, ambiguous WorkBuddy accounts, unknown versions,
required-feature negotiation, partial-registration receipts and GUI selection semantics.
Headless rendered export/import dialogs were visually inspected. These tests are separate
from native diagnostics and never discover actual agent homes.

Codex native-history update: canonical paginated `Reasoning` and `DynamicToolCall` items
were read as `reasoning` and `dynamicToolCall` by the installed binary. Tool status was
completed with unknown success (`null`); all turns were closed. Production registration
checks item count, type, order and body against imported entries. Fresh-process list/read
and production capture/re-export checks passed. Four-way synthetic matrix tests require
native kinds and stable tool labels/bodies, and missing target capabilities reject the
whole package before restoring files. Revision `codex-native-history-v2` avoids reusing
older plain-text imports; the archive format remains v1.

User-envelope update, 2026-12-04: inspected WorkBuddy 5.11.3's installed persisted-text
decoder, then checked synthetic known wrappers, Markdown-escaped variants, attachments,
long context before preview clipping, quoted/unknown/incomplete markup and non-user text.
Old WorkBuddy packages imported through production C# into both targets; fresh Codex
native reads contained the actual user text without context wrappers. Reasoning/tool
items and closed turns remained intact. Tests verify archive/package bytes, coexistence
with earlier imports and corrected-import deduplication. The total suite now has 103 tests.

WorkBuddy compatibility-policy update, 2026-12-04: removed the exact-version write gate.
Synthetic fixtures exercise 5.11.3, hypothetical newer versions, missing/inaccessible
version metadata, compatible optional/defaulted/generated columns and incompatible
required columns/triggers. A suppressed workspace insert is detected by readback and
rolls back the new session/body. Version-independent tests do not certify those hypothetical
native builds. History conversion remains `workbuddy-native-tools-v3` and still preserves
typed reasoning/tools. The total suite now has 116 tests.

Codex compatibility-policy update, 2026-12-04: removed the exact-version whitelist.
Preflight initializes the installed app-server and lists threads in an isolated, empty
temporary home. Version detection is informational; unavailable programs, failed protocol
connections and cancellation retain their separate outcomes. Actual registration still
checks every native item's type/order/body and closed turn state. Synthetic tests include
new/unknown versions, unavailable version metadata, failed connections and cancellation.
The suite now has 123 tests. The installed `0.173.0-alpha.4.1` passed production imports
from Codex and WorkBuddy, re-export, and fresh-process native list/read checks with separate
reasoning and completed tool cards. WorkBuddy 5.11.3 native re-reads also still passed.
No developer history store was used for these writes; full desktop UI and continuation
remain outside this validation.

Reasoning update, same date and Windows/native version: the 5.11.3 reader returned
two synthetic turns with reasoning in each turn's assistant content as `type: reasoning`,
separate from final `type: text` replies. Fresh native reads of production C# Codex→WorkBuddy
and WorkBuddy→WorkBuddy imports each returned exactly one expected reasoning block,
no duplicate summary in normal text, intact answers and no pending tools. No model
continuation or full desktop visual acceptance is implied. Automated coverage also checks
turn/request/parent linkage, exclusion of encrypted source data, preservation through
re-export, old-receipt compatibility and reimport after a conversion revision changes.

Tool-card update, same date/native version: the native reader returned six terminal
`type: tool` blocks across three synthetic turns, including one without a final assistant
reply. After explicit imported turn closure all requests were completed, with zero pending
tools. Fresh native reads of production C# Codex→WorkBuddy and WorkBuddy→WorkBuddy
imports each verified the expected Unicode card title, original command text in rawOutput,
archive-only rawInput, separate reasoning and answer blocks, no duplicate tool text in
ordinary messages, closed requests and no pending calls. Automated tests cover repeated
source IDs, opaque failure/unknown text, parent/result pairing, no invented command
arguments, lossless re-export and upgrade from both older conversion revisions. This
certifies generic native history projection, not every specialized tool UI or continuation.

## dsh addition, 2026-12-04

Windows x64, installed DeepSeek Harness Desktop 0.2.2-rc.5, Session format v4,
JSONL/Zstandard backend and workspace JSON unit v2. The installed first-party
format catalog accepted synthetic typed histories. Production C# imports were
then checked in a fresh process using the actual JSONL persistence backend and
workspace registry, configured only against isolated synthetic stores. All six
expected sessions were returned by both native lists; every history had separate
reasoning, one correctly paired tool result, and closed steps/turns. No model was
called or historical tool executed. The first Zstandard frame contains only the
header, as required by native listing; a successful exit with zero results is not
counted as verification.

Production package/import/re-export checks passed dsh → Codex → dsh,
dsh → WorkBuddy → dsh, dsh → Antigravity → dsh and dsh → dsh, with matching
reasoning/tool kinds, original tool bodies/labels and selected artifact bytes.
Codex used its installed app-server for registration and native typed-history
verification. WorkBuddy 5.12.3's installed history reader separately confirmed
native reasoning, a completed archive-only tool card, no pending calls and no
duplicated tool text. Antigravity's installed native service reported 2.38.0 and
validated imported typed histories; this extends history-read evidence beyond the
2.35.2 check above, not the full GUI lifecycle certification.

The full synthetic suite passed **167 tests**, including all **16 migration
directions**. dsh-specific tests cover unknown app versions, unsupported storage
formats, closed-app requirements, archived/subagent selection, generation precedence,
legacy packed reasoning/text, failed-attempt reasoning, reused tool IDs, damaged
logs, complete capture beyond preview limits, attachment paths, cancellation,
identity collisions and concurrent registry changes. VS2022 MSBuild built the full
solution in Release with the .NET 8 baseline. Automated tests never read real agent
homes. During this initial adapter validation, the local dsh session inspected
manually contained only a header; no real conversation was used as a fixture or modified.

Compatibility is based on format/schema rather than an application-version gate.
Close Desktop and CLI before import; custom CLI processes cannot all be detected.
General historical-version support, non-JSONL/custom roots configured through
plugins, native macOS/Linux operation, full graphical presentation and model
continuation remain unverified. See [dsh adapter](adapters/dsh.md).

## dsh empty-reasoning correction, 2026-12-04

dsh can persist an empty reasoning block before its final answer. WorkBuddy's
preview projects such a block as a missing-summary notice, so strict import
read-back correctly rejected a text mismatch. dsh capture now omits only empty or
whitespace-only reasoning placeholders. Its source-owned import normalizer applies
the same correction to existing packages before fingerprinting. Original archives,
nonempty summaries and tool records remain intact; no WorkBuddy validation was relaxed.

All **177 synthetic tests** passed, including the **16-direction** migration matrix
and new regressions for empty/whitespace blocks, old dsh packages into all four
targets, preserved failed receipts, deduplication and re-export. VS2022 MSBuild
built the solution in Debug with no warnings or errors.

Separately, the user-reported archived record was manually reproduced in an ignored
isolated store: the old conversion failed at history item 23, and the corrected
import completed. WorkBuddy **5.12.3**'s installed first-party history reader
confirmed matching nonempty reasoning/tool bodies, the final answer, completed
turns and no pending tools. Reimport skipped the duplicate. Hash checks confirmed
the original recovery files and failed receipt were unchanged. No real conversation
data was added to automated tests or repository fixtures. GUI presentation and
model continuation were not exercised in this diagnostic.
