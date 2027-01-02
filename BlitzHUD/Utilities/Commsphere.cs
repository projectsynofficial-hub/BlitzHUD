using System;
using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Where the game's own parts are, in the numbers this HUD draws with. They're the same on a full screen; with the game in a
    /// window (and plugin windows allowed outside it) drawing starts from the corner of the monitor, not of the game.
    /// </summary>
    public static unsafe class Scr
    {
        public static Vector2 Off { get; private set; }

        /// <summary>Once a frame, before anything's drawn.</summary>
        public static void Look() => Off = ImGui.GetMainViewport().Pos;

        public static Vector2 At(AtkResNode* n) => new Vector2(n->ScreenX, n->ScreenY) + Off;
    }

    /// <summary>
    /// What Commsphere has to say about people's stats: while you're In Character, the HP, MP and level on your profile and on those of
    /// other In Character players. Nothing without Commsphere, or when it has nothing to say (in a duty, in a fight).
    /// </summary>
    public static class RpStats
    {
        private const string Shared = "Blitz.Sheets";
        private static ConcurrentDictionary<string, int[]>? _board;
        private static bool _tried;

        public readonly record struct Sheet(int Hp, int MaxHp, int Mp, int MaxMp, int Level, float HpLong, float MpLong, int Overdrive)
        {
            public bool HasHp => MaxHp > 0;
            public bool HasMp => MaxMp > 0;
        }

        public static Sheet? Of(string name, string world)
        {
            if (!_tried)
            {
                _tried = true;
                try { _board = KingdomHeartsPlugin.Pi.GetOrCreateData(Shared, () => new ConcurrentDictionary<string, int[]>()); }
                catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't listen for Commsphere stats"); }
            }
            if (_board is not { IsEmpty: false } b || name.Length == 0 || world.Length == 0) return null;
            if (!b.TryGetValue($"{name}@{world}".ToLowerInvariant(), out var n) || n.Length < 6) return null;
            var c = KingdomHeartsPlugin.Cond;      // a real fight: the real ones, straight away
            if (c[ConditionFlag.InCombat] || c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]) return null;
            // it's written twice a second: anything older was left behind
            if (Environment.TickCount - n[5] > 5000) return null;
            // how long the meters are next to the longest, and overdrive in thousandths (-1: nothing to say)
            float Long(int i) => n.Length > i ? Math.Clamp(n[i] / 1000f, 0, 1) : 1;
            return new Sheet(n[0], n[1], n[2], n[3], n[4], Long(6), Long(7), n.Length > 8 ? Math.Min(n[8], 1000) : -1);
        }

        public static Sheet? Of(Dalamud.Game.ClientState.Objects.Types.IGameObject? o)
        {
            if (_board is { IsEmpty: true } || o is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter p) return null;
            try { return Of(p.Name.TextValue, p.HomeWorld.Value.Name.ToString()); } catch { return null; }
        }

        public static void Dispose()
        {
            if (_board == null) return;
            _board = null;
            try { KingdomHeartsPlugin.Pi.RelinquishData(Shared); } catch { }
        }
    }

    /// <summary>The roleplay quest you're on, from Commsphere: it leads the quest list and the banner, and the red arrow goes to it.</summary>
    public static class RpQuest
    {
        private const string Shared = "Blitz.Quest";
        private static string[]? _board;       // its name, what to do now, "territory|map|x|z|radius", our answer that we show it, its picture, what to call it
        private static bool _tried;

        private static string[]? Board
        {
            get
            {
                if (_tried) return _board;
                _tried = true;
                try { _board = KingdomHeartsPlugin.Pi.GetOrCreateData(Shared, () => new string[6]); }
                catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't listen for roleplay quests"); }
                return _board;
            }
        }

        public static bool On => Board is { Length: > 5 } b && !string.IsNullOrEmpty(b[0]);
        public static string Name => Disguise.Of(Board?[0] ?? "");
        public static string Line => Disguise.Of(Board?[1] ?? "");
        public static string Picture => Board?[4] ?? "";
        public static string Called => Board?[5] is { Length: > 0 } s ? s : "Current Roleplay Quest";
        /// <summary>It's been clicked: Commsphere opens the map on it, with its page alongside.</summary>
        public static void Open(string what)
        {
            try { KingdomHeartsPlugin.Pi.GetIpcSubscriber<string, object?>("Commsphere.Quest").InvokeAction(what); }
            catch (Exception e) { KingdomHeartsPlugin.Pl.Debug("Commsphere doesn't take clicks on its quest yet: " + e.Message); }
        }
        /// <summary>The minimap's arrow is ours to point.</summary>
        public static void Shown(bool yes) { if (Board is { Length: > 3 } b) b[3] = yes ? "1" : ""; }

        /// <summary>Where it wants you: the zone, its map, and the place.</summary>
        public static (uint Zone, uint Map, Vector2 At)? Goal
        {
            get
            {
                if (!On || Board![2] is not { Length: > 0 } s) return null;
                var p = s.Split('|');
                var c = System.Globalization.CultureInfo.InvariantCulture;
                return p.Length > 3 && uint.TryParse(p[0], out var z) && uint.TryParse(p[1], out var m) && float.TryParse(p[2], c, out var x) && float.TryParse(p[3], c, out var y) ? (z, m, new Vector2(x, y)) : null;
            }
        }

        public static void Dispose()
        {
            if (_board == null) return;
            if (_board.Length > 3) _board[3] = "";
            _board = null;
            try { KingdomHeartsPlugin.Pi.RelinquishData(Shared); } catch { }
        }
    }

    /// <summary>
    /// "Alex is typing...", under the chat's frame. Commsphere carries it between players; this only says which channel you're
    /// writing in (never what), and shows what comes back.
    /// </summary>
    public static unsafe class TypingLine
    {
        private const string Shared = "Blitz.Typing";
        private static string[]? _board;       // what you're typing in, what to show, and our answer that we show it
        private static bool _tried;

        private static string[]? Board
        {
            get
            {
                if (_tried) return _board;
                _tried = true;
                try { _board = KingdomHeartsPlugin.Pi.GetOrCreateData(Shared, () => new string[3]); }
                catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't listen for who's typing"); }
                return _board;
            }
        }

        /// <summary>From our own chat: the channel's number and who a tell is to, or nothing.</summary>
        public static void Mine(string what)
        {
            if (Board is { Length: > 2 } b && b[0] != what) b[0] = what;
        }

        /// <summary>A line that starts with a command goes where that says; most go to nobody.</summary>
        public static string Slash(string text)
        {
            var at = text.IndexOf(' ');
            if (at < 0) return "";
            switch (text[..at].ToLowerInvariant())
            {
                case "/s": case "/say": case "/y": case "/yell": case "/sh": case "/shout": case "/em": case "/emote": case "/me": return "10|";
                case "/p": case "/party": return "14|";
                case "/t": case "/tell":
                    var m = System.Text.RegularExpressions.Regex.Match(text[(at + 1)..], @"^(\S+ \S+@\w+) \S");
                    return m.Success ? "12|" + m.Groups[1].Value : "";
                default: return "";
            }
        }

        public static void Draw()
        {
            if (Board is not { Length: > 2 } b) return;
            b[2] = "1";
            var text = b[1];
            if (string.IsNullOrEmpty(text) || KingdomHeartsPlugin.Gui.GameUiHidden) return;
            Vector2 min, max; var band = 0f;
            var cfg = KingdomHeartsPlugin.Ui.Configuration;
            if (UIElements.Chat.NovaChatBridge.Fresh)
            {
                min = UIElements.Chat.NovaChatBridge.Pos; max = min + UIElements.Chat.NovaChatBridge.Size;
                if (cfg.ChatFrameEnabled && cfg.ChatFrameScriptBand) band = 24f * cfg.ChatFrameBandScale + 4f;
            }
            else
            {
                var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("ChatLog", 1).Address;
                if (a == null || !a->IsVisible || a->RootNode == null) return;
                min = new Vector2(a->X, a->Y) + Scr.Off; max = min + new Vector2(a->RootNode->Width, a->RootNode->Height) * a->Scale;
            }
            var vp = ImGui.GetMainViewport();
            const float size = 16f;
            // under the frame if there's room for it, else over the top of it
            var at = new Vector2(min.X + 4, max.Y + 8);
            if (at.Y + size > vp.Pos.Y + vp.Size.Y - 2) at.Y = min.Y - band - size - 5;
            var dl = ImGui.GetBackgroundDrawList();
            int start = dl.VtxBuffer.Size, istart = dl.IdxBuffer.Size;
            // three dots, coming one by one, then the words
            var dark = ImGui.GetColorU32(new Vector4(.02f, .03f, .08f, .95f));
            var t = ImGui.GetTime() * 2.6 % 4.0;
            for (var i = 0; i < 3; i++)
            {
                var c = at + new Vector2(4 + i * 8, size * .60f);
                dl.AddCircleFilled(c, 3.6f, dark, 12);
                dl.AddCircleFilled(c, 2.6f, ImGui.GetColorU32(new Vector4(.45f, .90f, 1f, .30f + .70f * (float)Math.Clamp(t - i, 0, 1))), 12);
            }
            at.X += 28;
            var f = ImGui.GetFont();
            text = Disguise.Of(text).TrimEnd('.');
            foreach (var o in new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, -1), new Vector2(0, 1.4f) }) dl.AddText(f, size, at + o, dark, text);
            dl.AddText(f, size, at, ImGui.GetColorU32(new Vector4(.88f, .95f, 1f, 1f)), text);
            OverlayYield.Apply(dl, start, istart);
        }

        public static void Dispose()
        {
            if (_board == null) return;
            if (_board.Length > 2) (_board[0], _board[2]) = ("", "");
            _board = null;
            try { KingdomHeartsPlugin.Pi.RelinquishData(Shared); } catch { }
        }
    }
}
