using System.Text;
using System.Text.RegularExpressions;
using Admin.Framework.Web;

namespace Admin.Server.Features.LowCode.Datasources;

/// <summary>
/// SQL 数据源安全校验器：基于词法掩码与关键字白名单校验只读 SELECT/WITH 语句及参数声明。
/// </summary>
public static partial class SqlDatasourceValidator
{
    /// <summary>数据源编码正则（与低代码页面编码规则一致）。</summary>
    public const string CodePattern = "^[a-z][a-z0-9_]{0,29}$";

    /// <summary>合法标识符正则（参数名、字段名）。</summary>
    public const string IdentifierPattern = "^[a-zA-Z_][a-zA-Z0-9_]{0,63}$";

    /// <summary>服务端自动注入的系统参数白名单。</summary>
    public static readonly IReadOnlySet<string> SystemParameters = new HashSet<string>(StringComparer.Ordinal)
    {
        "tenant_id",
        "user_id",
        "org_id",
        "keyword"
    };

    private static readonly HashSet<string> ForbiddenKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "CREATE", "TRUNCATE",
        "REPLACE", "MERGE", "EXEC", "EXECUTE", "ATTACH", "DETACH", "PRAGMA",
        "VACUUM", "GRANT", "REVOKE", "INTO", "CALL", "COPY", "LOAD", "SET"
    };

    [GeneratedRegex(CodePattern, RegexOptions.Compiled)]
    private static partial Regex CodeRegex();

    [GeneratedRegex(IdentifierPattern, RegexOptions.Compiled)]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"^(SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LeadingSelectOrWithRegex();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|DROP|ALTER|CREATE|TRUNCATE|REPLACE|MERGE|EXEC|EXECUTE|ATTACH|DETACH|PRAGMA|VACUUM|GRANT|REVOKE|INTO|CALL|COPY|LOAD|SET)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ForbiddenKeywordRegex();

    [GeneratedRegex(@"(?<![a-zA-Z0-9_@])@([a-zA-Z_][a-zA-Z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex ParameterRegex();

    /// <summary>校验数据源编码格式。</summary>
    public static bool IsValidCode(string? code)
        => !string.IsNullOrWhiteSpace(code) && CodeRegex().IsMatch(code);

    /// <summary>校验列名或参数名格式。</summary>
    public static bool IsValidIdentifier(string? identifier)
        => !string.IsNullOrWhiteSpace(identifier) && IdentifierRegex().IsMatch(identifier);

    /// <summary>判断参数名是否为系统保留参数（忽略大小写）。</summary>
    public static bool IsSystemParameter(string paramName)
        => SystemParameters.Contains(paramName)
           || SystemParameters.Any(s => string.Equals(s, paramName, StringComparison.OrdinalIgnoreCase))
           || paramName.StartsWith("__ds_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 规范化声明参数列表并执行安全校验，失败时抛出 <see cref="BizException"/>。
    /// </summary>
    public static IReadOnlyList<string> NormalizeAndValidateParams(IEnumerable<string>? declaredParams)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (declaredParams is null)
            return result;

        foreach (var raw in declaredParams)
        {
            var name = raw?.Trim();
            if (string.IsNullOrEmpty(name))
                throw new BizException("自定义参数名不能为空");

            if (!IsValidIdentifier(name))
                throw new BizException($"参数名 '{name}' 格式无效，仅允许字母、数字和下划线");

            if (name.StartsWith("__ds_", StringComparison.OrdinalIgnoreCase))
                throw new BizException($"参数名 '{name}' 为系统内部保留前缀");

            if (seen.Add(name))
            {
                result.Add(name);
            }
        }

        return result;
    }

    /// <summary>
    /// 对 SQL 语句及声明参数执行完整安全校验；不合法时抛出 <see cref="BizException"/>。
    /// </summary>
    public static void ValidateSql(string? sqlText, IReadOnlyCollection<string> declaredParams)
    {
        if (string.IsNullOrWhiteSpace(sqlText))
            throw new BizException("SQL 语句不能为空");

        // 1. 严格禁止分号与注释符号，防止多语句拼接或注释绕过
        if (sqlText.Contains(';', StringComparison.Ordinal)
            || sqlText.Contains("--", StringComparison.Ordinal)
            || sqlText.Contains("/*", StringComparison.Ordinal)
            || sqlText.Contains("*/", StringComparison.Ordinal))
        {
            throw new BizException("SQL 语句禁止包含分号或注释符号（;、--、/*、*/）");
        }

        // 2. 必须为单条 SELECT 或 WITH 开头语句
        var trimmed = sqlText.TrimStart();
        if (!LeadingSelectOrWithRegex().IsMatch(trimmed))
        {
            throw new BizException("SQL 数据源仅允许以 SELECT 或 WITH 开头的只读查询语句");
        }

        // 3. 掩码单引号字符串字面量，仅在代码区域检查危险关键字与参数引用
        var maskedSql = MaskSingleQuotedLiterals(trimmed);

        if (maskedSql.Contains("@@", StringComparison.Ordinal))
        {
            throw new BizException("SQL 语句不允许使用 @@ 系统变量");
        }

        var forbiddenMatch = ForbiddenKeywordRegex().Match(maskedSql);
        if (forbiddenMatch.Success && ForbiddenKeywords.Contains(forbiddenMatch.Value))
        {
            throw new BizException($"SQL 语句包含禁止使用的关键字 '{forbiddenMatch.Value.ToUpperInvariant()}'");
        }

        // 4. 提取 @param 并校验 @tenant_id 强制存在且所有参数均在白名单内
        var usedParams = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in ParameterRegex().Matches(maskedSql))
        {
            usedParams.Add(match.Groups[1].Value);
        }

        if (!usedParams.Contains("tenant_id"))
        {
            throw new BizException("SQL 语句必须包含 @tenant_id 租户隔离参数");
        }

        var declaredSet = new HashSet<string>(declaredParams, StringComparer.Ordinal);
        foreach (var used in usedParams)
        {
            if (SystemParameters.Contains(used))
                continue;

            if (!declaredSet.Contains(used))
            {
                throw new BizException($"SQL 语句引用了未声明的参数 '@{used}'");
            }
        }
    }

    /// <summary>
    /// 将单引号字符串字面量（含转义 ''）替换为空格占位符，避免字面量内容干扰关键字或参数扫描。
    /// </summary>
    internal static string MaskSingleQuotedLiterals(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        var inString = false;

        for (var i = 0; i < sql.Length; i++)
        {
            var ch = sql[i];
            if (!inString)
            {
                if (ch == '\'')
                {
                    inString = true;
                    sb.Append('\'');
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else
            {
                if (ch == '\'')
                {
                    // SQL 标准转义 ''
                    if (i + 1 < sql.Length && sql[i + 1] == '\'')
                    {
                        sb.Append("  ");
                        i++;
                    }
                    else
                    {
                        inString = false;
                        sb.Append('\'');
                    }
                }
                else
                {
                    sb.Append(' ');
                }
            }
        }

        if (inString)
        {
            throw new BizException("SQL 语句存在未闭合的单引号字符串");
        }

        return sb.ToString();
    }
}
