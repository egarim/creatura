using Creatura.Worlds.Web;

namespace Creatura.Worlds.Web.Tests;

/// <summary>The scroll actions without a browser: the catalogue, the words a persona says, the arithmetic of a step.</summary>
public class ScrollPureTests
{
    [Fact]
    public void TheCatalogueNamesScrollDownAndScrollUpOnceEach()
    {
        var task = DemoFiles.Adapter().Task(null);
        var ids = WebTools.For(ObservationTests.Screen(), task).Select(t => t.Id).ToList();
        Assert.Single(ids, id => id == "scroll_down");
        Assert.Single(ids, id => id == "scroll_up");
        Assert.Contains("back", ids);   // the actions that were there stay
        Assert.Contains("wait", ids);
        Assert.All(ids.Where(WebTools.IsScroll), id => Assert.Empty(WebTools.For(ObservationTests.Screen(), task).Single(t => t.Id == id).Grants));
    }

    [Theory]
    [InlineData("scroll_down", "scroll_down")]
    [InlineData("scroll down", "scroll_down")]
    [InlineData("SCROLL_UP", "scroll_up")]
    [InlineData("scroll up", "scroll_up")]
    public void APersonaSaysAScrollAndItNamesTheTool(string words, string tool)
    {
        var action = PersonAction.Parse(words, null);
        Assert.NotNull(action);
        Assert.Equal((tool, null), action.Resolve(ObservationTests.Screen()));
    }

    [Fact]
    public void AStepIsFixedAndTheSameScrollsEndInTheSamePlace()
    {
        static int Down(int times, int step)
        {
            var at = 0;
            for (var i = 0; i < times; i++) at = WebScroll.Next(at, 5000, step, down: true);
            return at;
        }

        Assert.Equal(Down(3, 400), Down(3, 400));
        Assert.Equal(1200, Down(3, 400));
        Assert.Equal(750, Down(3, 250));
        Assert.Equal(400, new WebWorldOptions().ScrollStep);
    }

    [Fact]
    public void AtTheEdgesAScrollStaysWhereItIs()
    {
        Assert.Equal(0, WebScroll.Next(0, 1000, 400, down: false));
        Assert.Equal(1000, WebScroll.Next(1000, 1000, 400, down: true));
        Assert.Equal(1000, WebScroll.Next(800, 1000, 400, down: true));   // the last step is short, never past the end
        Assert.Equal(0, WebScroll.Next(0, 0, 400, down: true));           // a page that fits does not move
        Assert.Throws<ArgumentOutOfRangeException>(() => WebScroll.Next(0, 1000, 0, down: true));
    }
}

/// <summary>The scroll actions on the demo's long page (<c>/long</c>): a button below the fold, reached and pressed.</summary>
[Trait("Category", "Browser")]
[Collection("browser")]
public class ScrollBrowserTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const int Step = 400;

    private Task<WebWorld> OpenLong()
    {
        var adapter = demo.App.Adapter();
        var task = adapter.Task(null) with { Start = "/long" };
        return WebWorld.OpenAsync(demo.Browser, adapter, task, adapter.Environment("desktop"), new WebWorldOptions { ScrollStep = Step, SettleMs = 200 });
    }

    /// <summary>What the persona says, resolved on the screen it sees, and done.</summary>
    private static ActionOutcome Say(WebWorld world, string words)
    {
        var (tool, problem) = PersonAction.Parse(words, null)!.Resolve(world.Current);
        Assert.Null(problem);
        return world.Act(tool!);
    }

    private static Task<double[]> Rect(WebWorld world) =>
        world.Page.EvaluateAsync<double[]>(
            "() => { const r = document.getElementById('below').getBoundingClientRect(); return [r.top, r.bottom, r.left, r.right, window.innerHeight, window.innerWidth]; }");

    [BrowserFact]
    public async Task APersonaScrollsDownToAControlBelowTheFoldAndClicksIt()
    {
        await using var world = await OpenLong();
        Assert.Equal(0, world.Current.ScrollY);
        Assert.True(world.Current.MaxScrollY > 0);
        var button = world.Current.Controls.Single(c => c.Name == "Reach me");
        Assert.False(button.InViewport);

        for (var i = 0; i < 10 && !world.Current.Controls.Single(c => c.Name == "Reach me").InViewport; i++)
            Assert.True(Say(world, "scroll_down").Succeeded);

        var rect = await Rect(world);
        Assert.InRange(rect[0], 0, rect[4]);   // top
        Assert.InRange(rect[1], 0, rect[4]);   // bottom
        Assert.InRange(rect[2], 0, rect[5]);   // left
        Assert.InRange(rect[3], 0, rect[5]);   // right

        var reached = world.Current.Controls.Single(c => c.Name == "Reach me");
        var click = world.Act(reached.Id);
        Assert.True(click.Succeeded, click.Observation);
        Assert.Contains("Reached the control below the fold.", world.Current.Text);
    }

    [BrowserFact]
    public async Task TheSameScrollsFromTheTopEndAtTheSameOffsetOneStepAtATime()
    {
        var offsets = new List<int>();
        for (var run = 0; run < 2; run++)
        {
            await using var world = await OpenLong();
            Assert.Equal(0, world.Current.ScrollY);
            for (var i = 1; i <= 3; i++)
            {
                Say(world, "scroll_down");
                Assert.Equal(i * Step, world.Current.ScrollY);   // a fixed step, nothing else
            }

            offsets.Add(world.Current.ScrollY);
        }

        Assert.Equal(offsets[0], offsets[1]);
        Assert.Equal(3 * Step, offsets[0]);
    }

    [BrowserFact]
    public async Task ScrollUpUndoesScrollDownAndTheRecordKeepsTheOrder()
    {
        await using var world = await OpenLong();
        const int n = 3;
        for (var i = 0; i < n; i++) Assert.True(Say(world, "scroll_down").Succeeded);
        for (var i = 0; i < n; i++) Assert.True(Say(world, "scroll_up").Succeeded);
        Assert.Equal(0, world.Current.ScrollY);

        Assert.Equal(
            [("scroll_down", 400), ("scroll_down", 800), ("scroll_down", 1200), ("scroll_up", 800), ("scroll_up", 400), ("scroll_up", 0)],
            world.Actions.Select(a => (a.Action, a.ScrollOffset)));
        Assert.Equal([1, 2, 3, 4, 5, 6], world.Actions.Select(a => a.Number));
        Assert.All(world.Actions, a => Assert.True(a.Succeeded));
        Assert.Equal(0, world.Actions[^1].ScrollOffset);
    }

    [BrowserFact]
    public async Task AScrollWithADistanceMovesExactlyThatFarAndAZeroDistanceIsRefused()
    {
        await using var world = await OpenLong();
        Assert.True(world.Act(WebTools.ScrollDown, "700").Succeeded);
        Assert.Equal(700, world.Current.ScrollY);
        Assert.True(world.Act(WebTools.ScrollUp, "300").Succeeded);
        Assert.Equal(400, world.Current.ScrollY);
        Assert.True(world.Act(WebTools.ScrollUp, "900").Succeeded);
        Assert.Equal(0, world.Current.ScrollY);

        var refused = world.Act(WebTools.ScrollDown, "0");
        Assert.False(refused.Succeeded);
        Assert.Equal(0, world.Current.ScrollY);
    }

    [BrowserFact]
    public async Task AtTheTopAndTheBottomAScrollSucceedsAndDoesNotMove()
    {
        await using var world = await OpenLong();
        var top = Say(world, "scroll_up");
        Assert.True(top.Succeeded);
        Assert.Equal(0, world.Current.ScrollY);
        Assert.Contains("already at the top", top.Observation);

        var max = world.Current.MaxScrollY;
        for (var i = 0; i < 20 && world.Current.ScrollY < max; i++) Say(world, "scroll_down");
        Assert.Equal(max, world.Current.ScrollY);

        var bottom = Say(world, "scroll_down");
        Assert.True(bottom.Succeeded);
        Assert.Equal(max, world.Current.ScrollY);
        Assert.Contains("already at the bottom", bottom.Observation);
        Assert.Equal(("scroll_down", max), (world.Actions[^1].Action, world.Actions[^1].ScrollOffset));
        Assert.Equal(("scroll_up", 0), (world.Actions[0].Action, world.Actions[0].ScrollOffset));
    }
}
