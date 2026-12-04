# Architecture

AgentRecordBridge is a modular desktop application. The source adapter reads a
record into a common model, Packaging persists it as a portable bundle, and the
target adapter plans and executes a version-aware native import.

## Dependency rules

| Project | Allowed internal dependencies |
| --- | --- |
| Domain | None |
| Abstractions | Domain |
| Application | Domain, Abstractions, Packaging |
| Packaging | Domain, Abstractions |
| Infrastructure | Domain, Abstractions |
| AdapterSupport | Domain |
| Adapters.Codex | Domain, Abstractions, AdapterSupport |
| Adapters.WorkBuddy | Domain, Abstractions, AdapterSupport |
| Adapters.Antigravity | Domain, Abstractions, AdapterSupport |
| Adapters.Dsh | Domain, Abstractions, AdapterSupport |
| Desktop | Application and the projects needed by its composition root |

Domain has no package dependencies or I/O. Adapters do not reference each other or
Desktop. Desktop feature code does not reference adapters or Infrastructure;
Composition wires those implementations. Application calls injected contracts.
Architecture tests enforce the project graph and the desktop feature boundary.

## Current implementation

`IAgentAdapter` exposes registration metadata. Readers opt into the separate
`IAgentRecordReader` contract. `AgentCatalog` validates IDs; `RecordBrowser` routes
read requests through those contracts without agent-name conditionals. Codex
implements automatic home detection, JSONL/Zstandard listing and bounded previews.
WorkBuddy uses its SQLite index and JSONL bodies. Antigravity scans SQLite/protobuf
stores and reads complete snapshots through an isolated first-party native service.
dsh reads JSONL/Zstandard generations and atomically registers new histories in the workspace JSON index.
AdapterSupport shares bounded streaming and file-reference classification; it
depends only on Domain and contains no agent-specific registration or UI. SQLite
schema knowledge stays inside WorkBuddy. Source capabilities control archive filtering.

`IRecordTransferAdapter` is the separate complete-capture and native-write contract.
`RecordTransferService` coordinates capture, local plans, restored file mappings, new
identities and durable receipts without source/target name conditionals. Packaging
implements v1 ZIP validation and content-addressed blobs; its dedicated `Wire/V1Wire`
DTOs isolate stable enum strings and property names from Domain changes. Infrastructure
remains an extension boundary. Display previews never serve as export snapshots.

All import adapters write a readable conversion, including same-agent imports.
Application preserves entry kinds through path mapping; each adapter selects a verified
native representation. Codex, WorkBuddy, Antigravity and dsh preserve reasoning summaries
as native reasoning items and tool display records as terminal generic history cards.
Every future target must declare its verified `NativeHistorySupport`; the default is
none. Before creating any restore directory or receipt, Application checks all package
entries against that declaration. Unsupported reasoning/tools reject the import instead
of silently becoming assistant messages. This applies to same-agent imports too.
Adapters must test preservation across import/re-export and validate closed native turns.
Their source text remains opaque; missing argument/output boundaries are not inferred.
Antigravity writes SQLite protobuf steps, annotations and both native summary indexes.
Its reader verifies the installed service's file-token-storage isolation before requests;
it never copies login state or calls model/tool execution methods. The offline target
guard prevents a running native service from overwriting the new summary cache. The
original cache bytes and unknown fields are retained. See [adapter details](../adapters/antigravity.md).
dsh writes native JSONL v4 events with typed reasoning and closed generic tool lifecycles.
Checksummed Zstandard header/body frames remain separate for native header-only listing.
The new session directory is published exclusively, then its validated workspace registry
is atomically replaced after a concurrent-change check. Existing record data is preserved.
The installed Desktop's package metadata reports format/version without executing vendor
code in the production application. See [dsh adapter details](../adapters/dsh.md).
Target conversion revisions are included in
deduplication and receipts so improved projections do not silently reuse old imports.
Original sources remain in the bundle and destination archive. Codex registers via
its installed app-server and verifies thread/read; WorkBuddy inserts a new JSONL
and transactional SQLite row. Codex checks app-server connectivity in an isolated home
before writing, then validates native history after registration. WorkBuddy checks schema
compatibility. Both report version evidence without an exact-version gate.
WorkBuddy validates the new history and index before committing. Its typed writer retains
the known format's capabilities; a compatible schema does not certify a new native UI version.
See [current behavior and recovery limits](../transfer.md).

`IRecordHistoryNormalizer` optionally lets the source adapter correct display projections in
older packages without requiring the source installation. Application invokes this pure
projection through the contract, before fingerprinting/path mapping; it does not branch on
agent names. WorkBuddy uses it for recognized user-context envelopes; dsh returns null
only for empty/whitespace reasoning placeholders. Nonempty summaries keep their type,
text and identity. Archive bytes and
`archive/record.json` retain the original package entries. Corrected display entries affect
deduplication so an earlier uncorrected import can coexist with a newly corrected one.

The real desktop lifetime triggers automatic initial scanning; constructors do no
filesystem work. Tests inject synthetic readers or temporary stores. Scan/read
cancellation plus request generations prevent stale results from replacing a new
selection. Large lists are displayed in batches, with explicit preview limits.

## Execution and remaining recovery work

Import follows validate → plan → stage → commit → verify. Plans are regenerated on
the destination machine. Filesystem and database changes use durable per-record
receipts, not a claimed cross-store atomic transaction. Automatic recovery/undo
remains future work.
Cancellation and recovery must preserve files changed after import.

Wire DTOs are owned by Packaging and versioned separately from in-memory domain
models. Unknown optional content is retained with provenance; unknown required
features prevent native writes. A portable package contains selected file bytes,
not dependencies on source-machine absolute paths.

## Scope

Built-in adapters are compiled with the application. Contributions arrive as PRs;
runtime third-party DLL loading, cloud sync and pairwise agent converters are out
of the initial architecture. UI accessibility, scaling and long-record paging are
required as the corresponding features are implemented.

See the [full design](design.zh-CN.md) and [architecture decisions](../adr/0001-modular-desktop.md).
