namespace Admin.Server.Features.Onboarding;

public sealed class OnboardingImportPageRefDto
{
    public string PageCode { get; set; } = string.Empty;
    public string PageName { get; set; } = string.Empty;
    public string? PermissionCode { get; set; }
}

public sealed class OnboardingStepMetricDto
{
    public string Label { get; set; } = string.Empty;
    public int Value { get; set; }
}

public sealed class OnboardingStepDto
{
    public string Key { get; set; } = string.Empty;
    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Completed { get; set; }
    public int Count { get; set; }
    public string Summary { get; set; } = string.Empty;
    public IReadOnlyList<OnboardingStepMetricDto> Metrics { get; set; } = [];
    public string ManagePath { get; set; } = string.Empty;
    public string? ManageLabel { get; set; }
    public IReadOnlyList<OnboardingImportPageRefDto> ImportPages { get; set; } = [];
}

public sealed class OnboardingStatusDto
{
    public bool IsCompleted { get; set; }
    public bool Dismissed { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int CompletedStepCount { get; set; }
    public int TotalStepCount { get; set; }
    public IReadOnlyList<OnboardingStepDto> Steps { get; set; } = [];
}
