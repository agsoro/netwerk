using Netwerk.Core;
using Xunit;

namespace Netwerk.Core.Tests;

public sealed class ConfigAndLogTests
{
    [Fact]
    public void Validate_DefaultConfig_ReturnsNoErrors()
    {
        var config = new NetwerkConfig();
        var errors = ConfigValidator.Validate(config);
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_InvalidPortAndCidr_ReturnsErrors()
    {
        var config = new NetwerkConfig();
        config.Server.Port = 0;
        config.Server.BasePath = "no-slash";
        config.Server.Auth.TrustedProxies = ["not-an-ip", "10.0.0.0/99"];
        config.Polling.DefaultPollIntervalSeconds = 1;

        var errors = ConfigValidator.Validate(config);
        Assert.True(errors.Count >= 4);
    }

    [Fact]
    public void LogBuffer_SeparatesDebugFromMainEntries()
    {
        var buffer = new LogBuffer(maxMainEntries: 5, maxDebugEntries: 3);
        buffer.Add(LogSeverity.Debug, "Test", "debug-1");
        buffer.Add(LogSeverity.Info, "Test", "info-1");
        buffer.Add(LogSeverity.Warning, "Test", "warn-1");
        buffer.Add(LogSeverity.Error, "Test", "err-1");

        var mainOnly = buffer.GetEntries(includeDebug: false);
        Assert.Equal(3, mainOnly.Count);
        Assert.DoesNotContain(mainOnly, e => e.Severity == LogSeverity.Debug);

        var withDebug = buffer.GetEntries(includeDebug: true);
        Assert.Equal(4, withDebug.Count);
    }
}
