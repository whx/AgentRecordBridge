# Fixture policy

Add synthetic records with a provenance manifest: agent version, storage fingerprint,
fixture intent and expected normalized result. No real conversations, account tokens,
company files or complete user databases belong in this directory.

`CodexReaderTests` constructs synthetic JSONL stores in isolated temporary folders.
The fixture provenance, modeled producer and supported shapes are documented in
`docs/adapters/codex.md`. UI tests use fake readers; test startup never discovers a
real user home. Native import and file-transfer fixtures are not implemented.

`WorkBuddyReaderTests` creates synthetic SQLite indices and JSONL bodies in temporary
folders, including live WAL writers and owned file-index references. Provenance and
supported shapes are in `docs/adapters/workbuddy.md`. No real WorkBuddy store is used
by the automated suite.

TransferTests generate synthetic ZIP packages, SQLite target indexes, frozen compressed
history chains, embedded attachment bytes and malformed packages at runtime. Native
clients are injected stubs; they do not invoke installed agents or access real home directories.
