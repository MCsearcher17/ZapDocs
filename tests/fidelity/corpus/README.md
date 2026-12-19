# Fidelity corpus

Put extra PDF or DOCX files here to add them to the fidelity regression gate, then run
`scripts\fidelity-gate.cmd --update` (or `dotnet tools/ZapDocs.Fidelity/bin/Release/net10.0-windows/ZapDocs.Fidelity.dll gate --update`)
and commit the new entries in `tests/fidelity/baseline.json` and `tests/fidelity/expected/`.

A file in this folder without a baseline entry makes CI fail, so nothing is measured by accident.
Only add documents that may be stored in the repository (no private or confidential content).
