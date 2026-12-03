using Creatura.Worlds.Web;

namespace Creatura.Worlds.Web.Tests;

/// <summary>A page without a browser: a viewport, a document, controls at fixed document positions, and a scroll offset the browser's way (held between 0 and the bottom).</summary>
internal sealed class FakeScrollPage(int viewportHeight, int documentHeight, params PageControl[] controls) : IScrollPage
{
    public int ScrollY { get; private set; }

    public List<int> ScrolledTo { get; } = [];

    public Task<PageScroll> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PageScroll(ScrollY, viewportHeight, documentHeight));

    public Task ScrollToAsync(int scrollY, CancellationToken cancellationToken = default)
    {
        ScrolledTo.Add(scrollY);
        ScrollY = Math.Clamp(scrollY, 0, Math.Max(0, documentHeight - viewportHeight));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PageControl>> ControlsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PageControl>>(controls);
}

/// <summary>The deterministic <c>ScrollDown</c> and <c>ScrollUp</c> actions against a fake page: viewport 600 px, a control at y=800.</summary>
public class ScrollActionTests
{
    private const int Viewport = 600;

    private static FakeScrollPage Page() =>
        new(Viewport, 3000, new PageControl("Reach me", 800, 840), new PageControl("Top link", 20, 40));

    [Fact]
    public async Task ScrollDownMovesScrollYByTheDistanceAndBringsTheControlAtY800IntoTheViewport()
    {
        var page = Page();
        var start = await page.ReadAsync();
        Assert.Equal(0, start.ScrollY);
        Assert.Equal(Viewport, start.ViewportHeight);

        var seen = await new ScrollDown(400).ExecuteAsync(page);

        Assert.Equal(0, seen.ScrollYBefore);
        Assert.Equal(400, seen.ScrollY);
        Assert.Equal(400, seen.Moved);
        Assert.Equal(400, page.ScrollY);
        var control = seen.Control("Reach me")!;
        Assert.Equal(400, control.Top);
        Assert.True(control.Top < Viewport);
        Assert.True(control.Top >= 0);
        Assert.True(control.InViewport);
        Assert.False(seen.Control("Top link")!.InViewport);   // scrolled out above
    }

    [Fact]
    public async Task BeforeTheScrollTheControlAtY800IsBelowTheViewport()
    {
        var page = Page();
        var stay = await new ScrollUp(1).ExecuteAsync(page);   // a no-op at the top reads the page as it is
        var control = stay.Control("Reach me")!;
        Assert.Equal(800, control.Top);
        Assert.False(control.InViewport);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(777)]
    public async Task ScrollDownIncreasesScrollYByExactlyTheRequestedDistance(int distance)
    {
        var page = Page();
        await page.ScrollToAsync(200);
        var seen = await new ScrollDown(distance).ExecuteAsync(page);
        Assert.Equal(200, seen.ScrollYBefore);
        Assert.Equal(200 + distance, seen.ScrollY);
    }

    [Fact]
    public async Task ScrollUpDecreasesScrollYByTheRequestedDistance()
    {
        var page = Page();
        await new ScrollDown(1000).ExecuteAsync(page);

        var seen = await new ScrollUp(300).ExecuteAsync(page);

        Assert.Equal(1000, seen.ScrollYBefore);
        Assert.Equal(700, seen.ScrollY);
        Assert.Equal(-300, seen.Moved);
        Assert.Equal(700, page.ScrollY);
        Assert.Equal(100, seen.Control("Reach me")!.Top);
    }

    [Fact]
    public async Task ScrollUpNeverGoesBelowZero()
    {
        var page = Page();
        await new ScrollDown(150).ExecuteAsync(page);

        var seen = await new ScrollUp(400).ExecuteAsync(page);
        Assert.Equal(150, seen.ScrollYBefore);
        Assert.Equal(0, seen.ScrollY);
        Assert.All(page.ScrolledTo, y => Assert.True(y >= 0));   // it never even asks for a negative offset

        var again = await new ScrollUp(400).ExecuteAsync(page);
        Assert.Equal(0, again.ScrollY);
        Assert.Contains("already at the top", again.Message);
    }

    [Fact]
    public async Task ScrollDownStopsAtTheBottomOfThePage()
    {
        var page = Page();   // max scroll: 3000 - 600 = 2400
        var seen = await new ScrollDown(5000).ExecuteAsync(page);
        Assert.Equal(2400, seen.ScrollY);
        Assert.Equal(2400, seen.MaxScrollY);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-400)]
    public void BothActionsAcceptOnlyAPositiveDistance(int distance)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollDown(distance));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollUp(distance));
    }

    [Fact]
    public async Task TheSameScrollsFromTheSameOffsetEndAtTheSamePlace()
    {
        static async Task<int> Run()
        {
            var page = Page();
            await new ScrollDown(400).ExecuteAsync(page);
            await new ScrollDown(300).ExecuteAsync(page);
            return (await new ScrollUp(250).ExecuteAsync(page)).ScrollY;
        }

        Assert.Equal(450, await Run());
        Assert.Equal(await Run(), await Run());
    }

    [Fact]
    public void TheWebWorldExposesScrollDownAndScrollUpInItsActionCatalog()
    {
        var names = WebActions.Catalog.Select(a => a.Name).ToList();
        Assert.Contains("ScrollDown", names);
        Assert.Contains("ScrollUp", names);
        Assert.Single(names, n => n == "ScrollDown");
        Assert.Single(names, n => n == "ScrollUp");

        // Each catalogue entry is a tool the world offers on every screen.
        var tools = WebTools.For(ObservationTests.Screen(), DemoFiles.Adapter().Task(null)).Select(t => t.Id).ToList();
        Assert.All(WebActions.Catalog, a => Assert.Contains(a.ToolId, tools));
        Assert.Equal(WebTools.ScrollDown, WebActions.Catalog.Single(a => a.Name == "ScrollDown").ToolId);
        Assert.Equal(WebTools.ScrollUp, WebActions.Catalog.Single(a => a.Name == "ScrollUp").ToolId);
    }

    [Theory]
    [InlineData("scroll_down", null, typeof(ScrollDown), 400)]
    [InlineData("scroll_down", "800", typeof(ScrollDown), 800)]
    [InlineData("scroll_up", " 250 ", typeof(ScrollUp), 250)]
    [InlineData("scroll_up", "", typeof(ScrollUp), 400)]
    public void AToolAndItsPayloadNameTheScrollAndItsDistance(string tool, string? payload, Type kind, int distance)
    {
        var scroll = WebActions.Scroll(tool, payload, 400)!;
        Assert.IsType(kind, scroll);
        Assert.Equal(distance, scroll.Distance);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("far")]
    public void APayloadThatIsNotAPositiveDistanceIsRefused(string payload)
    {
        Assert.Throws<ArgumentException>(() => WebActions.Scroll(WebTools.ScrollDown, payload, 400));
        Assert.Null(WebActions.Scroll(WebTools.Back, payload, 400));
    }
}
