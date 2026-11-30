using System.Security.Cryptography;
using System.Text;

namespace Creatura.Cells;

/// <summary>
/// Files of owner public keys: one per line, blank lines and lines starting with # left out, the form
/// <c>creatura cell owner-key --out</c> writes. A hub's <c>--trust</c> file and a home's teammates file are both one.
/// </summary>
public static class OwnerPublicKeys
{
    /// <summary>True when the text is an ECDSA P-256 public key, base64 SubjectPublicKeyInfo, as the cells write them.</summary>
    public static bool IsPublicKey(string text)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            return key.KeySize == 256;
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// The keys in the file, each once, in the order they first appear; none for an empty file. Anything else than a
    /// public key, a private key above all, refuses the whole file, and the message never repeats what the file holds.
    /// </summary>
    public static IReadOnlyList<string> Read(string path)
    {
        var keys = new List<string>();
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase) || line.StartsWith("-----", StringComparison.Ordinal))
                throw new ArgumentException($"{path} line {lineNumber} looks like a PEM block, perhaps a private key: a trust file holds public keys only");
            if (!IsPublicKey(line)) throw new ArgumentException($"{path} line {lineNumber} is not an ECDSA P-256 public key");
            if (!keys.Contains(line, StringComparer.Ordinal)) keys.Add(line);
        }
        return keys;
    }

    /// <summary>The keys as a file: a comment naming each by its fingerprint, then the key. LF line ends on every system.</summary>
    public static byte[] Render(IEnumerable<string> keys)
    {
        var text = new StringBuilder();
        foreach (var key in keys) text.Append("# creatura owner ").Append(CellKey.FingerprintOf(key)).Append('\n').Append(key).Append('\n');
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}
