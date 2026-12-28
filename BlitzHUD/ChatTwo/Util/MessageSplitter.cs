using System.Text;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;

namespace ChatTwo.Util;

/// <summary>
/// Blitz Chat long-message splitting. Cuts a message that is over the game's
/// 500-byte limit into several posts, keeping the channel command on each one.
/// Only in Party, Free Company and linkshells: anywhere else, one message is one post.
/// </summary>
public static class MessageSplitter
{
    public const int MaxBytes = 500;
    public const int InputBufferBytes = 4000;

    private static readonly Regex Allowed = new(@"^/(p|party|fc|freecompany|(l|linkshell|cwl|cwlinkshell)[1-8])$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Whether a line starting with this channel command may go out as several posts.</summary>
    public static bool Splits(string line) => Allowed.IsMatch(line.TrimStart().Split(' ')[0]);

    public static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);

    /// <summary>
    /// Splits a full chat line such as "/em waves..." or "/tell First Last@World hi...".
    /// Returns null anywhere but Party, Free Company and linkshells.
    /// </summary>
    public static List<string>? SplitLine(string line, bool numbered)
    {
        if (Bytes(line) <= MaxBytes)
            return [line];

        var (prefix, body) = PrefixOf(line);
        if (prefix == null || string.IsNullOrWhiteSpace(body))
            return null;

        var budget = MaxBytes - Bytes(prefix) - 1;
        if (budget < 60)
            return null;

        return SplitBody(body, budget, numbered).Select(b => $"{prefix} {b}").ToList();
    }

    /// <summary>Splits plain message text into pieces of at most <paramref name="budget"/> bytes.</summary>
    public static List<string> SplitBody(string body, int budget, bool numbered)
    {
        body = body.Trim();
        if (Bytes(body) <= budget)
            return [body];

        var reserve = numbered ? Bytes(" (99/99)") : 0;
        var pieces = SplitRaw(body, budget - reserve);

        if (numbered && pieces.Count > 1)
            for (var i = 0; i < pieces.Count; i++)
                pieces[i] = $"{pieces[i]} ({i + 1}/{pieces.Count})";

        return pieces;
    }

    /// <summary>How many posts a full chat line would become: 1 if it fits, 0 if it's too long for a channel that isn't split.</summary>
    public static int EstimatePosts(string line, bool numbered) => Bytes(line) <= MaxBytes ? 1 : SplitLine(line, numbered)?.Count ?? 0;

    private static (string? Prefix, string Body) PrefixOf(string line)
    {
        if (!line.StartsWith('/'))
            return (null, line);

        if (!Splits(line))
            return (null, line);

        var text = line.TrimStart();
        var at = text.IndexOf(' ');
        return at < 0 ? (null, line) : (text[..at], text[at..].TrimStart());
    }

    private static List<string> SplitRaw(string text, int limit)
    {
        var pieces = new List<string>();
        var rest = text;

        while (Bytes(rest) > limit)
        {
            var fit = CharsThatFit(rest, limit);
            var cut = BestCut(rest, fit);

            var piece = rest[..cut].TrimEnd();
            if (piece.Length == 0)
            {
                piece = rest[..fit];
                cut = fit;
            }

            pieces.Add(piece);
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
            pieces.Add(rest);

        return pieces;
    }

    /// <summary>Largest char count from the start of s that fits in limit bytes, never splitting a surrogate pair.</summary>
    private static int CharsThatFit(string s, int limit)
    {
        var bytes = 0;
        var i = 0;
        while (i < s.Length)
        {
            var len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1;
            var b = Encoding.UTF8.GetByteCount(s.AsSpan(i, len));
            if (bytes + b > limit)
                break;

            bytes += b;
            i += len;
        }

        return Math.Max(i, 1);
    }

    /// <summary>Prefers the end of a sentence, then a space, then a hard cut.</summary>
    private static int BestCut(string s, int fit)
    {
        if (fit >= s.Length)
            return s.Length;

        // Sentence end: punctuation (optionally followed by a closing quote or bracket) then a space.
        for (var i = fit - 1; i >= fit / 2; i--)
        {
            if (s[i] != ' ')
                continue;

            var j = i - 1;
            while (j > 0 && "\"'”’)]*".Contains(s[j]))
                j--;

            if (j >= 0 && ".!?…~".Contains(s[j]))
                return i;
        }

        // Otherwise the last space that keeps a reasonably full post.
        for (var i = fit; i >= fit * 3 / 10; i--)
            if (i < s.Length && s[i] == ' ')
                return i;

        return fit;
    }
}

/// <summary>Sends the remaining posts of a split message, one every few hundred milliseconds, on the game thread.</summary>
public static class ChatQueue
{
    private static readonly Queue<Action> Pending = new();
    private static long NextAt;
    private static int DelayMs = 1000;
    private static bool Hooked;

    public static void Enqueue(Action send, int delayMs)
    {
        DelayMs = Math.Clamp(delayMs, 300, 5000);
        if (Pending.Count == 0)
            NextAt = Environment.TickCount64 + DelayMs;

        Pending.Enqueue(send);
        if (!Hooked)
        {
            Plugin.Framework.Update += Tick;
            Hooked = true;
        }
    }

    public static void Clear()
    {
        Pending.Clear();
        if (Hooked)
        {
            Plugin.Framework.Update -= Tick;
            Hooked = false;
        }
    }

    private static void Tick(IFramework framework)
    {
        if (Pending.Count == 0)
        {
            Clear();
            return;
        }

        if (Environment.TickCount64 < NextAt)
            return;

        var send = Pending.Dequeue();
        NextAt = Environment.TickCount64 + DelayMs;

        try
        {
            send();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Blitz Chat: failed to send a split post");
        }

        if (Pending.Count == 0)
            Clear();
    }
}
