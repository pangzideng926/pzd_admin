using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.SerialRules.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.System.SerialRules;

public interface ISerialRuleService
{
    Task<PagedResult<SerialRuleDto>> GetPageAsync(SerialRulePageQuery query, CancellationToken ct = default);
    Task<SerialRuleDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<SerialRuleDto> CreateAsync(SerialRuleSaveRequest request, CancellationToken ct = default);
    Task<SerialRuleDto> UpdateAsync(long id, SerialRuleSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<SerialRulePreviewDto> PreviewAsync(string code, SerialRulePreviewRequest? request = null, CancellationToken ct = default);
}

public sealed class SerialRuleService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    TimeProvider? timeProvider = null) : ISerialRuleService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<SerialRuleDto>> GetPageAsync(
        SerialRulePageQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var resetBy = query.ResetBy?.Trim();

        var sugarQuery = db.Queryable<SysSerialRule>()
            .WhereIF(!string.IsNullOrEmpty(keyword), x => x.Code.Contains(keyword!) || x.Name.Contains(keyword!))
            .WhereIF(!string.IsNullOrEmpty(resetBy), x => x.ResetBy == resetBy!)
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<SerialRuleDto>
        {
            Items = items.Select(ToDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<SerialRuleDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysSerialRule>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("编号规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(entity);
    }

    public async Task<SerialRuleDto> CreateAsync(SerialRuleSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(x => x.Code == code, ct);
        if (exists)
        {
            throw new BizException($"编号规则编码 '{code}' 已存在");
        }

        var entity = new SysSerialRule
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = request.Name.Trim(),
            Pattern = request.Pattern.Trim(),
            ResetBy = request.ResetBy.Trim()
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<SerialRuleDto> UpdateAsync(long id, SerialRuleSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysSerialRule>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("编号规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysSerialRule>()
            .AnyAsync(x => x.Code == code && x.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"编号规则编码 '{code}' 已存在");
        }

        entity.Code = code;
        entity.Name = request.Name.Trim();
        entity.Pattern = request.Pattern.Trim();
        entity.ResetBy = request.ResetBy.Trim();

        await db.Updateable(entity)
            .UpdateColumns(x => new
            {
                x.Code,
                x.Name,
                x.Pattern,
                x.ResetBy,
                x.UpdatedAt,
                x.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(entity);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(x => x.Id == id, ct);
        if (!exists)
        {
            throw new BizException("编号规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        await db.SoftDeleteByIdAsync<SysSerialRule>(id, currentUser.UserId);
    }

    public async Task<SerialRulePreviewDto> PreviewAsync(
        string code,
        SerialRulePreviewRequest? request = null,
        CancellationToken ct = default)
    {
        var trimmedCode = code.Trim();
        var rule = await db.Queryable<SysSerialRule>()
            .Where(x => x.Code == trimmedCode)
            .FirstAsync(ct);

        var pattern = !string.IsNullOrWhiteSpace(request?.Pattern)
            ? request!.Pattern.Trim()
            : rule?.Pattern
              ?? throw new BizException("编号规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (!SerialRuleCodeHelper.HasValidSeqToken(pattern))
        {
            throw new BizException("编号格式必须包含有效的 {seq} 或 {seq:1-12} 占位符");
        }

        var resetBy = rule?.ResetBy ?? SerialRuleCodeHelper.InferResetByFromPattern(pattern);
        var ruleName = rule?.Name ?? trimmedCode;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var period = SerialRuleCodeHelper.ResolvePeriodKey(resetBy, utcNow);

        long nextSeq;
        if (request?.Seq is > 0)
        {
            nextSeq = request.Seq.Value;
        }
        else if (rule is not null)
        {
            var counter = await db.Queryable<SysSerialCounter>()
                .Where(c => c.RuleId == rule.Id && c.Period == period)
                .FirstAsync(ct);
            nextSeq = (counter?.Current ?? 0) + 1;
        }
        else
        {
            nextSeq = 1;
        }

        var preview = SerialRuleCodeHelper.FormatSerial(pattern, ruleName, utcNow, nextSeq);

        return new SerialRulePreviewDto
        {
            Code = trimmedCode,
            Pattern = pattern,
            ResetBy = resetBy,
            Period = period,
            NextSeq = nextSeq,
            Preview = preview
        };
    }

    private static SerialRuleDto ToDto(SysSerialRule entity) => new()
    {
        Id = entity.Id,
        Code = entity.Code,
        Name = entity.Name,
        Pattern = entity.Pattern,
        ResetBy = entity.ResetBy,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };
}
