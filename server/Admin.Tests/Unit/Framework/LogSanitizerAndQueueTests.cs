using System.Text.Json;
using Admin.Framework.Logging;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Admin.Tests.Unit.Framework;

public sealed class LogSanitizerAndQueueTests
{
    private sealed class FailingBackgroundLogWriter : IBackgroundLogWriter
    {
        public int Attempts { get; private set; }

        public Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default)
        {
            Attempts++;
            throw new InvalidOperationException("Simulated database write failure");
        }
    }

    private sealed class CapturingBackgroundLogWriter : IBackgroundLogWriter
    {
        private readonly List<LogEntryBase> _captured = [];
        private readonly Lock _sync = new();

        public IReadOnlyList<LogEntryBase> Captured
        {
            get
            {
                lock (_sync)
                {
                    return _captured.ToArray();
                }
            }
        }

        public Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _captured.AddRange(entries);
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void SanitizeJson_ShouldMaskNestedAndArraySensitiveFields_CaseInsensitively()
    {
        var input = """
        {
          "account": "alice",
          "password": "my-secret-password",
          "PasswordHash": "hash-val",
          "nested": {
            "oldPwd": "123456",
            "apiToken": "tok-abc",
            "client_secret": "sec-xyz",
            "normalField": "keep-me"
          },
          "items": [
            { "accessToken": "item-tok-1", "name": "A" },
            { "userPwd": "item-pwd-2", "name": "B" }
          ]
        }
        """;

        var sanitized = LogSanitizer.SanitizeJson(input)!;
        using var doc = JsonDocument.Parse(sanitized);
        var root = doc.RootElement;

        root.GetProperty("account").GetString().Should().Be("alice");
        root.GetProperty("password").GetString().Should().Be("***");
        root.GetProperty("PasswordHash").GetString().Should().Be("***");
        root.GetProperty("nested").GetProperty("oldPwd").GetString().Should().Be("***");
        root.GetProperty("nested").GetProperty("apiToken").GetString().Should().Be("***");
        root.GetProperty("nested").GetProperty("client_secret").GetString().Should().Be("***");
        root.GetProperty("nested").GetProperty("normalField").GetString().Should().Be("keep-me");

        var items = root.GetProperty("items");
        items[0].GetProperty("accessToken").GetString().Should().Be("***");
        items[0].GetProperty("name").GetString().Should().Be("A");
        items[1].GetProperty("userPwd").GetString().Should().Be("***");
        items[1].GetProperty("name").GetString().Should().Be("B");
    }

    [Fact]
    public void SanitizeQueryString_ShouldMaskSensitiveKeys()
    {
        var raw = "?page=1&token=secret-jwt&userPassword=abc123&pwd=xyz&clientSecret=s1&keyword=hello";

        var sanitized = LogSanitizer.SanitizeQueryString(raw)!;

        sanitized.Should().Contain("page=1");
        sanitized.Should().Contain("keyword=hello");
        sanitized.Should().Contain("token=***");
        sanitized.Should().Contain("userPassword=***");
        sanitized.Should().Contain("pwd=***");
        sanitized.Should().Contain("clientSecret=***");
        sanitized.Should().NotContain("secret-jwt");
        sanitized.Should().NotContain("abc123");
    }

    [Fact]
    public void Truncate_ShouldCapAt4096AndAppendTruncatedSuffix()
    {
        var oversized = new string('x', 5000);

        var truncated = LogSanitizer.Truncate(oversized)!;

        truncated.Should().EndWith(LogSanitizer.TruncatedSuffix);
        truncated.Length.Should().BeLessThanOrEqualTo(LogSanitizer.MaxLength);
        truncated.Length.Should().Be(LogSanitizer.MaxLength);
    }

    [Fact]
    public void SanitizeJson_OversizedPayload_ShouldMaskFirstAndTruncate()
    {
        var largeNote = new string('a', 5000);
        var json = JsonSerializer.Serialize(new { password = "secret-value", note = largeNote });

        var sanitized = LogSanitizer.SanitizeJson(json)!;

        sanitized.Should().Contain("\"password\":\"***\"");
        sanitized.Should().NotContain("secret-value");
        sanitized.Should().EndWith(LogSanitizer.TruncatedSuffix);
        sanitized.Length.Should().BeLessThanOrEqualTo(LogSanitizer.MaxLength);
    }

    [Fact]
    public async Task BackgroundQueue_WhenWriterThrows_ShouldIsolateFailureAndDrain()
    {
        var failingWriter = new FailingBackgroundLogWriter();
        var services = new ServiceCollection();
        services.AddSingleton<ChannelBackgroundLogQueue>();
        services.AddSingleton<IBackgroundLogQueue>(sp => sp.GetRequiredService<ChannelBackgroundLogQueue>());
        services.AddScoped<IBackgroundLogWriter>(_ => failingWriter);
        services.AddHostedService<LogQueueHostedService>();

        await using var provider = services.BuildServiceProvider();
        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var hs in hostedServices)
            await hs.StartAsync(CancellationToken.None);

        try
        {
            var queue = provider.GetRequiredService<IBackgroundLogQueue>();
            queue.Enqueue(new LoginLogEntry
            {
                TenantId = 1,
                TenantCode = "default",
                Account = "admin",
                Success = true
            }).Should().BeTrue();

            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue();
            failingWriter.Attempts.Should().BeGreaterThanOrEqualTo(1);
        }
        finally
        {
            foreach (var hs in hostedServices)
                await hs.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task BackgroundQueue_ShouldDeliverAllEntriesToWriterBeforeDrainCompletes()
    {
        var writer = new CapturingBackgroundLogWriter();
        var services = new ServiceCollection();
        services.AddSingleton<ChannelBackgroundLogQueue>();
        services.AddSingleton<IBackgroundLogQueue>(sp => sp.GetRequiredService<ChannelBackgroundLogQueue>());
        services.AddScoped<IBackgroundLogWriter>(_ => writer);
        services.AddHostedService<LogQueueHostedService>();

        await using var provider = services.BuildServiceProvider();
        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var hs in hostedServices)
            await hs.StartAsync(CancellationToken.None);

        try
        {
            var queue = provider.GetRequiredService<IBackgroundLogQueue>();
            for (var i = 0; i < 10; i++)
            {
                queue.Enqueue(new OpLogEntry
                {
                    TenantId = 1,
                    Module = "Test",
                    Action = $"Action-{i}",
                    Method = "POST",
                    Url = "/api/v1/test"
                });
            }

            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue();
            writer.Captured.Should().HaveCount(10);
        }
        finally
        {
            foreach (var hs in hostedServices)
                await hs.StopAsync(CancellationToken.None);
        }
    }
}
