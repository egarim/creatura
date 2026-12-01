using Creatura.Cells;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Creatura.Operator;

/// <summary>The Context as the console holds it: the rows <c>creatura cell context --json</c> gave, when, and what went wrong.</summary>
public sealed record ContextSnapshot(DateTimeOffset At, IReadOnlyList<ContextRow> Rows, string? Problem = null);

/// <summary>
/// The Context view's model: the claims and hand-offs of this home's ledger, a team's included (the owners it trusts,
/// <c>creatura cell trust</c>), read through <see cref="ICellCommand"/> (<c>creatura cell context --json</c>), never written.
/// </summary>
public sealed class ContextModel(ICellCommand cli, IReadOnlyList<string>? homeArgs = null)
{
    public IReadOnlyList<string> HomeArgs { get; } = homeArgs ?? [];

    public ContextSnapshot Read()
    {
        var (code, output, error) = cli.Run(["cell", "context", "--json", .. HomeArgs]);
        if (code != 0)
            return new ContextSnapshot(DateTimeOffset.UtcNow, [], (error.Trim().Length > 0 ? error.Trim() : output.Trim().Length > 0 ? output.Trim() : $"creatura exited {code}").Split('\n')[0]);
        try
        {
            return new ContextSnapshot(DateTimeOffset.UtcNow, Creatura.Cells.ContextView.Parse(output));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return new ContextSnapshot(DateTimeOffset.UtcNow, [], "creatura cell context --json did not answer with the Context: " + e.Message);
        }
    }
}

/// <summary>
/// The Context view on a terminal: one row per claim and hand-off, oldest first, with its time (UTC), its event, the
/// fingerprint of the owner whose key endorsed its cell, the cell and its words; read again every few seconds. Keys:
/// r reads again, q or Esc leaves.
/// </summary>
public sealed class ContextScreen : Window
{
    private readonly IApplication _app;
    private readonly ContextModel _model;
    private readonly Label _title = new() { X = 0, Y = 0, Width = Dim.Fill(), Height = 1 };
    private readonly TableView _table = new() { X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Fill(1), FullRowSelect = true };
    private readonly Label _keys = new() { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1, Text = "r read again   q quit" };

    public ContextScreen(IApplication app, ContextModel model)
    {
        _app = app;
        _model = model;
        Title = "creatura console: context";
        _table.Style.ShowHorizontalHeaderOverline = false;
        _table.Style.ExpandLastColumn = true;
        Add(_title, _table, _keys);
        _table.KeyDown += OnKey;
        KeyDown += OnKey;
        Reload();
        _app.AddTimeout(TimeSpan.FromSeconds(5), () =>
        {
            Reload();
            return true;
        });
    }

    /// <summary>The columns the screen draws, by name: what a test reads without a terminal.</summary>
    public static IReadOnlyDictionary<string, Func<ContextRow, object>> Columns { get; } = new Dictionary<string, Func<ContextRow, object>>
    {
        ["at (UTC)"] = r => CellJson.Stamp(r.At),
        ["event"] = r => r.Event,
        ["owner"] = r => r.Owner,
        ["cell"] = r => r.Name,
        ["claim"] = r => r.Claim,
        ["words"] = r => r.Text,
    };

    private void Reload()
    {
        var snapshot = _model.Read();
        var owners = snapshot.Rows.Select(r => r.Owner).Distinct(StringComparer.Ordinal).Count();
        _title.Text = snapshot.Problem is { } problem
            ? "the Context could not be read: " + problem
            : $"{snapshot.Rows.Count} entr{(snapshot.Rows.Count == 1 ? "y" : "ies")} (claims, hand-offs) from {owners} owner{(owners == 1 ? "" : "s")}; read {snapshot.At.ToLocalTime():HH:mm:ss}";
        _table.Table = new EnumerableTableSource<ContextRow>(snapshot.Rows, Columns.ToDictionary(c => c.Key, c => c.Value));
        _table.Update();
        SetNeedsDraw();
    }

    private void OnKey(object? sender, Key key)
    {
        if (key == Key.Q || key == Key.Esc)
        {
            _app.RequestStop();
            key.Handled = true;
        }
        else if (key == Key.R)
        {
            Reload();
            key.Handled = true;
        }
    }
}
