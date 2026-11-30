using System.Text.Json;
using Admin.Server.Features.LowCode.Runtime;
using FluentValidation;

namespace Admin.Server.Features.LowCode.Datasources;

/// <summary>
/// SQL 数据源列表分页查询参数。
/// </summary>
public sealed class SqlDatasourcePageQuery
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>页码（从 1 开始）。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页条数（1..200）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    /// <summary>关键字过滤（匹配编码或名称）。</summary>
    public string? Keyword { get; set; }
}

/// <summary>
/// SQL 数据源详情响应 DTO。
/// </summary>
public sealed class SqlDatasourceDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string SqlText { get; init; } = string.Empty;
    public List<string> Params { get; init; } = [];
    public string ValueField { get; init; } = string.Empty;
    public string LabelField { get; init; } = string.Empty;
    public int MaxRows { get; init; } = 200;
    public string? Description { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 新增或更新 SQL 数据源请求。
/// </summary>
public sealed class SaveSqlDatasourceRequest
{
    /// <summary>数据源唯一编码。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>数据源名称。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>只读查询 SQL。</summary>
    public string SqlText { get; set; } = string.Empty;

    /// <summary>声明的自定义参数名列表。</summary>
    public List<string>? Params { get; set; }

    /// <summary>选项值字段名。</summary>
    public string ValueField { get; set; } = string.Empty;

    /// <summary>选项显示标签字段名。</summary>
    public string LabelField { get; set; } = string.Empty;

    /// <summary>最大返回行数（1..200，默认 200）。</summary>
    public int MaxRows { get; set; } = 200;

    /// <summary>描述说明。</summary>
    public string? Description { get; set; }
}

/// <summary>
/// 临时 SQL 测试请求（保存前试运行）。
/// </summary>
public sealed class TestSqlDatasourceRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>待测试的 SQL 语句。</summary>
    public string SqlText { get; set; } = string.Empty;

    /// <summary>声明的自定义参数名列表。</summary>
    public List<string>? Params { get; set; }

    /// <summary>选项值字段名。</summary>
    public string ValueField { get; set; } = string.Empty;

    /// <summary>选项显示标签字段名。</summary>
    public string LabelField { get; set; } = string.Empty;

    /// <summary>最大返回行数（1..200）。</summary>
    public int MaxRows { get; set; } = 200;

    /// <summary>系统参数 @keyword 测试值。</summary>
    public string? Keyword { get; set; }

    /// <summary>页码。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页条数（1..200）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    /// <summary>测试传入的自定义参数值映射。</summary>
    public Dictionary<string, JsonElement>? ParamValues { get; set; }
}

/// <summary>
/// 已保存 SQL 数据源试运行请求。
/// </summary>
public sealed class TestSavedSqlDatasourceRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>关键字过滤。</summary>
    public string? Keyword { get; set; }

    /// <summary>页码。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页条数（1..200）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    /// <summary>自定义参数值映射。</summary>
    public Dictionary<string, JsonElement>? Params { get; set; }
}

/// <summary>
/// SQL 数据源试运行结果。
/// </summary>
public sealed class SqlDatasourceTestResult
{
    /// <summary>解析后的选项条目。</summary>
    public IReadOnlyList<RuntimeOptionItem> Items { get; init; } = [];

    /// <summary>匹配总条数。</summary>
    public int Total { get; init; }

    /// <summary>查询返回的结果列名集合。</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];
}

/// <summary>
/// 保存 SQL 数据源请求的输入校验器。
/// </summary>
public sealed class SaveSqlDatasourceRequestValidator : AbstractValidator<SaveSqlDatasourceRequest>
{
    public SaveSqlDatasourceRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("数据源编码不能为空")
            .Must(SqlDatasourceValidator.IsValidCode)
            .WithMessage("数据源编码必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("数据源名称不能为空")
            .MaximumLength(100).WithMessage("数据源名称长度不能超过100个字符");

        RuleFor(x => x.SqlText)
            .NotEmpty().WithMessage("SQL 语句不能为空")
            .MaximumLength(10000).WithMessage("SQL 语句长度不能超过10000个字符");

        RuleFor(x => x.ValueField)
            .NotEmpty().WithMessage("值字段不能为空")
            .Must(SqlDatasourceValidator.IsValidIdentifier)
            .WithMessage("值字段名格式无效");

        RuleFor(x => x.LabelField)
            .NotEmpty().WithMessage("显示字段不能为空")
            .Must(SqlDatasourceValidator.IsValidIdentifier)
            .WithMessage("显示字段名格式无效");

        RuleFor(x => x.MaxRows)
            .InclusiveBetween(1, 200).WithMessage("最大返回行数必须在 1 到 200 之间");

        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("描述长度不能超过500个字符");
    }
}
