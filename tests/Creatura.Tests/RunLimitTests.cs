using System.Globalization;
using System.Net;
using System.Text.Json;
using Creatura.Seats;

namespace Creatura.Tests;

/// <summary>
/// A run's money and token ceiling and an owner's persisted stop (T-CRE-20): the meter accumulates what a call spent,
/// the client quotes every call from the endpoint's prices and refuses before the transport is called when the run
/// would cross a limit or the model has no price, and <c>stop.json</c> stops the next call with a reason and an owner.
/// </summary>
public class RunLimitTests
{
    [Fact]
    public void RunMeterAccumulatesUsage()
    {
        var meter = new RunMeter();
        Assert.Equal(0m, meter.Usd);
        Assert.Equal(0L, meter.Tokens);

        meter.RecordUsage(1.50m, 340);

        Assert.Equal(1.50m, meter.Usd);
        Assert.Equal(340L, meter.Tokens);
    }

    [Fact]
    public async Task RunLoopStopsAtUsdLimit()
    {
        // One call is 300 prompt + 300 completion tokens at 1000 USD per million each: 0.60 USD.
        var endpoint = SeatFixtures.Json() with { InputPerMillion = 1000m, OutputPerMillion = 1000m };
        var handler = new SeatStubHandler((HttpStatusCode.OK, SeatStubHandler.OpenAiReply("ok", promptTokens: 300, completionTokens: 300)));
        var client = new ModelClient(new HttpClient(handler), keys: _ => "key")
        {
            RetryDelay = TimeSpan.Zero,
            Limit = new RunLimit(maxUsd: 1.00m),
        };
        var prompt = new List<ChatMessage> { new("user", new string('x', 1200)) }; // 400 characters, estimated at 300 tokens

        var first = await client.ChatAsync(endpoint, prompt, null, jsonMode: true, maxTokens: 300);

        Assert.False(first.Failed);
        Assert.Equal(0.60m, client.Meter.Usd);
        Assert.Single(handler.Requests);

        var second = await client.ChatAsync(endpoint, prompt, null, jsonMode: true, maxTokens: 300);

        Assert.True(second.Failed);
        Assert.Contains("run limit", second.Error);
        Assert.Contains("USD", second.Error);
        // Refused before sending: the transport saw no second call, and the refusal was not retried.
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task TokenLimitRefusesOversizedCall()
    {
        var handler = SeatStubHandler.OpenAi("ok");
        var client = new ModelClient(new HttpClient(handler), keys: _ => "key")
        {
            RetryDelay = TimeSpan.Zero,
            Limit = new RunLimit(maxTokens: 500),
        };
        var prompt = new List<ChatMessage> { new("user", new string('x', 400)) }; // estimated at 100 tokens

        // 100 estimated prompt tokens + 500 max completion tokens = 600, over the run's 500.
        var reply = await client.ChatAsync(SeatFixtures.Json(), prompt, null, jsonMode: true, maxTokens: 500);

        Assert.True(reply.Failed);
        Assert.Contains("token", reply.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UnpricedModelWithUsdLimitRefuses()
    {
        var handler = SeatStubHandler.OpenAi("ok");
        var client = new ModelClient(new HttpClient(handler), keys: _ => "key")
        {
            RetryDelay = TimeSpan.Zero,
            Limit = new RunLimit(maxUsd: 1.00m),
        };

        // The Foundry fixture has no input/output prices, so a USD quote cannot be made.
        var reply = await client.ChatAsync(SeatFixtures.Foundry(), [new("user", "hello")], null, jsonMode: true, maxTokens: 10);

        Assert.True(reply.Failed);
        Assert.Contains("no endpoint price", reply.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task OwnerStopPersistsAndBlocksNextCall()
    {
        var directory = Path.Combine(Path.GetTempPath(), "creatura-stop-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = SeatStubHandler.OpenAi("ok");
            var client = new ModelClient(new HttpClient(handler), keys: _ => "key") { StopPath = directory };

            var timestamp = new DateTimeOffset(2026, 12, 7, 12, 30, 0, TimeSpan.FromHours(2));
            OwnerStop.Write(directory, "maintenance", "ada", timestamp);

            var path = Path.Combine(directory, OwnerStop.FileName);
            Assert.True(File.Exists(path));
            using (var document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                Assert.Equal("maintenance", document.RootElement.GetProperty("reason").GetString());
                Assert.Equal("ada", document.RootElement.GetProperty("owner").GetString());
                Assert.Equal(timestamp, DateTimeOffset.Parse(document.RootElement.GetProperty("timestamp").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
            }

            var reply = await client.ChatAsync(SeatFixtures.Json(), [new("user", "hello")], null, jsonMode: true, maxTokens: 10);

            Assert.True(reply.Failed);
            Assert.Contains("owner 'ada'", reply.Error);
            Assert.Contains("maintenance", reply.Error);
            Assert.Empty(handler.Requests);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
