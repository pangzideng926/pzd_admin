using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_partner</c> 往来单位主数据系统数据源声明（含联系人明细页签 <c>contacts</c>，Spec §9.4）。
/// </summary>
public sealed class MdPartnerSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_partner";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "单位编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "单位名称", "string", Length: 200, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("short_name", "简称", "string", Length: 100, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("is_supplier", "是否供应商", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("is_customer", "是否客户", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("contact_name", "联系人", "string", Length: 64, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("phone", "联系电话", "string", Length: 32, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("address", "地址", "string", Length: 255, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("tax_no", "税号", "string", Length: 64, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "text", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> ContactFieldList =
    [
        new("name", "姓名", "string", Length: 64, Control: "input", Editable: true, Required: true),
        new("title", "职务", "string", Length: 64, Control: "input", Editable: true, Required: false),
        new("phone", "电话", "string", Length: 32, Control: "input", Editable: true, Required: false),
        new("email", "邮箱", "string", Length: 120, Control: "input", Editable: true, Required: false),
        new("is_default", "是否默认", "bool", Control: "switch", Editable: true, Required: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemDetailDescriptor> DetailTableList =
    [
        new("contacts", "联系人", "md_partner_contact", ContactFieldList)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["contacts"] = ContactFieldList
        };

    private static readonly IReadOnlyList<string> FilterableList =
        MasterDataSystemBindingHelper.BuildFilterableFields(HeaderFieldList);

    private static readonly IReadOnlyList<string> SortableList =
        MasterDataSystemBindingHelper.BuildSortableFields(HeaderFieldList);

    public string Code => SourceCode;
    public string Name => "往来单位";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_partner";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => DetailTableList;
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => DetailFieldMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_partner</c> 往来单位领域写入适配器（往来类型校验、联系人明细维护与引用守卫）。
/// </summary>
public sealed class MdPartnerSystemPageWriter(
    IPartnerQueries partnerQueries,
    IMasterDataReferenceGuard referenceGuard) : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdPartnerSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "单位编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "单位名称");

        MdPartner? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdPartner>()
                .Where(p => p.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("往来单位不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var (isSupplier, isCustomer) = ResolvePartnerFlags(h, existing);
        if (!isSupplier && !isCustomer)
        {
            throw new BizException("往来单位必须至少勾选「供应商」或「客户」之一", 422, 422);
        }

        var status = MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled);
        if (existing is not null)
        {
            var targetStatus = h.ContainsKey("status") ? status : existing.Status;
            await EnsureCanDisableIfTransitionedAsync(existing.Status, targetStatus, existing.Id, ct);
        }

        if (context.DetailRows.TryGetValue("contacts", out var contacts) && contacts.Count > 0)
        {
            var defaultCount = 0;
            for (var i = 0; i < contacts.Count; i++)
            {
                var row = contacts[i];
                _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "name", $"联系人第 {i + 1} 行姓名");
                if (MasterDataSystemBindingHelper.ReadBool(row, "is_default", false))
                {
                    defaultCount++;
                }
            }

            if (defaultCount > 1)
            {
                throw new BizException("同一往来单位最多只能设置一个默认联系人", 422, 422);
            }
        }
    }

    public override async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var h = context.HeaderValues;
        var now = DateTime.UtcNow;
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "单位编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "单位名称");

        await partnerQueries.EnsureCodeUniqueAsync(code, context.IsUpdate ? context.RecordId : null, ct);

        long headerId;
        if (!context.IsUpdate)
        {
            headerId = MasterDataSystemBindingHelper.ResolveNewId(context);
            var (isSupplier, isCustomer) = ResolvePartnerFlags(h, null);

            var entity = new MdPartner
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                ShortName = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "short_name"),
                IsSupplier = isSupplier,
                IsCustomer = isCustomer,
                ContactName = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "contact_name"),
                Phone = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "phone"),
                Address = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "address"),
                TaxNo = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "tax_no"),
                Status = MasterDataSystemBindingHelper.ReadStatus(h, MasterDataStatus.Enabled),
                Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark"),
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };

            await db.Insertable(entity).ExecuteCommandAsync(ct);
        }
        else
        {
            headerId = context.RecordId;
            var existing = await db.Queryable<MdPartner>()
                .Where(p => p.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("往来单位不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;
            var (isSupplier, isCustomer) = ResolvePartnerFlags(h, existing);

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("short_name")) existing.ShortName = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "short_name");
            existing.IsSupplier = isSupplier;
            existing.IsCustomer = isCustomer;
            if (h.ContainsKey("contact_name")) existing.ContactName = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "contact_name");
            if (h.ContainsKey("phone")) existing.Phone = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "phone");
            if (h.ContainsKey("address")) existing.Address = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "address");
            if (h.ContainsKey("tax_no")) existing.TaxNo = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "tax_no");
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(p => new
                {
                    p.Code,
                    p.Name,
                    p.ShortName,
                    p.IsSupplier,
                    p.IsCustomer,
                    p.ContactName,
                    p.Phone,
                    p.Address,
                    p.TaxNo,
                    p.Status,
                    p.Remark,
                    p.Version,
                    p.UpdatedBy,
                    p.UpdatedAt
                })
                .Where(p => p.Id == headerId && p.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }

        if (context.DetailRows.TryGetValue("contacts", out var contacts))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdPartnerContact>(c => c.HeaderId == headerId, context.UserId);
            }

            if (contacts.Count > 0)
            {
                var entities = contacts.Select((row, idx) => new MdPartnerContact
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    Name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "name", "联系人姓名"),
                    Title = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "title"),
                    Phone = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "phone"),
                    Email = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "email"),
                    IsDefault = MasterDataSystemBindingHelper.ReadBool(row, "is_default", false),
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();

                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }

        return headerId;
    }

    public override async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var items = await context.Db.Queryable<MdPartner>()
            .Where(p => context.Ids.Contains(p.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分往来单位不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);

        await context.Db.SoftDeleteAsync<MdPartnerContact>(c => context.Ids.Contains(c.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdPartner>(p => context.Ids.Contains(p.Id), context.UserId);
    }

    private static (bool IsSupplier, bool IsCustomer) ResolvePartnerFlags(
        IDictionary<string, object?> h,
        MdPartner? existing)
    {
        var hasPartnerType = h.ContainsKey("partner_type");
        var partnerType = hasPartnerType
            ? MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "partner_type")
            : null;

        if (partnerType is not null)
        {
            switch (partnerType.ToLowerInvariant())
            {
                case "supplier":
                    return (true, MasterDataSystemBindingHelper.ReadBool(h, "is_customer", false));
                case "customer":
                    return (MasterDataSystemBindingHelper.ReadBool(h, "is_supplier", false), true);
                case "both":
                    return (true, true);
                default:
                    throw new BizException($"不支持的往来类型 '{partnerType}'，仅支持 supplier / customer / both", 422, 422);
            }
        }

        var isSupplier = h.ContainsKey("is_supplier")
            ? MasterDataSystemBindingHelper.ReadBool(h, "is_supplier", existing?.IsSupplier ?? false)
            : existing?.IsSupplier ?? false;
        var isCustomer = h.ContainsKey("is_customer")
            ? MasterDataSystemBindingHelper.ReadBool(h, "is_customer", existing?.IsCustomer ?? false)
            : existing?.IsCustomer ?? false;

        return (isSupplier, isCustomer);
    }
}
