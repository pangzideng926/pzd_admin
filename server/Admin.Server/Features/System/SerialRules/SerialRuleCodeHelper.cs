using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Admin.Framework.Web;
using Admin.Server.Features.System.SerialRules.Entities;

namespace Admin.Server.Features.System.SerialRules;

/// <summary>
/// 编号规则编码构建、周期解析与格式化公共辅助类。
/// </summary>
public static partial class SerialRuleCodeHelper
{
    public const string DefaultLowCodePattern = "{PAGE_CODE_UPPER}-{yyyyMMdd}-{seq:4}";
    private const int MaxRuleCodeLength = 64;

    [GeneratedRegex(@"\{seq(?::(\d+))?\}", RegexOptions.Compiled)]
    private static partial Regex SeqTokenRegex();

    /// <summary>
    /// 构造低代码页面字段对应的稳定编号规则编码（格式 <c>lc_{pageCode}_{fieldCode}</c>，超 64 位时截取并附加 8 位哈希）。
    /// </summary>
    public static string BuildLowCodeRuleCode(string pageCode, string fieldCode)
    {
        var raw = $"lc_{pageCode.Trim()}_{fieldCode.Trim()}";
        if (raw.Length <= MaxRuleCodeLength)
        {
            return raw;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..8];
        var prefixLen = MaxRuleCodeLength - 1 - hash.Length;
        return $"{raw[..prefixLen]}_{hash}";
    }

    /// <summary>
    /// 根据模板中的日期占位符推断重置周期（Day / Month / Year / Never）。
    /// </summary>
    public static string InferResetByFromPattern(string pattern)
    {
        if (pattern.Contains("{yyyyMMdd}", StringComparison.Ordinal)
            || pattern.Contains("{yyMMdd}", StringComparison.Ordinal)
            || pattern.Contains("{dd}", StringComparison.Ordinal))
        {
            return SerialResetBy.Day;
        }

        if (pattern.Contains("{yyyyMM}", StringComparison.Ordinal)
            || pattern.Contains("{yyMM}", StringComparison.Ordinal)
            || pattern.Contains("{MM}", StringComparison.Ordinal))
        {
            return SerialResetBy.Month;
        }

        if (pattern.Contains("{yyyy}", StringComparison.Ordinal)
            || pattern.Contains("{yy}", StringComparison.Ordinal))
        {
            return SerialResetBy.Year;
        }

        return SerialResetBy.Never;
    }

    /// <summary>
    /// 根据旧版 <c>lc_serial_seq.period_key</c> 推断重置周期与默认模板。
    /// </summary>
    public static (string ResetBy, string Pattern) InferFromLegacyPeriodKey(string pageCode, string periodKey)
    {
        var prefix = pageCode.Trim().ToUpperInvariant();
        if (periodKey.Length == 8 && periodKey.All(char.IsDigit))
        {
            return (SerialResetBy.Day, $"{prefix}-{{yyyyMMdd}}-{{seq:4}}");
        }

        if (periodKey.Length == 6 && periodKey.All(char.IsDigit))
        {
            return (SerialResetBy.Month, $"{prefix}-{{yyyyMM}}-{{seq:4}}");
        }

        if (periodKey.Length == 4 && periodKey.All(char.IsDigit))
        {
            return (SerialResetBy.Year, $"{prefix}-{{yyyy}}-{{seq:4}}");
        }

        return (SerialResetBy.Never, $"{prefix}-{{seq:4}}");
    }

    /// <summary>
    /// 按规则重置策略与当前 UTC 时间解析周期键。
    /// </summary>
    public static string ResolvePeriodKey(string resetBy, DateTime utcNow)
        => resetBy switch
        {
            SerialResetBy.Day => utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            SerialResetBy.Month => utcNow.ToString("yyyyMM", CultureInfo.InvariantCulture),
            SerialResetBy.Year => utcNow.ToString("yyyy", CultureInfo.InvariantCulture),
            _ => "ALL"
        };

    /// <summary>
    /// 判断模板中是否包含合法的 <c>{seq}</c> 或 <c>{seq:N}</c> 占位符。
    /// </summary>
    public static bool HasValidSeqToken(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var matches = SeqTokenRegex().Matches(pattern);
        if (matches.Count == 0)
            return false;

        foreach (Match m in matches)
        {
            if (m.Groups[1].Success)
            {
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
                    || width is < 1 or > 12)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// 使用指定序号格式化编号；若序号超出 <c>{seq:N}</c> 所允许的最大值，抛出 HTTP 422 <see cref="BizException"/> 且明确包含规则名称。
    /// </summary>
    public static string FormatSerial(string pattern, string ruleName, DateTime utcNow, long seq)
    {
        var matches = SeqTokenRegex().Matches(pattern);
        foreach (Match match in matches)
        {
            var width = ParseWidth(match);
            var maxSeq = ComputeMaxForDigits(width);
            if (seq > maxSeq)
            {
                throw new BizException(
                    $"编号规则「{ruleName}」流水号已用满（最大 {maxSeq}），无法继续生成",
                    422,
                    422);
            }
        }

        var result = pattern
            .Replace("{yyyyMMdd}", utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyMMdd}", utcNow.ToString("yyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyyyMM}", utcNow.ToString("yyyyMM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyMM}", utcNow.ToString("yyMM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyyy}", utcNow.ToString("yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yy}", utcNow.ToString("yy", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{MM}", utcNow.ToString("MM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{dd}", utcNow.ToString("dd", CultureInfo.InvariantCulture), StringComparison.Ordinal);

        result = SeqTokenRegex().Replace(result, match =>
        {
            var width = ParseWidth(match);
            return seq.ToString($"D{width}", CultureInfo.InvariantCulture);
        });

        return result;
    }

    private static int ParseWidth(Match match)
    {
        if (match.Groups[1].Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed is >= 1 and <= 12)
        {
            return parsed;
        }

        return 4;
    }

    private static long ComputeMaxForDigits(int width)
    {
        long power = 1;
        for (var i = 0; i < width; i++)
        {
            power *= 10;
        }

        return power - 1;
    }
}
