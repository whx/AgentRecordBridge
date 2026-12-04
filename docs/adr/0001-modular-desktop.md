# ADR 0001 Modular desktop with a portable interchange format

Status: accepted for the initial skeleton. The runtime selection is superseded by
[ADR 0002](0002-vs2022-compatibility.md); the module boundaries remain accepted.

## Context

The application must move selected conversations and files between home and office
computers and across Codex, WorkBuddy and dsh. Community contributions should add
agents without creating a converter for each possible pair.

## Decision

Use .NET 10 and Avalonia, nine production projects and a UI-independent application
core. All adapters translate through a common record model. The `.agentpack` wire
format is independently versioned. Export works before a destination is chosen.
Use compiled-in adapter registration first; do not load arbitrary DLLs from bundles.

## Consequences

Each adapter can offer read support before write support. Format-specific fidelity
stays within that adapter, with explicit conversion reports. New semantics may
still require a reviewed domain or format change. Native imports require isolated
validation against concrete product versions. First-party unit tests alone cannot
establish that an imported record can continue in the target product.
