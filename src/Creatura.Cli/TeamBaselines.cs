using System.Security.Cryptography;
using System.Text.Json;

namespace Creatura.Cells;

/// <summary>Why a <see cref="BaselineStore"/> operation was refused.</summary>
public enum BaselineRejectReason
{
    None,

    /// <summary>The name is a path or otherwise not one file name under the store.</summary>
    InvalidName,

    /// <summary>There is no directory at the given path.</summary>
    MissingDirectory,

    /// <summary>A symbolic link under the directory resolves to a target outside it.</summary>
    LinkTargetOutsideWorkspace,

    /// <summary>A baseline of that name already covers a different tree, and a baseline never changes.</summary>
    Changed,

    /// <summary>No baseline of that name is held.</summary>
    NotFound,
}

/// <summary>The result of a <see cref="BaselineStore"/> operation: the baseline, or why it was refused.</summary>
public sealed record BaselineResult
{
    public BaselineRejectReason Reason { get; init; }

    public TeamBaseline? Baseline { get; init; }

    public bool Unchanged { get; init; }

    public string? Detail { get; init; }

    public bool Accepted => Reason == BaselineRejectReason.None;

    public static BaselineResult Ok(TeamBaseline baseline, bool unchanged = false) => new() { Baseline = baseline, Unchanged = unchanged };

    public static BaselineResult Rejected(BaselineRejectReason reason, string? detail = null) =>
        new() { Reason = reason, Detail = detail };
}

/// <summary>
/// A store of baselines under the project's team directory (the same layout as <see cref="TeamControl"/>): immutable
/// baseline metadata plus a snapshot of the tree. Every operation reports what happened in a <see cref="BaselineResult"/>
/// instead of throwing, so a caller can tell a bad name from a symlink that would carry data out of the workspace.
/// </summary>
public sealed class BaselineStore(string root)
{
    private static readonly JsonSerializerOptions Json = TeamControl.Json;

    private static readonly string[] Skipped = [".git", TeamControl.DirName];

    public string Dir { get; } = Path.Combine(Path.GetFullPath(root), TeamControl.DirName);

    private string Baselines => Path.Combine(Dir, "baselines");

    /// <summary>True when a baseline of <paramref name="name"/> is held. An invalid name is never held.</summary>
    public bool Contains(string name) =>
        ValidateName(name) is null && File.Exists(Path.Combine(Baselines, name + ".json"));

    /// <summary>
    /// Creates a baseline of the tree under <paramref name="directory"/>. A symbolic link whose final target lies
    /// outside the directory rejects the whole operation (<see cref="BaselineRejectReason.LinkTargetOutsideWorkspace"/>)
    /// and leaves the store untouched: no entry is written.
    /// </summary>
    public BaselineResult CreateFromDirectory(string directory, string name)
    {
        if (ValidateName(name) is { } badName) return BaselineResult.Rejected(BaselineRejectReason.InvalidName, badName);
        var full = Path.GetFullPath(directory);
        if (!Directory.Exists(full)) return BaselineResult.Rejected(BaselineRejectReason.MissingDirectory, $"no directory {full}");

        var (files, outside) = Scan(full);
        if (outside is not null)
            return BaselineResult.Rejected(BaselineRejectReason.LinkTargetOutsideWorkspace, outside);

        var treeHash = TeamControl.TreeHash(files);
        var file = Path.Combine(Baselines, name + ".json");
        if (File.Exists(file))
        {
            var existing = Read(file);
            if (existing.TreeHash != treeHash)
                return BaselineResult.Rejected(BaselineRejectReason.Changed, $"baseline {name} is {existing.TreeHash} and the tree is now {treeHash}");
            return BaselineResult.Ok(existing, unchanged: true);
        }

        var snapshot = Path.Combine(Baselines, name + ".files");
        foreach (var relative in files.Keys)
        {
            var target = Path.Combine(snapshot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(full, relative), target, overwrite: true);
        }

        var baseline = new TeamBaseline(name, full, treeHash, DateTimeOffset.UtcNow, files);
        Directory.CreateDirectory(Baselines);
        File.WriteAllText(file, JsonSerializer.Serialize(baseline, Json));
        return BaselineResult.Ok(baseline);
    }

    /// <summary>
    /// Opens the baseline <paramref name="name"/>. A name that is a path (such as <c>././x</c>) is refused as
    /// <see cref="BaselineRejectReason.InvalidName"/> without touching the file system.
    /// </summary>
    public BaselineResult Open(string name)
    {
        if (ValidateName(name) is { } badName) return BaselineResult.Rejected(BaselineRejectReason.InvalidName, badName);
        var file = Path.Combine(Baselines, name + ".json");
        return File.Exists(file)
            ? BaselineResult.Ok(Read(file))
            : BaselineResult.Rejected(BaselineRejectReason.NotFound, $"no baseline {name}");
    }

    /// <summary>Why <paramref name="name"/> is not one file name under the store, or null when it is.</summary>
    private static string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "a baseline needs a name";
        if (name is "." or "..") return $"{name} is not a baseline name";
        if (name.Contains("..", StringComparison.Ordinal)) return $"{name} is not a baseline name";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            return $"{name} is not a baseline name";
        return null;
    }

    private static TeamBaseline Read(string path) =>
        JsonSerializer.Deserialize<TeamBaseline>(File.ReadAllText(path), Json) ?? throw new FormatException($"{path} is empty");

    /// <summary>
    /// The files under <paramref name="dir"/> and, when a symbolic link leads outside it, that link's real target.
    /// Nothing outside the directory is read: the first escaping link stops the walk.
    /// </summary>
    private static (SortedDictionary<string, string> Files, string? Outside) Scan(string dir)
    {
        var root = Path.GetFullPath(dir);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { TeamControl.RealTarget(root) };
        string? outside = null;
        Walk(root, "");
        return (files, outside);

        void Walk(string current, string prefix)
        {
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                if (outside is not null) return;
                var relative = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
                if (Skipped.Any(s => relative == s || relative.StartsWith(s + "/", StringComparison.Ordinal))) continue;

                if (entry.LinkTarget is not null)
                {
                    string? target;
                    try { target = entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName; }
                    catch (IOException) { target = null; }
                    catch (UnauthorizedAccessException) { target = null; }
                    if (target is null) continue;

                    var real = TeamControl.RealTarget(target);
                    if (!TeamControl.ResolvesInside(root, real)) { outside = real; return; }
                    if (entry is DirectoryInfo && !seen.Add(real)) continue;
                }

                if (entry is DirectoryInfo directory) { Walk(directory.FullName, relative); continue; }
                files[relative] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(entry.FullName)));
            }
        }
    }
}
