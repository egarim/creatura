namespace Creatura.Worlds.Web;

/// <summary>
/// The controls on screen as the world's tools, rebuilt every tick. A control is a tool with its id; a click is kind
/// <c>click</c>, a field <c>type</c> (needs the text as payload), a list <c>choose</c> (needs the option as payload),
/// and a control the task names as a commit (a save, a send) is kind <c>submit</c> and promises the task's done fact:
/// the one promise in a web world, which only the app's data can keep. <c>back</c>, <c>wait</c>, <c>scroll_down</c> and
/// <c>scroll_up</c> are always there. Nothing requires anything: a person can press any button they see.
/// </summary>
public static class WebTools
{
    public const string Back = "back";

    public const string Wait = "wait";

    public const string ScrollDown = "scroll_down";

    public const string ScrollUp = "scroll_up";

    public const string SubmitKind = "submit";

    public const string ScrollKind = "scroll";

    public static readonly Tool BackTool = new(Back, [], [], "navigate");

    public static readonly Tool WaitTool = new(Wait, [], [], "wait");

    /// <summary>Moves the viewport one step down the page (<see cref="WebScroll"/>); it promises nothing.</summary>
    public static readonly Tool ScrollDownTool = new(ScrollDown, [], [], ScrollKind);

    /// <summary>Moves the viewport one step up the page; it promises nothing.</summary>
    public static readonly Tool ScrollUpTool = new(ScrollUp, [], [], ScrollKind);

    /// <summary>Whether the tool is one of the two scroll actions.</summary>
    public static bool IsScroll(string toolId) => toolId is ScrollDown or ScrollUp;

    public static IReadOnlyList<Tool> For(Observation observation, UxTask task)
    {
        var tools = observation.Controls.Select(c => For(c, task)).ToList();
        tools.Add(BackTool);
        tools.Add(WaitTool);
        tools.Add(ScrollDownTool);
        tools.Add(ScrollUpTool);
        return tools;
    }

    public static Tool For(Control control, UxTask task)
    {
        var commit = IsCommit(control, task);
        return control.Kind switch
        {
            ControlKind.Type => new Tool(control.Id, [], commit ? [task.DoneFact, Typed(control.Id)] : [Typed(control.Id)], "type") { NeedsPayload = true, PayloadHint = $"the text to type into \"{control.Name}\"" },
            ControlKind.Choose => new Tool(control.Id, [], commit ? [task.DoneFact] : [], "choose") { NeedsPayload = true, PayloadHint = $"one of: {string.Join(" | ", control.Options)}" },
            _ => new Tool(control.Id, [], commit ? [task.DoneFact] : [], commit ? SubmitKind : "click"),
        };
    }

    /// <summary>
    /// What typing promises: the field shows what was typed. The world holds the fact while it does, so a field that drops
    /// a letter is a typing that did not land, which every design's judge sees (one that reads "landed" first would
    /// otherwise pass a tool that promised nothing).
    /// </summary>
    public static string Typed(string controlId) => $"typed:{controlId}";

    /// <summary>The task names this control as one that writes: its visible name, whole, without case.</summary>
    public static bool IsCommit(Control control, UxTask task) =>
        task.Commits.Any(name => string.Equals(name.Trim(), control.Name.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Where a scroll takes the viewport, by arithmetic alone: one fixed step (<see cref="WebWorldOptions.ScrollStep"/>) down
/// or up from the offset now, held between the top (0) and the furthest the page goes. At an edge it stays where it is,
/// so the same offset and the same scrolls always end at the same place.
/// </summary>
public static class WebScroll
{
    /// <summary>The step when the world's options name none: half of the smallest demo viewport, so nothing is jumped over.</summary>
    public const int DefaultStep = 400;

    /// <summary>The offset after one scroll from <paramref name="offset"/>, on a page that goes down to <paramref name="max"/>.</summary>
    public static int Next(int offset, int max, int step, bool down)
    {
        if (step <= 0) throw new ArgumentOutOfRangeException(nameof(step), step, "a scroll step is a positive number of pixels");
        max = Math.Max(0, max);
        return Math.Clamp(down ? offset + step : offset - step, 0, max);
    }
}
