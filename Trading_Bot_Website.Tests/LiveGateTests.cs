using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TradingBot.Services;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class LiveGateTests
{
    private const string EnvironmentKey =
        "TradingBot__Safety__LiveTradingAcknowledged";
    private const string ConfigurationKey =
        "TradingBot:Safety:LiveTradingAcknowledged";

    [Fact]
    public void Live_mode_refuses_to_start_when_acknowledgement_is_false()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationKey] = "false"
            }).Build();

        Assert.True(MustRefuse("Live", FindSource(config)));
    }

    [Fact]
    public void Live_mode_starts_when_acknowledgement_is_true_from_environment()
    {
        var previous = Environment.GetEnvironmentVariable(EnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentKey, "true");
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [ConfigurationKey] = "false"
                })
                .AddEnvironmentVariables()
                .Build();

            var source = FindSource(config);
            Assert.Equal("environment variable", source);
            Assert.False(MustRefuse("Live", source));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentKey, previous);
        }
    }

    [Theory]
    [InlineData("false", "true", "environment variable")]
    [InlineData("true", "false", null)]
    public void Live_acknowledgement_uses_environment_as_winning_value(
        string userSecretValue, string environmentValue, string? expectedSource)
    {
        var previous = Environment.GetEnvironmentVariable(EnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentKey, environmentValue);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [ConfigurationKey] = userSecretValue
                })
                .AddEnvironmentVariables()
                .Build();

            var source = FindSource(config);
            Assert.Equal(expectedSource, source);
            Assert.Equal(expectedSource is null, MustRefuse("Live", source));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentKey, previous);
        }
    }

    [Fact]
    public void Paper_mode_starts_without_acknowledgement()
    {
        var config = new ConfigurationBuilder().Build();
        Assert.False(MustRefuse("Paper", FindSource(config)));
    }

    [Fact]
    public void Committed_config_does_not_acknowledge_live_trading()
    {
        var repositoryRoot = FindRepositoryRoot();
        using var json = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(repositoryRoot, "appsettings.json")));
        var acknowledged = json.RootElement
            .GetProperty("TradingBot").GetProperty("Safety")
            .GetProperty("LiveTradingAcknowledged").GetBoolean();
        Assert.False(acknowledged);
    }

    private static string? FindSource(IConfiguration configuration) =>
        (string?)GateType().GetMethod("FindLocalSource",
            BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { configuration });

    private static bool MustRefuse(string mode, string? source) =>
        (bool)GateType().GetMethod("MustRefuseStartup",
            BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object?[] { mode, source })!;

    private static Type GateType() =>
        typeof(SignalService).Assembly.GetType("LiveTradingAcknowledgement", throwOnError: true)!;

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Program.cs")) &&
                File.Exists(Path.Combine(directory.FullName, "appsettings.json")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
