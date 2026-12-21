using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KingdomHeartsPlugin.UIElements.Bubbles
{
    /// <summary>
    /// /roll for chat: "1d20+20+3-2", "2d6+1d4+3", "d20" … with an optional label ("1d20+5 Perception").
    /// The result is posted to your current chat channel as plain text everyone can read:
    ///   [Roll] 1d20+5 (Perception): [14] +5 = 19
    /// Anyone running Nova Blitz HUD or Blitz HUD sees that line as a dice card in their speech bubbles.
    /// </summary>
    public static class Dice
    {
        public const int MaxDice = 50, MaxSides = 1000, MaxTerms = 20;

        public sealed class Roll
        {
            public string Expr = "", Label = "", Dice = "";
            public int Total, Mod;
            public bool Nat20, Nat1;
        }

        private static readonly Regex Term = new(@"([+-]?)(\d*)[dD](\d+)|([+-]?)(\d+)", RegexOptions.Compiled);
        private static readonly Regex Line = new(@"\[Roll\] (?<expr>[0-9dD+\-]+)(?: \((?<label>[^)]{1,40})\))?: (?<dice>(?:-?\[[0-9,]+\] ?)+)(?<mod>[+-]\d+)? ?= (?<total>-?\d+)", RegexOptions.Compiled);
        private static readonly Regex Group = new(@"(-?)\[([0-9,]+)\]", RegexOptions.Compiled);

        /// <summary>Rolls "/roll" arguments. Returns the chat line to send, or null with an error message.</summary>
        public static string? Make(string args, out string error)
        {
            error = "";
            args = (args ?? "").Trim();
            if (args.Length == 0) args = "1d20";
            var space = args.IndexOf(' ');
            var expr = (space < 0 ? args : args[..space]).Replace(" ", "");
            var label = space < 0 ? "" : new string(args[(space + 1)..].Where(c => !char.IsControl(c) && c != '(' && c != ')' && c != '[' && c != ']').ToArray()).Trim();
            if (label.Length > 40) label = label[..40];

            var pos = 0; var terms = 0; var diceCount = 0;
            var groups = new StringBuilder(); var mod = 0; var total = 0;
            while (pos < expr.Length)
            {
                var m = Term.Match(expr, pos);
                if (!m.Success || m.Index != pos) { error = $"I can't read \"{expr}\". Try 1d20, 2d6+3 or 1d20+5-2."; return null; }
                if (++terms > MaxTerms) { error = $"That's more than {MaxTerms} parts."; return null; }
                if (terms > 1 && m.Groups[1].Value.Length == 0 && m.Groups[4].Value.Length == 0) { error = "Put + or - between the parts."; return null; }
                if (m.Groups[3].Success)
                {
                    var neg = m.Groups[1].Value == "-";
                    var n = m.Groups[2].Value.Length == 0 ? 1 : int.Parse(m.Groups[2].Value);
                    var sides = int.Parse(m.Groups[3].Value);
                    if (n < 1 || sides < 2 || sides > MaxSides) { error = $"Dice need 2 to {MaxSides} sides."; return null; }
                    if ((diceCount += n) > MaxDice) { error = $"That's more than {MaxDice} dice."; return null; }
                    var vals = new int[n];
                    for (var i = 0; i < n; i++) vals[i] = RandomNumberGenerator.GetInt32(1, sides + 1);
                    if (groups.Length > 0) groups.Append(' ');
                    groups.Append(neg ? "-[" : "[").Append(string.Join(",", vals)).Append(']');
                    total += (neg ? -1 : 1) * vals.Sum();
                }
                else
                {
                    var v = int.Parse(m.Groups[5].Value);
                    if (v > 100000) { error = "That number is too big."; return null; }
                    mod += m.Groups[4].Value == "-" ? -v : v;
                }
                pos += m.Length;
            }
            if (groups.Length == 0) { error = "Add at least one die, like 1d20."; return null; }
            total += mod;
            var sb = new StringBuilder("[Roll] ").Append(expr.ToLowerInvariant());
            if (label.Length > 0) sb.Append(" (").Append(label).Append(')');
            sb.Append(": ").Append(groups);
            if (mod != 0) sb.Append(' ').Append(mod > 0 ? "+" : "").Append(mod);
            sb.Append(" = ").Append(total);
            var line = sb.ToString();
            if (Encoding.UTF8.GetByteCount(line) > 480) { error = "That roll is too long for one chat line."; return null; }
            return line;
        }

        /// <summary>Reads a roll line from chat. Only lines whose numbers add up are accepted.</summary>
        public static Roll? Parse(string text)
        {
            var m = Line.Match(text ?? "");
            if (!m.Success) return null;
            var r = new Roll { Expr = m.Groups["expr"].Value, Label = m.Groups["label"].Value, Dice = m.Groups["dice"].Value.Trim() };
            if (!int.TryParse(m.Groups["total"].Value, out r.Total)) return null;
            if (m.Groups["mod"].Success && !int.TryParse(m.Groups["mod"].Value, out r.Mod)) return null;
            var sum = r.Mod; var groupCount = 0; var single = new List<int>();
            foreach (Match g in Group.Matches(r.Dice))
            {
                groupCount++;
                var vals = g.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                sum += (g.Groups[1].Value == "-" ? -1 : 1) * vals.Sum();
                if (groupCount == 1) single = vals;
            }
            if (sum != r.Total) return null;   // numbers don't add up: show it as ordinary text
            var oneD20 = groupCount == 1 && single.Count == 1 && Regex.IsMatch(r.Expr, @"^1?d20([+-]\d+)*$", RegexOptions.IgnoreCase);
            r.Nat20 = oneD20 && single[0] == 20;
            r.Nat1 = oneD20 && single[0] == 1;
            return r;
        }
    }
}
