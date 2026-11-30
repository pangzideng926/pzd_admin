using System.Text.Json;

namespace Admin.Server.Features.LowCode.Runtime;

public sealed class LowCodeRuntimeMetaDto
{
    public long FormId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Version { get; init; }
    public string DesignJson { get; init; } = string.Empty;
    public string? SchemaJson { get; init; }
    public string? ListJson { get; init; }
    public IReadOnlyList<LowCodeRuntimeTableMetaDto> Tables { get; init; } = [];
    public IReadOnlyDictionary<string, string> FieldPermissions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

public sealed class LowCodeRuntimeTableMetaDto
{
    public long Id { get; init; }
    public int Role { get; init; }
    public string Code { get; init; } = string.Empty;
    public string PhysicalName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Sort { get; init; }
    public IReadOnlyList<LowCodeRuntimeColumnMetaDto> Columns { get; init; } = [];
}

public sealed class LowCodeRuntimeColumnMetaDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string DataType { get; init; } = "string";
    public int? Length { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool Required { get; init; }
    public bool Unique { get; init; }
    public string? DefaultValue { get; init; }
    public string? DictCode { get; init; }
    public int Sort { get; init; }
    public bool ListShow { get; init; }
    public bool ListSearch { get; init; }
    public bool ListSortable { get; init; }
    public int? ListWidth { get; init; }
}

public sealed class LowCodePageRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    public string? Keyword { get; set; }
    public Dictionary<string, JsonElement>? Filters { get; set; }
    public string? SortBy { get; set; }
    public bool SortDesc { get; set; }
}

public sealed class LowCodeCreateResultDto
{
    public string Id { get; init; } = string.Empty;
}

public sealed class LowCodeDeleteRequest
{
    public long[] Ids { get; set; } = [];
}
