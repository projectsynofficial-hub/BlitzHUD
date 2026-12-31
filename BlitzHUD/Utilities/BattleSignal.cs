using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Commsphere's battles need the whole screen. While one is on, it says so here, and this HUD steps aside until it's over.
    /// Works whichever plugin loads first, and does nothing without Commsphere.
    /// </summary>
    public static class BattleSignal
    {
        private const string Shared = "Blitz.Battle";
        private static float[]? _data;
        private static bool _tried;

        public static bool On
        {
            get
            {
                if (!_tried)
                {
                    _tried = true;
                    try { _data = KingdomHeartsPlugin.Pi.GetOrCreateData(Shared, () => new float[1]); }
                    catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't listen for Commsphere battles"); }
                }
                return _data is { Length: > 0 } d && d[0] > 0;
            }
        }

        /// <summary>The battle is won or lost and its results are up: the chat goes too.</summary>
        public static bool Results => On && _data![0] > 1.5f;

        /// <summary>Where the chat goes: along the bottom, between the commands and the party's HP.</summary>
        public static (Vector2 Pos, Vector2 Size) ChatSpot(Vector2 size)
        {
            var screen = ImGui.GetMainViewport().Size;
            var u = Math.Clamp(screen.Y / 1080f, 0.6f, 3f);
            // the frame and its title sit around this, so it keeps a little clear on every side
            float left = 596 * u, right = screen.X - 672 * u;
            var w = Math.Clamp(right - left - 100 * u, 380 * u, 760 * u);
            size = new Vector2(w, 238 * u);
            return (new Vector2((left + right - w) / 2, screen.Y - 16 * u - size.Y), size);
        }

        public static void Dispose()
        {
            Disguise.Dispose();
            RpStats.Dispose();
            TypingLine.Dispose();
            RpQuest.Dispose();
            if (_data == null) return;
            _data = null;
            try { KingdomHeartsPlugin.Pi.RelinquishData(Shared); } catch { }
        }
    }

    /// <summary>
    /// For recording: Commsphere can ask for your names to be drawn as something else. Only what's drawn here changes; what's
    /// stored, sent and matched on stays as it is. Does nothing without Commsphere.
    /// </summary>
    public static class Disguise
    {
        private const string Shared = "Blitz.Disguise";
        private static string[]? _board;       // what to show, the names to hide (one a line), and our answer that we do it
        private static bool _tried;
        private static string _known = "", _alias = "";
        private static NameSwap? _names;
        private static readonly System.Collections.Generic.Dictionary<string, string> Done = new();

        public static string Of(string s)
        {
            if (!_tried)
            {
                _tried = true;
                try { _board = KingdomHeartsPlugin.Pi.GetOrCreateData(Shared, () => new string[3]); if (_board.Length > 2) _board[2] = "1"; }
                catch (Exception e) { KingdomHeartsPlugin.Pl.Warning(e, "Couldn't listen for hidden names"); }
            }
            if (_board is not { Length: > 1 } b || string.IsNullOrEmpty(b[0]) || string.IsNullOrEmpty(b[1]) || string.IsNullOrEmpty(s)) return s;
            if (!ReferenceEquals(b[1], _known) || !ReferenceEquals(b[0], _alias))
            {
                _known = b[1]; _alias = b[0];
                Done.Clear();
                _names = new(_known, _alias, System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.World>(), w => w.IsPublic), w => w.Name.ExtractText()));
            }
            if (Done.TryGetValue(s, out var had)) return had;
            if (Done.Count > 3000) Done.Clear();
            return Done[s] = _names!.Of(s);
        }

        /// <summary>Everybody's names are hidden, and with them which world anyone's from.</summary>
        public static bool All { get { Of("x"); return _board is { Length: > 1 } b && !string.IsNullOrEmpty(b[0]) && _names is { All: true }; } }

        /// <summary>A piece of a chat line. One that's linked to somebody is theirs even when nobody's heard of them yet.</summary>
        public static string Chat(string s, string? linked, bool title)
        {
            if (!All) return Of(s);
            if ((linked != null || title) && _names!.World(s)) return "";
            var r = Of(s);
            return linked is { Length: > 0 } && ReferenceEquals(r, s) ? s.Replace(linked, "Player") : r;
        }

        public static void Dispose()
        {
            if (_board == null) return;
            if (_board.Length > 2) _board[2] = "";
            _board = null;
            try { KingdomHeartsPlugin.Pi.RelinquishData(Shared); } catch { }
        }
    }
}
