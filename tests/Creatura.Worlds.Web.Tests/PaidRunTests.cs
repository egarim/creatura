using System.Net;
using System.Text;
using System.Text.Json;
using Creatura.Worlds.Web;

namespace Creatura.Worlds.Web.Tests;

/// <summary>The paid run's pieces the tests share: a runs folder of its own, fake seats and a fake meter. No browser, no network.</summary>
internal static class PaidRunFixture
{
    public static string RunsRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "creatura-paid-" + Guid.NewGuid().ToString("N"), "runs");
        Directory.CreateDirectory(root);
        return root;
    }

    public static JsonElement Summary(string runsRoot, string runId)
    {
        var path = Path.Combine(runsRoot, runId, "summary.json");
        Assert.True(File.Exists(path), $"no {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    /// <summary>A seat that is not a stub and answers fixed JSON, counting its calls.</summary>
    public sealed class FakeSeat(string role, string model, string content) : IPaidTransport
    {
        public string Role { get; } = role;

        public string Model { get; } = model;

        public bool IsStub => false;

        public int Calls { get; private set; }

        public Task<PaidReply> SendAsync(PaidCall call, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new PaidReply(content, 100, 20));
        }
    }

    public static (PaidTransports Transports, FakeSeat Persona, FakeSeat Judge, FakeSeat Vision) Seats()
    {
        var persona = new FakeSeat(PaidRoles.Persona, "fake-persona", """{"action":"type 1","text":"remember milk","confidence":0.9,"done":false,"why":"the field is there"}""");
        var judge = new FakeSeat(PaidRoles.Judge, "fake-judge", """{"findings":["ok"],"why":"the persona typed the note"}""");
        var vision = new FakeSeat(PaidRoles.Vision, "fake-vision", """{"description":"a notes app with an empty list, a field and an Add button"}""");
        return (new PaidTransports(persona, judge, vision), persona, judge, vision);
    }

    /// <summary>A meter that charges the next amount in its list for each call (the last one again when it runs out), and logs every charge.</summary>
    public sealed class FakeMeter(params decimal[] charges) : ICostMeter
    {
        public List<PaidCall> Charged { get; } = [];

        private decimal Next => charges[Math.Min(Charged.Count, charges.Length - 1)];

        public decimal Quote(PaidCall call) => Next;

        public decimal Charge(PaidCall call, PaidReply reply)
        {
            var cost = Next;
            Charged.Add(call);
            return cost;
        }
    }

    /// <summary>An <see cref="HttpMessageHandler"/> that records each request and answers the canned body for its URL.</summary>
    public sealed class RecordingHandler(IReadOnlyDictionary<string, string> replies) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body, string? Auth)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, url, body, request.Headers.Authorization?.ToString()));
            return replies.TryGetValue(url, out var reply)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such endpoint") };
        }
    }

    public static string Chat(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } }, usage = new { prompt_tokens = 50, completion_tokens = 10 } });
}

/// <summary>A run that would pass its per-run cap stops before the call that would pass it.</summary>
public partial class PaidRunTests
{
    [Fact]
    public async Task PaidRunCostCapStopsBeforeTheCallThatWouldPassIt()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, persona, judge, vision) = PaidRunFixture.Seats();
        // The first call costs 0.10; the next would cost 1.20, past the 1.00 cap.
        var meter = new PaidRunFixture.FakeMeter(0.10m, 1.20m);
        var config = new PaidRunConfig { ModelProvider = "paid", RunCapUsd = 1.00m, RunsRoot = root };

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config, "cap-run");

        Assert.Equal(PaidRunRecord.CostCapExceeded, record.Status);
        var summary = PaidRunFixture.Summary(root, "cap-run");
        Assert.Equal("cost_cap_exceeded", summary.GetProperty("status").GetString());
        Assert.True(summary.GetProperty("costUsd").GetDecimal() <= 1.00m);
        // The meter logged the one call before the cap and none after it; the seats after it were never called.
        Assert.Single(meter.Charged);
        Assert.Equal(1, vision.Calls);
        Assert.Equal(0, persona.Calls);
        Assert.Equal(0, judge.Calls);
    }

    [Fact]
    public async Task PaidRunCostCapStopsWhenTheFirstCallWouldPassIt()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, persona, judge, vision) = PaidRunFixture.Seats();
        var meter = new PaidRunFixture.FakeMeter(1.20m);
        var config = new PaidRunConfig { ModelProvider = "paid", RunCapUsd = 1.00m, RunsRoot = root };

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config, "cap-first");

        Assert.Equal(PaidRunRecord.CostCapExceeded, record.Status);
        Assert.Equal(0m, record.CostUsd);
        Assert.Empty(meter.Charged);
        Assert.Equal(0, vision.Calls + persona.Calls + judge.Calls);
    }
}

/// <summary>A run that would take all paid runs past the total cap makes no call at all.</summary>
public partial class PaidRunTests
{
    [Fact]
    public async Task PaidRunTotalCapRefusesARunThatWouldPassTenDollars()
    {
        var root = PaidRunFixture.RunsRoot();
        File.WriteAllText(Path.Combine(root, "total-spend.json"), """{"totalCostUsd": 9.90}""");
        var (transports, persona, judge, vision) = PaidRunFixture.Seats();
        var meter = new PaidRunFixture.FakeMeter(0.20m);
        var config = new PaidRunConfig { ModelProvider = "paid", RunsRoot = root };

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config, "total-run");

        Assert.Equal(0, vision.Calls + persona.Calls + judge.Calls);
        Assert.Empty(meter.Charged);
        var summary = PaidRunFixture.Summary(root, "total-run");
        Assert.Equal("total_cap_exceeded", summary.GetProperty("status").GetString());
        Assert.Equal(PaidRunRecord.TotalCapExceeded, record.Status);
        // The total is left as it was.
        Assert.Equal(9.90m, PaidSpend.Read(root));
    }
}

/// <summary>A completed run is recorded under runs/ with its cost and each model's use, and the total grows by it.</summary>
public partial class PaidRunTests
{
    [Fact]
    public async Task PaidRunRecordsRunSummaryCostAndUsage()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, _, _, _) = PaidRunFixture.Seats();
        // Three calls (vision, persona, judge) at 0.01 each: the meter charges 0.03 for the run.
        var meter = new PaidRunFixture.FakeMeter(0.01m);
        var config = new PaidRunConfig { ModelProvider = "paid", RunsRoot = root };

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config);

        var summary = PaidRunFixture.Summary(root, record.RunId);
        Assert.Equal(record.RunId, summary.GetProperty("runId").GetString());
        Assert.Equal("completed", summary.GetProperty("status").GetString());
        Assert.Equal(0.03m, summary.GetProperty("costUsd").GetDecimal());
        var usage = summary.GetProperty("usage").EnumerateArray().ToList();
        Assert.Equal(3, usage.Count);
        foreach (var (role, model) in new[] { ("persona", "fake-persona"), ("judge", "fake-judge"), ("vision", "fake-vision") })
        {
            var u = Assert.Single(usage, x => x.GetProperty("role").GetString() == role);
            Assert.Equal(model, u.GetProperty("model").GetString());
            Assert.Equal(1, u.GetProperty("calls").GetInt32());
            Assert.Equal(0.01m, u.GetProperty("costUsd").GetDecimal());
            Assert.Equal(100, u.GetProperty("promptTokens").GetInt64());
            Assert.Equal(20, u.GetProperty("completionTokens").GetInt64());
        }

        Assert.Contains("remember milk", summary.GetProperty("transcript")[1].GetProperty("content").GetString());
        Assert.True(File.Exists(Path.Combine(root, record.RunId, "transcript.json")));
        Assert.Equal(0.03m, PaidSpend.Read(root));
    }
}

/// <summary>A paid run posts to the real endpoints the config names, and what they answer is in the transcript.</summary>
public partial class PaidRunTests
{
    [Fact]
    public async Task PaidRunRealTransportsPostToEachEndpoint()
    {
        var root = PaidRunFixture.RunsRoot();
        var urls = new Dictionary<string, string>
        {
            ["PERSONA_URL"] = "http://persona.test/v1/chat/completions",
            ["JUDGE_URL"] = "http://judge.test/v1/chat/completions",
            ["VISION_URL"] = "http://vision.test/v1/chat/completions",
            ["PERSONA_KEY"] = "test-only-not-a-key",
        };
        var handler = new PaidRunFixture.RecordingHandler(new Dictionary<string, string>
        {
            [urls["PERSONA_URL"]] = PaidRunFixture.Chat("""{"action":"click 2","confidence":0.8,"done":false,"why":"persona-canned"}"""),
            [urls["JUDGE_URL"]] = PaidRunFixture.Chat("""{"findings":["ok"],"why":"judge-canned"}"""),
            [urls["VISION_URL"]] = PaidRunFixture.Chat("""{"description":"vision-canned"}"""),
        });
        var config = PaidRunConfig.Parse($$"""
            {
              "modelProvider": "paid",
              "persona": { "urlEnv": "PERSONA_URL", "keyEnv": "PERSONA_KEY", "model": "persona-model" },
              "judge": { "urlEnv": "JUDGE_URL", "model": "judge-model" },
              "vision": { "urlEnv": "VISION_URL", "model": "vision-model" },
              "runsRoot": {{JsonSerializer.Serialize(root)}}
            }
            """);

        var transports = PaidTransportFactory.Create(config, new HttpClient(handler), name => urls.GetValueOrDefault(name));
        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, new TokenPriceMeter(1m, 2m), config, "http-run");

        Assert.Equal(PaidRunRecord.Completed, record.Status);
        foreach (var name in new[] { "PERSONA_URL", "JUDGE_URL", "VISION_URL" })
            Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post && r.Url == urls[name]);
        Assert.Contains("persona-model", handler.Requests.Single(r => r.Url == urls["PERSONA_URL"]).Body);
        Assert.Equal("Bearer test-only-not-a-key", handler.Requests.Single(r => r.Url == urls["PERSONA_URL"]).Auth);
        Assert.Null(handler.Requests.Single(r => r.Url == urls["JUDGE_URL"]).Auth);

        // The vision's answer goes to the persona; the persona's to the judge.
        Assert.Contains("vision-canned", handler.Requests.Single(r => r.Url == urls["PERSONA_URL"]).Body);
        Assert.Contains("persona-canned", handler.Requests.Single(r => r.Url == urls["JUDGE_URL"]).Body);

        var transcript = File.ReadAllText(Path.Combine(root, "http-run", "transcript.json"));
        foreach (var canned in new[] { "persona-canned", "judge-canned", "vision-canned" })
        {
            Assert.Contains(record.Transcript, t => t.Content.Contains(canned, StringComparison.Ordinal));
            Assert.Contains(canned, transcript);
        }

        // The key never reaches a record.
        Assert.DoesNotContain("test-only-not-a-key", File.ReadAllText(Path.Combine(root, "http-run", "summary.json")));
        Assert.DoesNotContain("test-only-not-a-key", transcript);
        Assert.True(record.CostUsd > 0);
    }
}

/// <summary>The factory gives HTTP transports only to a config that asks for paid models; any other gets the stubs.</summary>
public partial class PaidRunTests
{
    private const string PaidConfig = """
        {
          "modelProvider": "paid",
          "persona": { "urlEnv": "CREATURA_TEST_PERSONA_URL", "keyEnv": "CREATURA_TEST_PERSONA_KEY", "model": "p" },
          "judge": { "urlEnv": "CREATURA_TEST_JUDGE_URL", "model": "j" },
          "vision": { "urlEnv": "CREATURA_TEST_VISION_URL", "model": "v" }
        }
        """;

    private static readonly Dictionary<string, string> Env = new()
    {
        ["CREATURA_TEST_PERSONA_URL"] = "http://persona.test/chat",
        ["CREATURA_TEST_JUDGE_URL"] = "http://judge.test/chat",
        ["CREATURA_TEST_VISION_URL"] = "http://vision.test/chat",
    };

    [Fact]
    public void PaidRunTransportSelectionPaidConfigGivesHttpTransports()
    {
        var path = Path.Combine(PaidRunFixture.RunsRoot(), "run.json");
        File.WriteAllText(path, PaidConfig);
        var config = PaidRunConfig.Load(path);

        Assert.True(config.IsPaid);
        var transports = PaidTransportFactory.Create(config, new HttpClient(), name => Env.GetValueOrDefault(name));
        foreach (var role in PaidRoles.All)
        {
            var t = Assert.IsType<HttpPaidTransport>(transports.For(role));
            Assert.False(t.IsStub);
            Assert.Equal(role, t.Role);
            Assert.Equal($"http://{role}.test/chat", t.Url);
        }
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"modelProvider": "stub"}""")]
    [InlineData("""{"persona": { "urlEnv": "CREATURA_TEST_PERSONA_URL", "model": "p" }}""")]
    public void PaidRunTransportSelectionOtherConfigsGiveTheStubs(string json)
    {
        var config = PaidRunConfig.Parse(json);

        var transports = PaidTransportFactory.Create(config, new HttpClient(), name => Env.GetValueOrDefault(name));

        foreach (var role in PaidRoles.All)
        {
            var t = Assert.IsType<StubPaidTransport>(transports.For(role));
            Assert.True(t.IsStub);
            Assert.Equal(role, t.Role);
        }
    }

    [Fact]
    public void PaidRunTransportSelectionPaidConfigWithAnUnsetVariableSaysWhich()
    {
        var config = PaidRunConfig.Parse(PaidConfig);

        var e = Assert.Throws<InvalidOperationException>(() => PaidTransportFactory.Create(config, new HttpClient(), _ => null));

        Assert.Contains("CREATURA_TEST_PERSONA_URL", e.Message);
    }

    [Fact]
    public async Task PaidRunTransportSelectionStubsCostNothingAndCallNothing()
    {
        var root = PaidRunFixture.RunsRoot();
        var meter = new PaidRunFixture.FakeMeter(5m);
        var config = new PaidRunConfig { RunsRoot = root };

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, PaidTransportFactory.Create(config), meter, config, "stub-run");

        Assert.Equal(PaidRunRecord.Completed, record.Status);
        Assert.Equal(0m, record.CostUsd);
        Assert.Empty(meter.Charged);
        Assert.False(File.Exists(PaidSpend.PathIn(root)));
    }

    [Fact]
    public async Task PaidRunPriceListFromConfigPricesEachModel()
    {
        var root = PaidRunFixture.RunsRoot();
        var config = PaidRunConfig.Parse($$"""
            {
              "runsRoot": {{JsonSerializer.Serialize(root)}},
              "maxTokens": 100,
              "prices": {
                "cheap-model": { "inputPerMillion": 0, "outputPerMillion": 1000 },
                "dear-model": { "inputPerMillion": 0, "outputPerMillion": 2000 }
              }
            }
            """);
        var meter = Assert.IsType<PriceListMeter>(config.Meter());

        // 100 reply tokens: 0.10 at 1000 per million, 0.20 at 2000 per million.
        Assert.Equal(0.10m, meter.Quote(new PaidCall("persona", "cheap-model", "", "", 100)));
        Assert.Equal(0.20m, meter.Quote(new PaidCall("judge", "dear-model", "", "", 100)));
        Assert.Throws<UnpricedModelException>(() => meter.Quote(new PaidCall("vision", "other-model", "", "", 100)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task PaidRunUnpricedModelIsNeverCalled()
    {
        var root = PaidRunFixture.RunsRoot();
        var urls = new Dictionary<string, string>
        {
            ["PERSONA_URL"] = "http://persona.test/v1/chat/completions",
            ["JUDGE_URL"] = "http://judge.test/v1/chat/completions",
            ["VISION_URL"] = "http://vision.test/v1/chat/completions",
        };
        var handler = new PaidRunFixture.RecordingHandler(new Dictionary<string, string>
        {
            [urls["PERSONA_URL"]] = PaidRunFixture.Chat("""{"action":"click 2","confidence":0.8,"done":false,"why":"p"}"""),
            [urls["JUDGE_URL"]] = PaidRunFixture.Chat("""{"findings":["ok"],"why":"j"}"""),
            [urls["VISION_URL"]] = PaidRunFixture.Chat("""{"description":"v"}"""),
        });
        var config = PaidRunConfig.Parse($$"""
            {
              "modelProvider": "paid",
              "persona": { "urlEnv": "PERSONA_URL", "model": "persona-model" },
              "judge": { "urlEnv": "JUDGE_URL", "model": "judge-model" },
              "vision": { "urlEnv": "VISION_URL", "model": "vision-model" },
              "runsRoot": {{JsonSerializer.Serialize(root)}},
              "prices": { "vision-model": { "inputPerMillion": 1, "outputPerMillion": 2 } }
            }
            """);

        var transports = PaidTransportFactory.Create(config, new HttpClient(handler), name => urls.GetValueOrDefault(name));
        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, config.Meter(), config, "unpriced-run");

        // Vision is priced and runs; the persona is not, so neither it nor the judge after it is called.
        Assert.Equal(PaidRunRecord.Unpriced, record.Status);
        Assert.Single(handler.Requests);
        Assert.Equal(urls["VISION_URL"], handler.Requests[0].Url);
    }
}

/// <summary>The task's acceptance tests, by the names it gives them.</summary>
public partial class PaidRunTests
{
    private static PaidRunConfig PaidOn(string root) => new() { ModelProvider = "paid", RunsRoot = root };

    [Fact]
    public async Task RealModelTransportsAreUsed()
    {
        var root = PaidRunFixture.RunsRoot();
        var urls = new Dictionary<string, string>
        {
            ["PERSONA_URL"] = "http://persona.test/v1/chat/completions",
            ["JUDGE_URL"] = "http://judge.test/v1/chat/completions",
            ["VISION_URL"] = "http://vision.test/v1/chat/completions",
        };
        var handler = new PaidRunFixture.RecordingHandler(new Dictionary<string, string>
        {
            [urls["PERSONA_URL"]] = PaidRunFixture.Chat("""{"action":"click 2","confidence":0.8,"done":false,"why":"p"}"""),
            [urls["JUDGE_URL"]] = PaidRunFixture.Chat("""{"findings":["ok"],"why":"j"}"""),
            [urls["VISION_URL"]] = PaidRunFixture.Chat("""{"description":"v"}"""),
        });
        var config = PaidRunConfig.Parse($$"""
            {
              "modelProvider": "paid",
              "persona": { "urlEnv": "PERSONA_URL", "model": "persona-model" },
              "judge": { "urlEnv": "JUDGE_URL", "model": "judge-model" },
              "vision": { "urlEnv": "VISION_URL", "model": "vision-model" },
              "runsRoot": {{JsonSerializer.Serialize(root)}},
              "prices": {
                "persona-model": { "inputPerMillion": 1, "outputPerMillion": 2 },
                "judge-model": { "inputPerMillion": 1, "outputPerMillion": 2 },
                "vision-model": { "inputPerMillion": 1, "outputPerMillion": 2 }
              }
            }
            """);

        var transports = PaidTransportFactory.Create(config, new HttpClient(handler), name => urls.GetValueOrDefault(name));
        foreach (var role in PaidRoles.All)
        {
            Assert.IsType<HttpPaidTransport>(transports.For(role));
            Assert.False(transports.For(role).IsStub);
        }

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, config.Meter(), config, "real-run");

        Assert.Equal(PaidRunRecord.Completed, record.Status);
        Assert.Equal(3, handler.Requests.Count);
        foreach (var (env, model) in new[] { ("PERSONA_URL", "persona-model"), ("JUDGE_URL", "judge-model"), ("VISION_URL", "vision-model") })
            Assert.Contains(model, Assert.Single(handler.Requests, r => r.Url == urls[env]).Body);
        Assert.True(record.CostUsd > 0m);
        Assert.Equal(["judge-model", "persona-model", "vision-model"], record.Usage.Select(u => u.Model).Order().ToArray());
    }

    [Fact]
    public async Task PerRunCapStopsAtOneDollar()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, persona, judge, vision) = PaidRunFixture.Seats();
        // The first call is estimated at, and costs, exactly 1.00: any further paid call would pass the cap.
        var meter = new PaidRunFixture.FakeMeter(1.00m, 0.01m);
        var config = PaidOn(root);
        Assert.Equal(1.00m, config.RunCapUsd);

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config, "one-dollar");

        Assert.Equal(PaidRunRecord.CostCapExceeded, record.Status);
        Assert.Equal(1.00m, record.CostUsd);
        Assert.Single(meter.Charged);
        Assert.Equal(1, vision.Calls);
        Assert.Equal(0, persona.Calls + judge.Calls);
        Assert.Equal("cost_cap_exceeded", PaidRunFixture.Summary(root, "one-dollar").GetProperty("status").GetString());
    }

    [Fact]
    public async Task TotalBudgetStopsAtTenDollars()
    {
        var root = PaidRunFixture.RunsRoot();
        PaidSpend.Write(root, 9.90m);
        var (transports, persona, judge, vision) = PaidRunFixture.Seats();
        var meter = new PaidRunFixture.FakeMeter(0.20m);
        var config = PaidOn(root);
        Assert.Equal(10.00m, config.TotalCapUsd);

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, config, "ten-dollars");

        Assert.Equal(PaidRunRecord.TotalCapExceeded, record.Status);
        Assert.Equal(0, vision.Calls + persona.Calls + judge.Calls);
        Assert.Empty(meter.Charged);
        Assert.Equal(9.90m, PaidSpend.Read(root));
    }

    [Fact]
    public async Task EveryPaidCallIsCounted()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, _, _, _) = PaidRunFixture.Seats();
        // Vision, persona, judge, in that order.
        var meter = new PaidRunFixture.FakeMeter(0.01m, 0.02m, 0.03m);

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, meter, PaidOn(root), "counted");

        Assert.Equal(PaidRunRecord.Completed, record.Status);
        Assert.Equal(3, record.Usage.Count);
        Assert.Equal(0.01m, Assert.Single(record.Usage, u => u.Model == "fake-vision").CostUsd);
        Assert.Equal(0.02m, Assert.Single(record.Usage, u => u.Model == "fake-persona").CostUsd);
        Assert.Equal(0.03m, Assert.Single(record.Usage, u => u.Model == "fake-judge").CostUsd);
        Assert.All(record.Usage, u => Assert.Equal(1, u.Calls));
        Assert.Equal(3, record.Transcript.Count);
        Assert.Equal(0.06m, record.CostUsd);
        Assert.Equal(record.Usage.Sum(u => u.CostUsd), record.CostUsd);
        Assert.Equal(0.06m, PaidSpend.Read(root));
    }

    [Fact]
    public async Task RunAndCostAreRecorded()
    {
        var root = PaidRunFixture.RunsRoot();
        var (transports, _, _, _) = PaidRunFixture.Seats();

        var record = await PaidRunner.RunAsync(PaidWebScenario.Demo, transports, new PaidRunFixture.FakeMeter(0.05m), PaidOn(root), "recorded");

        var path = Path.Combine(root, "recorded", "summary.json");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("recorded", text);
        foreach (var model in new[] { "fake-persona", "fake-judge", "fake-vision" }) Assert.Contains(model, text);
        var summary = PaidRunFixture.Summary(root, "recorded");
        Assert.Equal("recorded", summary.GetProperty("runId").GetString());
        Assert.Equal(0.15m, summary.GetProperty("costUsd").GetDecimal());
        Assert.Equal(record.CostUsd, summary.GetProperty("costUsd").GetDecimal());
    }

    [Fact]
    public async Task JudgeHumanCheckStillRuns()
    {
        // The person recorded "ok"; the paid judge says "ok": the check passes and the run completes.
        var agreed = PaidWebScenario.Demo with { PersonRecord = ["ok"] };
        var root = PaidRunFixture.RunsRoot();
        var (transports, _, _, _) = PaidRunFixture.Seats();
        var passed = await PaidRunner.RunAsync(agreed, transports, new PaidRunFixture.FakeMeter(0.01m), PaidOn(root), "check-pass");
        Assert.Equal(PaidRunRecord.Completed, passed.Status);

        // The person recorded "not-done"; the paid judge still says "ok": the verdict is checked and the run fails.
        var disagreed = PaidWebScenario.Demo with { PersonRecord = ["not-done"] };
        var (transports2, _, judge, _) = PaidRunFixture.Seats();
        var failed = await PaidRunner.RunAsync(disagreed, transports2, new PaidRunFixture.FakeMeter(0.01m), PaidOn(root), "check-fail");
        Assert.Equal(1, judge.Calls);
        Assert.Equal(PaidRunRecord.JudgeCheckFailed, failed.Status);
        Assert.Contains("person's record", failed.Detail);
        Assert.Equal("judge_check_failed", PaidRunFixture.Summary(root, "check-fail").GetProperty("status").GetString());
    }
}
