using System.Text.Json;
using Shadow.Core;
using Shadow.Runner.Adapters;

namespace Shadow.Runner;

public static class Experiment
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };
    public static readonly string[] Variants =
        ["clean", "mispost", "duplicate", "rounding", "no-gold", "missing-field", "zero-subtotal", "garbled-name", "split-save",
         "truncate-cents", "silent-drop", "no-backfill"];

    // `modernIntercept` is for tests: it injects faults between Shadow and the modern app.
    // `candidate` runs the modern app from another build folder, such as a mutant under evaluation,
    // and `migrator` does the same for the migration.
    public static async Task<Report> RunAsync(Lab lab, string scenario, string variant,
        DelegatingHandler? modernIntercept = null, string? candidate = null, string? migrator = null)
    {
        if (!Variants.Contains(variant)) throw new ArgumentException("Unknown variant.");
        var file = Scenarios.PathOf(lab.Root, scenario);
        var loaded = Scenarios.Read(await File.ReadAllTextAsync(file));
        var inputs = loaded.Requests;
        List<Step> steps = [];
        string? stopped = null;
        try
        {
            await using var legacy = await lab.CreateAsync(false);
            await using var modern = await lab.CreateAsync(true, variant, modernIntercept, candidate);
            IProjection legacyTables = new LegacyProjection(), modernTables = new ModernProjection();
            var left = new TrackingReader(legacy.Connection, legacyTables);
            var right = new TrackingReader(modern.Connection, modernTables);
            // The history goes straight into legacy's database before Change Tracking starts, so the
            // first tracked changes are the migration's.
            if (loaded.History.Length > 0) await LegacyHistory.SeedAsync(legacy.Connection, loaded.History);
            var initial = await left.StartAsync();
            var modernStart = await right.StartAsync();
            if (!initial.Equivalent(Migration.Legacy(loaded.History)) || !modernStart.Equivalent(State.Empty))
                throw new InvalidDataException("Seed mismatch. Expected legacy to hold exactly the history and modern to be empty.");
            var rules = new Rules(loaded.History);

            // Step 0: migrate the history, then check legacy and modern against the migration rules.
            if (loaded.History.Length > 0)
            {
                var migrated = await lab.MigrateAsync(legacy.Connection, modern.Connection, variant, migrator);
                var old = await left.AfterAsync(Reply.Received(0, ""));
                var next = await right.AfterAsync(migrated);
                steps.Add(new Step(Checkout.Migration, old, next, Classifier.Track(rules.CheckMigration(old, next), null)));
            }

            // CheckoutAsync never throws on what a target sends back, so both databases are read
            // and a step is recorded for every request. The run stops early only when Shadow
            // itself fails, such as on an unreadable database or a lost Change Tracking window,
            // or when missing evidence leaves later steps nothing reliable to be judged against.
            foreach (var input in inputs)
            {
                Observation old, next;
                // A fault is set up on both sides before the request and taken down once its
                // evidence has been read, so it never reaches another request.
                await using (await Faults.InstallAsync(input,
                    (legacy.Connection, legacyTables.Payments), (modern.Connection, modernTables.Payments)))
                {
                    old = await left.AfterAsync(await legacy.CheckoutAsync(input));
                    next = await right.AfterAsync(await modern.CheckoutAsync(input));
                }
                var check = Classifier.Track(rules.Check(input, old, next), steps.Count == 0 ? null : steps[^1].Check);
                steps.Add(new Step(input, old, next, check));
                // The request may never have arrived, or its write may land later. Either way the
                // ledger no longer matches what later requests assume.
                if (check.HasMissingRows())
                {
                    stopped = $"Stopped after {input.RequestId}: a reply was lost and the rows that request " +
                        "should have written are missing, so later steps cannot be judged.";
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            // Shadow itself failed, so the run stopped early. A violation already proven still blocks.
            var verdict = RunVerdict(Verdicts(steps)) == "Blocked" ? "Blocked" : "Inconclusive";
            return new(scenario, variant, verdict, Rules.IgnoredReceiptFields, steps.ToArray(),
                Classifier.Summarize(steps), null, ex.GetType().Name + ": " + ex.Message);
        }
        return new(scenario, variant, RunVerdict(Verdicts(steps)), Rules.IgnoredReceiptFields, steps.ToArray(),
            Classifier.Summarize(steps), stopped, null);
    }

    // Any Blocked step blocks the run. Otherwise any Inconclusive step makes it Inconclusive.
    // A step is Blocked when it is a migration regression, a shared violation or needs review.
    public static string RunVerdict(IReadOnlyCollection<string> stepVerdicts) =>
        stepVerdicts.Contains("Blocked") ? "Blocked"
        : stepVerdicts.Contains("Inconclusive") ? "Inconclusive"
        : "Passed";

    private static string[] Verdicts(List<Step> steps) => steps.Select(s => s.Check.Verdict).ToArray();
}
