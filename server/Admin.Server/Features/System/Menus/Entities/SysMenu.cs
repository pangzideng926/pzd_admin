using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Menus.Entities;

public enum MenuType
{
    Directory = 1,
    Menu = 2,
    Button = 3
}

public enum MenuClient
{
    Web = 1,
    Mobile = 2,
    All = 3
}

[SugarTable("sys_menu")]
public class SysMenu : PlatformEntityBase
{
    [SugarColumn(ColumnName = "parent_id")]
    public long ParentId { get; set; }

    [SugarColumn(ColumnName = "type")]
    public MenuType Type { get; set; } = MenuType.Menu;

    [SugarColumn(ColumnName = "title", Length = 100)]
    public string Title { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "path", Length = 200, IsNullable = true)]
    public string? Path { get; set; }

    [SugarColumn(ColumnName = "component", Length = 200, IsNullable = true)]
    public string? Component { get; set; }

    [SugarColumn(ColumnName = "icon", Length = 100, IsNullable = true)]
    public string? Icon { get; set; }

    [SugarColumn(ColumnName = "permission_code", Length = 128, IsNullable = true)]
    public string? PermissionCode { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "visible")]
    public bool Visible { get; set; } = true;

    [SugarColumn(ColumnName = "keep_alive")]
    public bool KeepAlive { get; set; }

    [SugarColumn(ColumnName = "low_code_form_id", IsNullable = true)]
    public long? LowCodeFormId { get; set; }

    [SugarColumn(ColumnName = "client")]
    public MenuClient Client { get; set; } = MenuClient.Web;
}
