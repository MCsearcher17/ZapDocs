# ZapDocs v1 — architecture and team rules

ZapDocs is a Windows-only, fully offline document converter (C# / WPF, .NET 10).
v1 conversions: PDF → DOCX, DOCX (and legacy DOC) → PDF, DOCX (and DOC) → TXT.
One window with a drag-and-drop area, a batch queue, an output-folder picker, light/dark theme
that follows Windows, Turkish + English UI.

## Hard constraints

- Free tools only. Runtime dependencies: .NET 10 itself plus NuGet libraries embedded in the app
  (DocumentFormat.OpenXml 3.5.1, PdfPig 0.1.14, CommunityToolkit.Mvvm 8.4.0). Nothing else may be
  required to be installed. No LibreOffice, no Ghostscript, no cloud APIs, no network calls.
- Microsoft Word is an **optional** engine: when it is installed it is used (better fidelity),
  when it is not, the built-in engines do the job. Word is driven by **late-bound COM**
  (`Type.GetTypeFromProgID("Word.Application")` + `dynamic`) — no interop assembly / NuGet package.
- Target: `net10.0` (Core) and `net10.0-windows` (Converters, App, Tests). C# latest, nullable enabled,
  implicit usings enabled (see `Directory.Build.props`).

## Projects

| Project | Path | Depends on | Contains |
| --- | --- | --- | --- |
| ZapDocs.Core | src/ZapDocs.Core | – | `IConverter`, `IBatchAwareConverter`, `EngineKind`, `EnginePreference`, `Formats`, `ConversionException` + `ConversionErrorCode`, `ConverterRegistry`, `ConversionService`, `OutputPathResolver`, `Log` |
| ZapDocs.Converters | src/ZapDocs.Converters | Core, OpenXml, PdfPig | `ConverterCatalog`, `Word/*` (COM engines), `BuiltIn/*` (pure .NET engines) |
| ZapDocs.App | src/ZapDocs.App | Core, Converters, CommunityToolkit.Mvvm | WPF UI, settings, localization |
| ZapDocs.Tests | tests/ZapDocs.Tests | Core, Converters, xUnit | unit + integration tests |

## Converter contract (read src/ZapDocs.Core/IConverter.cs — it is authoritative)

- `ConvertAsync(input, output, progress, ct)` writes **exactly** `output` (already unique, folder exists).
- It must **not block the calling thread**: it is awaited from the WPF UI thread. CPU work goes into
  `Task.Run`, Word work onto its own STA thread.
- Throw `ConversionException(code, message)` for expected failures:
  `EncryptedPdf`, `ScannedPdfNeedsOcr` (PDF has pages but no extractable text), `FileLocked`
  (IOException sharing violation), `CorruptFile`, `EngineFailed`, `OutputWriteFailed`.
  Throw `OperationCanceledException` on cancellation (`ct.ThrowIfCancellationRequested()` between pages /
  paragraphs). Never leave a partial output file (write to `output + ".tmp"` then `File.Move(tmp, output, true)`,
  delete tmp on failure).
- Report progress 0..1 (e.g. per page).
- Log with `ZapDocs.Core.Log.Info/Warn/Error`.

## Engine classes (names are fixed — `ConverterCatalog.cs` constructs them with parameterless constructors)

| Class (namespace) | Engine | Inputs | Target | Priority |
| --- | --- | --- | --- | --- |
| `ZapDocs.Converters.Word.WordPdfToDocxConverter` | Word | .pdf | docx (.docx) | 100 |
| `ZapDocs.Converters.Word.WordDocxToPdfConverter` | Word | .docx, .doc | pdf (.pdf) | 100 |
| `ZapDocs.Converters.Word.WordDocToTxtConverter` | Word | .doc | txt (.txt) | 100 |
| `ZapDocs.Converters.BuiltIn.PdfToDocxConverter` | BuiltIn | .pdf | docx | 10 |
| `ZapDocs.Converters.BuiltIn.DocxToPdfConverter` | BuiltIn | .docx | pdf | 10 |
| `ZapDocs.Converters.BuiltIn.DocxToTxtConverter` | BuiltIn | .docx | txt | 10 |

`EngineName`: "Microsoft Word" for Word engines, "ZapDocs" for built-in ones.
Ids: `pdf-docx-word`, `docx-pdf-word`, `doc-txt-word`, `pdf-docx-builtin`, `docx-pdf-builtin`, `docx-txt-builtin`.

Legacy `.doc` can only be handled by Word. Without Word a `.doc` file fails with `NoEngineAvailable`
(the UI shows "This needs Microsoft Word").

## File ownership (each agent edits only its own files)

| Owner | Files |
| --- | --- |
| Lead | `Directory.Build.props`, `*.sln`, all `*.csproj`, `src/ZapDocs.Core/**`, `ConverterCatalog.cs`, `docs/ARCHITECTURE.md` |
| Word engine | `src/ZapDocs.Converters/Word/**` |
| DOCX engines | `src/ZapDocs.Converters/BuiltIn/Docx*.cs`, `src/ZapDocs.Converters/BuiltIn/Fonts/**` |
| PDF→DOCX engine | `src/ZapDocs.Converters/BuiltIn/PdfToDocx*.cs`, `src/ZapDocs.Converters/BuiltIn/Pdf*.cs` |
| UI | `src/ZapDocs.App/**` |
| Tests | `tests/ZapDocs.Tests/**` (except the .csproj) |
| Docs & scripts | `README.md`, `.gitignore`, `.editorconfig`, `scripts/**` |

If you need a change in a file you do not own, describe it in your final report instead of editing it.

## Working environment caveat

The build machine for agents has **no .NET SDK and no network**. Nobody can compile here. Write code that
compiles on the first try on Windows with the .NET 10 SDK: be conservative with APIs, double-check
namespaces, overloads, `using` directives, nullable annotations and library versions. When you are not
sure about a library API, use WebSearch/WebFetch to check the exact signature for that version, or choose
a simpler API you are sure about.
