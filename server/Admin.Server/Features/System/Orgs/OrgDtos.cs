using FluentValidation;

namespace Admin.Server.Features.System.Orgs;

public sealed class OrgTreeQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class OrgTreeNode
{
    public long Id { get; set; }
    public long ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Type { get; set; }
    public int Sort { get; set; }
    public string TreePath { get; set; } = "/";
    public int Status { get; set; }
    public List<OrgTreeNode>? Children { get; set; }
}

public sealed class OrgSaveRequest
{
    public long? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Type { get; set; } = 1;
    public int Sort { get; set; }
    public int Status { get; set; } = 1;
}

public sealed class OrgSaveRequestValidator : AbstractValidator<OrgSaveRequest>
{
    public OrgSaveRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("机构名称不能为空")
            .MaximumLength(100).WithMessage("机构名称长度不能超过100个字符");

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("机构编码不能为空")
            .MaximumLength(64).WithMessage("机构编码长度不能超过64个字符");

        RuleFor(x => x.Type)
            .InclusiveBetween(1, 2).WithMessage("机构类型必须为1(公司)或2(部门)");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}
