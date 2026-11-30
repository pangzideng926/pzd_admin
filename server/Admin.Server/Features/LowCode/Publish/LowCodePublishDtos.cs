using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Designs;

namespace Admin.Server.Features.LowCode.Publish;

public sealed class PublishFormRequest
{
    public long? ParentMenuId { get; set; }
    public bool ConfirmDestructive { get; set; }
}

public sealed class PublishPreviewDto
{
    public bool HasDestructiveChanges { get; init; }
    public IReadOnlyList<DdlChangeItem> Changes { get; init; } = [];
}

public sealed class PublishOutcome
{
    public bool RequiresConfirmation { get; init; }
    public IReadOnlyList<DdlChangeItem> Changes { get; init; } = [];
    public LowCodeFormDto? Form { get; init; }

    public static PublishOutcome NeedConfirmation(IReadOnlyList<DdlChangeItem> changes)
        => new()
        {
            RequiresConfirmation = true,
            Changes = changes
        };

    public static PublishOutcome Succeeded(LowCodeFormDto form, IReadOnlyList<DdlChangeItem> changes)
        => new()
        {
            RequiresConfirmation = false,
            Changes = changes,
            Form = form
        };
}
