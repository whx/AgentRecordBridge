# Packaging boundary

Implements the independently versioned `.agentpack` v1 format, ZIP validation,
streamed blob I/O and SHA-256 content addressing. It does not depend on native
storage schemas, concrete adapters or Avalonia.

`Wire/V1Wire.cs` owns the serialized DTOs and stable enum strings. Domain
`PackedRecord` and `PackageManifest` are in-memory models mapped explicitly at
the wire boundary. Changes to Domain must not implicitly change the format.
See [v1 protocol](../../docs/formats/agentpack-v1/README.md).

An opened package owns a temporary verified blob store and is disposable.
Native writes begin only after all manifest payloads and references validate.
Archive names are never used as extraction destinations.
