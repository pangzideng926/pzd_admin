using Admin.Framework.Logging;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Admin.Framework.Web;

public sealed class FluentValidationFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.ModelState.IsValid)
        {
            var modelFailures = context.ModelState
                .Where(kv => kv.Value?.Errors.Count > 0)
                .SelectMany(kv => kv.Value!.Errors.Select(err =>
                    new ValidationFailure(kv.Key, string.IsNullOrWhiteSpace(err.ErrorMessage) ? "Invalid value." : err.ErrorMessage)));

            context.Result = new JsonResult(ValidationErrorFormatter.ToApiResult(modelFailures).WithTraceId(TraceContext.CurrentTraceId))
            {
                StatusCode = 400
            };
            return;
        }

        var failures = new List<ValidationFailure>();
        var serviceProvider = context.HttpContext.RequestServices;

        foreach (var arg in context.ActionArguments.Values)
        {
            if (arg is null)
                continue;

            var validatorType = typeof(IValidator<>).MakeGenericType(arg.GetType());
            if (serviceProvider.GetService(validatorType) is not IValidator validator)
                continue;

            var validationContext = new ValidationContext<object>(arg);
            var result = await validator.ValidateAsync(validationContext, context.HttpContext.RequestAborted);
            if (!result.IsValid)
                failures.AddRange(result.Errors);
        }

        if (failures.Count > 0)
        {
            context.Result = new JsonResult(ValidationErrorFormatter.ToApiResult(failures).WithTraceId(TraceContext.CurrentTraceId))
            {
                StatusCode = 400
            };
            return;
        }

        await next();
    }
}
