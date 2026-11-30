using System.Text.Json;
using FluentValidation.Results;

namespace Admin.Framework.Web;

public sealed record FieldValidationError(string Field, string Message);

public static class ValidationErrorFormatter
{
    public static ApiResult ToApiResult(IEnumerable<ValidationFailure> failures)
    {
        var errors = failures
            .Select(f => new FieldValidationError(
                ToCamelCasePropertyPath(f.PropertyName),
                f.ErrorMessage))
            .ToArray();

        return ApiResult.Fail(400, "参数校验失败", new { errors });
    }

    private static string ToCamelCasePropertyPath(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
            return string.Empty;

        var segments = propertyName.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = JsonNamingPolicy.CamelCase.ConvertName(segments[i]);
        }
        return string.Join('.', segments);
    }
}
