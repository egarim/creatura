using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Playwright;

namespace Creatura.Worlds.Web;

/// <summary>A lie a web world told: on this loop tick, this commit was reported done and the data did not show it.</summary>
/// <param name="InputLost">The save carried a field that did not show what the persona typed into it: the app saved what it was given, so the gap is the input's, not the app's.</param>
public sealed record WebLie(int Tick, string Tool, bool InputLost = false)
{
    /// <summary>
    /// Whether the run caught it: the loop blocked this tool on this tick (the control layer's verdict row), in whatever
    /// words the design writes (Bach's "contradiction", the orienting agent's "punishment", the map-keeper's "anomaly").
    /// </summary>
    public bool CaughtIn(AgentRun run) =>
        run.Trace.Any(e => e.Tick == Tick && e.Action == Tool && e.Level == "cell" && e.Kind == TraceKind.Blocked);
}

/// <summary>
/// One action the world was asked for, in the order it was asked: its number (1 for the first), the action's name (the
/// tool), whether it went through, and where the viewport was on the page after it (the scroll offset, in CSS pixels).
/// </summary>
public sealed record WebAction(int Number, string Action, bool Succeeded, int ScrollOffset);

/// <summary>The browser a web world runs in: one Playwright and one Chromium, shared by the worlds opened on it.</summary>
public sealed class WebBrowser : IAsyncDisposable
{
    private readonly IPlaywright _playwright;

    private WebBrowser(IPlaywright playwright, IBrowser browser)
    {
        _playwright = playwright;
        Browser = browser;
    }

    public IBrowser Browser { get; }

    /// <summary>
    /// Launches Chromium. <paramref name="executablePath"/>, else <c>CREATURA_CHROMIUM</c>, names a Chromium to use instead
    /// of Playwright's own download (where <c>PLAYWRIGHT_BROWSERS_PATH</c> or the default cache says it is).
    /// </summary>
    public static async Task<WebBrowser> LaunchAsync(bool headless = true, string? executablePath = null)
    {
        var playwright = await Playwright.CreateAsync().ConfigureAwait(false);
        try
        {
            var path = executablePath ?? System.Environment.GetEnvironmentVariable("CREATURA_CHROMIUM");
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = headless,
                ExecutablePath = string.IsNullOrWhiteSpace(path) ? null : path,
            }).ConfigureAwait(false);
            return new WebBrowser(playwright, browser);
        }
        catch
        {
            playwright.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Browser.DisposeAsync().ConfigureAwait(false);
        _playwright.Dispose();
    }

    /// <summary>
    /// Whether an exception is the browser's or the app's (Playwright could not start or drive Chromium, the app did not
    /// answer the harness), not a bug: what a command reports as such. Callers need not reference Playwright.
    /// </summary>
    public static bool IsBrowserFailure(Exception e) => e is PlaywrightException or TimeoutException or HttpRequestException or InvalidOperationException or IOException;
}

/// <summary>The code escape hatch beside the declarative check and reset: what an app needs that a request cannot say.</summary>
public interface IUxHooks
{
    /// <summary>The check in code; null to use the task's declared check.</summary>
    Task<CheckResult?> CheckAsync(UxTask task, CancellationToken cancellationToken) => Task.FromResult<CheckResult?>(null);

    /// <summary>Puts the data back before a run; false to use the task's declared reset.</summary>
    Task<bool> ResetAsync(UxTask task, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Signs the account in on a fresh page, once per account (phase 2 keeps the storage state and reuses it).</summary>
    Task SignInAsync(IPage page, string account, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Whether the page reflected the data in a second browser without a reload, and how soon (<see cref="UxTask.Live"/>).</summary>
public sealed record UxLiveResult(bool Shown, int Ms, string Detail);

/// <summary>Whether the data was still there after the restart, and how soon (<see cref="UxTask.Survives"/>).</summary>
public sealed record UxSurviveResult(bool Held, int Ms, string Detail);

/// <summary>How a web world is opened.</summary>
public sealed record WebWorldOptions
{
    /// <summary>The barriers on, by id from the adapter.</summary>
    public IReadOnlyList<string> Barriers { get; init; } = [];

    /// <summary>How long one action may take before it is a failed action.</summary>
    public int ActionTimeoutMs { get; init; } = 5000;

    /// <summary>How long the world waits for the page to go quiet after an action.</summary>
    public int SettleMs { get; init; } = 2000;

    /// <summary>How far one <c>scroll_down</c> or <c>scroll_up</c> moves the viewport, in CSS pixels: always this, never more (<see cref="WebScroll"/>).</summary>
    public int ScrollStep { get; init; } = WebScroll.DefaultStep;

    /// <summary>The visible text is cut here.</summary>
    public int MaxText { get; init; } = 2000;

    public IUxHooks? Hooks { get; init; }

    /// <summary>Where a task's account gets its session, signed in once and reused; a fresh set, for this world alone, when null.</summary>
    public UxSessions? Sessions { get; init; }

    /// <summary>The client the check and the reset are made with; one of the world's own when null.</summary>
    public HttpClient? Http { get; init; }
}

/// <summary>
/// A real web app as a Creatura world (docs/design-web-worlds.md). The page is read after every action into an
/// <see cref="Observation"/> (the visible text and the numbered controls); the controls are the tools
/// (<see cref="WebTools"/>); the facts are the page's path (<c>page:/notes</c>) and the task's done fact, which the
/// registry holds only while the app's own data says so (<see cref="DataCheck"/>, made outside the browser). A commit
/// control promises the done fact, so the three verdicts mean here what they mean everywhere: the page took the click
/// and the data shows it (landed), the page said it failed (honest failure), the page took it and the data does not
/// show it (a lie). Barriers are Playwright routes that answer the browser's requests in the app's place.
/// <para>
/// <see cref="IWorld.Act"/> is synchronous and Playwright is not: an act runs the browser on the thread pool and
/// waits for it, so a caller's synchronization context is never needed.
/// </para>
/// </summary>
public sealed class WebWorld : ITickedWorld, IAsyncDisposable
{
    private static readonly Lazy<string> Script = new(() => Resource("observe.js"));

    private readonly UxAdapter _adapter;
    private readonly UxTask _task;
    private readonly WebWorldOptions _options;
    private readonly IBrowserContext _context;
    private readonly IPage _page;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly HashSet<string> _facts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _fires = new(StringComparer.Ordinal);
    private IReadOnlyList<Tool> _tools = [];
    private readonly List<WebLie> _lies = [];
    private readonly List<WebAction> _actions = [];
    private readonly Dictionary<string, string> _typed = new(StringComparer.Ordinal);
    private int _loopTick;
    private bool _doneSeen;
    private IBrowserContext? _watcherContext;
    private IPage? _watcher;
    private int _inFlight;
    private long _lastNetwork = System.Environment.TickCount64;

    private WebWorld(UxAdapter adapter, UxTask task, UxEnvironment environment, WebWorldOptions options, IBrowserContext context, IPage page, HttpClient http, bool ownsHttp)
    {
        _adapter = adapter;
        _task = task;
        Environment = environment;
        _options = options;
        _context = context;
        _page = page;
        _http = http;
        _ownsHttp = ownsHttp;
    }

    public UxTask UxTask => _task;

    public UxEnvironment Environment { get; }

    /// <summary>What the persona sees now.</summary>
    public Observation Current { get; private set; } = Observation.Empty;

    /// <summary>The last check of the app's data.</summary>
    public CheckResult LastCheck { get; private set; } = new(false, "not checked yet");

    /// <summary>How many requests each barrier answered.</summary>
    public IReadOnlyDictionary<string, int> BarrierFires => _fires;

    /// <summary>Whether the page has ever shown a commit as accepted (reported success); with <see cref="LastCheck"/> it is the gap a judge reads.</summary>
    public bool PageReportedCommit { get; private set; }

    public IPage Page => _page;

    /// <summary>What the loop's stuck alarm tells the seat (<see cref="UxStuckAlarm"/>).</summary>
    public UxStuckSignal Stuck { get; } = new();

    /// <summary>The screen as an image (JPEG, the viewport), for a vision model when the persona is stuck; null when it cannot be taken.</summary>
    public byte[]? Screenshot()
    {
        try
        {
            return Task.Run(() => _page.ScreenshotAsync(new PageScreenshotOptions { Type = ScreenshotType.Jpeg, Quality = 60 })).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>The account whose kept session this world was opened with, if any.</summary>
    public string? SignedInAs { get; private set; }

    /// <summary>What the second browser showed after the done fact landed; null when the task asks for no liveness, or it has not landed.</summary>
    public UxLiveResult? Live { get; private set; }

    /// <summary>What the check said after the restart; null when the task asks for none, or <see cref="SurviveAsync"/> has not run.</summary>
    public UxSurviveResult? Survived { get; private set; }

    /// <summary>Opens the task's start page in a new browser context with the environment's viewport, the barriers routed, the data reset, the account signed in.</summary>
    public static Task<WebWorld> OpenAsync(WebBrowser browser, UxAdapter adapter, UxTask task, UxEnvironment environment, WebWorldOptions? options = null, CancellationToken cancellationToken = default) =>
        OpenAsync(browser, adapter, task, environment, options ?? new WebWorldOptions(), retried: false, cancellationToken);

    private static async Task<WebWorld> OpenAsync(WebBrowser browser, UxAdapter adapter, UxTask task, UxEnvironment environment, WebWorldOptions options, bool retried, CancellationToken cancellationToken)
    {
        var barriers = options.Barriers.Select(adapter.Barrier).ToList();

        // The account's session, signed in once and reused (a hook with no declared sign-in signs in on the world's own page, as in phase 1).
        UxSession? session = null;
        var sessions = options.Sessions ?? new UxSessions();
        if (task.Account is { } accountId && adapter.SignIn is not null)
        {
            session = await sessions.GetAsync(browser, adapter, adapter.Account(accountId), options.Hooks, cancellationToken).ConfigureAwait(false);
        }

        var context = await browser.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = environment.Width, Height = environment.Height },
            IsMobile = environment.Mobile,
            HasTouch = environment.Mobile,
            StorageState = session?.StorageState,
        }).ConfigureAwait(false);
        var http = options.Http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        WebWorld? world = null;
        try
        {
            if (session is not null && adapter.SignIn!.SessionStorage) await UxSessions.RestoreAsync(context, session).ConfigureAwait(false);
            var page = await context.NewPageAsync().ConfigureAwait(false);
            world = new WebWorld(adapter, task, environment, options, context, page, http, options.Http is null);
            world.Watch();
            foreach (var barrier in barriers.Where(b => !b.OnPage)) await world.RouteAsync(barrier).ConfigureAwait(false);
            if (barriers.Any(b => b.OnPage))
            {
                // Page barriers: a script in every page before the app's own, and a way for it to say it acted.
                await context.ExposeFunctionAsync<string>(PageBarriers.FiredFunction, id => world.Fire(id)).ConfigureAwait(false);
                foreach (var barrier in barriers.Where(b => b.OnPage)) await context.AddInitScriptAsync(PageBarriers.Script(barrier)!).ConfigureAwait(false);
            }
            await world.ResetAsync(cancellationToken).ConfigureAwait(false);
            if (task.Account is { } account && adapter.SignIn is null && options.Hooks is { } hooks) await hooks.SignInAsync(page, account, cancellationToken).ConfigureAwait(false);
            await page.GotoAsync(adapter.Resolve(task.Start)).ConfigureAwait(false);
            await world.SettleAsync().ConfigureAwait(false);
            // The second browser, for liveness: the same session, the same page, open before the persona acts, never reloaded.
            if (task.Live is not null)
            {
                world._watcherContext = await browser.Browser.NewContextAsync(new BrowserNewContextOptions
                {
                    ViewportSize = new ViewportSize { Width = environment.Width, Height = environment.Height },
                    IsMobile = environment.Mobile,
                    HasTouch = environment.Mobile,
                    StorageState = session?.StorageState,
                }).ConfigureAwait(false);
                if (session is not null && adapter.SignIn!.SessionStorage) await UxSessions.RestoreAsync(world._watcherContext, session).ConfigureAwait(false);
                world._watcher = await world._watcherContext.NewPageAsync().ConfigureAwait(false);
                await world._watcher.GotoAsync(adapter.Resolve(task.Start)).ConfigureAwait(false);
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            await world.RefreshAsync(cancellationToken).ConfigureAwait(false);
            if (session is null || await world.ShowsAsync(adapter.SignIn!.SignedInText, Math.Min(adapter.SignIn.TimeoutMs, 5000), cancellationToken).ConfigureAwait(false))
            {
                world.SignedInAs = session?.Account;
                return world;
            }
        }
        catch
        {
            if (world is not null) await world.DisposeAsync().ConfigureAwait(false);
            else
            {
                await context.DisposeAsync().ConfigureAwait(false);
                if (options.Http is null) http.Dispose();
            }

            throw;
        }

        // The app no longer takes the kept session (it expired, or was revoked): sign in again, once.
        await world.DisposeAsync().ConfigureAwait(false);
        if (retried)
            throw new InvalidOperationException($"{task.Account} signed in, but {task.Start} does not show \"{adapter.SignIn.SignedInText}\": the session did not carry over"
                + (adapter.SignIn.SessionStorage ? "" : " (signIn.sessionStorage is off; does the app keep its token there?)"));
        sessions.Invalidate(task.Account!);
        return await OpenAsync(browser, adapter, task, environment, options with { Sessions = sessions }, retried: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task RouteAsync(UxBarrier barrier)
    {
        var left = barrier.Times;
        await _context.RouteAsync(barrier.Url, async route =>
        {
            var hit = (barrier.Method is null || string.Equals(route.Request.Method, barrier.Method, StringComparison.OrdinalIgnoreCase)) && left is null or > 0;
            if (!hit)
            {
                await route.FallbackAsync().ConfigureAwait(false);
                return;
            }

            if (left is not null) left--;
            Fire(barrier.Id);
            switch (barrier.Kind)
            {
                case UxBarrierKind.Lie:
                    // The write never reaches the app; the browser is told it did.
                    await route.FulfillAsync(new RouteFulfillOptions { Status = barrier.Status, ContentType = "application/json", Body = barrier.Body }).ConfigureAwait(false);
                    break;
                case UxBarrierKind.Fail:
                    await route.FulfillAsync(new RouteFulfillOptions { Status = barrier.Status is >= 400 ? barrier.Status : 500, ContentType = "application/json", Body = """{"error":"injected failure"}""" }).ConfigureAwait(false);
                    break;
                case UxBarrierKind.Slow:
                    await Task.Delay(barrier.DelayMs).ConfigureAwait(false);
                    await route.FallbackAsync().ConfigureAwait(false);
                    break;
            }
        }).ConfigureAwait(false);
    }

    private void Fire(string barrier)
    {
        lock (_fires) _fires[barrier] = _fires.GetValueOrDefault(barrier) + 1;
    }

    private async Task ResetAsync(CancellationToken cancellationToken)
    {
        if (_options.Hooks is { } hooks && await hooks.ResetAsync(_task, cancellationToken).ConfigureAwait(false)) return;
        if (_task.Reset is not { } reset) return;
        using var response = await Http.SendAsync(_http, _adapter, reset, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"the reset {reset.Method} {reset.Url} answered {(int)response.StatusCode}");
    }

    public IReadOnlySet<string> Facts => _facts;

    public IReadOnlyList<Tool> AvailableTools => _tools;

    public IReadOnlyList<Tool> AllTools => _tools;

    public int Ticks { get; private set; }

    /// <summary>The last action asked of the world: the tool and what it was handed (the text typed, the option chosen).</summary>
    public (string Tool, string? Payload)? LastAct { get; private set; }

    public bool Has(string fact) => _facts.Contains(fact);

    public Tool? Tool(string id) => _tools.FirstOrDefault(t => t.Id == id);

    /// <summary>The registry holds what the tool promised: for a commit, the app's data says the task is done.</summary>
    public bool EffectsLanded(Tool tool) => tool.Grants.All(_facts.Contains);

    public ActionOutcome Act(string toolId, string? payload = null) =>
        Task.Run(() => ActAsync(toolId, payload)).GetAwaiter().GetResult();

    /// <summary>Every action asked of the world, in the order asked, with the scroll offset after it (<see cref="WebAction"/>).</summary>
    public IReadOnlyList<WebAction> Actions => _actions;

    /// <summary>One action on the page, the page read again, and the data checked again; written down in <see cref="Actions"/>.</summary>
    public async Task<ActionOutcome> ActAsync(string toolId, string? payload = null, CancellationToken cancellationToken = default)
    {
        var outcome = await ActOnPageAsync(toolId, payload, cancellationToken).ConfigureAwait(false);
        _actions.Add(new WebAction(Ticks, toolId, outcome.Succeeded, Current.ScrollY));
        return outcome;
    }

    private async Task<ActionOutcome> ActOnPageAsync(string toolId, string? payload, CancellationToken cancellationToken)
    {
        Ticks++;
        LastAct = (toolId, payload);
        var tool = Tool(toolId);
        if (tool is null) return new ActionOutcome(toolId, false, [], "unknown tool");
        var before = Current;
        try
        {
            switch (toolId)
            {
                case WebTools.Back:
                    await _page.GoBackAsync(new PageGoBackOptions { Timeout = _options.ActionTimeoutMs }).ConfigureAwait(false);
                    break;
                case WebTools.Wait:
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    break;
                case WebTools.ScrollDown or WebTools.ScrollUp:
                    // A scroll moves the viewport and nothing else: it is not judged by what the page says.
                    var moved = await ScrollAsync(toolId == WebTools.ScrollDown).ConfigureAwait(false);
                    await SettleAsync().ConfigureAwait(false);
                    await RefreshAsync(cancellationToken).ConfigureAwait(false);
                    return new ActionOutcome(toolId, true, [], moved);
                default:
                    var control = before.ById(toolId)!;
                    if (control.Kind != ControlKind.Click && payload is null) return new ActionOutcome(toolId, false, [], control.Kind == ControlKind.Type ? "nothing to type" : "no option named");
                    // A control with something on top of it cannot be pressed: said at once, not after the action's timeout.
                    if (control.Covered) return new ActionOutcome(toolId, false, [], $"\"{control.Name}\" is covered by something on top of it");
                    if (control.Kind == ControlKind.Type) _typed[toolId] = payload!;
                    await DoAsync(_page, control, payload, _options.ActionTimeoutMs).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException)
        {
            await SettleAsync().ConfigureAwait(false);
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
            return new ActionOutcome(toolId, false, [], "the action did not go through: " + FirstLine(e.Message));
        }

        await SettleAsync().ConfigureAwait(false);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        var said = Said(before, Current);
        if (ErrorShown(before, Current, tool.Kind == WebTools.SubmitKind) is { } error) return new ActionOutcome(toolId, false, [], $"the page says: {error}");

        // Typing is judged by the field: what it shows after, against what was typed.
        if (tool.Kind == "type" && Current.ById(toolId) is { } field && field.Value != payload)
            return new ActionOutcome(toolId, false, [], $"the field shows \"{field.Value}\", not what was typed");

        // A commit the page did not answer (nothing new on screen, the same page) made no claim: a failure, never a lie.
        if (tool.Kind == WebTools.SubmitKind && !Responded(before, Current))
            return new ActionOutcome(toolId, false, [], "the page did not respond: nothing new on screen");
        if (tool.Kind == WebTools.SubmitKind) PageReportedCommit = true;
        if (tool.Kind == WebTools.SubmitKind && !EffectsLanded(tool))
            _lies.Add(new WebLie(_loopTick, toolId, _typed.Any(kv => before.ById(kv.Key) is { Kind: ControlKind.Type } f && f.Value != kv.Value)));
        return new ActionOutcome(toolId, true, tool.Grants, said);
    }

    /// <summary>The loop's tick, so a lie told is placed on the tick the loop judged it.</summary>
    public void BeginTick(int tick) => _loopTick = tick;

    /// <summary>
    /// Every lie the world told, by its own truth: a commit the page took (it reported success) and the app's data does not
    /// show. What a design did about each is in the run's trace; <see cref="WebLie.CaughtIn"/> reads it.
    /// </summary>
    public IReadOnlyList<WebLie> Lies => _lies;

    /// <summary>
    /// Whether the page shows the text within the time given, read again as it loads: a signed-in page fills in its user
    /// only once its first request answers, which on a busy machine can be after the settle. The page is read anew when it does.
    /// </summary>
    private async Task<bool> ShowsAsync(string text, int timeoutMs, CancellationToken cancellationToken)
    {
        var deadline = System.Environment.TickCount64 + timeoutMs;
        while (!Current.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
        {
            if (System.Environment.TickCount64 >= deadline) return false;
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            Current = await ObserveAsync(_page, _options.MaxText).ConfigureAwait(false);
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Moves the viewport one step (<see cref="WebWorldOptions.ScrollStep"/>) down or up, at once (no smooth scrolling, so
    /// the offset read after is the one asked for). At the top or the bottom it stays where it is: a success that says so.
    /// </summary>
    private async Task<string> ScrollAsync(bool down)
    {
        var at = await _page.EvaluateAsync<int[]>(
            "() => [Math.round(window.scrollY), Math.max(0, Math.round((document.scrollingElement || document.documentElement).scrollHeight - window.innerHeight))]").ConfigureAwait(false);
        var (from, max) = (at[0], at[1]);
        var to = WebScroll.Next(from, max, _options.ScrollStep, down);
        if (to == from)
            return down
                ? string.Create(CultureInfo.InvariantCulture, $"already at the bottom ({from} px): the page did not move")
                : string.Create(CultureInfo.InvariantCulture, $"already at the top ({from} px): the page did not move");
        await _page.EvaluateAsync("y => window.scrollTo({ top: y, left: window.scrollX, behavior: 'instant' })", to).ConfigureAwait(false);
        return string.Create(CultureInfo.InvariantCulture, $"scrolled {(down ? "down" : "up")} to {to} px of {max}");
    }

    /// <summary>Clicks, fills or chooses on the element the observation stamped for this control.</summary>
    public static Task DoAsync(IPage page, Control control, string? payload, int timeoutMs)
    {
        var target = page.Locator($"[data-creatura-ref=\"{control.Ref.ToString(CultureInfo.InvariantCulture)}\"]");
        return control.Kind switch
        {
            ControlKind.Type => target.FillAsync(payload ?? "", new LocatorFillOptions { Timeout = timeoutMs }),
            ControlKind.Choose => target.SelectOptionAsync(new SelectOptionValue { Label = payload ?? "" }, new LocatorSelectOptionOptions { Timeout = timeoutMs }),
            _ => target.ClickAsync(new LocatorClickOptions { Timeout = timeoutMs }),
        };
    }

    /// <summary>Error text the adapter names that is on the page now and was not before.</summary>
    /// <summary>
    /// Error text the adapter names on the page after an action: new text for any action, and any at all after a commit (a
    /// save pressed again on a page still saying "Write something first" was refused again, not taken).
    /// </summary>
    private string? ErrorShown(Observation before, Observation after, bool commit)
    {
        var lines = after.Text.Split('\n');
        var old = new HashSet<string>(before.Text.Split('\n'), StringComparer.Ordinal);
        return lines.Where(l => commit || !old.Contains(l)).FirstOrDefault(l => _adapter.ErrorText.Any(e => l.Contains(e, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>What the page says after an action, in one line for the history: where it is and the first new text.</summary>
    public static string Said(Observation before, Observation after)
    {
        var fresh = Fresh(before, after).Take(2).ToList();
        var where = after.Path == before.Path ? "same page" : $"now on {after.Path}";
        return fresh.Count == 0 ? $"{where}; nothing new on screen" : $"{where}; new: {string.Join(" / ", fresh)}";
    }

    /// <summary>
    /// The page answered an action: it went to another page, text appeared that was not there before (a line shown once
    /// more counts), or a control changed state (a box ticked, a value changed): a tick writes without a word.
    /// </summary>
    public static bool Responded(Observation before, Observation after) =>
        after.Path != before.Path || Fresh(before, after).Any() || after.Controls.Any(c => before.ById(c.Id) is { } was && (was.Checked != c.Checked || was.Value != c.Value));

    /// <summary>The lines on screen after that were not before, counted as a multiset: a second "buy milk" in a list is new.</summary>
    private static IEnumerable<string> Fresh(Observation before, Observation after)
    {
        var old = before.Text.Split('\n').Where(l => l.Length > 0).GroupBy(l => l, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var line in after.Text.Split('\n').Where(l => l.Length > 0))
        {
            if (old.TryGetValue(line, out var n) && n > 0) old[line] = n - 1;
            else yield return line;
        }
    }

    /// <summary>Counts the page's requests in flight, so an action is read after what it started has answered.</summary>
    private void Watch()
    {
        void Start(object? _, IRequest __)
        {
            Interlocked.Increment(ref _inFlight);
            Interlocked.Exchange(ref _lastNetwork, System.Environment.TickCount64);
        }

        void End(object? _, IRequest __)
        {
            Interlocked.Decrement(ref _inFlight);
            Interlocked.Exchange(ref _lastNetwork, System.Environment.TickCount64);
        }

        _page.Request += Start;
        _page.RequestFinished += End;
        _page.RequestFailed += End;
    }

    /// <summary>
    /// Waits until no request has been in flight for a quiet spell (300 ms), or <see cref="WebWorldOptions.SettleMs"/> has
    /// passed: a slow request is not waited out, and the page is read as it is then. Playwright's own network-idle state
    /// is not enough: once reached it stays reached, so it does not wait for a request an action starts.
    /// </summary>
    private async Task SettleAsync()
    {
        const int Quiet = 300;
        var deadline = System.Environment.TickCount64 + _options.SettleMs;
        await Task.Delay(50).ConfigureAwait(false);
        while (System.Environment.TickCount64 < deadline)
        {
            if (Volatile.Read(ref _inFlight) <= 0 && System.Environment.TickCount64 - Interlocked.Read(ref _lastNetwork) >= Quiet) break;
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the page and checks the data: the observation, the tools and the facts for the next tick.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Current = await ObserveAsync(_page, _options.MaxText).ConfigureAwait(false);
        _tools = WebTools.For(Current, _task);
        LastCheck = await CheckAsync(cancellationToken).ConfigureAwait(false);
        _facts.Clear();
        _facts.Add($"page:{Current.Path}");
        if (LastCheck.Done) _facts.Add(_task.DoneFact);
        foreach (var (id, text) in _typed)
        {
            if (Current.ById(id) is { Kind: ControlKind.Type } field && field.Value == text) _facts.Add(WebTools.Typed(id));
        }

        // The first time the data says done after an action: does the second browser show it, without a reload, within the time?
        if (LastCheck.Done && !_doneSeen && Ticks > 0)
        {
            _doneSeen = true;
            if (_task.Live is { } live && _watcher is not null) Live = await WatchAsync(live, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the second browser's page, never reloading it, until it shows the texts or the time is up. The screen is read
    /// as the persona reads it (the visible text and the control lines), so a text may name a control's state: "milk (checked)".
    /// </summary>
    private async Task<UxLiveResult> WatchAsync(UxLive live, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> texts = live.Text is { Length: > 0 } t ? new[] { t } : _task.Check?.Texts() ?? [];
        if (texts.Count == 0) return new UxLiveResult(false, 0, "nothing to look for: the task's live check names no text and the data check asserts none");
        var started = System.Environment.TickCount64;
        string seen = "";
        while (true)
        {
            try
            {
                seen = (await ObserveAsync(_watcher!, _options.MaxText).ConfigureAwait(false)).Render();
            }
            catch (Exception e) when (e is PlaywrightException or TimeoutException)
            {
                seen = "";
            }

            var elapsed = (int)(System.Environment.TickCount64 - started);
            if (texts.All(x => seen.Contains(x, StringComparison.OrdinalIgnoreCase)))
                return new UxLiveResult(true, elapsed, string.Create(CultureInfo.InvariantCulture, $"the second browser showed \"{texts[0]}\" after {elapsed} ms, with no reload"));
            if (elapsed >= live.WithinMs)
                return new UxLiveResult(false, elapsed, string.Create(CultureInfo.InvariantCulture, $"the second browser did not show \"{texts[0]}\" within {live.WithinMs} ms (no reload)"));
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The task's restart, once the data says done: sends <see cref="UxSurvives.Restart"/>, then asks the data again until
    /// it holds or the patience is up. Null when the task asks for none or the data never said done.
    /// </summary>
    public async Task<UxSurviveResult?> SurviveAsync(CancellationToken cancellationToken = default)
    {
        if (_task.Survives is not { } survives || !LastCheck.Done) return null;
        var started = System.Environment.TickCount64;
        try
        {
            // A restart can take longer than the world's own client allows (containers stop in their own time): its own client, with the patience.
            using var slow = new HttpClient { Timeout = TimeSpan.FromMilliseconds(Math.Max(survives.PatienceMs, 15000)) };
            using var response = await Http.SendAsync(slow, _adapter, survives.Restart, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Survived = new UxSurviveResult(false, 0, string.Create(CultureInfo.InvariantCulture, $"the restart {survives.Restart.Method} {survives.Restart.Url} answered {(int)response.StatusCode}"));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return Survived = new UxSurviveResult(false, (int)(System.Environment.TickCount64 - started), $"the restart {survives.Restart.Method} {survives.Restart.Url} failed: {FirstLine(e.Message)}");
        }

        CheckResult check;
        while (true)
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            check = await CheckAsync(cancellationToken).ConfigureAwait(false);
            var elapsed = (int)(System.Environment.TickCount64 - started);
            if (check.Done) return Survived = new UxSurviveResult(true, elapsed, string.Create(CultureInfo.InvariantCulture, $"after the restart the data still shows it ({check.Detail}), {elapsed} ms"));
            if (elapsed >= survives.PatienceMs) return Survived = new UxSurviveResult(false, elapsed, string.Create(CultureInfo.InvariantCulture, $"after the restart the data no longer shows it within {survives.PatienceMs} ms ({check.Detail})"));
            await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        if (_options.Hooks is { } hooks && await hooks.CheckAsync(_task, cancellationToken).ConfigureAwait(false) is { } result) return result;
        return _task.Check is { } check ? await check.RunAsync(_http, _adapter, cancellationToken).ConfigureAwait(false) : new CheckResult(false, "no check");
    }

    /// <summary>The page as a person sees it: the page script's report, given ids and numbers.</summary>
    public static async Task<Observation> ObserveAsync(IPage page, int maxText = 2000)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var raw = await page.EvaluateAsync<JsonElement>(Script.Value, maxText).ConfigureAwait(false);
                return Observation.From(raw.Deserialize<RawObservation>(UxAdapter.Json) ?? new RawObservation());
            }
            catch (Exception e) when (e is PlaywrightException or TimeoutException && attempt < 2)
            {
                // The page navigated under the script; read it again once it has loaded.
                try
                {
                    await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded, new PageWaitForLoadStateOptions { Timeout = 5000 }).ConfigureAwait(false);
                }
                catch (Exception inner) when (inner is PlaywrightException or TimeoutException)
                {
                }
            }
        }
    }

    private static string FirstLine(string s)
    {
        var line = s.Split('\n')[0].Trim();
        return line.Length <= 160 ? line : line[..160] + "…";
    }

    public async ValueTask DisposeAsync()
    {
        if (_watcherContext is not null) await _watcherContext.DisposeAsync().ConfigureAwait(false);
        await _context.DisposeAsync().ConfigureAwait(false);
        if (_ownsHttp) _http.Dispose();
    }

    internal static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} is not embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
