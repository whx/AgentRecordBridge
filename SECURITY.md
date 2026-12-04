# Security reporting and data handling

Do not put real conversations, attachments, API keys or complete databases into
public issues. Reproduce problems with synthetic inputs and sanitized diagnostics.
When the repository enables GitHub private vulnerability reporting, use that route
for security-sensitive details.

Startup discovery and preview do not mutate source stores. Explicit export reads
selected records and files; explicit import creates new native sessions. Credentials
and complete agent databases are not exported. Remote files are not fetched.
Preview text is displayed as plain text. Both targets import tools as closed native history
cards with archive-only metadata. WorkBuddy writes paired call/results; Codex writes
canonical completed items and paired, inert response-history entries. No tool is registered
or invoked from those entries; Codex never sends `turn/start` during import.
Neither path replays commands. Card completion means archive completion, not a claim that
the original command succeeded. Imported turns are explicitly closed to avoid pending history.

Packages are unencrypted ZIP containers. SHA-256 detects corruption, not authorship.
The reader checks all payloads before native writes and rejects unknown required
features, conflicting entries, paths outside the fixed content-addressed layout,
links and exceeded limits. Original content is data, never executed as commands,
SQL, plugins or import plans. Restored filenames have generated numeric prefixes,
so archived instruction/configuration files do not become active workspace settings.

Native imports use new IDs and new directories. Codex checks app-server connectivity in
an owned, empty temporary home using initialize/thread-list only; it never opens the real
profile during this check. Actual registration verifies native item types, order and body.
Neither target blocks solely on a different/unknown version number;
WorkBuddy uses schema/account checks and treats the installed version as informational.
WorkBuddy rejects missing fields, unwritable generated fields, required fields without
defaults and unknown triggers, while permitting compatible schema additions. Before commit,
its C# reader checks imported entry kinds/text and both index rows; failure rolls back the
new transaction and removes only the newly created body. This is not native UI verification.
Existing native records are not overwritten. Failure receipts distinguish completed
and pending registration; do not blindly retry a partially registered conversation.
Path/link checks are best effort against concurrent filesystem changes, not an OS
sandbox. Local Codex app-server registration uses the target's existing configuration;
no source configuration or credentials are activated. See [transfer limits](docs/transfer.md).
