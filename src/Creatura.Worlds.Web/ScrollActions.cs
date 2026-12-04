using System.Globalization;
using Microsoft.Playwright;

namespace Creatura.Worlds.Web;

/// <summary>Where the viewport is on a page: the offset from the top, the viewport's height and the document's, in CSS pixels.</summary>
public sealed record PageScroll(int ScrollY, int ViewportHeight, int DocumentHeight)
{
    /// <summary>The furthest the viewport can go down the page (0 when the page fits).</summary>
    public int MaxScrollY => Math.Max(0, DocumentHeight - ViewportHeight);
}

/// <summary>A control on the page by where it sits in the document: its name and its top and bottom from the document's top.</summary>
public sealed record PageControl(string Name, int DocumentTop, int DocumentBottom);

/// <summary>A control as the viewport shows it after a scroll: top and bottom relative to the viewport's top.</summary>
public sealed record ScrolledControl(string Name, int Top, int Bottom, bool InViewport);

/// <summary>
/// The page a scroll acts on: read where it is, move it, list its controls. <see cref="PlaywrightScrollPage"/> is the
/// browser's; a test passes a fake, so the actions are checked without a browser.
/// </summary>
public interface IScrollPage
{
    Task<PageScroll> ReadAsync(CancellationToken cancellationToken = default);

    Task ScrollToAsync(int scrollY, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PageControl>> ControlsAsync(CancellationToken cancellationToken = default);
}

/// <summary>What a scroll saw: the offset before and after, the viewport, the controls relative to it, and a line for the persona.</summary>
public sealed record ScrollObservation(int ScrollYBefore, int ScrollY, int ViewportHeight, int MaxScrollY, IReadOnlyList<ScrolledControl> Controls, string Message)
{
    /// <summary>How far the viewport moved: positive down, negative up.</summary>
    public int Moved => ScrollY - ScrollYBefore;

    public ScrolledControl? Control(string name) => Controls.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}

/// <summary>
/// A deterministic scroll by a positive distance in CSS pixels: the offset after is the offset before plus (down) or
/// minus (up) the distance, held between 0 and the bottom of the page, and nothing else on the page changes.
/// </summary>
public abstract record ScrollAction
{
    protected ScrollAction(int distance)
    {
        if (distance <= 0) throw new ArgumentOutOfRangeException(nameof(distance), distance, "a scroll distance is a positive number of pixels");
        Distance = distance;
    }

    public int Distance { get; }

    /// <summary>The action's name in the web world's catalogue (<see cref="WebActions.Catalog"/>).</summary>
    public abstract string Name { get; }

    protected abstract bool Down { get; }

    /// <summary>The offset after this scroll from <paramref name="from"/> on a page that goes down to <paramref name="max"/>.</summary>
    public int Target(int from, int max) => Math.Clamp(Down ? from + Distance : from - Distance, 0, Math.Max(0, max));

    public async Task<ScrollObservation> ExecuteAsync(IScrollPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var before = await page.ReadAsync(cancellationToken).ConfigureAwait(false);
        var to = Target(before.ScrollY, before.MaxScrollY);
        if (to != before.ScrollY) await page.ScrollToAsync(to, cancellationToken).ConfigureAwait(false);
        var after = await page.ReadAsync(cancellationToken).ConfigureAwait(false);
        var controls = (await page.ControlsAsync(cancellationToken).ConfigureAwait(false))
            .Select(c =>
            {
                var top = c.DocumentTop - after.ScrollY;
                var bottom = c.DocumentBottom - after.ScrollY;
                return new ScrolledControl(c.Name, top, bottom, bottom > 0 && top < after.ViewportHeight);
            })
            .ToList();
        var message = after.ScrollY == before.ScrollY
            ? string.Create(CultureInfo.InvariantCulture, $"already at the {(Down ? "bottom" : "top")} ({after.ScrollY} px): the page did not move")
            : string.Create(CultureInfo.InvariantCulture, $"scrolled {(Down ? "down" : "up")} to {after.ScrollY} px of {after.MaxScrollY}");
        return new ScrollObservation(before.ScrollY, after.ScrollY, after.ViewportHeight, after.MaxScrollY, controls, message);
    }
}

/// <summary>Moves the viewport down the page by <see cref="ScrollAction.Distance"/> pixels, stopping at the bottom.</summary>
public sealed record ScrollDown(int Distance) : ScrollAction(Distance)
{
    public override string Name => WebActions.ScrollDown;

    protected override bool Down => true;
}

/// <summary>Moves the viewport up the page by <see cref="ScrollAction.Distance"/> pixels, never above the top (0).</summary>
public sealed record ScrollUp(int Distance) : ScrollAction(Distance)
{
    public override string Name => WebActions.ScrollUp;

    protected override bool Down => false;
}

/// <summary>One deterministic action a web world offers: its name and the tool id it runs as.</summary>
public sealed record WebActionEntry(string Name, string ToolId, string Description);

/// <summary>The deterministic actions every web world offers besides the controls on screen.</summary>
public static class WebActions
{
    public const string ScrollDown = "ScrollDown";

    public const string ScrollUp = "ScrollUp";

    public static readonly IReadOnlyList<WebActionEntry> Catalog =
    [
        new("Back", WebTools.Back, "go back one page"),
        new("Wait", WebTools.Wait, "wait a second for the page"),
        new(ScrollDown, WebTools.ScrollDown, "move the viewport down by a positive distance in pixels (the world's step when none is given)"),
        new(ScrollUp, WebTools.ScrollUp, "move the viewport up by a positive distance in pixels, never above the top"),
    ];

    /// <summary>The scroll a tool and its payload name: the payload is the distance in pixels, <paramref name="step"/> when empty; null for any other tool.</summary>
    /// <exception cref="ArgumentException">The payload is not a positive whole number.</exception>
    public static ScrollAction? Scroll(string toolId, string? payload, int step)
    {
        if (!WebTools.IsScroll(toolId)) return null;
        var distance = step;
        if (!string.IsNullOrWhiteSpace(payload)
            && (!int.TryParse(payload.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out distance) || distance <= 0))
            throw new ArgumentException($"a scroll distance is a positive number of pixels, not '{payload}'", nameof(payload));
        return toolId == WebTools.ScrollDown ? new ScrollDown(distance) : new ScrollUp(distance);
    }
}

/// <summary>The browser page as an <see cref="IScrollPage"/>: scrolls land at once (no smooth scrolling); controls are the ones the observation stamped.</summary>
public sealed class PlaywrightScrollPage(IPage page) : IScrollPage
{
    public async Task<PageScroll> ReadAsync(CancellationToken cancellationToken = default)
    {
        var at = await page.EvaluateAsync<int[]>(
            "() => [Math.round(window.scrollY), Math.round(window.innerHeight), Math.round((document.scrollingElement || document.documentElement).scrollHeight)]").ConfigureAwait(false);
        return new PageScroll(at[0], at[1], at[2]);
    }

    public Task ScrollToAsync(int scrollY, CancellationToken cancellationToken = default) =>
        page.EvaluateAsync("y => window.scrollTo({ top: y, left: window.scrollX, behavior: 'instant' })", scrollY);

    public async Task<IReadOnlyList<PageControl>> ControlsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await page.EvaluateAsync<System.Text.Json.JsonElement>(
            """
            () => [...document.querySelectorAll('[data-creatura-ref]')].map(e => {
              const r = e.getBoundingClientRect();
              return [(e.getAttribute('aria-label') || e.innerText || e.value || '').trim(), Math.round(r.top + window.scrollY), Math.round(r.bottom + window.scrollY)];
            })
            """).ConfigureAwait(false);
        return rows.EnumerateArray()
            .Select(r => new PageControl(r[0].GetString() ?? "", (int)r[1].GetDouble(), (int)r[2].GetDouble()))
            .ToList();
    }
}
