using System.Globalization;
using System.Text.RegularExpressions;

namespace Admin.Server.Features.MasterData.Services;

/// <summary>
/// BOM 与工艺路线版本号及编码自动递增共享辅助类。
/// </summary>
internal static partial class MasterDataVersionHelper
{
    [GeneratedRegex(@"^(?<prefix>[Vv]?)(?<major>\d+)(?<suffix>\.\d+)?$", RegexOptions.Compiled)]
    private static partial Regex VersionRegex();

    public static string ResolveNextVersion(string currentVersion, IReadOnlySet<string> existingVersions, string? requestedVersion)
    {
        if (!string.IsNullOrWhiteSpace(requestedVersion))
        {
            return requestedVersion.Trim();
        }

        var candidate = IncrementVersion(currentVersion);
        var safety = 0;
        while (existingVersions.Contains(candidate) && safety++ < 1000)
        {
            candidate = IncrementVersion(candidate);
        }

        return candidate;
    }

    public static string IncrementVersion(string? currentVersion)
    {
        var raw = string.IsNullOrWhiteSpace(currentVersion) ? "V1.0" : currentVersion.Trim();
        var match = VersionRegex().Match(raw);
        if (match.Success && int.TryParse(match.Groups["major"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major))
        {
            var prefix = string.IsNullOrEmpty(match.Groups["prefix"].Value) ? "V" : match.Groups["prefix"].Value;
            var suffix = match.Groups["suffix"].Value;
            return $"{prefix}{major + 1}{suffix}";
        }

        return raw.Length <= 28 ? $"{raw}-V2" : "V2.0";
    }

    public static string ResolveUniqueRoutingCode(
        string sourceCode,
        string sourceVersion,
        string nextVersion,
        IReadOnlySet<string> existingCodes,
        string? requestedCode)
    {
        if (!string.IsNullOrWhiteSpace(requestedCode))
        {
            return requestedCode.Trim();
        }

        var baseCode = sourceCode.Trim();
        var verSuffix = $"-{sourceVersion.Trim()}";
        if (baseCode.EndsWith(verSuffix, StringComparison.OrdinalIgnoreCase) && baseCode.Length > verSuffix.Length)
        {
            baseCode = baseCode[..^verSuffix.Length];
        }

        var candidate = TruncateCode($"{baseCode}-{nextVersion}", 64);
        var seq = 2;
        while (existingCodes.Contains(candidate) && seq < 1000)
        {
            candidate = TruncateCode($"{baseCode}-{nextVersion}-{seq++}", 64);
        }

        return candidate;
    }

    private static string TruncateCode(string value, int maxLen)
        => value.Length <= maxLen ? value : value[..maxLen];
}
