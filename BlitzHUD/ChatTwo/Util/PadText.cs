using System.Text;

namespace ChatTwo.Util;

/// <summary>
/// The Scratch Pad's text. One running page, laid out into posts that each fit the game's limit and lines that fit the pad.
/// In the page a single line break is only where a line was turned, so it's a space when it's sent; an empty line is one you
/// put there, and what's after it starts a new post.
/// </summary>
public static class PadText
{
    /// <summary>Kept a little under the game's 500.</summary>
    public const int Limit = 495;
    private const int NumberRoom = 8;           // " (99/99)"

    /// <summary>One post: what it says, and where it is on the page (characters, from the first to just past the last).</summary>
    public readonly record struct Post(string Body, int Start, int End);

    public sealed class Page
    {
        public string Text = "";
        public List<Post> Posts = [];
        /// <summary>For each character of the text it was made from (and its end), where that is now. Null if nothing moved.</summary>
        public int[]? Moved;
    }

    private static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);

    /// <summary>Scripts that are written without spaces, which can be turned anywhere.</summary>
    private static bool Wide(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    /// <summary>What's kept on disk: as it was typed, without the turned lines.</summary>
    public static string Plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r') continue;
            if (c != '\n') { sb.Append(c); continue; }
            var run = i;
            while (run < text.Length && (text[run] is '\n' or '\r')) run++;
            var breaks = text.AsSpan(i, run - i).Count('\n');
            if (breaks > 1) sb.Append('\n', breaks);
            else if (!(sb.Length > 0 && run < text.Length && Wide(sb[^1]) && Wide(text[run]))) sb.Append(' ');
            i = run - 1;
        }
        return sb.ToString();
    }

    /// <param name="prefix">The channel command that goes in front of each, or "".</param>
    /// <param name="width">How wide a piece of text is.</param>
    /// <param name="room">How wide a line may be.</param>
    public static Page Lay(string text, string prefix, Func<string, float> width, float room)
    {
        // back to what was typed, remembering where each character came from
        var was = new List<int>(text.Length + 1);
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r') continue;
            if (c == '\n')
            {
                var before = i > 0 && text[i - 1] == '\n';
                var after = i + 1 < text.Length && text[i + 1] == '\n';
                if (!before && !after)
                {
                    if (i > 0 && i + 1 < text.Length && Wide(text[i - 1]) && Wide(text[i + 1])) continue;
                    c = ' ';
                }
            }
            sb.Append(c);
            was.Add(i);
        }
        var plain = sb.ToString();

        // parts between the empty lines, then posts within each
        var budget = Limit - (prefix == "" ? NumberRoom : Bytes(prefix) + 1);    // with no channel picked there's still one to come
        var parts = new List<(int From, int To)>();
        for (var i = 0; i < plain.Length;)
        {
            while (i < plain.Length && (plain[i] is '\n' or ' ')) i++;
            if (i >= plain.Length) break;
            var end = plain.IndexOf("\n\n", i, StringComparison.Ordinal);
            if (end < 0) end = plain.Length;
            parts.Add((i, end));
            i = end;
        }
        var alone = parts.Count == 1 && Bytes(plain[parts[0].From..parts[0].To].Trim()) <= budget;
        var limit = alone ? budget : budget - NumberRoom;

        var turned = new HashSet<int>();         // spaces that become the end of a line
        var added = new HashSet<int>();          // places with no space, where a line end has to be put in
        var cuts = new List<(int From, int To)>();
        foreach (var (from, to) in parts)
        {
            var at = from;
            while (true)
            {
                while (at < to && plain[at] == ' ') at++;
                if (at >= to) break;
                if (Bytes(plain[at..to].TrimEnd()) <= limit) { cuts.Add((at, to)); break; }
                var cut = Cut(plain, at, to, limit);
                cuts.Add((at, cut));
                if (plain[cut] == ' ')
                {
                    while (cut + 1 < to && plain[cut + 1] == ' ') cut++;
                    turned.Add(cut);
                    at = cut + 1;
                }
                else { added.Add(cut); at = cut; }
            }
        }

        // turn the lines
        foreach (var (from, to) in cuts)
        {
            var line = from;
            var last = -1;                       // the latest place this line could be turned
            for (var i = from; i < to; i++)
            {
                var open = plain[i] == ' ' && (i + 1 >= to || plain[i + 1] != ' ');
                var tight = !open && i > line && Wide(plain[i]) && Wide(plain[i - 1]);
                if (!open && !tight && i + 1 < to) continue;
                var upto = open || tight ? i : i + 1;
                if (last >= line && last > 0 && width(plain[line..upto]) > room)
                {
                    if (plain[last] == ' ') { turned.Add(last); line = last + 1; }
                    else { added.Add(last); line = last; }
                    last = -1;
                }
                if (open || tight) last = i;
            }
        }

        var page = new Page();
        var o = new StringBuilder(plain.Length + 16);
        var now = new int[plain.Length + 1];
        for (var i = 0; i < plain.Length; i++)
        {
            if (added.Contains(i)) o.Append('\n');
            now[i] = o.Length;
            o.Append(turned.Contains(i) ? '\n' : plain[i]);
        }
        now[plain.Length] = o.Length;
        page.Text = o.ToString();
        foreach (var (from, to) in cuts)
        {
            var body = plain[from..to].Trim();
            if (body != "") page.Posts.Add(new Post(body, now[from], from == to ? now[from] : now[to - 1] + 1));
        }
        if (page.Text.Length != text.Length)
        {
            page.Moved = new int[text.Length + 1];
            var p = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                while (p < was.Count && was[p] < i) p++;
                page.Moved[i] = now[Math.Min(p, plain.Length)];
            }
        }
        return page;
    }

    /// <summary>Where a post ends: the end of a sentence if there's one in the second half, or the last space, or wherever it's full.</summary>
    private static int Cut(string s, int from, int to, int limit)
    {
        var fit = from;
        for (var bytes = 0; fit < to;)
        {
            var n = char.IsHighSurrogate(s[fit]) && fit + 1 < to ? 2 : 1;
            bytes += Encoding.UTF8.GetByteCount(s.AsSpan(fit, n));
            if (bytes > limit) break;
            fit += n;
        }
        if (fit <= from) return Math.Min(from + 1, to - 1);
        var half = from + (fit - from) / 2;
        for (var i = fit; i > half; i--)
        {
            if (i < to && s[i] == ' ')
            {
                var j = i - 1;
                while (j > from && "\"'”’)]* ".Contains(s[j])) j--;
                if (".!?…~".Contains(s[j])) return i;
            }
            else if (i < to && "。！？」".Contains(s[i - 1]) && Wide(s[i])) return i;
        }
        for (var i = fit; i > from + (fit - from) * 3 / 10; i--)
            if (i < to && s[i] == ' ') return i;
        return fit;
    }

    /// <summary>What's sent or copied: the channel, the post, and its number if there's more than one.</summary>
    public static string Line(IReadOnlyList<Post> posts, int i, string prefix) =>
        $"{(prefix == "" ? "" : prefix + " ")}{posts[i].Body}{(posts.Count > 1 ? $" ({i + 1}/{posts.Count})" : "")}";
}
