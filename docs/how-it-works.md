# How squalify works

> **Status (v1.1.x).** This page describes squalify 1.1.x. The descriptor schema v1 is frozen: `schemaVersion` is `1.1` (1.0 plus the Touchstone and key=value families), `schema/descriptor-v1.schema.json` describes exactly what the profiler writes, and `docs/descriptor.md` is normative and holds the versioning policy and the changelog. Built: the CLI and library shell, the descriptor model and canonical writer with its determinism kit, the byte pass, format choice, the generic text and binary profiles, the value classifier, the delimited-text profiler, field profiles, header-unit conventions, row classes, repeated blocks, fingerprints and detect-rule hints, and the values tier. Also built: sketches past the exact caps (HyperLogLog and Greenwald-Khanna), a character budget for shape masks, sketch precision scaled by the field count to nominally fit a memory allowance and published in `limits.sketches`, and memory accounting with a tested ceiling. Also built: the null-spelling bounds (`limits.nullSpellings`, with a count of the distinct dropped spellings) and prefix profiling (the byte limit with its cut at a whole line, the opt-in first-record ceiling, and `Profiler.ProfilePrefix`, which returns the descriptor with the exact prefix bytes from one read). Also built, from the schema 1.1 change: the Touchstone profiler (versions 1 and 2, with noise data) and the whole-file key=value/INI profiler, which add two families, `touchstone` and `keyValue`, to the delimited, text and binary ones, and the issues `incompleteBlock`, `nonMonotonicFrequency`, `portMismatch`, `duplicateKey` and `sectionsTruncated`. Still to come, as 1.x minor releases: the STDF profiler and the kind rule table (until then the kind is one of three interim labels, `binary`, `empty` or `text`); their source files are marked *(planned)*, and `docs/descriptor.md` lists the planned members and values. Parquet is not in v1: a Parquet file is profiled as binary with a `parquet` magic hint. The issues `invalidUtf8` and `invalidUnicode` also carry the line and the layout region of each invalid byte, and `encoding.invalidBytesTolerated` marks a charset kept despite stray bytes. The option `--layout-only` (`ProfileOptions.LayoutOnly`) computes only the encoding, dialect, layout, header names and row classes: it builds no field accumulators and no hints, and the descriptor says so with `layoutOnly: true` and null sections (section 13). When an architectural review or a slice changes how squalify works, this page and its diagrams are updated in the same change (see "Docs" in `AGENTS.md`).

squalify reads one data file and writes a **descriptor**: a JSON summary of what the file is and what is inside it. Other tools, such as DataBall, read the descriptor to decide how to handle the file. squalify never changes the file and never needs the network.

Each diagram shows one idea. Labels are in plain language, with the code name in small text. Source paths are relative to `src/squalify/`, so the CLI project is written `../squalify.Cli/`.

## 1. The pieces

The `squalify` command is a thin shell around the library. Each kind of file has its own profiler. The library uses only the .NET libraries; the command adds a command-line parser. The descriptor is the only thing that leaves the tool.

```mermaid
flowchart LR
    CLI["squalify command<br/><small>squalify.Cli</small>"] --> Lib
    Host["Your app"] --> Lib
    Lib["Profiler library<br/><small>Profiler.Profile, Profiler.ProfilePrefix</small>"] --> Profilers["Format profilers<br/><small>touchstone, keyValue, delimited, text, binary;<br/>stdf (planned)</small>"]
    Lib --> Out["Descriptor JSON"]
    Out --> Consumers["DataBall and other tools"]
```

*Source: `../squalify.Cli/CommandFactory.cs`, `../squalify.Cli/CliApp.cs`, `ToolInfo.cs`, `SqualifyException.cs`, `Descriptor/`, `Json/DescriptorWriter.cs`, `Profiler.cs`, `Formats/FormatRegistry.cs`, `Formats/GenericTextProfiler.cs`, `Formats/GenericBinaryProfiler.cs`, `Delimited/DelimitedProfiler.cs`, `Touchstone/TouchstoneProfiler.cs`, `KeyValue/KeyValueProfiler.cs`; the STDF profiler under `Formats/` (planned).* The CLI works today: `squalify --version` prints the tool version, and `squalify profile <file>` writes the descriptor to stdout, or to the `-o` file. The `touchstone`, `keyValue`, `delimited`, `text` and `binary` profilers exist so far, so every file is described as a Touchstone network, a key=value document, a delimited table, text, binary or empty; the STDF profiler in the diagram is planned. A directory is an error.

## 2. One profile run

Every file goes through the same steps. A step that reads the file reads all of it, start to end (the exceptions are the hint step, which re-reads only the first lines, up to the header, and a run with a byte limit, which reads only the start of the file: step 0 cuts it, and every step sees just that prefix; step 0 can also stop the run when the first line is over the ceiling; a library caller that also wants the prefix bytes uses `Profiler.ProfilePrefix`, see below), and keeps only bounded summaries in memory. The file can be far larger than RAM.

```mermaid
flowchart TD
    Z["0. Only with a byte limit:<br/>cut the prefix, or refuse<br/>a first line over the ceiling<br/><small>ScopeCut</small>"] -.-> A
    A["1. Byte pass: hash, encoding,<br/>text or binary, magic bytes<br/><small>ByteSniffer</small>"] --> B["2. Choose a format<br/><small>FormatRegistry</small>"]
    B --> C["3. Read the structure:<br/>regions, header, unit conventions, records<br/><small>IFormatProfiler, HeaderConventionParser</small>"]
    C --> D["4. Profile every field:<br/>types and statistics, and group the rows<br/><small>FieldAccumulator, RowClassAccumulator</small>"]
    D --> E["5. Summarize: fingerprints, hints,<br/>interim kind label<br/><small>Projection, HintBuilder, InterimKinds.For</small>"]
    E --> F["6. Check the values policy,<br/>then write canonical JSON<br/><small>ValuesPolicy.Verify, DescriptorWriter</small>"]
```

*Source: `Json/DescriptorWriter.cs`, `Profiler.cs`, `Sources/ScopeCut.cs`, `Sniff/ByteSniffer.cs`, `Formats/FormatRegistry.cs`, `Formats/IFormatProfiler.cs`, `Delimited/DelimitedProfiler.cs`, `Units/HeaderConventionParser.cs`; `Fields/FieldAccumulator.cs`, `Fields/RowClassAccumulator.cs`, `Delimited/DelimitedPass.cs`; `Fingerprint/Projection.cs`, `Hints/HintBuilder.cs`; `Descriptor/InterimKinds.cs`, `Descriptor/IssueCodes.cs`, `Descriptor/EvidenceStages.cs`; `Kind/` (planned).* Steps 3 to 5 are only partly built: the Touchstone, key=value, delimited, generic text and generic binary profiles make up step 3 for now (the delimited one also parses the header-unit conventions here, section 8), step 4 is built for delimited text, Touchstone and key=value files (they all feed the same field accumulators; section 3a), and step 5 builds the fingerprints and hints (section 7) but the kind label holds a fixed placeholder value until sq-15 lands (section 8). Row classes are built too (section 10). For delimited text, step 3 is two reads of the file: one while the format is chosen (the structure pass) and one when the delimited profiler has won; the hint step then makes a third, bounded read (`LineReader`) of the lines up to the header, to take the text of the header and preamble lines. A UTF-16 or UTF-32 file gets one more streaming read, right after the byte pass, that counts invalid units (section 12). A run with `--layout-only` skips the field half of step 4 and the hint step: see section 13. Issue codes and evidence stages each come from one place, `IssueCodes` and `EvidenceStages` (with the interim kind labels in `InterimKinds`); the evidence is sorted by stage in the order of `EvidenceStages.Order`, and a stage that is not in it is refused, not sorted last.

**Getting the prefix bytes too.** A byte-limited `Profiler.Profile` streams the source and opens it several times. `Profiler.ProfilePrefix` is the library call for a caller that needs the very same bytes for its own parser: it opens the source once and keeps what the passes read in one buffer, so each step reads from the buffer. The result holds the descriptor, the first `scope.bytesRead` bytes of the buffer and the scope, so the descriptor describes exactly the bytes returned. A first record over the ceiling is refused with a `SqualifyException` whose `Code` is `firstRecordTooLong` (`SqualifyErrorCodes`), the one failure of the library that has a code so far. The cut prefix can sniff with another code-unit layout than the window the cut was made in; `SniffResult.ForCut` then keeps the window's layout, so the prefix decodes in the charset that the descriptor reports. The cut contract is stated in full in the [user guide](user-guide.md#reading-only-a-prefix); this page does not restate it.

```mermaid
flowchart TD
    S["The file or stream<br/><small>IProfileSource</small>"] -->|"opened once"| B["One buffer of the bytes read so far<br/><small>BufferedSource</small>"]
    B --> C["Check the first line, find the cut<br/><small>ScopeCut</small>"]
    B --> P["Every pass, over the cut only<br/><small>ByteSniffer, format and field passes</small>"]
    C -->|"the cut"| K["Re-sniff the cut, keep the window's layout<br/><small>ScopeCut, then SniffResult.ForCut</small>"]
    K --> P
    C -->|"first record over the ceiling"| E["Refused, nothing profiled<br/><small>SqualifyException with Code firstRecordTooLong</small>"]
    P --> D["The descriptor"]
    B --> X["The cut bytes: the first scope.bytesRead<br/><small>ReadOnlyMemory</small>"]
    D --> R["Descriptor, prefix and scope together<br/><small>ProfiledPrefix</small>"]
    X --> R
```

*Source: `Profiler.cs` (`ProfilePrefix`), `ProfiledPrefix.cs`, `Sources/BufferedSource.cs`, `Sources/ScopeCut.cs`, `Sniff/SniffResult.cs`, `SqualifyException.cs`, `SqualifyErrorCodes.cs`.*

## 3. Choosing a format

Every profiler looks at the file and gives a score from 0 to 1. The highest score wins, and a tie goes to whichever profiler comes first in the registry list. Every score and its reason are kept in the descriptor's evidence, so you can see why a format was chosen. The text and binary profilers score from the byte-pass result alone. A delimited table cannot be recognized that way, so the delimited profiler is handed the file too and reads all of it while it scores (the structure pass of section 4); if it wins, it keeps what it found, so the file is not read again for the same work. The Touchstone profiler reads only the first lines (the option line, or `[Version]`, and the first line of numbers). The key=value profiler reads the whole file as lines, and a file that otherwise passes its checks also goes through the delimited scoring pass once, so that a table is never read as a document.

```mermaid
flowchart LR
    S["Byte-pass result and the file<br/><small>SniffResult, IProfileSource</small>"] --> P2["STDF (planned): FAR record at start → 1.0"]
    S --> P3["Touchstone: extension + option line → 0.9 (0.7 without the extension, when the first line is [Version] or an option line of 2+ recognised tokens, then numeric data)<br/><small>TouchstoneProfiler, reads only the head</small>"]
    S --> P4["Key=value document: 80 percent of the lines are key/value lines, and no table → 0.8<br/><small>KeyValueProfiler</small>"]
    S --> P5["Delimited table: whole-file structure pass → 0.3 + 0.4 × best delimiter score (0.5 for a header-only or one-column table)<br/><small>DelimitedProfiler</small>"]
    S --> P6["Plain text / other binary (a Parquet file included) → 0.1–0.2"]
    P2 & P3 & P4 & P5 & P6 --> W["Highest score wins<br/><small>ties: registry order</small>"]
    W --> Ev["All scores go to evidence"]
```

*Source: `Formats/FormatRegistry.cs`, `Formats/IFormatProfiler.cs`, `Delimited/DelimitedProfiler.cs`, `Formats/GenericTextProfiler.cs`, `Formats/GenericBinaryProfiler.cs`, `Touchstone/TouchstoneProfiler.cs`, `KeyValue/KeyValueProfiler.cs`; the STDF profiler is planned.* A file with no bytes is called empty before any profiler scores it. For files that are not empty, the evidence lists the score of each profiler that is registered, in registry order; today that is touchstone, keyValue, delimited, text and binary.

A profiler can also decline a file and say why. When the delimited profiler finds delimiter evidence but gives up, because no delimiter is good enough and at least one candidate was disqualified, it scores 0 and hands back an issue (`tooIrregular`) and its evidence. The registry passes these on even though the profiler lost, so the plain text profile describes the file and the descriptor still explains why it is not treated as a table.

```mermaid
flowchart TD
    D["Delimited profiler scores the file<br/><small>DelimitedProfiler.Score</small>"] --> V{"Is any delimiter good enough?<br/><small>DialectSelector</small>"}
    V -- "yes" --> Keep["Score 0.5 to 0.7, and keeps what it found<br/><small>FormatScore.State</small>"]
    V -- "no, but it is a header-only or one-column table" --> Deg["Score 0.5, and keeps what it found<br/><small>DegenerateShapes</small>"]
    V -- "no, but some were disqualified" --> Dec["Declines with score 0, an issue and evidence<br/><small>FormatScore.NotChosenIssues</small>"]
    V -- "no, none disqualified" --> Plain["Declines with score 0"]
    Dec --> T["Plain text profile wins; the issue is written<br/><small>FormatRegistry.Detect, Profiler</small>"]
    Plain --> T2["Plain text profile wins<br/><small>GenericTextProfiler</small>"]
```

*Source: `Delimited/DelimitedProfiler.cs`, `Delimited/DialectSelector.cs`, `Delimited/DegenerateShapes.cs`, `Formats/IFormatProfiler.cs`, `Formats/FormatRegistry.cs`, `Profiler.cs`.*

### 3a. Touchstone files and key=value documents

Two profilers read a file as lines and not as records, with one streaming line reader (`LineScan`, which hands each line with its number and byte offset to a callback).

```mermaid
flowchart TD
    L["Lines, one by one<br/><small>LineScan</small>"] --> T{"Which profiler won?"}
    T -- "touchstone" --> T1["Option line and keywords<br/><small>TouchstoneSyntax</small>"]
    T1 --> T2["Numbers of the data lines as one flat stream,<br/>cut into blocks of 1 + 2N² values<br/>(1 + N(N+1) for Lower/Upper)<br/><small>TouchstonePass</small>"]
    T2 --> T3["Whole blocks go to the field accumulators:<br/>freq, S11.mag, S11.ang, ...; noise.* for noise data<br/><small>FieldAccumulator</small>"]
    T --> T4["Regions: preamble, data, noise, footer<br/><small>TouchstoneRegions</small>"]
    T -- "keyValue" --> K1["Sections, keys and values per line<br/><small>KeyValueSyntax, KeyValuePass</small>"]
    K1 --> K2["Each value goes to the accumulator of its key:<br/>one field per different key<br/><small>FieldAccumulator</small>"]
    T3 & T4 & K2 --> D["Dialect, sections, table, issues, evidence"]
```

*Source: `Text/LineScan.cs`, `Touchstone/TouchstoneSyntax.cs`, `Touchstone/TouchstonePass.cs`, `Touchstone/TouchstoneRegions.cs`, `KeyValue/KeyValueSyntax.cs`, `KeyValue/KeyValuePass.cs`, `Fields/FieldAccumulator.cs`.* A Touchstone block is held until it is whole, so a file that ends in the middle of one leaves no half-counted field (the issue `incompleteBlock`). The synthesized fields of a Touchstone file are named by the order of the data: a Version 1 two-port file has `S21` before `S12`. A key=value document has a table of one field per key and one row per section, and its `sections` member lists the keys of each section (and, in the values tier, their values). Section names, keys and the Touchstone dialect are always included; comment text only as a stable-line regex with `--include-values`. The fingerprint projections of both families are in section 7, and their rules in [design.md](design.md#touchstone) and [descriptor.md](descriptor.md#touchstone).

## 4. Reading a delimited file

A lab CSV is often more than a header and rows. squalify splits the file into regions. It tries every common delimiter at the same time, in one pass over the whole file. It picks the delimiter that gives the longest steady run of rows with the same field count, and whose cells split cleanly. On tables padded with spaces, splitting on spaces looks almost as steady, so cleanliness decides.

```mermaid
flowchart TD
    F["The whole file, decoded once<br/><small>TextScanner</small>"] --> T["One reader per delimiter, side by side:<br/>comma, tab, semicolon, bar, spaces<br/><small>RecordTokenizer</small>"]
    T --> R["Field counts stored as runs<br/><small>FieldCountRle</small>"]
    R --> K["Score each delimiter:<br/>share of rows in the steady run<br/>× share of clean cells<br/><small>DialectSelector</small>"]
    K --> W["Best score wins, if it is good enough:<br/>at least 2 rows (6 for spaces) and a score of 0.5<br/><small>ties: tab beats spaces, then more fields, then fixed order</small>"]
    T -. "quote never closes, or<br/>count changes too often" .-> X["That delimiter is disqualified"]
```

*Source: `Delimited/TextScanner.cs`, `Delimited/RecordTokenizer.cs`, `Delimited/FieldCountRle.cs`, `Delimited/DialectSelector.cs`.* Quotes follow the usual CSV rule (a doubled quote is one quote, and a quoted cell may hold a comma or a line break). A closing quote may be followed by spaces before the comma or the line end, as in padded tables. A stray quote inside a quoted cell, with no comma or line end after it, is kept as plain text, because some instruments write quotes inside a quoted cell without doubling them. A cell counts as clean when it is quoted or contains none of the characters `,` `;` `|` other than its own delimiter, and, for those three delimiters, no tab inside the cell. Spaces never make a cell unclean, and a decimal comma such as `1,5` does not count, so a semicolon file with decimal commas is told apart from a comma file. A delimiter is only chosen when it is good enough: its steady run has at least 2 rows (6 for spaces) and its score is at least 0.5. When tab and spaces tie, tab wins.

Where the run begins matters as much as which delimiter wins. A row can start the run when the next five rows have the table's field count, and the window may step over up to two stragglers on the way: rows with two or more fields but the wrong count (counted as ragged rows), comment lines, and a one-field line once the header and three rows have come before it. A one-field line earlier than that, such as a `key=value` setting or a title above the table, is not a straggler: it ends the window, so lines like that stay in the preamble. The window ends at the last row of the right width, so a footer after it, of any length, never counts. This is why a short row among the first data rows no longer costs the table its header.

```mermaid
flowchart TD
    A["A row with the table's field count k<br/><small>DialectSelector.Evaluate</small>"] --> B["Read on until five rows have k fields<br/><small>DialectSelector.StartWindowHolds</small>"]
    B --> C{"A row with another field count?"}
    C -- "two or more fields, a comment,<br/>or a one-field line after the header and three rows" --> D["Step over it, at most twice<br/>(a ragged row is reported)"]
    C -- "after the last k row" --> G["The window ends: a footer never counts"]
    D --> B
    C -- "one field, earlier than that:<br/>key=value, title" --> E["The window fails:<br/>this row cannot start the run"]
    C -- "no, five found" --> F["The run starts at this row"]
```

*Source: `Delimited/DialectSelector.cs`, `Delimited/FieldCountRle.cs`, `Delimited/RecordTokenizer.cs` (it flags comment lines in pass 1).*

A long key/value preamble can outnumber a short table, and then the modal count is 2 and the table is read as two columns. The preamble rule (sq-88) takes the table's width instead, when every line above the table is a two-field line whose first field ends in a colon, and the table it gives is viable on its own (a score of 0.5 with the preamble left out). Otherwise the modal reading stands. When the preamble has about as many lines as the table has rows, the modal count can already be the table's width while the preamble lines in the score pull it below 0.5. The same rule then leaves them out (sq-90). A table that is good enough with its preamble counted keeps its score.

```mermaid
flowchart TD
    M["The modal field count is 2, or it is the width of<br/>the wider run and that reading is not viable<br/><small>DialectSelector.Evaluate</small>"] --> Q{"Is every line above the first wider run<br/>a two-field line whose first field ends in a colon?<br/><small>FieldCountRun.ColonKeyRecords</small>"}
    Q -- "no" --> Keep["k stays the modal count, full denominator"]
    Q -- "yes, but the wider run is narrower than 3,<br/>has fewer than 2 records or its window fails" --> Keep
    Q -- "yes, and the wider run is 3 or more fields,<br/>has 2 or more records and its window holds" --> V{"Is that table viable?<br/>at least 2 records (6 for spaces) and a score of 0.5<br/><small>DialectSelector.ScoreRun</small>"}
    V -- "no" --> Keep
    V -- "yes" --> Take["k is the wider run's width; the lines above it<br/>are the preamble and leave the score's denominator<br/><small>DialectSelector.FindPreambleRule</small>"]
```

*Source: `Delimited/DialectSelector.cs`, `Delimited/FieldCountRle.cs`, `Delimited/RecordTokenizer.cs` (it sets the colon fact of each record's first field in pass 1).*

Two tiny shapes get a second chance when no delimiter is good enough, because they are still tables. A file whose only multi-field line is its last line is a table with a header and no rows, when that line sits within the first 1,000 lines, only blank, comment or `key=value` lines come before it, and every cell reads like a single-word column name (filled, different, not a number, short, and no spaces unless quoted): `Time,Vcc(V),Icc` qualifies, `Hello, world` does not. squalify reports zero rows, every field `empty`, and the issue `noDataRows`. A file where no delimiter occurs at all is a one-column table when its first line is a header that the values below disagree with, such as a text header over numbers, and the delimiter is then written as `none`. A column of plain text, a log or prose does not qualify, so it stays text. The evidence lists both shapes and says why the other was declined.

```mermaid
flowchart TD
    N["No delimiter is good enough"] --> H["Only the last line has several fields, within the first 1,000 lines,<br/>after a blank, comment or key=value preamble,<br/>and each cell is a single-word name?<br/><small>DegenerateShapes.TryHeaderOnly</small>"]
    H -- "yes" --> HO["Table with a header and no rows<br/>issue noDataRows"]
    H -- "no" --> C["One field in every line, and the first line is a header<br/>that the values below disagree with?<br/><small>DegenerateShapes.TrySingleColumn</small>"]
    C -- "yes" --> OC["One-column table, delimiter none"]
    C -- "no" --> T["Plain text profile"]
```

*Source: `Delimited/DegenerateShapes.cs`, `Delimited/DialectSelector.cs`.*

The header is not always the first row of that run. Some exports put rows of limits, units or line numbers above the header, lined up with its columns. squalify scores the first rows of the run and picks the one that looks most like names over typed data. The rows above it become **annotation** rows: their labels are kept, their cells are opt-in.

```mermaid
flowchart TD
    S["First 1,000 rows of the steady run<br/><small>DelimitedPass</small>"] --> C["Every row is a header candidate<br/><small>HeaderDetector</small>"]
    C --> E["Only rows with names filled and different, that disagree<br/>with a typed column below, can win<br/><small>HeaderDetector.Evaluate</small>"]
    E --> Sc["Score = filled × not numbers × different<br/>× (0.5 + 0.5 × contrast)<br/><small>HeaderDetector.Evaluate</small>"]
    Sc --> H["Best score wins<br/>a tie goes to the earlier row<br/><small>HeaderDetector.Detect</small>"]
    H --> A["Rows above it:<br/>annotation rows<br/><small>DelimitedPass</small>"]
    H --> U["Row below it is a units row when every non-empty cell disagrees with its column type,<br/>is at most 16 characters and sits in a column that is not text<br/><small>HeaderDetector.IsUnitsRow; empty cells do not count</small>"]
```

*Source: `Delimited/DelimitedPass.cs`, `Delimited/HeaderDetector.cs`.* The contrast is the share of typed columns (columns that are not text) that the candidate disagrees with, so a row of units scores below the header that sits under it. A header with a blank or repeated name is still taken when nothing else qualifies, with an issue. A table made only of text takes its first row as the header and says so in the evidence. A first data row that is all `NULL` is never taken for a units row, so the interleaved separator rows of an ATE export do no harm. A comment line (`#`, `!`, `//`) is free text: it is never a header, an annotation row or a label, wherever it sits. The evidence lists the eligible candidates and the winner, and one summary line that counts the rest by reason.

With the dialect and header known, the file falls into regions, each with line and byte ranges. Regions tile the file: a blank line belongs to the region before it.

```mermaid
flowchart TD
    R1["Preamble: Lot=A12, Temp=25, comments<br/><small>keys always kept, values opt-in</small>"] --> RA["Annotation rows (optional): limits, units<br/><small>labels kept, cells opt-in</small>"]
    RA --> R2["Header row: Freq(MHz), Pout(dBm), …<br/><small>best-scoring candidate</small>"]
    R2 --> R3["Units row (optional): MHz, dBm<br/><small>text opt-in</small>"]
    R3 --> R4["Data rows (none in a header-only table)<br/><small>the steady run of k fields</small>"]
    R4 --> R5["Footer (optional)"]
    R4 -. "a new header and table follow" .-> R6["Next block: its own preamble, header and data<br/><small>block region; see below</small>"]
```

*Source: `Delimited/DelimitedPass.cs`, `Delimited/LineClassifier.cs`, `Delimited/DialectSelector.cs`, `Delimited/HeaderDetector.cs`, `Descriptor/Layout.cs`.*

Lab exports often repeat a header and a table per site, temperature or sweep. A **block** is one such header and table. The field-count runs from the structure pass show where a later run of at least 5 rows with the table's field count follows rows with another field count, and squalify takes that run for a new block in one of two cases. Either one of its first 5 rows is **exactly the first block's header**, which works whatever the types are (a table of only text too), and the rows before it become the block's annotation. Or its first row is a header: names filled and different, and its values disagree with at least half of the typed columns below it, with a note, a `key=value` line or a one-field line before it (a short two-field row does not count). Otherwise the odd rows are ragged rows of one table, so one bad row cannot split a table. The rows between the last row of a block and the next header are the next block's preamble, not ragged rows. While a run is being decided its rows are held, a bounded number of them, and are then either processed as the table's own rows or turned into the new block.

```mermaid
flowchart TD
    Runs["Field counts as runs, from the structure pass<br/><small>FieldCountRle</small>"] --> Cand["Candidates: a later run of 5 or more rows<br/>after rows with another field count<br/><small>BlockDetector.Candidates</small>"]
    Cand --> Held["Rows of the gap and the first 100 of the run are held<br/><small>DelimitedPass, PendingBlock</small>"]
    Held --> Q{"Does one of the first 5 rows repeat the first header exactly?<br/>Or is the first row a header that disagrees<br/>with half the typed columns, after a note or key=value line?<br/><small>DelimitedPass.ResolvePending, HeaderDetector.OpensWithHeader</small>"}
    Q -- "no" --> Rag["The odd rows are ragged rows of one table<br/><small>raggedRows</small>"]
    Q -- "yes" --> Blk["A new block: the held rows before the header are its preamble<br/>and annotation<br/><small>block region, dialect.blocks</small>"]
    Blk --> Same{"Same header text as the first block?<br/><small>DelimitedPass.StartBlock</small>"}
    Same -- "yes" --> Agg["Rows join the same fields and row classes,<br/>with no switch counted at the boundary<br/><small>RowClassAccumulator.Break</small>"]
    Same -- "no" --> Het["This and later blocks are not profiled;<br/>their header lines are listed<br/><small>heterogeneousBlocks</small>"]
```

*Source: `Delimited/BlockDetector.cs`, `Delimited/DelimitedPass.cs`, `Delimited/HeaderDetector.cs`, `Delimited/FieldCountRle.cs`, `Fields/RowClassAccumulator.cs`.* The file is read once, so aggregation stops at the first block whose header differs from the first block's: the leading blocks with the same header are one table, and the block with another header and the blocks after it are not profiled, but their regions are still in the layout. The same stop applies after 1,000 blocks (the issue `blocksTruncated`). Blocks that are only separated by blank lines, with the header repeated inside one run of rows, are not recognised. With more than one block, `layout.regions` holds a `block` region per block, each with its own regions inside, and `dialect.blocks` is the count. A block region has only its index, its lines and its regions: squalify does not name a block, so a consumer reads the file for that. The fingerprint says that there are several blocks, never how many, so 3 blocks and 5 give the same hash.

squalify also reports how the table is padded (fixed line length or not) and whether numbers use a decimal comma. It describes a fixed-width table but still reads every row through the tokenizer. Every data row is read a second time and handed to the field accumulators, one per column, so the descriptor says what each field holds; section 5 shows what they keep. (With `--layout-only` no accumulator is made: the row only gives the row classes their empty-or-not mask, section 13.)

## 5. Profiling one field

Each value is classified on its own: empty, true/false, whole number, decimal number, date, time or text. A field's type is the narrowest type that fits **every** non-empty value. Empty markers such as `NA`, `NA.` or `-` come from a fixed, versioned list that is never learned from the data, and the classifier says which marker it matched, so a consumer can decide which markers it treats as empty. The descriptor counts the markers by their entry in that list, so `NULL`, `Null` and `null` are all counted as `null`.

Dates never assume a locale. `6/5/2026` could be June 5 or May 6, so squalify reports both possible orders and marks the field ambiguous. It then leaves out the date range and whether the dates rise or fall, because both would assume one order. The same goes for the clock: a time with `AM` or `PM` is a 12-hour time, and a two-digit year such as `6/5/26` stays text, because squalify would have to guess the century.

The classifier looks at one value at a time and takes the first test that fits, in this order. Two flags ride along: *leading zero* only on whole and decimal numbers, and *looks like a decimal comma* on a decimal number or text. It also hands on what it parsed (the number, or the date and time parts), so nothing parses the text a second time. It only reads the value and the file's decimal separator, so it gives the same answer on every machine and in every language setting.

```mermaid
flowchart TD
    V["One value, trimmed of tabs, line breaks, spaces and no-break spaces<br/><small>ValueClassifier.Trim, ValueClassifier.Classify</small>"] --> N{"In the empty list?<br/>NA, NA., N/A, null, NaN, -, blank<br/><small>ValueClassifier.NullVocabulary</small>"}
    N -- "yes" --> Nn["Empty, and which marker matched<br/><small>ValueClass.NullToken</small>"]
    N -- "no" --> B{"true, false, yes, no?"}
    B -- "yes" --> Bb["Boolean"]
    B -- "no" --> Num{"A number?<br/><small>decimal separator from the file</small>"}
    Num -- "whole" --> I["Whole number<br/><small>flag: leading zero</small>"]
    Num -- "decimal" --> F["Decimal number<br/><small>flags: leading zero, looks like a decimal comma</small>"]
    Num -- "no" --> D{"A date, a date and time,<br/>or a time?"}
    D -- "yes" --> Dd["Date or time, with every possible field order and the clock<br/><small>DateOrders</small>"]
    D -- "no" --> S["Text<br/><small>flag: looks like a decimal comma<br/>(for example 1,5 when the separator is a point)</small>"]
```

*Source: `Values/ValueClassifier.cs`, `Values/DateOrders.cs`, `Values/ValueClass.cs`.*

Every column has its own **field accumulator**. It receives the column's values in file order, in one pass, and keeps only bounded summaries, so a file can be far larger than memory. The delimited reader feeds it the text of each cell; other formats will feed it typed values through the same class, so the statistics match whatever the format.

```mermaid
flowchart TD
    V["One cell, as written"] --> C["Trim and classify<br/><small>FieldAccumulator.AddText, ValueClassifier.Classify</small>"]
    C -- "empty marker" --> N["Count the marker<br/><small>nullTokens, by entry in the empty list</small>"]
    N --> Sp["Count the exact spelling too, untrimmed<br/><small>FieldAccumulator.AddNullSpelling</small>"]
    C -- "a value" --> U["Count its vote and join the field's type<br/><small>TypeLattice.Join</small>"]
    U --> A["Every value: length, shape mask, flags,<br/>distinct count, same-as-the-first, repeats<br/><small>FieldAccumulator.AddValue</small>"]
    U --> Nu["Numbers: min, max, mean, spread,<br/>rising or falling, quantiles<br/><small>FieldAccumulator.AddNumeric,<br/>FieldAccumulator.BuildNumeric</small>"]
    U --> Te["Dates and times: possible orders, clock,<br/>range, rising or falling,<br/>quantiles<br/><small>FieldAccumulator.AddTemporalValue,<br/>FieldAccumulator.BuildTemporal</small>"]
```

*Source: `Fields/FieldAccumulator.cs`, `Fields/TypeLattice.cs`, `Fields/TemporalMath.cs`, `Fields/RowClassAccumulator.cs`, `Fields/SpellingCounter.cs` (the spelling bounds and the remembered hashes), `Delimited/DelimitedPass.cs` (the hook is `DelimitedPass.ProcessData`).*

A field's type is the join of what its values vote for. Whole numbers join with decimal numbers, a date joins with a date and time, and any other mix is text. A value that is empty does not vote.

The spelling of an empty marker is counted too (`nullSpellings`), exactly as written and not trimmed, so `NULL`, `Null` and ` NULL ` stay apart for a reader with its own idea of what is empty. Every empty marker is counted, in every row; the separator rows get a second, table-level count (see section 10). The count is bounded (a field keeps at most 64 distinct spellings of at most 256 characters, and counts the rest in `nullSpellingsOther`, plus how many different spellings those were in `nullSpellingsOtherDistinct`, exactly up to 64 and marked `nullSpellingsOtherDistinctCapped` beyond that), and the descriptor publishes the bounds in `limits.nullSpellings`, so a reader never has to hard-code them. A reader can tell one very long spelling from many different ones, and a column is single-spelled when its kept spellings plus the different dropped ones come to one.

```mermaid
flowchart LR
    E["No value yet<br/><small>empty</small>"] --> Bo["true / false<br/><small>bool</small>"]
    E --> I["Whole number<br/><small>int</small>"] --> Fl["Decimal number<br/><small>float</small>"]
    E --> Da["Date<br/><small>date</small>"] --> Dt["Date and time<br/><small>datetime</small>"]
    E --> Ti["Time<br/><small>time</small>"]
    Bo -. "any other mix" .-> St["Text<br/><small>string</small>"]
    Fl -. "any other mix" .-> St
    Dt -. "any other mix" .-> St
    Ti -. "any other mix" .-> St
```

*Source: `Fields/TypeLattice.cs` (the join is `TypeLattice.Join`).*

Dates are the one place where the type can depend on more than the votes. Each date allows some field orders, and the field keeps the orders that every one of its dates allows. The votes are still reported as they were counted.

```mermaid
flowchart TD
    D["Each date allows some orders<br/><small>6/5/2026: day-month or month-day</small>"] --> I["The field keeps the orders every date allows<br/><small>FieldAccumulator, DateOrders</small>"]
    I --> One{"How many are left?"}
    One -- "one" --> Ok["Range, rising or falling, and quantiles are written"]
    One -- "several" --> Amb["Ambiguous: range, rising or falling<br/>and quantiles are left out"]
    One -- "none" --> Str["The field becomes text, and the evidence says why<br/><small>type / dateOrderConflict</small>"]
```

*Source: `Fields/FieldAccumulator.cs`, `Values/DateOrders.cs`, `Fields/TemporalMath.cs`.*

Every value of a field is also reduced to a **shape mask**: `9` for a digit, `A` for an upper-case letter, `a` for a lower-case letter, punctuation and spaces kept as they are, and `?` for anything that is not plain ASCII (and for curly braces, which the run counts use). A run of two or more is written with a count, so `Lot-A12` is `Aa{2}-A9{2}`. The masks show how a field is written without showing what is in it. A field keeps at most 64 masks, and at most its share of a global budget of mask text, and counts the rest as `other`. File names use the same masks.

Some facts about a field are cheap to keep exactly, and some are not. Counts, the minimum and maximum, the mean and the spread take constant memory. The distinct count and the quantiles need the values themselves, so they are exact only up to a cap (10,000 distinct values and 100,000 values per field). A global budget keeps wide files bounded: each field gets the smaller of its cap and its share of the budget, so a file of 2,000 columns gets 5,000 quantile values and 1,000 distinct values per column, and `limits` in the descriptor records the caps in effect. The budget also covers the text of the shape masks, because a few adversarial values could otherwise make 2,000 columns hold hundreds of megabytes of masks.

Past a cap a **sketch** takes over: a small, fixed-size summary that answers the same question with a known error, and the descriptor says so (`approximate: true`, with `relativeStdError` for a distinct count and `rankError` for quantiles). The distinct count becomes a HyperLogLog estimate, whose typical error is about 0.8 percent (1.4 percent at worst). The quantiles become a Greenwald-Khanna summary, whose rank error is at most 0.1 percent of the number of values. At that precision a field holds about 16 KiB for the distinct count and 28 to 35 KB for the quantiles, and a wide table would pay that for every column. So the sketches get a budget of their own, 64 MiB, separate from the 64 MiB of read-buffer headroom in the memory ceiling described below: from a table of 548 columns on, every column gets coarser sketches, by a fixed rule of the number of columns, so that all of them together nominally stay within it (columns with few distinct values can hold more than their nominal share; that is counted in the memory estimate). A table of 2,000 columns gets a distinct count with a typical error of 1.6 percent and quantiles within 0.4 percent of the rank, and the descriptor records both (`limits.sketches`, which every descriptor carries, and `relativeStdError` and `rankError` in every column). When the cap is crossed, the values already held are poured into the sketch in file order and freed. Both sketches use no randomness: HyperLogLog hashes with squalify's own xxHash64 and gives the same answer for the same set of values in any order, and Greenwald-Khanna depends only on the values and their order, so the descriptor is still the same on every machine.

```mermaid
flowchart TD
    B["Global budget: 10,000,000 quantile values, 2,000,000 distinct values<br/>and 16,000,000 characters of shape masks<br/><small>Limits.Budget</small>"] --> P["Per field: the smaller of the cap and the budget<br/>divided by the number of fields<br/><small>MemoryBudget.Effective</small>"]
    F["Number of fields in the table"] --> P
    F --> Q["Sketch precision: the finest level whose sketches,<br/>for every field, nominally fit the sketch budget of 64 MiB<br/><small>MemoryBudget.SketchPrecision</small><br/>written to limits.sketches"]
    P --> X{"More values than the cap?"}
    X -- "no" --> Exact["Exact distinct count and quantiles<br/><small>no approximate mark</small>"]
    X -- "yes" --> Move["Pour the values held so far into a sketch, in file order, and free them<br/><small>FieldAccumulator.AddDistinct,<br/>FieldAccumulator.StartNumericSketch</small>"]
    Move --> Hll["Distinct count: HyperLogLog, 16 KiB, error about 0.8% (1.4% at worst)<br/>at the full precision, coarser for a wide table<br/><small>HyperLogLog</small>"]
    Move --> Gk["Quantiles: Greenwald-Khanna, error at most 0.1% of the values<br/>at the full precision, coarser for a wide table<br/><small>GreenwaldKhanna</small>"]
    Q --> Hll
    Q --> Gk
    Hll --> Ap["Marked approximate, with the error<br/>(min, max, mean and spread are not affected)<br/><small>approximate, relativeStdError, rankError</small>"]
    Gk --> Ap
```

*Source: `Fields/MemoryBudget.cs`, `Fields/ProfileLimits.cs`, `Fields/FieldAccumulator.cs`, `Descriptor/Options.cs`, `Sketches/HyperLogLog.cs`, `Sketches/GreenwaldKhanna.cs`.*

Dates need one more step. A date written `3/4/2026` has not yet been read as day-month or month-day, and the two readings put the same dates in a different order. So when the cap is crossed, the field starts one summary for each reading that is still possible, over the date as read that way. When a later date rules a reading out, that summary is dropped, and the one that is left gives the quantiles.

```mermaid
flowchart TD
    V["Dates held so far, as parsed parts<br/><small>FieldAccumulator.AddTemporalValue</small>"] --> C{"More dates than the cap?"}
    C -- "no" --> E["Read them under the field's order and sort<br/>Exact quantiles"]
    C -- "yes" --> S["One summary for each order still possible<br/>(two while day-month and month-day both fit), fed in file order<br/><small>FieldAccumulator.StartTemporalSketches</small>"]
    S --> N["Each later date goes to every summary still possible<br/><small>FieldAccumulator.AddToSketches</small>"]
    N --> R{"Does a date rule a reading out?"}
    R -- "yes" --> D["Drop that summary"] --> N
    R -- "no" --> W["The field's final order picks the summary<br/>that is written<br/><small>FieldAccumulator.BuildTemporal</small>"]
```

*Source: `Fields/FieldAccumulator.cs`, `Fields/TemporalMath.cs`, `Sketches/GreenwaldKhanna.cs`.*

Memory is also **accounted for**, so that a leak shows up in a test. Every field accumulator can estimate how many bytes it holds (the exact-value buffers, the distinct set, the shape masks, the top values, the null spellings with the remembered hashes of the dropped ones, the sketches). While the file streams, the delimited pass adds these up every 1,024 rows, together with the row classes and the header sample, and keeps the peak. The ceiling is that peak plus a fixed 64 MiB for the read buffers and some headroom. The runtime itself is not budgeted: a test measures how much the process grows over a baseline, which is the peak of the same process after it profiled a small file. Two tests (and the 1 GiB runs of the throughput benchmark described in CONTRIBUTING.md) profile a generated stream in a fresh process with the default runtime settings and check that the growth never exceeds the ceiling: one on a 256 MB stream and one on a 4 GB stream, both run by hand, because the process growth depends on how much freed memory the runtime keeps, which varies by OS (on a Windows CI runner it once grew 89 MB). A third test, which runs in the normal test run, forces a collection at sampled points and checks that the live heap stays close to the estimate. The ceiling is only a check, and squalify never stops or slows down because of it. It covers the streaming profile; the prefix buffer that `Profiler.ProfilePrefix` keeps (at most the byte limit plus the overshoot) is separate and is not part of this estimate.

```mermaid
flowchart TD
    A["Each field accumulator estimates the bytes it holds<br/><small>FieldAccumulator.EstimatedBytes</small>"] --> Sum["The pass adds them up every 1,024 rows,<br/>with row classes and the header sample, and keeps the peak<br/><small>DelimitedPass.EstimatedBytes, MemoryTrace</small>"]
    Sum --> Ce["Ceiling = peak estimate + 64 MiB for read buffers and headroom<br/><small>MemoryBudget.CeilingBytes</small>"]
    Base["Baseline: the peak of the same process<br/>after profiling a small file<br/><small>MemoryProbe</small>"] --> T
    Ce --> T{"Test: did the process grow over its baseline<br/>by more than the ceiling?<br/><small>MemoryBoundTests</small>"}
    T -- "no" --> Ok["The accounting holds"]
    T -- "yes" --> Leak["Something holds memory the accounting does not know about"]
```

*Source: `Fields/MemoryBudget.cs`, `Fields/MemoryTrace.cs`, `Fields/FieldAccumulator.cs`, `Fields/SpellingCounter.cs`, `Fields/ChunkedBuffer.cs`, `Delimited/DelimitedPass.cs`; `../../tests/squalify.Tests/MemoryBoundTests.cs`.*

## 6. What is always included, and what needs `--include-values`

By default a descriptor describes the **shape** of the data and its statistics, not its contents. Literal text from the file appears only when you ask for it: all of it with `--include-values`, or only named keys and columns with `--include-values-for <name>` (repeatable). A name is matched whole, ignoring ASCII upper and lower case, against preamble keys, annotation labels, key=value keys and column names, and it opens every one of that name: `--include-values-for lot` opens a preamble key `Lot` and a column `LOT` together. A name that matches nothing is reported as the issue `includeValuesForUnmatched`, so a typo is not silent.

A column with one value for the whole file, such as a serial number, is a special case. Its range would just be that value, so its statistics are opt-in too: the descriptor leaves them out and says `statsWithheld: "constant"`, but still reports the column's length, shapes and distinct count. A column that has one value and otherwise only empty markers counts as one-value, and for numbers and dates "one value" means the same number or date however it is written, so `1`, `1.0` and `01` are one value.

```mermaid
flowchart LR
    subgraph always["Always included"]
        direction TB
        A1["Header names, preamble keys,<br/>section names and keys,<br/>STDF test names (planned)"]
        A2["Types, counts, shapes"]
        A3["Number and date ranges,<br/>means, quantiles<br/><small>not for one-value columns</small>"]
        A4["Units parsed from header names"]
        A1 ~~~ A2 ~~~ A3 ~~~ A4
    end
    subgraph optin["Only with --include-values<br/>(or --include-values-for, for the names given)"]
        direction TB
        O1["Values of preamble key=value lines<br/>and of key=value documents"]
        O2["Ten most common values and their counts,<br/>text min/max<br/><small>TopK</small>"]
        O3["Units-row and annotation cells,<br/>comment text"]
        O4["Statistics of one-value columns"]
        O1 ~~~ O2 ~~~ O3 ~~~ O4
    end
    always ~~~ optin
```

*Source: `Descriptor/Options.cs` (`ProfileOptions`), `ValuesPolicy.cs` (the list of value-bearing members), `Fields/FieldAccumulator.cs` (the one-value-column rule, top values, text min/max), `Fields/TopK.cs`.*

The most common values are exact while a column has at most 10,000 distinct values (fewer in a very wide file). Past that, a fixed set of 1,000 counters takes over, the output says `approximate: true`, and `maxError` says by how much a listed count can be too high.

Two checks keep values out. Before a profiler keeps a value (a preamble value, an annotation cell, a units cell, a column's common values), it asks the policy whether that key, label or column is opted in, so a value that may not be written is never held in memory. Then, before the writer writes anything, it checks the finished descriptor against the same list, and a value that slipped through stops the run as a bug rather than reaching the file.

```mermaid
flowchart TD
    L["List of value-bearing members<br/><small>ValuesPolicy</small>"] --> G["Is this key, label or column<br/>opted in?<br/><small>ValuesGate</small>"]
    O["The options<br/><small>--include-values, --include-values-for</small>"] --> G
    G --> C["Profilers keep a value only if it is<br/><small>DelimitedPass, FieldAccumulator</small>"]
    C --> D["Descriptor"]
    D --> W["Writer checks every value-bearing member<br/>against the list, and stops on a leak<br/><small>ValuesPolicy.Verify</small>"]
    L --> W
    W --> J["JSON"]
```

*Source: `ValuesPolicy.cs` (`ValuesPolicy`, `ValuesGate`, `Verify`), `Delimited/DelimitedPass.cs`, `Fields/FieldAccumulator.cs`, `Json/DescriptorWriter.cs`.*

## 7. Fingerprints and hints

squalify hashes a stripped-down copy of the descriptor that contains no data values. Two files of the same type therefore get the same fingerprint, even when their data differs. There are four fingerprints at different levels of strictness (a layout-only run has no `typed`, because it types no field; section 13). `structure` uses no column names at all, so it survives a changed column set. `layout` adds the column names (upper and lower case count as the same) and the preamble keys, `typed` adds the column types, and `names` keeps only the sorted set of names, so it survives reordered columns.

A matching fingerprint does not prove two files are the same kind of file. Many unrelated CSVs share one `structure`, and files whose columns change per run get a new `layout` each time. A column that is empty in one file and filled in another changes `typed` only, so a consumer treats `empty` as matching any type and `int` as inside `float`. Consumers combine fingerprints with names and hints.

```mermaid
flowchart LR
    D["Descriptor parts:<br/>format, layout, table"] --> P["Value-free projection<br/><small>Projection</small>"]
    P --> S["structure<br/><small>format, dialect, region kinds;<br/>no names</small>"]
    P --> L["layout<br/><small>format, delimiter, regions,<br/>preamble keys, header convention,<br/>column names</small>"]
    P --> T["typed<br/><small>layout + column types</small>"]
    P --> N["names<br/><small>sorted column names only</small>"]
```

*Source: `Fingerprint/Projection.cs`.*

Names are compared with upper-case ASCII letters folded to lower case and nothing else, never with the system's Unicode tables, so the hashes are the same on every machine. A name with a control character or a replacement character (a stray byte that could not be read as text) would differ from file to file, so it is left out and reported as an issue instead of making every sibling file unique.

```mermaid
flowchart TD
    N["One header name or preamble key"] --> Q{"Has a control character<br/>or a replacement character?<br/><small>Projection.IsExcluded</small>"}
    Q -- "yes" --> X["Left out: column shows as #index,<br/>key is dropped, issue is counted<br/><small>nameExcludedFromFingerprint</small>"]
    Q -- "no" --> F["Fold A to Z to lower case<br/><small>Ordinal.AsciiFold</small>"]
    F --> K["Goes into layout, typed and names<br/><small>fields, preambleKeys</small>"]
```

*Source: `Fingerprint/Projection.cs`, `Fingerprint/DelimitedFingerprint.cs`, `Determinism/Ordinal.cs`.*

Each kind of file adds its own part to the projection through one small interface. Delimited text adds its dialect and preamble keys (for a file with several blocks, those of the first block, plus the fact that there are several), a Touchstone file its version, port count, parameter, data format, matrix format and whether it has noise data, and a key=value document its separator, its section names and its keys. The STDF family will add its own when its profiler arrives.

```mermaid
flowchart TD
    P["Projection<br/><small>Projection</small>"] --> R["Find the family's contributor<br/><small>FingerprintContributors.For</small>"]
    R --> DC["Delimited: dialect,<br/>preamble keys and line kind<br/><small>DelimitedFingerprint</small>"]
    R --> TC["Touchstone: version, ports, parameter,<br/>format, matrix, noise<br/><small>TouchstoneFingerprint</small>"]
    R --> KC["Key=value: separator, section names and keys<br/><small>KeyValueFingerprint</small>"]
    R -. "later slice" .-> OC["STDF<br/><small>(planned)</small>"]
    DC --> M["Members written right after the family name<br/><small>FingerprintContribution</small>"]
    TC --> M
    KC --> M
    OC -.-> M
    M --> H["Hash of the compact JSON text<br/><small>SHA-256</small>"]
```

*Source: `Fingerprint/IFingerprintContributor.cs`, `Fingerprint/DelimitedFingerprint.cs`, `Fingerprint/TouchstoneFingerprint.cs`, `Fingerprint/KeyValueFingerprint.cs`. The STDF contributor is (planned).*

The **hints** are facts a consumer can turn into match rules: the extension, the named magic bytes with their offset, the header names, the first five names, the columns that had no empty values outside blank separator rows, the delimiter, and the file-name shape. The most useful are the **stable lines**: a regex for the header line, a looser one for just its first five names, and one for each `key=value` line in the preamble. Each regex is built from the real text of the line, so it matches the file as written, including quotes and padding. A comment or free-text line is data, so its regex is written only with `--include-values`, and a line with a stray unreadable byte or a control character gets no regex.

The regexes use a very small part of the regex language, so the same text works in .NET and in other engines. squalify checks every regex against its own line under two engines (the .NET default and its stricter ECMAScript mode) and keeps only the ones that match under both.

```mermaid
flowchart TD
    L["Header and preamble lines<br/>noted while reading<br/><small>DelimitedPass</small>"] --> R["Read those physical lines again<br/>from the file as written<br/><small>LineReader</small>"]
    R --> E["Escape the text, add anchors<br/><small>PortableRegex</small>"]
    E --> C{"Matches its own line<br/>in both engines?<br/><small>PortableRegex.MatchesBoth</small>"}
    C -- "yes" --> K["Kept, sorted by line, then regex<br/><small>hints.stableLines</small>"]
    C -- "no" --> D["Left out"]
```

*Source: `Delimited/DelimitedPass.cs` (`ReadStableLines`), `Text/LineReader.cs`, `Hints/PortableRegex.cs`, `Hints/HintBuilder.cs`.*

## 8. Header-unit conventions and the kind label

Lab exports carry units in many custom ways: `I_Total(A)`, `Pout[dBm]`, `VCC_V`, a units row under the header, or not at all. squalify reports which way each column name does it, and which way the file does it most. It reads the header names only, never the values, so the result is always included in the descriptor.

Each header name is tried against a short list, in this order, and the first match wins. The patterns and the unit table follow DataBall's header parser, so a consumer can map the conventions directly. The one addition is the bracket form, and digits alone in brackets (`Trace[0]`) are an array index, not a unit.

```mermaid
flowchart TD
    N["One header name, trimmed<br/><small>HeaderConventionParser.Parse</small>"] --> P{"Ends with (text) after a name?<br/>Pout(dBm)"}
    P -- "yes" --> Pp["Paren convention: base name + unit text<br/><small>nameParenUnit</small>"]
    P -- "no" --> B{"Ends with [text] after a name,<br/>text not only digits?<br/>Pout[dBm]"}
    B -- "yes" --> Bb["Bracket convention<br/><small>nameBracketUnit</small>"]
    B -- "no" --> U{"Last _ is followed by a unit<br/>from the fixed table?<br/>VCC_V"}
    U -- "yes" --> Uu["Underscore convention<br/><small>nameUnderscoreUnit, UnitTable.IsKnown</small>"]
    U -- "no" --> Nn["Plain name, no unit<br/><small>none</small>"]
    Pp -.-> Fl["Unit text not in the table:<br/>flag unknownUnit, as in Date(date)<br/><small>NameParts.UnknownUnit</small>"]
    Bb -.-> Fl
```

*Source: `Units/HeaderConventionParser.cs`, `Units/UnitTable.cs`.* The parenthesis and bracket forms accept any unit text and flag the ones the table does not know, so `RowID(id)` is split into the base `RowID` and the unit `id`, with the flag. The underscore form needs a known unit, so `I_Total` stays a plain name. The table is fixed and versioned (`limits.unitTable`): V, A, W, Hz, s, Ohm, F, H, dB, dBm, dBc, %, C, K and the angle units `°` and `deg`, with the SI prefixes f to G on the first eight. Matching is case-sensitive, except for a short list of spelled-out aliases such as `ohm` and `degC`. When the file has a units row, every name without a unit of its own gets the convention `unitsRow`, but only when its units cell has a value; the units text itself is a value and stays opt-in.

The file then gets one summary: how many names use each convention, and the most common one. A tie goes to the earlier convention in the list above, with `none` last, so a file with as many unit names as plain names counts as using the unit convention. A table with no header has no names, so it gets no convention.

```mermaid
flowchart LR
    A["Every header name<br/><small>DelimitedPass.Build</small>"] --> C["Count names per convention<br/><small>HeaderConventionParser.Analyze</small>"]
    C --> D["Most common wins;<br/>a tie goes to the earlier convention<br/><small>nameParenUnit first, none last</small>"]
    D --> L["layout.headerConvention:<br/>dominant, share, counts<br/><small>HeaderConventionInfo</small>"]
    D --> H["hints.headerConvention<br/><small>Hints</small>"]
    D --> E["Evidence: one score per convention<br/><small>stage unit</small>"]
```

*Source: `Units/HeaderConventionParser.cs`, `Delimited/DelimitedPass.cs`, `Hints/HintBuilder.cs`.*

A second rule set, the **kind label**, is still planned: today `Profiler` writes only an interim label from the byte-pass class, `empty` (`K12`), `binary` (`K11`) or `text` (`K09`). The rule set will read the finished descriptor (never the file) and suggest a generic label such as `labSweepTable`, `stdfTestLog` or `touchstoneNetwork`. The first rule in a fixed, ordered list that matches wins, and every rule's result is kept as evidence.

```mermaid
flowchart LR
    D["Finished descriptor<br/><small>including headerConvention</small>"] --> K["Ordered kind rules<br/><small>KindRules</small>"]
    K --> L["kind: labSweepTable<br/><small>+ evidence per rule</small>"]
```

*Source: `Kind/` (planned).*

## 9. Why the output never changes

The same file, options and squalify version always give the same descriptor, byte for byte, on Windows, macOS and Linux, within one .NET runtime major version. (The one runtime-dependent detail is how the JSON writer escapes characters that the runtime's Unicode tables leave unassigned, so a new runtime major can change those bytes; consumers pin the package and the runtime. The fingerprint hashes do not depend on the runtime.) Five guardrails make that true.

```mermaid
flowchart LR
    G1["No time, paths or machine info<br/>in the output"] --> Same
    G2["One thread, input order;<br/>everything sorted before writing<br/><small>Ordinal, CountMap</small>"] --> Same
    G3["Fixed JSON writer: key order,<br/>LF newlines, number format<br/><small>DescriptorWriter, CanonicalNumber</small>"] --> Same
    G4["Platform-independent math and hashing<br/><small>DetMath, XxHash64</small>"] --> Same
    G5["Golden files compared<br/>on all three OSes<br/><small>Golden</small>"] --> Same
    Same["Byte-identical descriptor<br/><small>within one .NET runtime major</small>"]
```

*Source: `Determinism/Ordinal.cs`, `Determinism/DetMath.cs`, `Determinism/XxHash64.cs`, `Descriptor/CountMap.cs`, `Json/DescriptorWriter.cs`, `Json/CanonicalNumber.cs`; `../../tests/squalify.Tests/Golden.cs`.*

Sketches are part of this guarantee: the sketches' hashes, their registers and their summaries use only integers and the same additions, multiplications and divisions, and a golden test pins their output on all three systems.

Logarithms are the one place where platforms can disagree: the system math library may differ by one bit between operating systems. squalify therefore computes them itself, from additions, multiplications and divisions only, which every CPU rounds identically. A reference table made with an arbitrary-precision tool pins the result bit for bit. Hashing uses squalify's own copy of xxHash64, checked against published test vectors.

## 10. Row classes

Row classes are for delimited tables only: a Touchstone or key=value table has none (`table.rowClasses` is left out). Some exports mix several kinds of row in one table: measurement rows, setup rows, error rows and empty separator rows, switching kind on almost every line. Regions cannot describe that, because a region is one stretch of lines. squalify groups the data rows by which columns are filled in, and reports each group, how often the kind switches, and how many rows are completely empty. Column null counts are also given without the empty rows, so separators do not look like missing measurements.

```mermaid
flowchart TD
    R["Each data row, in file order<br/><small>DelimitedPass.ProcessData</small>"] --> M["Mark which columns are empty<br/><small>null mask, one array reused</small>"]
    M --> N["Name the group from its filled columns<br/><small>XxHash64, rc:...; a different name from the row before is a switch, counted in transitions</small>"]
    N --> K{"One of the first<br/>64 groups?"}
    K -- "yes" --> C["Count it: rows, first and last line<br/><small>RowClass.Count, FirstLine, LastLine</small>"]
    K -- "no" --> T["Only count it as truncated<br/><small>truncated</small>"]
    M -. "every column empty" .-> E["Also count an empty row, leave it out of each column's<br/>null count outside separators, and note how its cells are<br/>spelled (all alike, or mixed; at most 64 spellings of at most 256 characters,<br/>the rest counted as other, and how many different ones)<br/><small>allNullRows, nullsExcludingAllNullRows,<br/>allNullRowSpellings, allNullRowSpellingsOther,<br/>allNullRowSpellingsOtherDistinct</small>"]
```

*Source: `Fields/RowClassAccumulator.cs`, `Fields/SpellingCounter.cs`, `Delimited/DelimitedPass.cs`, `Descriptor/Table.cs`.*

A group's name is a hash of the numbers of its filled columns, and nothing else: not the line, not the order of the rows, not the file. The same kind of row therefore gets the same name wherever it sits, as long as the column order is the same. An empty row is a group too (with no columns), and it is also counted on its own, so a consumer can take the rows of the table minus the empty ones. Rows with the wrong number of columns belong to no group. The note of how the cells of an empty row are spelled is bounded like the one per column: the table keeps at most 64 distinct spellings of at most 256 characters, counts the empty rows of any other spelling in `allNullRowSpellingsOther`, and says in `allNullRowSpellingsOtherDistinct` how many different spellings those were (exactly up to 64; `allNullRowSpellingsOtherDistinctCapped` appears when there were more). When a file has several blocks with the same header, a block boundary is never counted as a switch. Memory stays bounded: 64 groups are kept with exact counts, and the rows of any later group are only counted.

## 11. Writing the descriptor

The finished descriptor is a tree of plain model objects. The writer turns it into bytes in one fixed way: it writes each object's keys in the order the schema document lists, and it never sorts, because the model already holds every list and map in order. Inside the field profiles it leaves out what carries nothing (most members that are null, a flags group of zeros, an `approximate` that is false, an empty `nullSpellings`, a `nullSpellingsOther` of 0, a `nullSpellingsOtherDistinct` of 0 and a `nullSpellingsOtherDistinctCapped` that is false; the table's `allNullRowSpellings` members, including `allNullRowSpellingsOtherDistinct`, are always written, as the other row-class members are, except `allNullRowSpellingsOtherDistinctCapped`, which is written only when it is true); a few members that consumers read, such as `name`, `rawName`, `nameParts`, `nullTokens`, `constant` and `statsWithheld`, stay as null), and a layout pass then puts every small object or list (120 characters or fewer) on one line, so a wide table stays compact. Numbers and text go through fixed rules, so the same model gives the same bytes on every machine, within one .NET runtime major version (the runtime decides how characters that its Unicode tables leave unassigned are escaped).

```mermaid
flowchart TD
    M["Descriptor model:<br/>lists and maps already sorted<br/><small>Descriptor, CountMap</small>"] --> W["Write every object<br/>in the documented key order<br/><small>DescriptorWriter</small>"]
    W --> N["Numbers: shortest round-trip form,<br/>-0 as 0, NaN and Infinity as strings<br/><small>CanonicalNumber</small>"]
    W --> T["Text and layout: UTF-8, no BOM,<br/>LF newlines, 2-space indent,<br/>small objects on one line,<br/>one trailing LF<br/><small>CompactLayout</small>"]
    N --> B["Descriptor bytes"]
    T --> B
    B -. "tests compare with" .-> G["Golden file<br/><small>Golden</small>"]
```

*Source: `Descriptor/`, `Json/DescriptorWriter.cs`, `Json/CompactLayout.cs`, `Json/CanonicalNumber.cs`; `../../tests/squalify.Tests/Golden.cs`.* The key order is part of the schema: see [descriptor.md](descriptor.md#canonical-form). The schema file `schema/descriptor-v1.schema.json` (a closed subset of JSON Schema 2020-12) describes the same shapes; the tests validate every golden against it, check its members against the tables in `descriptor.md`, and check its enum values against the code and lists in the tests, so that the document, the schema and the writer cannot drift apart.

## 12. Text, binary or empty?

The byte pass counts every byte of the file once and then applies seven rules, in order. The first rule that fits decides. With a byte limit, the window's layout rule of section 2 applies. A file is never rejected: odd bytes are counted, and invalid UTF-8 in ascii or utf-8 text is also reported as an issue (`invalidUtf8`), and `encoding.invalidBytesTolerated` says that the label was kept despite those bytes. Invalid UTF-16 or UTF-32 (a lone surrogate, a stray last byte, an impossible UTF-32 value) is found by a second look at those files, counted in the same invalid-bytes number and reported as `invalidUnicode`; there is no allowance for it, because the byte order mark or the NUL pattern already fixed the encoding. A few stray invalid bytes in an otherwise plain text file do not change its encoding, because a single bad byte in a large log should not turn it into "Latin-1" or "binary"; the allowance is at most 8 per file and at most 1 per 64 KiB. Both issues say where the first invalid bytes are: once the layout is known, each byte offset gets the line it is on and the name of the layout region that holds it (preamble, annotation, header, units, data, footer, or `unknown` for a file that is not a table), so a consumer that accepts a stray byte in a preamble but not in the data can tell without rereading the file.

```mermaid
flowchart TD
    S["Count every byte<br/><small>ByteSniffer</small>"] --> R1["1. No bytes?"]
    R1 --> R2["2. Known magic<br/>such as gzip?"]
    R2 --> R3["3. UTF-16/32<br/>byte order mark?"]
    R3 --> R4["4. NULs in a<br/>UTF-16 pattern?"]
    R4 --> R5["5. Other NULs, or over<br/>5% control bytes?"]
    R5 --> R6["6 and 7. Plain text<br/><small>SniffResult</small>"]
    R1 -. "yes" .-> E["empty"]
    R2 -. "yes" .-> B["binary<br/><small>magic named, not unpacked</small>"]
    R5 -. "yes" .-> B
    R3 -. "yes" .-> T16["text: UTF-16 or UTF-32"]
    R4 -. "yes" .-> T16
    T16 -. "second read" .-> V["Count invalid units into invalidBytes<br/>and the invalidUnicode issue<br/><small>InvalidUnicodeScanner, TextDecoder</small>"]
    R6 --> T["text: ascii, utf-8 or latin-1"]
    T16 -. "with a byte limit" .-> K["With a byte limit: the window's layout<br/><small>SniffResult.ForCut</small>"]
    T -. "with a byte limit" .-> K
    V -. "once the layout is known" .-> L["Name the line and layout region<br/>of each invalid byte<br/><small>InvalidByteLocator</small>"]
    T -. "ascii or utf-8 with<br/>tolerated invalid bytes" .-> L
```

*Source: `Sniff/ByteSniffer.cs`, `Sniff/SniffResult.cs`, `Sniff/MagicTable.cs`, `Text/InvalidUnicodeScanner.cs`, `Text/TextDecoder.cs`, `Text/InvalidByteLocator.cs`, `Profiler.cs`.* The exact thresholds and the magic table are in [descriptor.md](descriptor.md#encoding).

## 13. The layout-only profile

Row classes exist for delimited tables only. A Touchstone or key=value file keeps its dialect, regions, sections and field names in a layout-only profile, and has no row classes to compute.

A consumer that only classifies a file reads the encoding, the dialect, the layout regions, the header names and the row classes, and nothing a field's values give. With `--layout-only` squalify does that part of the work and leaves the rest out. The byte pass, the choice of format, the regions, the header and units rows, the header conventions, the blocks and the padding are the same steps, and they read the sampled rows, not the field accumulators, so they give the same answer as a full profile. What changes is the pass over the data rows: no field accumulator is made, so nothing is typed, counted, sketched or shaped, and each cell only gets one check, is it an empty marker, because the row classes group rows by which fields are empty. The check is the first test of the classifier in section 5, so the row classes are the same as a full profile's.

```mermaid
flowchart TD
    O["The option<br/><small>--layout-only, ProfileOptions.LayoutOnly</small>"] --> P["Same byte pass, format choice, regions,<br/>header, blocks and padding<br/><small>ByteSniffer, DelimitedProfiler, HeaderDetector</small>"]
    P --> R["Every data row: is each cell an empty marker?<br/>Group the rows by the answer<br/><small>ValueClassifier.IsNull, RowClassAccumulator</small>"]
    P -. "not made" .-> A["Field accumulators, sketches, hints<br/>and the typed fingerprint<br/><small>FieldAccumulator, HintBuilder, Projection</small>"]
    R --> D["Descriptor with layoutOnly: true,<br/>hints and fingerprint.typed null,<br/>fields that hold only names<br/><small>DescriptorWriter</small>"]
```

*Source: `Descriptor/Options.cs`, `Delimited/DelimitedPass.cs`, `Values/ValueClassifier.cs`, `Fingerprint/Projection.cs`, `Profiler.cs`, `Json/DescriptorWriter.cs`, `../squalify.Cli/CommandFactory.cs`.* The descriptor marks what it left out, so a reader can tell "not computed" from "empty": `layoutOnly` is `true`, `hints` and `fingerprint.typed` are `null`, each field holds only its index and names, and there is no `type` evidence. Every issue is kept, because none comes from a field's values. Before it writes, the writer checks that the shape agrees with the flag (`DescriptorWriter.CheckShape`: a layout-only descriptor must hold no hints, typed fingerprint, type evidence or field statistic, and a full one must hold them) and writes the reduced field shape for a layout-only table; a contradiction is refused, so the bytes and the model cannot disagree. The header sample, the first 1,000 rows, is still held (the header decision needs it), so on a wide table most of the memory stays; the saving is the accumulators, and it grows with the rows. The members that are left out are listed in [descriptor.md](descriptor.md#layout-only-profile).
