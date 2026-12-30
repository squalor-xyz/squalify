// SPDX-License-Identifier: Apache-2.0
namespace squalor.squalify;

/// <summary>What pass 1 learned about one delimiter candidate.</summary>
internal sealed record CandidateResult
{
    /// <summary>The candidate.</summary>
    public required DelimiterKind Kind { get; init; }

    /// <summary>Why the candidate was disqualified, or none.</summary>
    public Disqualification Disqualified { get; init; }

    /// <summary>The line of the disqualification.</summary>
    public long DisqualifiedLine { get; init; }

    /// <summary>The modal field count among records with at least two fields (1 when there are none), or the width of the table under the preamble rule (sq-88).</summary>
    public int K { get; init; } = 1;

    /// <summary>True when a data run was found.</summary>
    public bool HasRun { get; init; }

    /// <summary>Records in the run that have <see cref="K"/> fields.</summary>
    public long InRun { get; init; }

    /// <summary>Non-blank records in the file, less the preamble of the preamble rule (sq-88).</summary>
    public long Total { get; init; }

    /// <summary>The clean share of the run's tokens.</summary>
    public double Clean { get; init; } = 1.0;

    /// <summary>The candidate's score: records in the run with k fields over non-blank records (less the preamble, under the preamble rule, sq-88), times the clean share.</summary>
    public double Score { get; init; }

    /// <summary>The line where the run starts.</summary>
    public long RunFirstLine { get; init; }

    /// <summary>The byte offset where the run starts.</summary>
    public long RunFirstByte { get; init; }

    /// <summary>The line where the run ends.</summary>
    public long RunLastLine { get; init; }

    /// <summary>The number of literal quotes the candidate saw.</summary>
    public long LiteralQuotes { get; init; }

    /// <summary>The number of quoted fields the candidate opened.</summary>
    public long QuotedFields { get; init; }

    /// <summary>The evidence reason, a fixed template with value-free numbers.</summary>
    public required string Reason { get; init; }

    /// <summary>True when the candidate may be chosen: its run has at least two records (six for whitespace runs) and its score is at least 0.5.</summary>
    public bool Viable { get; init; }

    /// <summary>True when the only record with two or more fields is the last record, a single physical line, and every other record has one field (a possible header-only table; the cells are checked later).</summary>
    public bool LooksHeaderOnly { get; init; }

    /// <summary>True when every record has one field and there are at least <see cref="DegenerateShapes.MinSingleColumnRecords"/> of them (a possible one-column table; the first line is checked later).</summary>
    public bool LooksSingleColumn { get; init; }

    /// <summary>The degenerate shape under which this candidate was claimed, or <see cref="DegenerateShape.None"/>.</summary>
    public DegenerateShape Shape { get; init; }
}

/// <summary>The outcome of choosing the delimiter.</summary>
internal sealed class DialectSelection
{
    /// <summary>Every candidate, in candidate order.</summary>
    public required IReadOnlyList<CandidateResult> Candidates { get; init; }

    /// <summary>The chosen candidate, or null when no candidate is viable.</summary>
    public CandidateResult? Best { get; init; }

    /// <summary>The evidence entry (stage <c>dialect</c>, topic <c>delimiter</c>).</summary>
    public required Evidence Evidence { get; init; }

    /// <summary>The <c>tooIrregular</c> issue when no candidate is viable and at least one was disqualified; otherwise null.</summary>
    public Issue? TooIrregular { get; init; }

    /// <summary>The profiler score: 0.3 plus 0.4 times the best candidate's score, or 0 when there is none.</summary>
    public double ProfilerScore { get; init; }

    /// <summary>The evidence entry (stage <c>dialect</c>, topic <c>shape</c>) of a claimed degenerate table, or null.</summary>
    public Evidence? ShapeEvidence { get; init; }

    /// <summary>The reason of the format score of a claimed degenerate table, or null.</summary>
    public string? ShapeReason { get; init; }
}

/// <summary>
/// Chooses the delimiter from the pass-1 tally of every candidate. For each candidate, k is the modal field count among
/// records with at least two fields (a tie goes to the larger k); the data run starts at the first record that has k
/// fields and has min(5, remaining) further records with k fields in its window, where up to
/// <see cref="RunStartRaggedTolerance"/> records with another field count are skipped (ragged records, comment lines and, inside a table, a stray one-field line; records after the last one with k fields
/// are the footer and never count; see <c>StartWindowHolds</c>); the run ends at the last record with k fields. The score is the share of
/// non-blank records that are in the run with k fields, times the clean share. The highest score wins; ties go to the
/// larger k, then to candidate order. The preamble rule (sq-88) can take the width of a table under a preamble of key-value
/// lines in place of a modal k of 2, when that table is viable; the preamble then holds no records of the run and does not
/// count in the score. It leaves the preamble out of the score in the same way when the modal k is the table's width but is
/// not viable with the preamble counted (sq-90).
/// </summary>
internal static class DialectSelector
{
    /// <summary>A record opens a run when the next records, up to this many, have k fields (ragged ones skipped, see <see cref="RunStartRaggedTolerance"/>).</summary>
    public const int RunWindow = 5;

    /// <summary>The most records with another field count that the run-start window skips; one more fails the window.</summary>
    public const int RunStartRaggedTolerance = 2;

    /// <summary>The k-field records (header included) that must precede a one-field line in the window before the window may skip it as a stray row.</summary>
    public const int RunStartMinRecordsBeforeStrayLine = 4;

    private const double MinScore = 0.5;
    private const long MinRunRecords = 2;

    // The preamble rule's result: the table's width, the records and the lines before the table's run.
    private sealed record PreambleRule(int K, long Records, long Lines);

    // Whitespace runs are weak evidence (prose splits into words too), so they need a full window of records.
    private const long MinWhitespaceRunRecords = RunWindow + 1;
    private const int MaxListedLines = 10;

    /// <summary>Evaluates the candidates and chooses one.</summary>
    /// <param name="tallies">One tokenizer and its tally per candidate, in candidate order.</param>
    /// <param name="runLimit">The run limit (<c>limits.fieldCountRuns</c>), for the evidence reason.</param>
    /// <param name="runawayQuote">The runaway-quote limit (<c>limits.runawayQuote</c>), for the evidence reason.</param>
    /// <returns>The selection.</returns>
    public static DialectSelection Select(IReadOnlyList<(RecordTokenizer Tokenizer, FieldCountRle Rle)> tallies, long runLimit, long runawayQuote)
    {
        var results = new List<CandidateResult>();
        foreach (var (tokenizer, rle) in tallies)
        {
            results.Add(Evaluate(tokenizer, rle, runLimit, runawayQuote));
        }

        CandidateResult? best = null;
        foreach (var result in results)
        {
            if (!result.Viable)
            {
                continue;
            }

            if (best is null || result.Score > best.Score || (result.Score == best.Score && result.K > best.K && !TabBeatsWhitespace(best, result)))
            {
                best = result;
            }
        }

        var candidates = results
            .Select(static r => new Candidate(DelimiterCandidates.Text(r.Kind), r.Disqualified == Disqualification.None ? r.Score : 0.0, r.Reason))
            .ToArray();
        var evidence = new Evidence(EvidenceStages.Dialect, "delimiter", best is null ? null : DelimiterCandidates.Text(best.Kind), candidates);

        Issue? irregular = null;
        if (best is null)
        {
            var lines = results
                .Where(static r => r.Disqualified != Disqualification.None)
                .Select(static r => r.DisqualifiedLine)
                .OrderBy(static l => l)
                .ToArray();
            if (lines.Length > 0)
            {
                irregular = new Issue(IssueCodes.TooIrregular, lines.Length, FirstLines: lines.Take(MaxListedLines).ToArray());
            }
        }

        return new DialectSelection
        {
            Candidates = results,
            Best = best,
            Evidence = evidence,
            TooIrregular = irregular,
            ProfilerScore = best is null ? 0.0 : 0.3 + (0.4 * best.Score),
        };
    }

    // Whitespace's split always contains tab's, so on a tie tab wins whatever k is (owner decision 9).
    private static bool TabBeatsWhitespace(CandidateResult best, CandidateResult challenger)
    {
        return best.Kind == DelimiterKind.Tab && challenger.Kind == DelimiterKind.Whitespace;
    }

    private static CandidateResult Evaluate(RecordTokenizer tokenizer, FieldCountRle rle, long runLimit, long runawayQuote)
    {
        var kind = tokenizer.Kind;
        if (tokenizer.Disqualified == Disqualification.RunawayQuote)
        {
            return new CandidateResult
            {
                Kind = kind,
                Disqualified = tokenizer.Disqualified,
                DisqualifiedLine = tokenizer.DisqualifiedLine,
                LiteralQuotes = tokenizer.LiteralQuotes,
                QuotedFields = tokenizer.QuotedFields,
                Reason = "disqualified: runaway quote opened at line " + Ordinal.Invariant(tokenizer.DisqualifiedLine),
            };
        }

        if (tokenizer.Disqualified == Disqualification.TooIrregular)
        {
            return new CandidateResult
            {
                Kind = kind,
                Disqualified = tokenizer.Disqualified,
                DisqualifiedLine = tokenizer.DisqualifiedLine,
                LiteralQuotes = tokenizer.LiteralQuotes,
                QuotedFields = tokenizer.QuotedFields,
                Reason = "disqualified: too irregular, more than " + Ordinal.Invariant(runLimit) + " field-count runs by line " + Ordinal.Invariant(tokenizer.DisqualifiedLine),
            };
        }

        var modal = ModalFieldCount(rle.Runs);
        var plain = ScoreRun(tokenizer, rle, modal, null);
        if (modal != 2 && plain.Viable)
        {
            return plain;
        }

        var preamble = FindPreambleRule(rle.Runs, modal);
        if (preamble is not null)
        {
            // The rule's width is taken only when the table it gives is viable; otherwise the file keeps its modal reading.
            var ruled = ScoreRun(tokenizer, rle, preamble.K, preamble);
            if (ruled.Viable)
            {
                return ruled;
            }
        }

        return plain;
    }

    // Scores the data run of the records with k fields. `preamble` is the preamble rule's result when k is its width, else null.
    private static CandidateResult ScoreRun(RecordTokenizer tokenizer, FieldCountRle rle, int k, PreambleRule? preamble)
    {
        var kind = tokenizer.Kind;
        var runs = rle.Runs;
        var total = rle.Records - (preamble?.Records ?? 0);
        var literal = QuotedSuffix(tokenizer.QuotedFields) + LiteralSuffix(tokenizer.LiteralQuotes);
        if (k == 0)
        {
            return new CandidateResult
            {
                Kind = kind,
                Total = total,
                LiteralQuotes = tokenizer.LiteralQuotes,
                QuotedFields = tokenizer.QuotedFields,
                Reason = "k=1; no run" + literal,
                LooksSingleColumn = total >= DegenerateShapes.MinSingleColumnRecords && runs.Count == 1,
                RunFirstLine = runs.Count == 1 ? runs[0].FirstLine : 0,
                RunFirstByte = runs.Count == 1 ? runs[0].FirstByte : 0,
                RunLastLine = runs.Count == 1 ? runs[0].LastLine : 0,
            };
        }

        var lastK = -1;
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            if (runs[i].FieldCount == k)
            {
                lastK = i;
                break;
            }
        }

        var startIndex = -1;
        var startSkipped = 0;
        for (var i = 0; i < runs.Count; i++)
        {
            // Only the first record of a k-run can be the start: if a later record of the run qualified, so would the first.
            if (runs[i].FieldCount == k && StartWindowHolds(runs, i, k, lastK, out var skipped))
            {
                startIndex = i;
                startSkipped = skipped;
                break;
            }
        }

        if (startIndex < 0)
        {
            return new CandidateResult
            {
                Kind = kind,
                K = k,
                Total = total,
                LiteralQuotes = tokenizer.LiteralQuotes,
                QuotedFields = tokenizer.QuotedFields,
                Reason = "k=" + Ordinal.Invariant(k) + "; no run" + literal,
            };
        }

        var lastIndex = startIndex;
        for (var i = runs.Count - 1; i > startIndex; i--)
        {
            if (runs[i].FieldCount == k)
            {
                lastIndex = i;
                break;
            }
        }

        long inRun = 0;
        long tokens = 0;
        long clean = 0;
        for (var i = startIndex; i <= lastIndex; i++)
        {
            tokens += runs[i].Tokens;
            clean += runs[i].CleanTokens;
            if (runs[i].FieldCount == k)
            {
                inRun += runs[i].Records;
            }
        }

        var cleanShare = tokens > 0 ? clean / (double)tokens : 1.0;
        var score = (inRun / (double)total) * cleanShare;
        var first = runs[startIndex];
        var lastLine = runs[lastIndex].LastLine;
        var reason = "k=" + Ordinal.Invariant(k)
            + "; " + Ordinal.Invariant(inRun) + "/" + Ordinal.Invariant(total) + " records"
            + "; clean=" + CanonicalNumber.FormatFinite(cleanShare)
            + "; run lines " + Ordinal.Invariant(first.FirstLine) + "-" + Ordinal.Invariant(lastLine)
            + PreambleSuffix(preamble)
            + SkippedSuffix(startSkipped)
            + literal;
        return new CandidateResult
        {
            Kind = kind,
            K = k,
            HasRun = true,
            InRun = inRun,
            Total = total,
            Clean = cleanShare,
            Score = score,
            RunFirstLine = first.FirstLine,
            RunFirstByte = first.FirstByte,
            RunLastLine = lastLine,
            LiteralQuotes = tokenizer.LiteralQuotes,
            QuotedFields = tokenizer.QuotedFields,
            Reason = reason,
            Viable = inRun >= (kind == DelimiterKind.Whitespace ? MinWhitespaceRunRecords : MinRunRecords) && score >= MinScore,
            LooksHeaderOnly = kind != DelimiterKind.Whitespace
                && inRun == 1
                && startIndex == runs.Count - 1
                && first.FirstLine == lastLine
                && runs.Take(startIndex).All(static r => r.FieldCount == 1),
        };
    }

    // Whether the first record of run `start` (a k-run) can start the data run: its window holds when the next
    // min(5, remaining) k-field records are reached after skipping at most RunStartRaggedTolerance records with another
    // field count. This is the one place that decides where a run starts (sq-34 replaced the lead rule here).
    //
    // The window ends at the last k-field record: records after it are the footer, however many, and never count
    // against the allowance. Before that, a skipped record is a ragged data row with at least two fields, or a comment
    // line (free text, counted as commentInData). A one-field record that is not a comment, such as a key=value line or a
    // title, is skipped only inside a table: when the k-field records of the window before it number at least
    // RunStartMinRecordsBeforeStrayLine (the header and three rows). Earlier it ends the window, which is what keeps
    // k-field title lines followed by a key=value line preamble (sq-28).
    //
    // `skipped` is the number of records skipped.
    private static bool StartWindowHolds(IReadOnlyList<FieldCountRun> runs, int start, int k, int lastK, out int skipped)
    {
        skipped = 0;
        var seen = runs[start].Records;
        var need = RunWindow - (seen - 1);
        for (var j = start + 1; need > 0 && j < runs.Count; j++)
        {
            if (j > lastK)
            {
                return true;
            }

            if (runs[j].FieldCount == k)
            {
                need -= runs[j].Records;
                seen += runs[j].Records;
                continue;
            }

            var run = runs[j];
            var stray = run.FieldCount < 2 && run.CommentRecords != run.Records;
            if (stray && seen < RunStartMinRecordsBeforeStrayLine)
            {
                return false;
            }

            skipped += (int)Math.Min(run.Records, RunStartRaggedTolerance + 1);
            if (skipped > RunStartRaggedTolerance)
            {
                return false;
            }
        }

        return true;
    }

    // The preamble rule (sq-88). When the modal count is 2 because a preamble of key-value lines (two fields, the first
    // ending in a colon) outnumbers a wider table, the table's width is k. It applies when every record before the first
    // run that is not two-field is such a line, that run is at least 3 fields wide with at least 2 records, and its window
    // holds (the same rule as for any k-run). The preamble records then are not part of the score's denominator.
    // It also applies when the modal count is already that width (sq-90): the preamble has about as many lines as the table
    // has records, and only its place in the denominator makes the score too low. Evaluate asks then only when the modal
    // reading is not viable, so a viable candidate keeps its score and evidence.
    // Returns null when the rule does not apply. Evaluate takes the width only when the candidate it gives is viable.
    private static PreambleRule? FindPreambleRule(IReadOnlyList<FieldCountRun> runs, int modal)
    {
        var start = 0;
        while (start < runs.Count && runs[start].FieldCount == 2 && runs[start].ColonKeyRecords == runs[start].Records)
        {
            start++;
        }

        if (start == 0 || start == runs.Count || runs[start].FieldCount < 3 || runs[start].Records < 2)
        {
            return null;
        }

        var width = runs[start].FieldCount;
        if (modal != 2 && modal != width)
        {
            return null;
        }

        var lastWide = start;
        for (var i = runs.Count - 1; i > start; i--)
        {
            if (runs[i].FieldCount == width)
            {
                lastWide = i;
                break;
            }
        }

        if (!StartWindowHolds(runs, start, width, lastWide, out _))
        {
            return null;
        }

        long records = 0;
        for (var i = 0; i < start; i++)
        {
            records += runs[i].Records;
        }

        return new PreambleRule(width, records, runs[start].FirstLine - 1);
    }

    private static string PreambleSuffix(PreambleRule? rule)
    {
        return rule is null ? string.Empty : "; preamble rule: " + Ordinal.Invariant(rule.Lines) + " lines before the run";
    }

    // The modal field count among records with at least two fields; a tie goes to the larger count. 0 when there is none.
    private static int ModalFieldCount(IReadOnlyList<FieldCountRun> runs)
    {
        var counts = new Dictionary<int, long>();
        foreach (var run in runs)
        {
            if (run.FieldCount >= 2)
            {
                counts[run.FieldCount] = counts.GetValueOrDefault(run.FieldCount) + run.Records;
            }
        }

        var best = 0;
        long bestRecords = 0;
        foreach (var (fieldCount, records) in counts)
        {
            if (records > bestRecords || (records == bestRecords && fieldCount > best))
            {
                best = fieldCount;
                bestRecords = records;
            }
        }

        return best;
    }

    private static string SkippedSuffix(int skipped)
    {
        return skipped > 0 ? "; " + Ordinal.Invariant(skipped) + " non-k records skipped in the start window" : string.Empty;
    }

    private static string QuotedSuffix(long quotedFields)
    {
        return "; " + Ordinal.Invariant(quotedFields) + " quoted fields";
    }

    private static string LiteralSuffix(long literalQuotes)
    {
        return literalQuotes > 0 ? "; " + Ordinal.Invariant(literalQuotes) + " literal quotes" : string.Empty;
    }
}
