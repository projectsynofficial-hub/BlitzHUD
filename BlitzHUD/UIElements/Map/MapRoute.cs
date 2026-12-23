using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// The way from one map to another on foot: which exits of this map are on the shortest route there. Every map's
    /// exits (stairs, gates and ferries too) and where they lead are in the game's own map markers.
    /// </summary>
    internal static class MapRoute
    {
        internal readonly record struct Exit(uint To, Vector2 At, bool Ferry = false);

        internal static Dictionary<uint, List<Exit>>? Exits;
        internal static HashSet<uint> Through = new();   // towns, fields, housing and their buildings: a route doesn't lead through a duty
        internal static long AskedAt = -60_000;
        private static (uint From, string To) _last;
        private static List<Vector2> _way = new();

        internal static readonly Regex Open = new(@"^[a-z]\d[tfhi]\d/\d\d$", RegexOptions.Compiled);

        /// <summary>Where on this map (in the world) the exits to take are. Empty: no way there on foot, or not worked out yet.</summary>
        public static List<Vector2> Toward(uint from, List<uint> to)
        {
            if (Exits == null)
            {
                if (Environment.TickCount64 - AskedAt > 15_000) { AskedAt = Environment.TickCount64; Task.Run(Load); }   // (again in a while if it didn't work)
                return new List<Vector2>();
            }
            to.Sort();
            var key = (from, string.Join(",", to));
            if (key == _last) return _way;
            _last = key;
            return _way = Find(from, to);
        }

        internal static List<Vector2> Find(uint from, List<uint> to)
        {
            var way = new List<Vector2>();
            if (Exits == null || to.Count == 0 || to.Contains(from) || !Exits.TryGetValue(from, out var here)) return way;
            // how many maps away each one is from here
            var far = new Dictionary<uint, int> { [from] = 0 }; var before = new Dictionary<uint, List<uint>>();
            var line = new List<uint> { from }; var goal = 0u; var steps = int.MaxValue;
            for (var i = 0; i < line.Count; i++)
            {
                var at = line[i]; var n = far[at];
                if (n >= steps) break;
                if (to.Contains(at)) { goal = at; steps = n; break; }
                if (at != from && !Through.Contains(at)) continue;
                if (!Exits.TryGetValue(at, out var exits)) continue;
                foreach (var e in exits)
                {
                    if (!far.TryGetValue(e.To, out var m)) { far[e.To] = n + 1; before[e.To] = new List<uint> { at }; line.Add(e.To); }
                    else if (m == n + 1 && !before[e.To].Contains(at)) before[e.To].Add(at);
                }
            }
            if (goal == 0) return way;
            // back from there: the maps right next to this one that are on a shortest way
            var first = new HashSet<uint>(); var seen = new HashSet<uint>(); var back = new Stack<uint>(); back.Push(goal);
            while (back.Count > 0)
            {
                var at = back.Pop();
                if (!seen.Add(at)) continue;
                foreach (var b in before[at]) if (b == from) first.Add(at); else back.Push(b);
            }
            foreach (var e in here) if (first.Contains(e.To) && !e.Ferry) way.Add(e.At);
            if (way.Count == 0) foreach (var e in here) if (first.Contains(e.To)) way.Add(e.At);   // only by ferry
            return way;
        }

        private static void Load()
        {
            try
            {
                var maps = new List<(uint Id, string Name, uint Markers, float Scale, Vector2 Offset)>();
                foreach (var m in KingdomHeartsPlugin.Dm.GetExcelSheet<Lumina.Excel.Sheets.Map>())
                    if (m.TerritoryType.RowId != 0) maps.Add((m.RowId, m.Id.ToString(), m.MapMarkerRange, m.SizeFactor, new Vector2(m.OffsetX, m.OffsetY)));
                var links = new Dictionary<uint, List<(uint To, Vector2 At, bool Ferry)>>();
                foreach (var row in KingdomHeartsPlugin.Dm.GetSubrowExcelSheet<Lumina.Excel.Sheets.MapMarker>())
                    foreach (var k in row)
                        if (k.DataType == 1 && k.DataKey.RowId != 0)
                        {
                            if (!links.TryGetValue(row.RowId, out var l)) links[row.RowId] = l = new();
                            l.Add((k.DataKey.RowId, new Vector2(k.X, k.Y), k.Icon == 0));   // (ferries are only a name on the map)
                        }
                Build(maps, links);
            }
            catch (Exception e) { KingdomHeartsPlugin.Pl.Debug("Map routes: " + e.Message); }
        }

        internal static void Build(List<(uint Id, string Name, uint Markers, float Scale, Vector2 Offset)> maps, Dictionary<uint, List<(uint To, Vector2 At, bool Ferry)>> links)
        {
            var real = new HashSet<uint>(); var through = new HashSet<uint>(); var exits = new Dictionary<uint, List<Exit>>();
            foreach (var m in maps)
            {
                if (m.Name == "" || m.Name.StartsWith("region") || m.Name.StartsWith("world")) continue;
                real.Add(m.Id);
                if (Open.IsMatch(m.Name)) through.Add(m.Id);
            }
            foreach (var m in maps)
            {
                if (!real.Contains(m.Id) || m.Markers == 0 || m.Scale <= 0 || !links.TryGetValue(m.Markers, out var l)) continue;
                var list = new List<Exit>();
                foreach (var (to, at, ferry) in l)
                    if (to != m.Id && real.Contains(to)) list.Add(new Exit(to, (at - new Vector2(1024f)) / (m.Scale / 100f) - m.Offset, ferry));
                if (list.Count > 0) exits[m.Id] = list;
            }
            Through = through;
            Exits = exits;
        }
    }
}
