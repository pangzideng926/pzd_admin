namespace Admin.Framework.DataScope;

public sealed class EffectiveDataScope
{
    public bool IsAll { get; init; }
    public bool IncludeSelf { get; init; }
    public IReadOnlyList<long> AllowedOrgIds { get; init; } = [];

    public static EffectiveDataScope All() => new() { IsAll = true };

    public static EffectiveDataScope None() => new() { IsAll = false, IncludeSelf = false, AllowedOrgIds = [] };

    public static EffectiveDataScope Self() => new() { IsAll = false, IncludeSelf = true, AllowedOrgIds = [] };

    public static EffectiveDataScope From(bool isAll, bool includeSelf, IEnumerable<long> allowedOrgIds)
        => isAll
            ? All()
            : new EffectiveDataScope
            {
                IsAll = false,
                IncludeSelf = includeSelf,
                AllowedOrgIds = allowedOrgIds.Distinct().ToArray()
            };
}
