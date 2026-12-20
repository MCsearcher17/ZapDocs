# PDF → DOCX fidelity (v1.0.1)

Findings from a real user document (a LaTeX course specification, 4 pages, NimbusRomNo9L fonts, vector
circuit diagrams) converted with the Word engine (Word PDF Reflow), and the rules every engine must follow.

## What went wrong in v1.0.0

| Item | Source PDF | Word output |
| --- | --- | --- |
| Body text | NimbusRomNo9L-Regu (Times clone) 10.9 pt | Calibri 11 pt |
| Title "Adjustable Linear DC Power Supply" | NimbusRomNo9L-Medi 17.2 pt **bold** | Calibri 17, not bold |
| Top line "MICROELECTRONIC CIRCUITS I \| …" | Medi 12 pt **bold** | Calibri 12, not bold |
| Section headings "1. Objective" … | Medi 14.3 pt **bold** | Heading 2, Calibri 14.5, not bold |
| Sub-headings "A.1 Route A …", "Design route and score factor" | Medi 12 pt **bold** | Heading 3, Calibri **11**, not bold |
| Inline labels "S1. Input:", "Analytical design.", table headers | Medi 10.9 pt **bold** | not bold — the whole DOCX has **0 bold runs** |
| Labels inside the circuit diagrams (146 text boxes) | NimbusRomNo9L 6.8–10 pt, some italic | Calibri 7–10 |
| Page header | NimbusRomNo9L 10 pt | Calibri 10 |
| "Mert ALTINTAŞ" | drawn as "S" + spacing cedilla "¸" (LaTeX OT1 `\c{S}`) | "ALTINTAS¸" |
| "230 V rms", "V_max = (N + 6) V", "0.65 V" | thin spaces (`\,`) drawn as gaps, no space char | "230Vrms", "Vmax =(N +6)V", "0.65V" |
| Subscripts (V_max, I_O R_S, f_route) | smaller glyphs, lowered | kept as `w:vertAlign` — correct, must stay |
| Circuit diagrams | vector paths | DrawingML shapes — correct, must stay |

Root cause of the lost bold: LaTeX Type 1 fonts have **no /FontWeight and no ForceBold flag**. The only bold
signals are the font name suffix `-Medi` (Medium, weight 500) and `/StemV` (140 for -Medi vs 85 for -Regu).
Word ignores both; the v1.0.0 built-in engine only looked for "Bold/Black/Heavy/Semibold" in the name.
Root cause of Calibri: NimbusRomNo9L is not installed on Windows, so Word substitutes its default font instead of
the metric-compatible Times New Roman.

## Rules (both engines)

1. Family mapping (subset tag "ABCDEF+" stripped, case-insensitive, also with spaces/hyphens removed):
   NimbusRomNo9L, NimbusRoman, Nimbus Roman No9 L, TeXGyreTermes, Times*, TimesNewRoman*, LiberationSerif,
   Tinos, FreeSerif, STIX*/XITS → **Times New Roman**; NimbusSanL, NimbusSans, TeXGyreHeros, Helvetica*, Arial*,
   LiberationSans, Arimo, FreeSans → **Arial**; NimbusMonL, NimbusMono, TeXGyreCursor, Courier*, LiberationMono,
   Cousine, FreeMono → **Courier New**; CMSY/CMEX/CMMI and *Math* fonts (symbols, math italic) → **Cambria Math**; CMR/CMBX/CMTI/LMRoman
   (Computer/Latin Modern text) → **Cambria Math** when the glyph is a digit/symbol inside a formula, otherwise the
   body family (LaTeX uses CMR for "=", "(", digits in math); Calibri, Cambria, Georgia, Garamond, Palatino → same name
   (Palatino → "Palatino Linotype", Book Antiqua stays); anything else installed under the same family name on
   Windows → that name; unknown → the family of the document body if serif/sans can be told from Flags (Serif bit)
   else "Times New Roman" for serif, "Arial" for sans.
2. Bold when any of: name contains Bold, Black, Heavy, Semibold, SemiBold, Demi, DemiBold, Medi, Medium, ExtraBold,
   UltraBold, "Bd" as a style token (e.g. "ArialBd", "Arial,Bold", "-Bd"); /FontWeight ≥ 500; Flags ForceBold;
   /StemV ≥ 120 for a text font whose name carries no weight word (StemV is a weak hint: it is ignored for
   symbol/math fonts and when the name says "Light", "Thin", "Book", "Regular", "Regu" or "Roman"; /FontWeight
   and ForceBold still make such a font bold).
3. Italic when name contains Italic, Ital, Oblique, Obl, Slanted, "It" as a style token ("-It", "BoldIt"), or
   /ItalicAngle ≠ 0 for a text font, or Flags Italic bit. CMMI (math italic) letters are italic, CMSY/CMEX are not.
4. Sizes: the rendered size (font size × text matrix scale), rounded to the nearest half point in Word.
   Sub-/superscript glyphs keep `w:vertAlign` and get the **size of the surrounding line text**, never their own
   smaller rendered size (Word shrinks vertAligned text itself — setting both makes them doubly small).
5. Split diacritics are merged: "S¸"/"¸S" → "Ş", "s¸" → "ş", "C¸" → "Ç", "c¸" → "ç", "g˘" → "ğ", "G˘" → "Ğ",
   "I˙" → "İ", "o¨"/"¨o" → "ö", "u¨" → "ü" (and the general NFC rule for any base + spacing accent).
6. A visible gap in the PDF between two glyphs on one line (≥ 0.15 em, includes LaTeX thin spaces) becomes a
   space in the DOCX when the DOCX has none there. Never insert a space inside a subscript/superscript run boundary
   ("V" + subscript "max") or between a digit and "%"/"°" when the PDF gap is < 0.15 em.
7. Things that are already right must stay right: drawings, text boxes positions, tables, vertAlign, math
   (`m:oMath`), fields (PAGE), hyperlinks, numbering, section/page setup.

## Word engine: DocxStyleRestorer

Runs after Word saves the DOCX, before the file is moved to the final path. Failure is never fatal: on any
exception the Word output is kept as it is and a warning is logged.

- Text sources: `word/document.xml`, all header/footer parts, footnotes/endnotes, and runs inside text boxes
  (`w:txbxContent`, in tables and in DrawingML groups). For `mc:AlternateContent` the `mc:Choice` content is
  aligned and the same run changes are applied to the matching runs of `mc:Fallback` (VML `v:textbox`), which hold
  the same text in the same order.
- Alignment: PDF glyph texts and DOCX run chars are compared without whitespace after NFKC + DiacriticComposer
  normalisation. Anchors are unique 8-char shingles found in both; the longest increasing chain of anchors is kept;
  the gaps between anchors are aligned with a bounded edit-distance DP. DOCX segments left unmatched (text boxes and
  headers that Word placed elsewhere) are searched again anywhere in the PDF stream. Headers/footers repeat on every
  page: match them against page 1 (then any page).
- Apply: per DOCX char take the PDF glyph style; split runs where the style changes; set `w:rFonts` ascii/hAnsi/cs
  (and remove `asciiTheme`/`hAnsiTheme`/`cstheme`, which otherwise win over the explicit name), `w:sz` + `w:szCs`,
  `w:b` + `w:bCs`, `w:i` + `w:iCs` written explicitly as on/off (`w:val="0"` when off, because the paragraph style
  — e.g. Heading 2 — may switch them on). Keep every other run property (color, vertAlign, caps, spacing, lang).
  Runs inside `m:oMath` are left alone.
- Styles: set Normal (and docDefaults) to the PDF body style so unmatched text matches the rest; set the heading
  styles Word used (Heading1/2/3, localized ids such as "Balk1") to the family of their paragraphs.
- Report: `DocxRestoreReport`, logged as Info. A match ratio below 0.6 means the restorer could not follow the
  document: it then changes nothing except diacritics and logs a warning.

## Built-in engine

Uses `PdfFontClassifier` for family/bold/italic, `DiacriticComposer` for text, keeps the real size of every run
(headings keep their PDF size and are still mapped to Heading 1–3 styles for navigation, with explicit run size and
bold), sets Normal to the PDF body style, and keeps subscripts/superscripts as `w:vertAlign`.

Layout (built-in engine):

- Tables: `PdfRulings` reads straight lines and thin boxes from the page paths. `PdfTableDetector` finds ruled grids
  (touching horizontal + vertical rulings, ≥ 70 % of lattice edges drawn, full top and bottom border; missing inner
  borders become `gridSpan` / `vMerge`), rule-only tables (≥ 2 horizontal rules of equal width with text gutters
  between them, booktabs) and borderless tables (≥ 3 rows, ≥ 3 columns of short texts with gutters ≥ 1.5 × size).
  A text row whose first column is empty continues the row above. Column alignment: right when the right edges line
  up, centred when the centres do.
- Diagrams: clusters of vector shapes (not only horizontal lines) with short labels inside; their labels become one
  paragraph per row with left tab stops and an exact line height.
- Running text: paragraphs in the top / bottom 12 % of the page repeated (digits ignored) on ≥ 40 % of the pages move
  to the DOCX header / footer; a number that grows with the page becomes a PAGE field.
- Page setup and paragraphs: margins, indents (hanging indents included), line spacing and paragraph spacing are
  measured from the PDF. Pages whose text reaches the bottom get no hard page break.

