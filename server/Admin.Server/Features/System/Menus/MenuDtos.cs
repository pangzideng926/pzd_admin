using Admin.Server.Features.System.Menus.Entities;
using FluentValidation;

namespace Admin.Server.Features.System.Menus;

public static class MenuClientNames
{
    public const string Web = "web";
    public const string Mobile = "mobile";
    public const string All = "all";

    public static string ToClientString(this MenuClient client) => client switch
    {
        MenuClient.Web => Web,
        MenuClient.Mobile => Mobile,
        MenuClient.All => All,
        _ => Web
    };

    public static bool TryParse(string? value, out MenuClient client)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case Web:
                client = MenuClient.Web;
                return true;
            case Mobile:
                client = MenuClient.Mobile;
                return true;
            case All:
                client = MenuClient.All;
                return true;
            default:
                client = MenuClient.Web;
                return false;
        }
    }
}

public sealed class MenuTreeNodeDto
{
    public long Id { get; init; }
    public long? ParentId { get; init; }
    public MenuType Type { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Path { get; init; }
    public string? Component { get; init; }
    public string? Icon { get; init; }
    public string? PermissionCode { get; init; }
    public int Sort { get; init; }
    public bool Visible { get; init; }
    public bool KeepAlive { get; init; }
    public long? LowCodeFormId { get; init; }
    public string? LowCodeFormCode { get; init; }
    public string Client { get; init; } = MenuClientNames.Web;
    public List<MenuTreeNodeDto>? Children { get; set; }
}

public sealed class MenuSaveRequest
{
    public long? ParentId { get; set; }
    public MenuType Type { get; set; } = MenuType.Menu;
    public string Title { get; set; } = string.Empty;
    public string? Path { get; set; }
    public string? Component { get; set; }
    public string? Icon { get; set; }
    public string? PermissionCode { get; set; }
    public int Sort { get; set; }
    public bool Visible { get; set; } = true;
    public bool KeepAlive { get; set; }
    public long? LowCodeFormId { get; set; }
    public string Client { get; set; } = MenuClientNames.Web;
}

public sealed class MenuSaveRequestValidator : AbstractValidator<MenuSaveRequest>
{
    public MenuSaveRequestValidator()
    {
        RuleFor(x => x.Title)
            .NotEmpty().WithMessage("菜单标题不能为空")
            .MaximumLength(100).WithMessage("菜单标题长度不能超过100");

        RuleFor(x => x.Type)
            .IsInEnum().WithMessage("菜单类型无效");

        RuleFor(x => x.Client)
            .NotEmpty().WithMessage("适用终端不能为空")
            .Must(c => MenuClientNames.TryParse(c, out _))
            .WithMessage("适用终端只能为 web、mobile 或 all");

        RuleFor(x => x.PermissionCode)
            .NotEmpty().WithMessage("按钮类型菜单必须填写权限标识")
            .When(x => x.Type == MenuType.Button);

        RuleFor(x => x.PermissionCode)
            .MaximumLength(128).WithMessage("权限标识长度不能超过128");
    }
}

public static class MenuTreeBuilder
{
    public static MenuTreeNodeDto ToDto(SysMenu menu, List<MenuTreeNodeDto>? children = null) => new()
    {
        Id = menu.Id,
        ParentId = menu.ParentId == 0 ? null : menu.ParentId,
        Type = menu.Type,
        Title = menu.Title,
        Path = menu.Path,
        Component = menu.Component,
        Icon = menu.Icon,
        PermissionCode = menu.PermissionCode,
        Sort = menu.Sort,
        Visible = menu.Visible,
        KeepAlive = menu.KeepAlive,
        LowCodeFormId = menu.LowCodeFormId,
        LowCodeFormCode = null,
        Client = menu.Client.ToClientString(),
        Children = children
    };

    public static List<MenuTreeNodeDto> BuildTree(IEnumerable<SysMenu> menus)
    {
        var ordered = menus
            .OrderBy(m => m.Sort)
            .ThenBy(m => m.Id)
            .ToList();

        var nodeMap = ordered.ToDictionary(
            m => m.Id,
            m => ToDto(m));

        var roots = new List<MenuTreeNodeDto>();

        foreach (var menu in ordered)
        {
            var dto = nodeMap[menu.Id];
            if (menu.ParentId != 0 && nodeMap.TryGetValue(menu.ParentId, out var parent))
            {
                parent.Children ??= [];
                parent.Children.Add(dto);
            }
            else
            {
                roots.Add(dto);
            }
        }

        return roots;
    }
}
