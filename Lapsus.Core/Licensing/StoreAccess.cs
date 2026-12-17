namespace Lapsus.Core.Licensing;

public static class StoreProducts
{
    public const string Yearly = "com.lapsus.app.plus.yearly";

    public const string Lifetime = "com.lapsus.app.plus.lifetime";

    public static readonly string[] All = [Yearly, Lifetime];
}

public enum StorePlan
{
    None,
    Yearly,
    Lifetime
}

public readonly record struct StoreEntitlement(StorePlan Plan, DateTimeOffset? Expires = null, bool IsTrial = false)
{
    public static StoreEntitlement None { get; } = new(StorePlan.None);
}

public enum StoreAccessKind
{
    NotStoreBuild,
    Lifetime,
    Subscription,
    Trial,
    Free
}

public readonly record struct StoreAccess(StoreAccessKind Kind, int TrialDaysLeft = 0, DateTimeOffset? Renews = null)
{
    public bool PaidFeatures => Kind is not StoreAccessKind.Free;
}

public static class StoreAccessPolicy
{
    public static StoreAccess Decide(bool isStoreBuild, StoreEntitlement entitlement, DateTimeOffset now)
    {
        if (!isStoreBuild)
            return new StoreAccess(StoreAccessKind.NotStoreBuild);

        if (entitlement.Plan == StorePlan.Lifetime)
            return new StoreAccess(StoreAccessKind.Lifetime);

        if (entitlement.Plan != StorePlan.Yearly || entitlement.Expires <= now)
            return new StoreAccess(StoreAccessKind.Free);

        return entitlement.IsTrial
            ? new StoreAccess(StoreAccessKind.Trial, TrialDaysLeft(entitlement.Expires, now), entitlement.Expires)
            : new StoreAccess(StoreAccessKind.Subscription, Renews: entitlement.Expires);
    }

    public static int TrialDaysLeft(DateTimeOffset? ends, DateTimeOffset now) =>
        ends is { } end ? Math.Max(1, (int)Math.Ceiling((end - now).TotalDays)) : 0;

    public static StorePlan PlanOf(string productId) => productId switch
    {
        StoreProducts.Lifetime => StorePlan.Lifetime,
        StoreProducts.Yearly => StorePlan.Yearly,
        _ => StorePlan.None
    };

    public static StoreEntitlement Strongest(IEnumerable<StoreEntitlement> owned)
    {
        var best = StoreEntitlement.None;
        foreach (var item in owned)
        {
            if (item.Plan == StorePlan.Lifetime)
                return item;

            if (item.Plan == StorePlan.Yearly
                && (best.Plan == StorePlan.None || (item.Expires ?? DateTimeOffset.MinValue) > (best.Expires ?? DateTimeOffset.MinValue)))
                best = item;
        }

        return best;
    }
}
