namespace Admin.Framework.Logging;

[AttributeUsage(AttributeTargets.Method)]
public sealed class OpLogAttribute(string action, string? module = null) : Attribute
{
    public string Action { get; } = action;
    public string? Module { get; } = module;
}
