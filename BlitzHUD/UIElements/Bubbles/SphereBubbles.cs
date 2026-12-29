using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility.Raii;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Bubbles
{
    /// <summary>
    /// "Sphere Bubbles": broadcast-style speech bubbles over nearby players (and you) for Say, Party, Tell,
    /// Cross-world Linkshell and emotes. Emotes are italic except text inside quotes; *asterisk actions* in
    /// other channels can be italic too.
    /// </summary>
    public sealed class SphereBubbles : IDisposable
    {
        private enum Kind { Say, Party, Tell, Cwls, Emote }

        private sealed class Seg { public string Text = ""; public bool Italic; }

        private sealed class Bubble
        {
            public Kind Kind;
            public string Tag = "";
            public string Name = "";
            public List<Seg> Segs = new();
            public long Born;
            public float Life;   // seconds
            public Dice.Roll? Roll;   // a /roll line: drawn as a dice card
        }

        private readonly object _lock = new();
        private readonly Dictionary<ulong, List<Bubble>> _bubbles = new();

        private IFontHandle? _regular, _italic;
        private float _fontPx;
        private readonly Utilities.Steady _steady = new();   // keeps bubbles from shaking

        public SphereBubbles()
        {
            KingdomHeartsPlugin.Chat.ChatMessageUnhandled += OnChat;
        }

        public void Dispose()
        {
            KingdomHeartsPlugin.Chat.ChatMessageUnhandled -= OnChat;
            _regular?.Dispose();
            _italic?.Dispose();
        }

        // ---------------------------------------------------------------- receiving

        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        private void OnChat(IChatMessage msg)
        {
            try
            {
                var cfg = Cfg;
                if (!cfg.BubblesEnabled) return;

                var type = (int)msg.LogKind;
                Kind kind; string tag;
                switch (type)
                {
                    case 10: kind = Kind.Say; tag = ""; if (!cfg.BubbleSay) return; break;
                    case 14: case 32: kind = Kind.Party; tag = "PARTY"; if (!cfg.BubbleParty) return; break;
                    case 12: case 13: kind = Kind.Tell; tag = "TELL"; if (!cfg.BubbleTell) return; break;
                    case 37: kind = Kind.Cwls; tag = "CWLS 1"; if (!cfg.BubbleCwls) return; break;
                    case >= 101 and <= 107: kind = Kind.Cwls; tag = $"CWLS {type - 99}"; if (!cfg.BubbleCwls) return; break;
                    case 28: case 29: kind = Kind.Emote; tag = ""; if (!cfg.BubbleEmote) return; break;
                    default: return;
                }

                var self = KingdomHeartsPlugin.Ot.LocalPlayer;
                IPlayerCharacter? speaker = null;
                // Commsphere shows NPC speech ("| Guard says: Halt!") as the NPC talking: an emote with no sender
                var npc = type == 28 && string.IsNullOrWhiteSpace(msg.Sender.TextValue);
                var isSelf = msg.SourceKind == XivChatRelationKind.LocalPlayer || type == 12; // outgoing tells sit over you
                if (type == 29)
                {
                    // standard emotes: "You dote upon X." is yours; otherwise the emoter is the first name in the line
                    var line = msg.Message.TextValue.TrimStart();
                    if (line.StartsWith("You ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("You'", StringComparison.OrdinalIgnoreCase)) isSelf = true;
                    speaker = isSelf ? self : Renamed(msg.Message, line) ?? FirstNamed(line);
                }
                else if (isSelf)
                    speaker = self;
                else if (npc)
                    return;   // another player's NPC line: their name is gone, and a name inside the speech isn't who's talking
                else
                    speaker = Find(msg.Sender) ?? Find(msg.Message);

                if (speaker == null) return;
                if (speaker.GameObjectId == self?.GameObjectId && !cfg.BubbleSelf) return;

                if (type == 12)
                {
                    var to = FirstPlayerName(msg.Sender) ?? Clean(msg.Sender.TextValue);
                    if (to.Length > 0) tag = $"TELL to {Utilities.Disguise.Of(to)}";
                }

                var body = StripWorlds(msg.Message);
                string text = type switch
                {
                    28 when npc => body,
                    28 => $"{speaker.Name.TextValue} {body}",   // custom emote: "Name does a thing."
                    _ => body,
                };
                text = Utilities.Disguise.Of(Clean(text));
                if (text.Length == 0) return;
                var roll = kind == Kind.Emote ? null : Dice.Parse(text);

                var bubble = new Bubble
                {
                    Kind = kind,
                    Tag = cfg.BubbleTags ? tag : "",
                    Name = kind == Kind.Emote || !cfg.BubbleNames ? "" : Utilities.Disguise.Of(speaker.Name.TextValue),
                    Segs = kind == Kind.Emote ? EmoteSegments(text) : (cfg.BubbleAsteriskItalic ? AsteriskSegments(text) : new List<Seg> { new() { Text = text } }),
                    Born = Environment.TickCount64,
                    Life = roll != null ? cfg.BubbleSeconds + 4f : Math.Clamp(cfg.BubbleSeconds + text.Length * 0.05f, cfg.BubbleSeconds, cfg.BubbleSeconds + 8f),
                    Roll = roll,
                };

                lock (_lock)
                {
                    if (!_bubbles.TryGetValue(speaker.GameObjectId, out var list))
                        _bubbles[speaker.GameObjectId] = list = new List<Bubble>();
                    list.Add(bubble);
                    while (list.Count > 2) list.RemoveAt(0);   // newest two per person
                }
            }
            catch (Exception e)
            {
                KingdomHeartsPlugin.Pl.Warning(e, "Sphere Bubbles: could not read a chat line");
            }
        }

        private static IPlayerCharacter? Find(SeString? s)
        {
            if (s == null) return null;
            var pp = s.Payloads.OfType<PlayerPayload>().FirstOrDefault();
            var players = KingdomHeartsPlugin.Ot.OfType<IPlayerCharacter>();
            if (pp != null)
            {
                var exact = players.FirstOrDefault(p => p.Name.TextValue == pp.PlayerName && p.HomeWorld.RowId == pp.World.RowId)
                            ?? players.FirstOrDefault(p => p.Name.TextValue == pp.PlayerName);
                if (exact != null) return exact;
            }
            var text = s.TextValue;
            if (string.IsNullOrWhiteSpace(text)) return null;
            // longest matching name wins ("Yuna Braska" over "Yuna")
            return players.Where(p => p.Name.TextValue.Length > 0 && text.Contains(p.Name.TextValue))
                          .OrderByDescending(p => p.Name.TextValue.Length).FirstOrDefault();
        }

        /// <summary>
        /// Commsphere can show an emote under the person's RP name, so their real name isn't in the text any more.
        /// The player link in the line still says who it is. Null when the real name is there (nothing was renamed).
        /// </summary>
        private static IPlayerCharacter? Renamed(SeString s, string line)
        {
            var pp = s.Payloads.OfType<PlayerPayload>().FirstOrDefault();
            if (pp == null || string.IsNullOrEmpty(pp.PlayerName) || line.Contains(pp.PlayerName)) return null;
            return KingdomHeartsPlugin.Ot.OfType<IPlayerCharacter>()
                .FirstOrDefault(p => p.Name.TextValue == pp.PlayerName && p.HomeWorld.RowId == pp.World.RowId);
        }

        /// <summary>The nearby player whose name appears earliest in the text (the one doing the emote).</summary>
        private static IPlayerCharacter? FirstNamed(string text)
        {
            IPlayerCharacter? best = null; var bestAt = int.MaxValue;
            var self = KingdomHeartsPlugin.Ot.LocalPlayer;
            foreach (var p in KingdomHeartsPlugin.Ot.OfType<IPlayerCharacter>())
            {
                var n = p.Name.TextValue;
                if (n.Length == 0) continue;
                var at = text.IndexOf(n, StringComparison.Ordinal);
                if (at >= 0 && (at < bestAt || (at == bestAt && n.Length > best!.Name.TextValue.Length))) { best = p; bestAt = at; }
            }
            return best ?? (text.Length > 0 ? null : self);
        }

        /// <summary>Text of the line with "Name[icon]World" player links shortened to just "Name".</summary>
        private static string StripWorlds(SeString s)
        {
            var text = s.TextValue;
            foreach (var pp in s.Payloads.OfType<PlayerPayload>())
            {
                string world;
                try { world = pp.World.Value.Name.ToString(); } catch { continue; }
                if (string.IsNullOrEmpty(world) || string.IsNullOrEmpty(pp.PlayerName)) continue;
                // name, optional cross-world icon glyph (private-use area), then the world name
                text = System.Text.RegularExpressions.Regex.Replace(text,
                    System.Text.RegularExpressions.Regex.Escape(pp.PlayerName) + @"[\uE000-\uF8FF]?\s?" + System.Text.RegularExpressions.Regex.Escape(world),
                    pp.PlayerName);
                // shown under an RP name instead (Commsphere): the world is still stuck to the end of it
                if (!text.Contains(pp.PlayerName))
                    text = new System.Text.RegularExpressions.Regex(@"(?<=\w)[\uE000-\uF8FF]?" + System.Text.RegularExpressions.Regex.Escape(world) + @"\b").Replace(text, "", 1);
            }
            return text;
        }

        private static string? FirstPlayerName(SeString s) => s.Payloads.OfType<PlayerPayload>().FirstOrDefault()?.PlayerName;

        /// <summary>Drops control characters and collapses spaces. Game icon glyphs are kept (the game font draws them).</summary>
        private static string Clean(string s)
        {
            var sb = new StringBuilder(s.Length);
            var lastSpace = false;
            foreach (var c in s)
            {
                if (char.IsControl(c)) continue;
                var sp = char.IsWhiteSpace(c);
                if (sp && (lastSpace || sb.Length == 0)) continue;
                sb.Append(sp ? ' ' : c);
                lastSpace = sp;
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Emotes: italic, except anything inside quotes (the quote marks stay upright too).</summary>
        private static List<Seg> EmoteSegments(string text)
        {
            var segs = new List<Seg>();
            var sb = new StringBuilder();
            var inQuote = false;
            void Flush(bool italic) { if (sb.Length > 0) { segs.Add(new Seg { Text = sb.ToString(), Italic = italic }); sb.Clear(); } }
            foreach (var c in text)
            {
                var open = c == '“' || (c == '"' && !inQuote);
                var close = c == '”' || (c == '"' && inQuote);
                if (!inQuote && open) { Flush(true); inQuote = true; sb.Append(c); continue; }
                if (inQuote && close) { sb.Append(c); Flush(false); inQuote = false; continue; }
                sb.Append(c);
            }
            Flush(!inQuote);
            return segs;
        }

        /// <summary>Say/Party/Tell/CWLS: *actions* become italic (asterisks hidden) when they are paired.</summary>
        private static List<Seg> AsteriskSegments(string text)
        {
            if (text.Count(c => c == '*') < 2) return new List<Seg> { new() { Text = text } };
            var segs = new List<Seg>();
            var parts = text.Split('*');
            var pairedEnd = parts.Length % 2 == 1 ? parts.Length : parts.Length - 1; // an odd leftover asterisk stays literal
            for (var i = 0; i < parts.Length; i++)
            {
                var t = i < pairedEnd || i == 0 ? parts[i] : "*" + parts[i];
                if (t.Length == 0) continue;
                segs.Add(new Seg { Text = t, Italic = i % 2 == 1 && i < pairedEnd });
            }
            return segs;
        }

        /// <summary>Speech gets “curly quotes” around it, like a classic FF dialogue box.</summary>
        private static List<Seg> Quoted(List<Seg> segs, bool on)
        {
            if (!on || segs.Count == 0) return segs;
            segs[0] = new Seg { Text = "“" + segs[0].Text, Italic = segs[0].Italic };
            segs[^1] = new Seg { Text = segs[^1].Text + "”", Italic = segs[^1].Italic };
            return segs;
        }

        // ---------------------------------------------------------------- drawing

        private static Vector4 Colour(Kind k) => k switch
        {
            Kind.Party => new Vector4(0.45f, 0.76f, 1.00f, 1f),   // blue
            Kind.Tell  => new Vector4(0.82f, 0.62f, 1.00f, 1f),   // purple
            Kind.Cwls  => new Vector4(0.55f, 0.93f, 0.55f, 1f),   // green
            Kind.Emote => new Vector4(0.98f, 0.92f, 0.80f, 1f),   // warm white
            _          => new Vector4(0.96f, 0.96f, 0.98f, 1f),   // say: white
        };

        private static Vector4 Accent(Kind k) => k switch
        {
            Kind.Say   => new Vector4(1.00f, 0.82f, 0.25f, 1f),   // sphere gold
            Kind.Emote => new Vector4(1.00f, 0.60f, 0.24f, 1f),   // amber
            _          => Colour(k),
        };

        private void EnsureFonts(float px)
        {
            if (_regular != null && Math.Abs(px - _fontPx) < 0.01f) return;
            _regular?.Dispose(); _italic?.Dispose();
            _fontPx = px;
            var atlas = KingdomHeartsPlugin.Pi.UiBuilder.FontAtlas;
            _regular = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, px));
            _italic = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, px) { SkewStrength = px / 6f });
        }

        private static float Head(IPlayerCharacter pc)
        {
            float h;
            try
            {
                var race = pc.Customize[(int)CustomizeIndex.Race];
                var height = pc.Customize[(int)CustomizeIndex.Height];   // 0..100
                h = race switch
                {
                    3 => 1.05f,          // Lalafell
                    5 => 2.20f,          // Roegadyn
                    7 => 2.10f,          // Hrothgar
                    2 => 2.00f,          // Elezen
                    8 => 1.95f,          // Viera
                    4 => 1.62f,          // Miqo'te
                    _ => 1.75f,          // Hyur, Au Ra
                };
                h *= 0.92f + 0.16f * (height / 100f);
            }
            catch { h = 1.8f; }
            return h;
        }

        private struct Laid { public string Text; public bool Italic; public float X; public float W; public int Line; }

        public void Draw()
        {
            var cfg = Cfg;
            if (!cfg.BubblesEnabled) return;
            if (KingdomHeartsPlugin.Gui.GameUiHidden || KingdomHeartsPlugin.Cs.IsGPosing) return;
            if (KingdomHeartsPlugin.Cond[ConditionFlag.OccupiedInCutSceneEvent] || KingdomHeartsPlugin.Cond[ConditionFlag.WatchingCutscene] || KingdomHeartsPlugin.Cond[ConditionFlag.WatchingCutscene78]) return;
            var self = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (self == null) return;

            EnsureFonts(Math.Clamp(cfg.BubbleFontPx, 10f, 36f));
            if (_regular is not { Available: true } || _italic is not { Available: true }) return;

            var now = Environment.TickCount64;
            List<(IPlayerCharacter pc, List<Bubble> list, float dist)> draw = new();
            lock (_lock)
            {
                foreach (var id in _bubbles.Keys.ToList())
                {
                    var list = _bubbles[id];
                    list.RemoveAll(b => (now - b.Born) / 1000f > b.Life);
                    if (list.Count == 0) { _bubbles.Remove(id); continue; }
                    if (KingdomHeartsPlugin.Ot.SearchById(id) is not IPlayerCharacter pc) continue;
                    var d = Vector3.Distance(pc.Position, self.Position);
                    if (d > cfg.BubbleRange) continue;
                    draw.Add((pc, list.ToList(), d));
                }
            }

            if (draw.Count == 0) return;

            // An invisible, click-through, full-screen layer that stays behind every other window.
            // (A real window, so the game font's texture is bound correctly when we switch fonts.)
            Dalamud.Interface.Utility.ImGuiHelpers.ForceNextWindowMainViewport();
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().Pos);
            ImGui.SetNextWindowSize(ImGui.GetMainViewport().Size);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav;
            using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            if (!ImGui.Begin("##BlitzSphereBubbles", flags)) { ImGui.End(); return; }
            var dl = ImGui.GetWindowDrawList();
            var clock = Utilities.Steady.Now;
            foreach (var (pc, list, _) in draw.OrderByDescending(x => x.dist))   // nearest drawn last (on top)
            {
                var world = pc.Position + new Vector3(0, Head(pc) + 0.12f + cfg.BubbleHeight, 0);
                if (!KingdomHeartsPlugin.Gui.WorldToScreen(world, out var anchor)) continue;
                anchor = _steady.Of(pc.GameObjectId, anchor, clock);

                var y = anchor.Y;
                for (var i = list.Count - 1; i >= 0; i--)   // newest at the bottom, older stacked above
                {
                    var b = list[i];
                    var age = (now - b.Born) / 1000f;
                    var a = Math.Min(1f, age / 0.15f) * Math.Clamp((b.Life - age) / 0.6f, 0f, 1f);
                    if (i < list.Count - 1) a *= 0.75f;
                    var h = DrawBubble(dl, b, new Vector2(anchor.X, y), a, i == list.Count - 1, cfg);
                    y -= h + 4f;
                }
            }
            ImGui.End();
        }

        /// <summary>Draws one bubble whose tail tip (or bottom edge) sits at <paramref name="bottom"/>. Returns its height.</summary>
        private float DrawBubble(ImDrawListPtr dl, Bubble b, Vector2 bottom, float alpha, bool tail, Settings cfg)
        {
            if (b.Roll != null) return DrawRoll(dl, b, b.Roll, bottom, alpha, cfg);
            var px = _fontPx;
            var maxW = Math.Max(120f, cfg.BubbleMaxWidth);
            var padX = px * 0.75f; var padY = px * 0.5f;
            var lineH = px * 1.15f;

            // measure words in their own style, then wrap
            var laid = new List<Laid>();
            float spaceW;
            using (_regular!.Push()) spaceW = ImGui.CalcTextSize(" ").X;
            float x = 0, widest = 0; var line = 0; const int maxLines = 6; var truncated = false;
            foreach (var seg in b.Segs)
            {
                foreach (var word in seg.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    float w;
                    using ((seg.Italic ? _italic! : _regular!).Push()) w = ImGui.CalcTextSize(word).X;
                    var lead = x > 0 ? spaceW : 0f;
                    if (x > 0 && x + lead + w > maxW) { line++; x = 0; lead = 0; }
                    if (line >= maxLines) { truncated = true; break; }
                    laid.Add(new Laid { Text = word, Italic = seg.Italic, X = x + lead, W = w, Line = line });
                    x += lead + w;
                    widest = Math.Max(widest, x);
                }
                if (truncated) break;
            }
            if (truncated && laid.Count > 0) { var last = laid[^1]; last.Text += "…"; laid[^1] = last; }
            var lines = laid.Count == 0 ? 1 : laid[^1].Line + 1;

            // header: speaker name (white) + small channel tag in the channel colour
            var nameH = b.Name.Length > 0 || b.Tag.Length > 0 ? px * 1.05f : 0f;
            float nameW = 0f, tagW = 0f;
            using (_regular!.Push())
            {
                if (b.Name.Length > 0) nameW = ImGui.CalcTextSize(b.Name).X;
                if (b.Tag.Length > 0) tagW = ImGui.CalcTextSize(b.Tag).X * 0.7f + (nameW > 0 ? px * 0.5f : 0f);
            }

            var bevel = MathF.Max(2f, px * 0.14f);                 // silver frame thickness
            var w2 = MathF.Max(widest, nameW + tagW) + padX * 2;
            var h2 = padY * 2 + nameH + lines * lineH;
            var tailH = 0f;
            var min = new Vector2(MathF.Round(bottom.X - w2 / 2), MathF.Round(bottom.Y - h2));
            var max = min + new Vector2(w2, h2);

            uint C(Vector4 c, float m = 1f) => ImGui.GetColorU32(c with { W = c.W * alpha * m });
            var text = Colour(b.Kind); var accent = Accent(b.Kind);
            var op = Math.Clamp(cfg.BubbleOpacity, 0.1f, 1f);
            var r = MathF.Max(3f, px * 0.25f);

            // drop shadow
            dl.AddRectFilled(min + new Vector2(3, 4), max + new Vector2(3, 4), C(new Vector4(0, 0, 0, 0.45f * op)), r);
            // silver bevel frame: light outer edge, darker inner edge
            dl.AddRectFilled(min, max, C(new Vector4(0.80f, 0.82f, 0.88f, op)), r);
            dl.AddRect(min, max, C(new Vector4(0.30f, 0.31f, 0.38f, op)), r, ImDrawFlags.None, 1f);
            var inMin = min + new Vector2(bevel); var inMax = max - new Vector2(bevel);
            dl.AddRectFilled(inMin - Vector2.One, inMax + Vector2.One, C(new Vector4(0.16f, 0.17f, 0.24f, op)), r * 0.5f);
            // classic diagonal blue gradient: brighter top-left, deep navy bottom-right
            dl.AddRectFilledMultiColor(inMin, inMax,
                C(new Vector4(0.17f, 0.24f, 0.74f, op)), C(new Vector4(0.09f, 0.13f, 0.52f, op)),
                C(new Vector4(0.01f, 0.02f, 0.20f, op)), C(new Vector4(0.05f, 0.08f, 0.36f, op)));
            // thin highlight along the inner top edge
            dl.AddLine(new Vector2(inMin.X + 1, inMin.Y + 0.5f), new Vector2(inMax.X - 1, inMin.Y + 0.5f), C(new Vector4(1, 1, 1, 0.18f * op)), 1f);

            var shadow = C(new Vector4(0, 0, 0, 0.85f));
            var ty = min.Y + padY;
            if (nameH > 0)
            {
                using (_regular!.Push())
                {
                    var np = new Vector2(min.X + padX, ty);
                    if (b.Name.Length > 0)
                    {
                        dl.AddText(np + new Vector2(1, 1), shadow, b.Name);
                        dl.AddText(np, C(new Vector4(0.97f, 0.97f, 1f, 1f)), b.Name);
                    }
                    if (b.Tag.Length > 0)
                    {
                        var tp = new Vector2(np.X + nameW + (nameW > 0 ? px * 0.5f : 0f), ty + px * 0.22f);
                        dl.AddText(ImGui.GetFont(), px * 0.7f, tp + new Vector2(1, 1), shadow, b.Tag);
                        dl.AddText(ImGui.GetFont(), px * 0.7f, tp, C(accent), b.Tag);
                    }
                }
                ty += nameH;
            }

            // words
            var col = C(text);
            foreach (var l in laid)
            {
                var p = new Vector2(min.X + padX + l.X, ty + l.Line * lineH);
                using ((l.Italic ? _italic! : _regular!).Push())
                {
                    dl.AddText(p + new Vector2(1, 1), shadow, l.Text);
                    dl.AddText(p, col, l.Text);
                }
            }

            return h2 + tailH;
        }
    
        /// <summary>A /roll result: a dice card with the big total in stat-strip orange (gold for a natural 20, red for a natural 1).</summary>
        private float DrawRoll(ImDrawListPtr dl, Bubble b, Dice.Roll roll, Vector2 bottom, float alpha, Settings cfg)
        {
            var px = _fontPx;
            var padX = px * 0.75f; var padY = px * 0.5f;
            uint C(Vector4 c, float m = 1f) => ImGui.GetColorU32(c with { W = c.W * alpha * m });
            var op = Math.Clamp(cfg.BubbleOpacity, 0.1f, 1f);
            var orange = new Vector4(1f, 0.58f, 0.16f, 1f); var teal = new Vector4(0.35f, 0.85f, 0.80f, 1f);
            var gold = new Vector4(1f, 0.84f, 0.30f, 1f); var red = new Vector4(1f, 0.32f, 0.30f, 1f);
            var totalCol = roll.Nat20 ? gold : roll.Nat1 ? red : orange;

            var head = (b.Name.Length > 0 ? b.Name : "") ;
            var expr = roll.Expr + (roll.Label.Length > 0 ? "  " + roll.Label : "");
            var detail = roll.Dice + (roll.Mod != 0 ? (roll.Mod > 0 ? " +" : " ") + roll.Mod : "");
            var badge = roll.Nat20 ? "NAT 20!" : roll.Nat1 ? "NAT 1" : "";
            var totalTxt = roll.Total.ToString();
            var big = px * 2.1f; var small = px * 0.72f;

            float headW, exprW, detW, totW, badgeW, fs;
            using (_regular!.Push())
            {
                fs = ImGui.GetFontSize();
                headW = head.Length > 0 ? ImGui.CalcTextSize(head).X : 0f;
                exprW = ImGui.CalcTextSize(expr).X * small / fs;
                detW = ImGui.CalcTextSize(detail).X * small / fs;
                totW = ImGui.CalcTextSize(totalTxt).X * big / fs;
                badgeW = badge.Length > 0 ? ImGui.CalcTextSize(badge).X * small / fs : 0f;
            }
            var die = big * 0.9f;   // d20 emblem
            var rowW = die + px * 0.45f + totW + px * 0.45f + MathF.Max(detW, badgeW);
            var w2 = MathF.Max(MathF.Max(headW, exprW), rowW) + padX * 2;
            var headH = head.Length > 0 ? px * 1.05f : 0f;
            var h2 = padY * 2 + headH + small * 1.2f + big * 1.05f;
            var min = new Vector2(MathF.Round(bottom.X - w2 / 2), MathF.Round(bottom.Y - h2));
            var max = min + new Vector2(w2, h2);
            var r = MathF.Max(3f, px * 0.25f); var bevel = MathF.Max(2f, px * 0.14f);

            // same silver-framed FF7 box as the speech bubbles
            dl.AddRectFilled(min + new Vector2(3, 4), max + new Vector2(3, 4), C(new Vector4(0, 0, 0, 0.45f * op)), r);
            dl.AddRectFilled(min, max, C(new Vector4(0.80f, 0.82f, 0.88f, op)), r);
            dl.AddRect(min, max, C(new Vector4(0.30f, 0.31f, 0.38f, op)), r, ImDrawFlags.None, 1f);
            var inMin = min + new Vector2(bevel); var inMax = max - new Vector2(bevel);
            dl.AddRectFilledMultiColor(inMin, inMax,
                C(new Vector4(0.17f, 0.24f, 0.74f, op)), C(new Vector4(0.09f, 0.13f, 0.52f, op)),
                C(new Vector4(0.01f, 0.02f, 0.20f, op)), C(new Vector4(0.05f, 0.08f, 0.36f, op)));
            if (roll.Nat20 || roll.Nat1)
                dl.AddRect(inMin, inMax, C(totalCol, 0.85f), r * 0.5f, ImDrawFlags.None, 2f);

            var shadow = C(new Vector4(0, 0, 0, 0.85f));
            var y = min.Y + padY;
            using (_regular!.Push())
            {
                var f = ImGui.GetFont();
                if (head.Length > 0)
                {
                    var hp = new Vector2(min.X + padX, y);
                    dl.AddText(hp + new Vector2(1, 1), shadow, head);
                    dl.AddText(hp, C(new Vector4(0.97f, 0.97f, 1f, 1f)), head);
                    y += headH;
                }
                var ep = new Vector2(min.X + padX, y);
                dl.AddText(f, small, ep + new Vector2(1, 1), shadow, expr);
                dl.AddText(f, small, ep, C(teal), expr);
                y += small * 1.2f;

                // d20 emblem: a hexagon with an inner triangle
                var dc = new Vector2(min.X + padX + die / 2f, y + big * 0.52f); var dr = die * 0.5f;
                for (var k = 0; k < 6; k++) { var a = -MathF.PI / 2 + k * MathF.PI / 3; dl.PathLineTo(dc + new Vector2(MathF.Cos(a), MathF.Sin(a)) * dr); }
                dl.PathFillConvex(C(new Vector4(0.06f, 0.10f, 0.32f, 1f)));
                for (var k = 0; k < 6; k++) { var a = -MathF.PI / 2 + k * MathF.PI / 3; dl.PathLineTo(dc + new Vector2(MathF.Cos(a), MathF.Sin(a)) * dr); }
                dl.PathStroke(C(totalCol), ImDrawFlags.Closed, MathF.Max(1.5f, px * 0.1f));
                var t0 = dc + new Vector2(0, -dr * 0.62f); var t1 = dc + new Vector2(dr * 0.56f, dr * 0.34f); var t2 = dc + new Vector2(-dr * 0.56f, dr * 0.34f);
                dl.AddTriangle(t0, t1, t2, C(totalCol, 0.8f), MathF.Max(1f, px * 0.07f));

                // big total with a dark outline, then the breakdown
                var tp = new Vector2(dc.X + dr + px * 0.45f, y);
                foreach (var o in new[] { new Vector2(-1.5f, 0), new Vector2(1.5f, 0), new Vector2(0, -1.5f), new Vector2(0, 2f) })
                    dl.AddText(f, big, tp + o, C(new Vector4(0.02f, 0.03f, 0.10f, 0.95f)), totalTxt);
                dl.AddText(f, big, tp, C(totalCol), totalTxt);
                var bx = tp.X + totW + px * 0.45f;
                if (badge.Length > 0)
                {
                    dl.AddText(f, small, new Vector2(bx, y + big * 0.12f) + new Vector2(1, 1), shadow, badge);
                    dl.AddText(f, small, new Vector2(bx, y + big * 0.12f), C(totalCol), badge);
                }
                var dp = new Vector2(bx, y + big * (badge.Length > 0 ? 0.55f : 0.35f));
                dl.AddText(f, small, dp + new Vector2(1, 1), shadow, detail);
                dl.AddText(f, small, dp, C(new Vector4(0.85f, 0.92f, 1f, 1f)), detail);
            }
            return h2;
        }
}
}
