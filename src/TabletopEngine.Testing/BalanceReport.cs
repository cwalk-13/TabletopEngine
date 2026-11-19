using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace TabletopEngine.Testing;

/// <summary>The interpretable product of a balance run: a few headline health checks, then
/// per-dimension breakdowns, with flagged reproductions attached. Aggregated from a
/// <see cref="BalanceRun"/>'s rows, so it is deterministic for a given run and carries no wall-clock
/// timing (which lets two same-seed runs compare equal). Serializes to JSON for tooling and renders to
/// a readable text summary for the CLI. docs/engine-design/08-simulation-and-balance.md, "The report".</summary>
public sealed record BalanceReport(
    string DefinitionHash,
    string AgentDescription,
    int Games,
    ulong Seed,
    Integrity Integrity,
    OutcomeSummary Outcomes,
    LengthSummary Length,
    ScoreSummary Score,
    ImmutableArray<MetricSummary> Metrics,
    CoverageSummary Coverage,
    ImmutableArray<FlaggedGame> Flagged)
{
    /// <summary>Aggregates the raw rows into the report. The definition supplies the scoring-line order,
    /// the metric kinds, and the seats.</summary>
    public static BalanceReport Summarize(BalanceRun run, GameDefinition def)
    {
        var rows = run.Outcomes;
        var ok = rows.Where(o => o.Status == OutcomeStatus.Ok).ToImmutableArray();

        // A row exists for every game index 0..Games-1, so an array keys status by index.
        var statusByIndex = new OutcomeStatus[rows.Length];
        foreach (var o in rows)
        {
            if (o.Index >= 0 && o.Index < statusByIndex.Length)
            {
                statusByIndex[o.Index] = o.Status;
            }
        }

        bool IsIntegrity(FlaggedGame f) =>
            f.Index >= 0 && f.Index < statusByIndex.Length && statusByIndex[f.Index] != OutcomeStatus.Ok;

        // Integrity leads: faults and invariant breaks, with their reproductions (the non-OK records).
        var faults = rows.Count(o => o.Status == OutcomeStatus.Faulted);
        var invariantBreaks = rows.Count(o => o.Status == OutcomeStatus.InvariantBroken);
        var integrityRepros = run.Flagged.Where(IsIntegrity).ToImmutableArray();
        var outlierRepros = run.Flagged.Where(f => !IsIntegrity(f)).ToImmutableArray();
        var integrity = new Integrity(faults, invariantBreaks, integrityRepros);

        // Outcomes: win rate per seat with a Wilson 95% interval, plus the draw rate.
        var n = rows.Length;
        var seats = def.Game.Seats.Select(s => new PlayerId(s)).ToImmutableArray();
        var seatRates = seats.Select(seat =>
        {
            var wins = rows.Count(o => o.WinnerSeat is { } w && w.Equals(seat));
            var (rate, lo, hi) = Stats.Wilson(wins, n);
            return new SeatRate(seat, wins, rate, lo, hi);
        }).ToImmutableArray();
        var draws = rows.Count(o => o.WinnerSeat is null);
        var outcomes = new OutcomeSummary(n, seatRates, draws, n == 0 ? 0 : (double)draws / n);

        // Length and score are over finished games.
        var length = new LengthSummary(
            Stats.Dist(ok.Select(o => (long)o.Turns)),
            Stats.Dist(ok.Select(o => (long)o.Actions)));

        var totalsDist = Stats.Dist(ok.SelectMany(o => o.Totals.Values.Select(v => (long)v)));
        var lineSums = ImmutableSortedDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
        long totalPoints = 0;
        var seatScores = 0;
        foreach (var o in ok)
        {
            foreach (var (_, lines) in o.ScoreLines)
            {
                seatScores++;
                foreach (var (lineId, points) in lines)
                {
                    lineSums[lineId] = (lineSums.TryGetValue(lineId, out var cur) ? cur : 0) + points;
                    totalPoints += points;
                }
            }
        }

        var scoredPerSeat = seatScores;
        var composition = def.Scoring.Lines.Select(line =>
        {
            var sum = lineSums.TryGetValue(line.Id, out var s) ? s : 0;
            var mean = scoredPerSeat == 0 ? 0.0 : (double)sum / scoredPerSeat;
            var share = totalPoints == 0 ? 0.0 : 100.0 * sum / totalPoints;
            return new ScoreLineShare(line.Id, mean, share);
        }).ToImmutableArray();
        var score = new ScoreSummary(totalsDist, composition);

        // Declared metrics, one summary per key (per-seat metrics already split into id:<seat> keys).
        var metricKeys = rows.SelectMany(o => o.Metrics.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal);
        var metrics = metricKeys.Select(key =>
        {
            var values = ok.Select(o => o.Metrics.TryGetValue(key, out var v) ? v : 0L).ToImmutableArray();
            var (kind, per) = MetricMeta(def, key);
            var d = Stats.Dist(values);
            return new MetricSummary(key, kind, per, d.Mean, d.P50, d.P95, d.Min, d.Max, values.Sum());
        }).ToImmutableArray();

        return new BalanceReport(
            run.DefinitionHash, run.AgentDescription, run.Games, run.Seed,
            integrity, outcomes, length, score, metrics, RollUpCoverage(run.Coverage), outlierRepros);
    }

    private static (string Kind, string Per) MetricMeta(GameDefinition def, string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var baseId = colon < 0 ? key : key[..colon];
        foreach (var m in def.Checks.Metrics)
        {
            if (m.Id == baseId)
            {
                return (m.Kind.ToString().ToLowerInvariant(), m.Per.ToString().ToLowerInvariant());
            }
        }

        return ("unknown", "unknown");
    }

    /// <summary>Rolls the per-node hit counts up to never-reached nodes and dead cards: a card
    /// (<c>entities/&lt;id&gt;/…</c>) is dead when every one of its nodes went unreached.</summary>
    private static CoverageSummary RollUpCoverage(BalanceCoverage coverage)
    {
        var neverReached = ImmutableArray.CreateBuilder<string>();
        var perCard = ImmutableSortedDictionary.CreateBuilder<string, (int Total, int Unreached)>(StringComparer.Ordinal);
        for (var i = 0; i < coverage.NodePaths.Length; i++)
        {
            var path = coverage.NodePaths[i];
            var unreached = coverage.Hits[i] == 0;
            if (unreached)
            {
                neverReached.Add(path);
            }

            if (path.StartsWith("entities/", StringComparison.Ordinal))
            {
                var rest = path["entities/".Length..];
                var slash = rest.IndexOf('/', StringComparison.Ordinal);
                var card = slash < 0 ? rest : rest[..slash];
                var cur = perCard.TryGetValue(card, out var existing) ? existing : (Total: 0, Unreached: 0);
                perCard[card] = (cur.Total + 1, cur.Unreached + (unreached ? 1 : 0));
            }
        }

        var deadCards = perCard
            .Where(kv => kv.Value.Total > 0 && kv.Value.Unreached == kv.Value.Total)
            .Select(kv => kv.Key)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToImmutableArray();

        return new CoverageSummary(
            coverage.NodePaths.Length,
            coverage.NodePaths.Length - neverReached.Count,
            neverReached.ToImmutable(),
            deadCards);
    }

    // ---- rendering ------------------------------------------------------------------------------

    /// <summary>The canonical JSON product: deterministic, timing-free, for tooling and the future UI.</summary>
    public string ToJson()
    {
        static JsonNode Dist(Distribution d) => new JsonObject
        {
            ["mean"] = Round(d.Mean), ["p50"] = d.P50, ["p95"] = d.P95, ["min"] = d.Min, ["max"] = d.Max,
        };
        static JsonNode Flag(FlaggedGame f) => new JsonObject
        {
            ["reason"] = f.Reason, ["index"] = f.Index, ["seed"] = f.Seed,
        };

        var root = new JsonObject
        {
            ["definitionHash"] = DefinitionHash,
            ["agent"] = AgentDescription,
            ["games"] = Games,
            ["seed"] = Seed,
            ["integrity"] = new JsonObject
            {
                ["clean"] = Integrity.IsClean,
                ["faults"] = Integrity.Faults,
                ["invariantBreaks"] = Integrity.InvariantBreaks,
                ["reproductions"] = new JsonArray(Integrity.Reproductions.Select(Flag).ToArray()),
            },
            ["outcomes"] = new JsonObject
            {
                ["draws"] = Outcomes.Draws,
                ["drawRate"] = Round(Outcomes.DrawRate),
                ["seats"] = new JsonArray(Outcomes.Seats.Select(s => (JsonNode)new JsonObject
                {
                    ["seat"] = s.Seat.Value, ["wins"] = s.Wins, ["rate"] = Round(s.Rate), ["lo"] = Round(s.Lo), ["hi"] = Round(s.Hi),
                }).ToArray()),
            },
            ["length"] = new JsonObject { ["turns"] = Dist(Length.Turns), ["actions"] = Dist(Length.Actions) },
            ["score"] = new JsonObject
            {
                ["totals"] = Dist(Score.Totals),
                ["composition"] = new JsonArray(Score.Composition.Select(c => (JsonNode)new JsonObject
                {
                    ["line"] = c.Line, ["meanPerSeat"] = Round(c.MeanPerSeat), ["sharePercent"] = Round(c.SharePercent),
                }).ToArray()),
            },
            ["metrics"] = new JsonArray(Metrics.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = m.Id, ["kind"] = m.Kind, ["per"] = m.Per, ["mean"] = Round(m.Mean),
                ["p50"] = m.P50, ["p95"] = m.P95, ["min"] = m.Min, ["max"] = m.Max, ["total"] = m.Total,
            }).ToArray()),
            ["coverage"] = new JsonObject
            {
                ["totalNodes"] = Coverage.TotalNodes,
                ["reachedNodes"] = Coverage.ReachedNodes,
                ["nodesNeverReached"] = new JsonArray(Coverage.NodesNeverReached.Select(p => (JsonNode)p!).ToArray()),
                ["cardsNeverReached"] = new JsonArray(Coverage.CardsNeverReached.Select(c => (JsonNode)c!).ToArray()),
            },
            ["flagged"] = new JsonArray(Flagged.Select(Flag).ToArray()),
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A readable summary for the CLI. Leads with integrity, then the per-dimension sections.</summary>
    public string ToText(string gameId)
    {
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append('\n');

        Line($"balance report for '{gameId}' — {Games} game(s), seed {Seed}, agent {AgentDescription}");
        Line();

        Line(Integrity.IsClean
            ? "INTEGRITY: clean"
            : $"INTEGRITY: {Integrity.Faults} fault(s), {Integrity.InvariantBreaks} invariant break(s) — FAIL");
        foreach (var r in Integrity.Reproductions.Take(10))
        {
            Line($"    game {r.Index} (seed {r.Seed}): {r.Reason}");
        }

        Line();
        Line("OUTCOMES (win rate, 95% CI):");
        foreach (var s in Outcomes.Seats)
        {
            Line($"    {s.Seat.Value,-10} {Pct(s.Rate),6}  [{Pct(s.Lo)}, {Pct(s.Hi)}]  ({s.Wins} wins)");
        }

        Line($"    {"draws",-10} {Pct(Outcomes.DrawRate),6}  ({Outcomes.Draws})");

        Line();
        Line("LENGTH:");
        Line($"    actions: {DistText(Length.Actions)}");
        Line($"    turns  : {DistText(Length.Turns)}");

        Line();
        Line("SCORE:");
        Line($"    totals : {DistText(Score.Totals)}");
        Line("    composition (share of total points):");
        foreach (var c in Score.Composition)
        {
            Line($"      {c.Line,-12} {Pct(c.SharePercent / 100.0),6}  (mean {c.MeanPerSeat:0.0}/seat)");
        }

        if (!Metrics.IsDefaultOrEmpty)
        {
            Line();
            Line("METRICS:");
            foreach (var m in Metrics)
            {
                Line($"    {m.Id} ({m.Kind}/{m.Per}): mean {m.Mean:0.0}  p50 {m.P50}  p95 {m.P95}  [{m.Min}, {m.Max}]  total {m.Total}");
            }
        }

        Line();
        Line($"COVERAGE: {Coverage.ReachedNodes}/{Coverage.TotalNodes} nodes reached; {Coverage.CardsNeverReached.Length} dead card(s)");
        foreach (var card in Coverage.CardsNeverReached.Take(20))
        {
            Line($"    dead card: {card}");
        }

        foreach (var path in Coverage.NodesNeverReached.Take(20))
        {
            Line($"    unreached: {path}");
        }

        if (!Flagged.IsDefaultOrEmpty)
        {
            Line();
            Line($"FLAGGED (outliers): {Flagged.Length}");
            foreach (var f in Flagged.Take(10))
            {
                Line($"    game {f.Index} (seed {f.Seed}): {f.Reason}");
            }
        }

        return sb.ToString();
    }

    private static double Round(double value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private static string Pct(double fraction) => (fraction * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string DistText(Distribution d) =>
        $"mean {d.Mean:0.0}  p50 {d.P50}  p95 {d.P95}  [{d.Min}, {d.Max}]";
}

/// <summary>The non-negotiable layer: any faulted or invariant-broken game is a logic flaw. The CLI
/// gates on a non-clean integrity section. Reproductions carry the record for a byte-exact replay.</summary>
public sealed record Integrity(int Faults, int InvariantBreaks, ImmutableArray<FlaggedGame> Reproductions)
{
    public bool IsClean => Faults == 0 && InvariantBreaks == 0;
}

/// <summary>One seat's win rate with a Wilson 95% confidence interval. Seat advantage is the headline
/// balance number.</summary>
public sealed record SeatRate(PlayerId Seat, int Wins, double Rate, double Lo, double Hi);

public sealed record OutcomeSummary(int Games, ImmutableArray<SeatRate> Seats, int Draws, double DrawRate);

/// <summary>A distribution, not just a mean: a bimodal or long-tailed shape is itself a flag.</summary>
public sealed record Distribution(double Mean, long P50, long P95, long Min, long Max);

public sealed record LengthSummary(Distribution Turns, Distribution Actions);

/// <summary>Where points come from: a score line's mean per seat and its share of all points. A
/// category at ~0 is a dead subsystem under this agent; one near 100% dominates the design.</summary>
public sealed record ScoreLineShare(string Line, double MeanPerSeat, double SharePercent);

public sealed record ScoreSummary(Distribution Totals, ImmutableArray<ScoreLineShare> Composition);

public sealed record MetricSummary(string Id, string Kind, string Per, double Mean, long P50, long P95, long Min, long Max, long Total);

/// <summary>Dead content under this agent: nodes (effect branches) and whole cards that random play
/// never exercised.</summary>
public sealed record CoverageSummary(int TotalNodes, int ReachedNodes, ImmutableArray<string> NodesNeverReached, ImmutableArray<string> CardsNeverReached);

/// <summary>The statistics the summaries need, kept deterministic (same inputs, same output).</summary>
internal static class Stats
{
    private const double Z95 = 1.959963984540054;   // the 97.5th percentile of the standard normal

    /// <summary>Wilson score interval for a proportion — well-behaved near 0 and 1, where a normal
    /// approximation is not. docs/engine-design/08: "Intervals come from the sample size."</summary>
    public static (double Rate, double Lo, double Hi) Wilson(int wins, int n)
    {
        if (n == 0)
        {
            return (0, 0, 0);
        }

        var p = (double)wins / n;
        var z2 = Z95 * Z95;
        var denom = 1 + z2 / n;
        var center = (p + z2 / (2.0 * n)) / denom;
        var margin = Z95 / denom * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n));
        return (p, Math.Max(0, center - margin), Math.Min(1, center + margin));
    }

    public static Distribution Dist(IEnumerable<long> source)
    {
        var values = source.ToArray();
        Array.Sort(values);
        if (values.Length == 0)
        {
            return new Distribution(0, 0, 0, 0, 0);
        }

        var sum = 0.0;
        foreach (var v in values)
        {
            sum += v;
        }

        return new Distribution(sum / values.Length, Percentile(values, 50), Percentile(values, 95), values[0], values[^1]);
    }

    private static long Percentile(long[] sorted, int pct)
    {
        var rank = (int)Math.Ceiling(pct / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}
