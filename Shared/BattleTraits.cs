namespace XCXBuilderSimulator.Shared;

internal sealed class BattleTraits(Catalog catalog, GearDefinition gear)
{
    private readonly int[][] paths = catalog.TraitDrops.GetValueOrDefault(gear.Id) ?? [];
    internal bool HasDrops => paths.Length > 0;

    // 0x874f0 removes previously drawn IDs before testing the remaining candidates.
    // Its empty-list fallback is ID 1. Keep whole paths together across slots.
    private IEnumerable<int> Choices(int pool, int[] prefix) =>
        catalog.TraitPools[pool].Except(prefix).DefaultIfEmpty(1);

    private bool Matches(int[] path, int[] prefix)
    {
        if (prefix.Length > path.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
            if (!Choices(path[i], prefix[..i]).Contains(prefix[i])) return false;
        return true;
    }

    internal IEnumerable<int> Next(int[] prefix) => paths
        .Where(path => path.Length > prefix.Length && Matches(path, prefix))
        .SelectMany(path => Choices(path[prefix.Length], prefix)).Distinct();

    internal bool IsRoll(int[] ids) => paths.Any(path => ids.Length == path.Length && Matches(path, ids));

    internal EquippedGear SetRoll(EquippedGear item, int[] ids) =>
        IsRoll(ids) ? item with { RolledTraits = [.. ids], Traits = [.. ids, .. new int[3 - ids.Length]] } : item;

    private int Start(EquippedGear item, int index) =>
        (item.RolledTraits ?? gear.Traits).ElementAtOrDefault(index);

    // 0x33ebe0 adds the high four bits (upgrades) to the low twelve (original
    // ID). 0x33ec30 sums all three counters. 0x53fb20 tests the current ID's
    // material recipe, so a missing recipe ends the chain even below rank XX.
    private bool HasNext(int id) => catalog.AugmentById.GetValueOrDefault(BuildPlanner.TraitKey(gear, id)) is { CanUpgrade: true }
        && catalog.AugmentById.ContainsKey(BuildPlanner.TraitKey(gear, id + 1));

    internal int Remaining(EquippedGear item) =>
        gear.UpgradeBudget - ((item.Traits ?? gear.Traits).Sum() - (item.RolledTraits ?? gear.Traits).Sum());

    internal bool CanChange(EquippedGear item, int index, int delta)
    {
        int start = Start(item, index);
        int current = (item.Traits ?? gear.Traits)[index];
        return start > 0 && delta switch
        {
            -1 => current > start,
            1 => Remaining(item) > 0 && current - start < 15 && HasNext(current),
            _ => false,
        };
    }

    internal EquippedGear Change(EquippedGear item, int index, int delta)
    {
        if (!CanChange(item, index, delta)) return item;
        int[] traits = [.. item.Traits ?? gear.Traits];
        traits[index] += delta;
        return item with { Traits = traits };
    }

    private bool Reachable(int start, int target, int budget)
    {
        if (target < start || target > start + Math.Min(15, budget)) return false;
        for (int id = start; id < target; id++)
            if (!HasNext(id)) return false;
        return true;
    }

    // Old saves have no original roll. Prefer a matching stock item, then
    // the legal drop that needs the fewest upgrades to explain the saved IDs.
    private int[]? RecoverRoll(int[] desired)
    {
        if (gear.Traits.Zip(desired).All(pair => Reachable(pair.First, pair.Second, gear.UpgradeBudget)))
            return null;
        int count = desired.TakeWhile(id => id != 0).Count();
        if (count == 0 || desired.Skip(count).Any(id => id != 0)) return null;
        int[]? best = null;
        int bestCost = gear.UpgradeBudget + 1;
        foreach (var path in paths.Where(path => path.Length == count))
        {
            Search(path, [], 0);
            if (bestCost == 0) break;
        }
        return best;

        void Search(int[] path, int[] prefix, int cost)
        {
            if (cost >= bestCost) return;
            int i = prefix.Length;
            if (i == count)
            {
                best = prefix;
                bestCost = cost;
                return;
            }
            foreach (int id in Choices(path[i], prefix))
                if (Reachable(id, desired[i], bestCost - cost - 1))
                    Search(path, [.. prefix, id], cost + desired[i] - id);
        }
    }

    internal EquippedGear Repair(EquippedGear item)
    {
        if (item.Traits is null && item.RolledTraits is null) return item;
        var desired = (item.Traits ?? item.RolledTraits ?? gear.Traits).Take(3).ToArray();
        Array.Resize(ref desired, 3);
        var roll = item.RolledTraits is { } ids && IsRoll(ids) ? ids : HasDrops ? RecoverRoll(desired) : null;
        var effective = (roll ?? gear.Traits).ToArray();
        Array.Resize(ref effective, 3);
        int remaining = gear.UpgradeBudget;
        for (int i = 0; i < effective.Length; i++)
        {
            if (!Reachable(effective[i], desired[i], remaining)) continue;
            remaining -= desired[i] - effective[i];
            effective[i] = desired[i];
        }
        return item with { RolledTraits = roll, Traits = effective };
    }
}
