namespace AntiFragmentation;

public sealed record RetrievalOptions(int Days = 7, int ExtendedDays = 14,
    int MaxPostings = 500, int ChannelLimit = 20, int ResultLimit = 15,
    int Words = 12, int Phrases = 8, int Identifiers = 10)
{
    internal void Validate()
    {
        if (Days < 1 || ExtendedDays < Days || ExtendedDays > 365 ||
            MaxPostings is < 1 or > 100000 || ChannelLimit is < 1 or > 1000 ||
            ResultLimit is < 1 or > 3000 || Words is < 1 or > 100 ||
            Phrases is < 1 or > 100 || Identifiers is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(RetrievalOptions));
    }
}

public readonly record struct TimeRange(DateTimeOffset Start, DateTimeOffset End);

public static class WindowPlanner
{
    public static TimeRange Select(DateTimeOffset created, DateTimeOffset snapshot,
        RetrievalOptions options, bool explicitIdentifier = false)
    {
        options.Validate();
        if (created > snapshot) throw new ArgumentOutOfRangeException(nameof(created));
        var width = TimeSpan.FromDays(explicitIdentifier ? options.ExtendedDays : options.Days);
        var start = created - DateTimeOffset.MinValue < width
            ? DateTimeOffset.MinValue : created.ToUniversalTime() - width;
        var end = snapshot - created < width ? snapshot.ToUniversalTime() : created.ToUniversalTime() + width;
        return new(start, end);
    }
}
