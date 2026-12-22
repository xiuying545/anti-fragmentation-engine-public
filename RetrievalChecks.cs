using AntiFragmentation;

internal static class RetrievalChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var t = new DateTimeOffset(2030, 1, 30, 0, 0, 0, TimeSpan.Zero);
        var cutoff = t.AddDays(14);
        VersionedItem Row(string id, double day, string title, string? anchor = null,
            string body = "", long rev = 1, bool visible = true, bool deleted = false) =>
            new(new(id, id == "s" ? "Optics" : "Lab", t.AddDays(day), title, body, anchor),
                rev, visible, deleted);

        var data = new[] {
            Row("s",0,"sky mosaic","sky-27"),
            Row("b",7,"sky mosaic","sky-27"),
            Row("a",-7,"sky mosaic"),
            Row("body",0,"",body:"sky mosaic"),
            Row("edge",7,"sky mosaic") with { Value = new("edge","Lab",t.AddDays(7).AddSeconds(1),"sky mosaic") },
            Row("extended",14,"sky mosaic","sky-27"),
            Row("past",-15,"sky mosaic","sky-27"),
            Row("hidden",1,"sky mosaic"), Row("hidden",1,"sky mosaic",rev:2,visible:false),
            Row("removed",0,"sky mosaic"), Row("removed",0,"",rev:2,deleted:true),
            Row("edited",0,"sky mosaic"), Row("edited",0,"pulsar",rev:2),
            Row("blank",0,""), Row("future",15,"sky mosaic","sky-27")
        };
        var index = new SnapshotIndex(data, cutoff);
        var reader = new CandidateReader(index);
        var result = reader.Find("s")!;
        var ids = result.Hits.Select(x => x.Id).ToArray();
        check(ids.SequenceEqual(new[] {"b","a","body","extended"}), "inclusive window, field weights and cross-team retrieval");
        check(result.Hits[0].Evidence.Length == 3 &&
            Math.Abs(result.Hits[0].Score - 2.0/62 - 1.0/61) < 1e-12, "three ranked channels");
        check(result.Hits.Single(x => x.Id == "extended").Evidence.Single() is
            { Channel: Channel.Identifier, Extended: true }, "only exact artifact extends window");
        check(new CandidateReader(index, new(ExtendedDays:7)).Find("s")!.Hits.Length == 3,
            "expansion can be disabled");
        check(reader.Find("future") == null && reader.Find("hidden") == null &&
            reader.Find("removed") == null && reader.Find("unknown") == null, "hidden and missing indistinguishable");
        check(index.GetSeed("edited")!.Revision == 2 && !ids.Contains("edited"), "new revision replaces stale text");
        check(reader.Find("blank") is { Hits.Length: 0, Truncated: false }, "empty stays eligible");
        check(index.Count == 9 && index.Titles.Count == 7 && index.Bodies.Count == 1, "scoped field statistics");
        check(Math.Abs(Ranking.Bm25(new(10,4),2,1,4) - Math.Log(4.4)) < 1e-12,
            "BM25 hand calculation at mean length");
        check(Ranking.Bm25(new(0,0),0,0,0) == 0, "empty field guard");
        check(Math.Abs(Ranking.Reciprocal(1) + Ranking.Reciprocal(3) - 0.0322664585) < 1e-8, "RRF hand calculation");
        var shuffled = new CandidateReader(new SnapshotIndex(data.Reverse(),cutoff)).Find("s")!;
        check(shuffled.Hits.Select(x => (x.Id,x.Score)).SequenceEqual(result.Hits.Select(x => (x.Id,x.Score))),
            "stable under reordering");
        var time = WindowPlanner.Select(t.ToOffset(TimeSpan.FromHours(8)), t.AddDays(1), new());
        check(time.Start == t.AddDays(-7) && time.End == t.AddDays(1), "snapshot caps UTC interval");
        var bulk = new SnapshotIndex(Enumerable.Range(0,10000)
            .Select(i => Row(i.ToString("D5"),0,"signal")),cutoff);
        var bounded = new CandidateReader(bulk,new(MaxPostings:8,ChannelLimit:4,ResultLimit:2)).Find("00000")!;
        check(bounded.RowsVisited == 8 && bounded.Hits.Select(h=>h.Id).SequenceEqual(new[]{"00001","00002"}),
            "10000 rows, eight postings scored, ordinal tie-break");
        check(bounded.Limits == (CoverageLimit.Postings | CoverageLimit.Channel | CoverageLimit.Results),
            "independent truncation flags");
        check(new CandidateReader(index,new(Words:1)).Find("s")!.Limits.HasFlag(CoverageLimit.Terms),
            "term budget");
        try { reader.Find("s", new CancellationToken(true)); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { check(true, "cancellation"); }
        try { _ = new CandidateReader(index, new(Days:0)); throw new Exception("Accepted invalid options"); }
        catch (ArgumentOutOfRangeException) { check(true, "invalid settings rejected"); }
    }
}
