namespace XCXBuilderSimulator.Shared;

internal sealed record TimelineSummary(decimal Seconds, decimal? Damage, int Invalid)
{
    public decimal? Dps => Seconds > 0 ? Damage / Seconds : null;

    public static TimelineSummary From(IReadOnlyList<CombatEvent> events)
    {
        decimal? total = events.Count == 0 ? null : 0;
        foreach (var row in events)
        {
            // Each impact already includes its hit count. Snapshot ticks have no expected value.
            if (!row.Invalid && row.Damage is { HitRollOnly: false } damage)
                total += damage.Expected;
        }
        return new(events.LastOrDefault()?.Time ?? 0, total, events.Count(row => row.Invalid));
    }
}
