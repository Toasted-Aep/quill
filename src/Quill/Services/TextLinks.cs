using System.Text.RegularExpressions;
using Microsoft.UI.Text;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 78.4: the links Quill makes out of addresses in a text box.
/// Over <see cref="RichEditTextDocument"/> and nothing else of WinUI, so
/// tools/SmallFixesProof runs it on the text engine Quill ships.
///
/// <para><b>What the engine does with them, measured.</b> A link whose words are its
/// own address (<c>https://example.com</c> to <c>https://example.com</c>) is stored
/// with its address, but once stored and opened again it reads as
/// <see cref="LinkType.ClientLink"/>: still a link, drawn as one, with an EMPTY
/// <c>Link</c>, and the next store leaves the address out. A link with other words
/// (<c>example.com</c>) keeps its address through any number of stores.</para>
///
/// <para>So such a link has to be made again when its box is stored for another
/// reason, or the exports lose it; and must not be made again when nothing else
/// happened, or a click in and out rewrites the box every session.</para></summary>
public static class TextLinks
{
    private static readonly Regex UrlRx = new(
        @"(?i)\b(?:https?://|www\.)[^\s""]+|\b[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:com|org|net|edu|gov|io|dev|app|co|me|de|it|tr|uk|fr|ai)(?:/[^\s]*)?\b",
        RegexOptions.Compiled);

    /// <summary>Links every address in the document that has no link. When
    /// <paramref name="changed"/> is false (the box is as it was when it was reached)
    /// and every address is already some kind of link, nothing is written.
    /// Returns whether a link was made.</summary>
    public static bool Linkify(RichEditTextDocument doc, bool changed)
    {
        bool linked = false;
        try
        {
            doc.GetText(TextGetOptions.None, out string plain);
            if (plain.Length < 4) return false;
            var bare = new List<Match>();
            foreach (Match m in UrlRx.Matches(plain))
            {
                var range = doc.GetRange(m.Index, m.Index + m.Length);
                if (!string.IsNullOrEmpty(range.Link)) continue;
                bare.Add(m);
                if (range.CharacterFormat.LinkType != LinkType.ClientLink) changed = true;
            }
            if (!changed) return false;
            // Last first: making a link puts its hidden address into the text, which moves
            // everything after it. In reading order only the first of several was ever made.
            for (int i = bare.Count - 1; i >= 0; i--)
            {
                var m = bare[i];
                string url = m.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? m.Value : "https://" + m.Value;
                try { doc.GetRange(m.Index, m.Index + m.Length).Link = "\"" + url + "\""; linked = true; } catch { }
            }
        }
        catch { }
        return linked;
    }

    /// <summary>The address the link at <paramref name="at"/> opens, or null. A link
    /// that lost its address to a store and an open is its own address.</summary>
    public static string? TargetAt(ITextRange at)
    {
        at.Expand(TextRangeUnit.Link);
        string? link = at.Link;
        if (string.IsNullOrEmpty(link) && at.CharacterFormat.LinkType == LinkType.ClientLink)
        {
            at.GetText(TextGetOptions.None, out string words);
            link = words;
        }
        return string.IsNullOrEmpty(link) ? null : link.Trim('"');
    }
}
