using System.Text;

namespace QuillProof;

/// <summary>
/// CONCEPTS-REF §59.11: ONE WAY TO PIN A CALL SITE, shared by PanelProof,
/// PlacementProof, PasteProof and BitmapGateProof. It is the pattern
/// tools/LayerRoundTrip section 29 set: the shipping source is read as CODE
/// (every // and /* */ comment removed outside literals, every
/// <c>#if false ... #endif</c> block removed, all whitespace squashed out),
/// and a pin asserts that its needles occur INSIDE ONE NAMED MEMBER - whose
/// signature must occur exactly once - in the order given.
///
/// <para><b>What a pin catches, and what it does not.</b> A pin catches the
/// DELETION of a wired call and GROSS edits to it: the call removed, commented
/// out, put under <c>#if false</c>, moved to another member, reordered, or
/// reworded. It does NOT catch an edit that leaves the pinned text standing -
/// a line added after it in the same member, a local function shadowing a
/// name, a field the call reads set wrong elsewhere, a condition symbol other
/// than <c>false</c> - and it runs none of the code it pins. It is NOT a
/// wiring gate. The screen run is: screen run 27 found two fixes (TODO 8.21's
/// clipping and 8.24's wheel) that passed every pin, every harness and a full
/// review, and failed on screen.</para>
/// </summary>
public static class SourcePins
{
    public static string? FindUp(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, rel);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>A repository file, read as CODE (see <see cref="Code"/>).</summary>
    public static string CodeOf(params string[] rel)
    {
        string r = Path.Combine(rel);
        return Code(File.ReadAllText(FindUp(r) ?? throw new FileNotFoundException(r)));
    }

    /// <summary>Every whitespace character removed.</summary>
    public static string Squash(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) if (!char.IsWhiteSpace(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Lines from <c>#if false</c> to its matching <c>#endif</c>
    /// removed (nested <c>#if</c>s counted); an <c>#else</c> at that level
    /// resumes the code.</summary>
    public static string DropIfFalse(string src)
    {
        var lines = src.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder(src.Length);
        int dead = 0;   // depth inside a dead #if false; 0 = live
        foreach (var line in lines)
        {
            string t = line.Trim();
            bool isIf = t.StartsWith("#if", StringComparison.Ordinal);
            if (dead == 0)
            {
                if (isIf && Squash(t) == "#iffalse") { dead = 1; continue; }
                sb.Append(line).Append('\n');
                continue;
            }
            if (isIf) dead++;
            else if (t.StartsWith("#endif", StringComparison.Ordinal)) dead--;
            else if (dead == 1 && t.StartsWith("#else", StringComparison.Ordinal)) dead = 0;
        }
        return sb.ToString();
    }

    /// <summary>C# source as CODE: <c>#if false</c> blocks dropped, every //
    /// and /* */ comment removed outside string and char literals, then
    /// squashed.</summary>
    public static string Code(string src)
    {
        src = DropIfFalse(src);
        var sb = new StringBuilder(src.Length);
        int i = 0, n = src.Length;
        while (i < n)
        {
            char c = src[i];
            char d = i + 1 < n ? src[i + 1] : '\0';
            if (c == '/' && d == '/') { while (i < n && src[i] != '\n') i++; continue; }
            if (c == '/' && d == '*')
            {
                int end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                sb.Append(' ');
                continue;
            }
            if (c == '"' && d == '"' && i + 2 < n && src[i + 2] == '"')
            {
                int end = src.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                int stop = end < 0 ? n : end + 3;
                sb.Append(src, i, stop - i); i = stop; continue;
            }
            bool verbatim = (c == '@' && d == '"') || ((c == '@' || c == '$') && (d == '@' || d == '$') && d != c
                                                       && i + 2 < n && src[i + 2] == '"');
            if (verbatim)
            {
                int q = src.IndexOf('"', i);
                sb.Append(src, i, q - i + 1);
                i = q + 1;
                while (i < n)
                {
                    if (src[i] == '"' && i + 1 < n && src[i + 1] == '"') { sb.Append("\"\""); i += 2; continue; }
                    sb.Append(src[i]);
                    if (src[i++] == '"') break;
                }
                continue;
            }
            if (c == '"' || c == '\'')
            {
                sb.Append(c); i++;
                while (i < n)
                {
                    char e = src[i];
                    sb.Append(e); i++;
                    if (e == '\\' && i < n) { sb.Append(src[i]); i++; continue; }
                    if (e == c || e == '\n') break;
                }
                continue;
            }
            sb.Append(c); i++;
        }
        return Squash(sb.ToString());
    }

    /// <summary>The text of ONE member of squashed code, from its signature
    /// (which must occur exactly once) through its matching closing brace, or
    /// its semicolon for an expression-bodied member. Null when missing or not
    /// unique.</summary>
    public static string? Member(string code, string signature)
    {
        string sig = Squash(signature);
        int at = code.IndexOf(sig, StringComparison.Ordinal);
        if (at < 0 || code.IndexOf(sig, at + 1, StringComparison.Ordinal) >= 0) return null;
        int depth = 0;
        for (int i = at + sig.Length; i < code.Length; i++)
        {
            char c = code[i];
            if (c == '"' || c == '\'')
            {
                for (i++; i < code.Length && code[i] != c; i++) if (code[i] == '\\') i++;
                continue;
            }
            if (c == ';' && depth == 0) return code.Substring(at, i - at + 1);
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return code.Substring(at, i - at + 1);
        }
        return null;
    }

    /// <summary>Whether every needle occurs inside the named member, each
    /// after the one before it; the reason when not.</summary>
    public static (bool Ok, string Why) PinIn(string code, string signature, params string[] inOrder)
    {
        string? body = Member(code, signature);
        if (body == null)
            return (false, code.Contains(Squash(signature), StringComparison.Ordinal)
                ? "the member '" + signature + "' is not unique or its braces do not close"
                : "the member '" + signature + "' is not in the code");
        int pos = 0;
        foreach (var needle in inOrder)
        {
            string sn = Squash(needle);
            int i = body.IndexOf(sn, pos, StringComparison.Ordinal);
            if (i < 0)
                return (false, (body.Contains(sn, StringComparison.Ordinal) ? "OUT OF ORDER in " : "MISSING from ")
                               + signature + ": " + needle);
            pos = i + sn.Length;
        }
        return (true, "");
    }

    /// <summary>Whether none of the needles occurs inside the named member
    /// (which must exist).</summary>
    public static (bool Ok, string Why) AbsentIn(string code, string signature, params string[] needles)
    {
        string? body = Member(code, signature);
        if (body == null) return (false, "the member '" + signature + "' is not in the code or not unique");
        foreach (var needle in needles)
            if (body.Contains(Squash(needle), StringComparison.Ordinal))
                return (false, "FOUND in " + signature + ": " + needle);
        return (true, "");
    }

    /// <summary>How many times a needle occurs in squashed code.</summary>
    public static int Count(string code, string needle)
    {
        string sn = Squash(needle);
        int n = 0;
        for (int i = code.IndexOf(sn, StringComparison.Ordinal); i >= 0; i = code.IndexOf(sn, i + sn.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
