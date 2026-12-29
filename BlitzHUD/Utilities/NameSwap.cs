#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KingdomHeartsPlugin.Utilities;

/// <summary>
/// Names, and what each is drawn as instead. Words are looked up rather than searched for, so a whole city's worth costs no more
/// than one. Commsphere has the same thing, and sends the list a line at a time: "name" or "name, tab, what it's shown as".
/// </summary>
public sealed class NameSwap
{
    private readonly Dictionary<string, string> full = [], part = [];
    private readonly HashSet<string> worlds;
    private readonly Regex? tail;
    private readonly int most = 1;
    /// <summary>Everybody's: worlds go too.</summary>
    public readonly bool All;

    public NameSwap(string list, string alias, IEnumerable<string> worldNames)
    {
        worlds = new(StringComparer.OrdinalIgnoreCase);
        foreach (var l in list.Split('\n'))
        {
            if (l == "\t") { All = true; continue; }
            var t = l.IndexOf('\t');
            var (name, show) = t < 0 ? (l, alias) : (l[..t], l[(t + 1)..]);
            if (name == "") continue;
            if (t >= 0 && name.Contains(' ')) { full.TryAdd(name, show); full.TryAdd(name.ToUpperInvariant(), show); }
            else { part.TryAdd(name, show); if (t >= 0) part.TryAdd(name.ToUpperInvariant(), show); }
            most = Math.Min(8, Math.Max(most, name.Count(c => c is ' ' or '-') + 1));
        }
        if (!All) return;
        worlds.UnionWith(worldNames.Where(w => w.Length > 2));
        if (worlds.Count == 0) return;
        var any = "(?:" + string.Join('|', worlds.OrderByDescending(w => w.Length).Select(Regex.Escape)) + ")";
        tail = new(@"\G(?:\s?\(" + any + @"\)|\s?[@,\uE05D\u00BB]?\s?" + any + @"(?![\p{L}\p{N}]))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    public bool World(string s) => All && worlds.Contains(s.Trim());

    private static bool In(string s, int i) => char.IsLetterOrDigit(s[i]) || s[i] is '\'' or '\u2019' && i > 0 && i + 1 < s.Length && char.IsLetter(s[i - 1]) && char.IsLetter(s[i + 1]);

    /// <summary>The same words with the names in them swapped, or the very same string when there aren't any.</summary>
    public string Of(string s)
    {
        if (string.IsNullOrEmpty(s) || full.Count + part.Count == 0) return s;
        List<(int A, int B)>? words = null;
        for (var i = 0; i < s.Length;)
        {
            if (!In(s, i)) { i++; continue; }
            var a = i;
            while (i < s.Length && In(s, i)) i++;
            (words ??= []).Add((a, i));
        }
        if (words == null) return s;
        StringBuilder? sb = null;
        var last = 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (words[i].A < last) continue;
            for (var n = Math.Min(most, words.Count - i); n > 0; n--)
            {
                var (a, b) = (words[i].A, words[i + n - 1].B);
                // a name cut short to a letter always has a full stop after it, and "Will I" isn't one
                if (n > 1 && b - words[i + n - 1].A == 1 && (b >= s.Length || s[b] != '.')) continue;
                if (b - a > 64 || Find(s, a, ref b) is not { } show) continue;
                sb ??= new();
                sb.Append(s, last, a - last).Append(show);
                last = b;
                // "Viola H." leaves its full stop behind only when that's the end of a sentence, which can't be told: it goes
                if (last < s.Length && s[last] == '.' && b - words[i + n - 1].A == 1) last++;
                if (tail?.Match(s, last) is { Success: true } m) last = m.Index + m.Length;
                i += n - 1;
                break;
            }
        }
        return sb == null ? s : sb.Append(s, last, s.Length - last).ToString();
    }

    private string? Find(string s, int a, ref int b)
    {
        string? Look(string k) => full.TryGetValue(k, out var v) || part.TryGetValue(k, out v) ? v : null;
        var key = s[a..b];
        if (Look(key) is { } v) return v;
        if (key.Length > 2 && key[^1] is 's' or 'S' && key[^2] is '\'' or '\u2019' && Look(key[..^2]) is { } own) { b -= 2; return own; }
        // the log runs a name and its world together: "HyacinthBalmung"
        if (All && key.Contains(' '))
            foreach (var w in worlds)
                if (key.Length > w.Length + 3 && key.EndsWith(w, StringComparison.Ordinal) && Look(key[..^w.Length]) is { } joined) return joined;
        return null;
    }
}
