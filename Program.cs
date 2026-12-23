using AntiFragmentation;

var t = new DateTimeOffset(2030, 1, 30, 0, 0, 0, TimeSpan.Zero);
var engine = new Engine(new Item[] {
    new("A", "Optics", t, "Schedule mosaic exposures", Anchor: "sky-27"),
    new("B", "Compute", t.AddDays(7), "Align mosaic tiles", Anchor: "sky-27", Concept: "image export"),
    new("C", "Archive", t.AddDays(6), "Publish composites", Concept: "image export"),
    new("D", "Optics", t.AddDays(7).AddSeconds(1), "Calibrate", Anchor: "sky-27"),
    new("E", "Radio", t, "Repair antenna"),
    new("F", "Lab", t, "Schedule mosaic preview")
});
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
var result = engine.Find("A");
Check(result.Hits.Select(m => m.Id).SequenceEqual(new[] {"B","F"}), "window and lexical evidence");
Check(engine.Find("B").Hits.Any(m => m.Id == "C"), "concept across teams");
Check(engine.Propose("A").SequenceEqual(new[] {"A","B"}), "no transitive merge");
Check(engine.Find("A", 14).Hits.Any(m => m.Id == "D"), "extended search");
Check(engine.Find("A", maxPosting: 1).Truncated, "skipped postings");
Check(engine.Find("A", limit: 1).Truncated, "limited output");
Check(!engine.Find("E").Hits.Any(), "unrelated work");

RetrievalChecks.Run(Check);
await PipelineChecks.Run(Check);
await RecoveryChecks.Run(Check);
await ReasoningChecks.Run(Check);
await RegressionChecks.Run(Check);
await EffortRuleChecks.Run(Check);
await RegistrationChecks.Run(Check);
await ScreeningChecks.Run(Check);
await WorkReadingChecks.Run(Check);
