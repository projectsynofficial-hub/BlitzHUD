using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// Party members and edge arrows on the maps, one of these per map window.
    /// Party members (game icon 060421, a blue dot) show our small yellow pointer, turned the way each one faces.
    /// The arrows on the minimap's edge are matched to the marker they belong to by the icon number the game keeps
    /// with every marker: a FATE's arrow is red, a far away party member's is the yellow of the player's own pointer.
    /// </summary>
    internal sealed unsafe class MapMarkerLooks
    {
        private readonly Dictionary<nint, (float Rot, float Ox, float Oy)> _turned = new();   // what a picture's turn was before ours
        private readonly HashSet<nint> _tinted = new();
        private static readonly HashSet<string> _logged = new();
        private nint _addon;

        /// <summary>A party dot that isn't our pointer yet was seen: the swap still has to take.</summary>
        public bool SawPlainDot;

        private enum Kind { None, Fate, Party }

        private readonly record struct Spot(nint Node, Vector2 At, float Turn);

        private readonly List<Spot> _dots = new();
        private readonly List<(nint Node, Vector2 At, Kind Kind, int Cell)> _arrows = new();
        private Spot? _pin;
        private readonly List<nint> _owners = new();
        private readonly Dictionary<nint, Kind> _markers = new();

        /// <summary>Before the map draws. Off puts everything back.</summary>
        public void Update(AtkUnitBase* a, AddonNaviMap* nav, bool arrows, bool pointers)
        {
            if (a == null) return;
            if (_addon != (nint)a) { _turned.Clear(); _tinted.Clear(); _addon = (nint)a; }   // window rebuilt: forget old nodes
            SawPlainDot = false;
            if (!arrows && !pointers && _turned.Count == 0 && _tinted.Count == 0) return;

            _dots.Clear(); _arrows.Clear(); _pin = null; _owners.Clear(); _markers.Clear();
            if (nav != null && arrows) ReadMarkers(nav);
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Walk(m->NodeList[i], true, Kind.None, arrows, pointers);

            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null) return;
            // how far the map itself is turned: where your pointer points on the map, less where you really face
            var turn = _pin is { } p ? p.Turn - Heading(me.Rotation) : 0f;
            if (_dots.Count > 0) TurnDots(me, turn);
            foreach (var arrow in _arrows) Colour(arrow, me, turn);
        }

        // ---------- reading the map ----------

        private void ReadMarkers(AddonNaviMap* nav)
        {
            var fates = new HashSet<uint> { 60496 };
            var fm = FateManager.Instance();
            if (fm != null)
                foreach (var f in fm->Fates.AsSpan())
                {
                    if (f.Value == null) continue;
                    if (f.Value->IconId != 0) fates.Add(f.Value->IconId);
                    if (f.Value->MapIconId != 0) fates.Add(f.Value->MapIconId);
                }
            foreach (ref var k in nav->NaviMap.NaviMapMarkers)
            {
                if (k.ComponentNode == null || k.IconId == 0) continue;
                _markers[(nint)k.ComponentNode] = k.IconId == 60421 ? Kind.Party
                    : fates.Contains(k.IconId) || (k.SecondaryIconId != 0 && fates.Contains(k.SecondaryIconId)) ? Kind.Fate
                    : Kind.None;
            }
        }

        private void Walk(AtkResNode* n, bool shown, Kind kind, bool arrows, bool pointers)
        {
            if (n == null || _owners.Count > 5) return;
            shown &= n->IsVisible();
            if (n->Type == NodeType.Image) { Picture(n, shown, kind, arrows, pointers); return; }
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            if (_markers.TryGetValue((nint)n, out var k)) kind = k == Kind.None ? (Kind)(-1) : k;   // (-1: a marker, but not one of ours)
            _owners.Add((nint)n);
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) Walk(cm->NodeList[j], shown, kind, arrows, pointers);
            _owners.RemoveAt(_owners.Count - 1);
        }

        private void Picture(AtkResNode* n, bool shown, Kind kind, bool arrows, bool pointers)
        {
            var dot = false; var arrow = false;
            if (shown)
                foreach (var s in MinimapPointerArt.SourcesOf(n))
                {
                    if (s.File.EndsWith("/060443.tex") || s.File.EndsWith("/060443_hr1.tex")) _pin = Place(n);
                    else if (s.File.EndsWith("/060421.tex") || s.File.EndsWith("/060421_hr1.tex"))
                    {
                        if (!pointers) continue;
                        if (MinimapPointerArt.IsOurs(s)) { dot = true; _dots.Add(Place(n)); } else SawPlainDot = true;
                    }
                    else if (arrows && s.File.Contains("navimap") && Cell(s) is >= 0 and var cell)
                    {
                        Log(cell, kind);
                        if ((int)kind == -1) continue;                              // a quest's or something else's: leave it
                        if (kind == Kind.None && cell != 2) continue;               // no marker known: only the blue one can be ours
                        arrow = true; _arrows.Add(((nint)n, Place(n).At, kind, cell));
                    }
                }
            // the game reuses these pictures for other markers: anything that stopped being ours goes back at once
            if (!dot && _turned.Remove((nint)n, out var was)) { n->SetOrigin(was.Ox, was.Oy); n->SetRotation(was.Rot); }
            if (!arrow && _tinted.Remove((nint)n)) Tint(n, null, default);
        }

        /// <summary>Middle of a picture and how far it's turned, on the map window.</summary>
        private Spot Place(AtkResNode* n)
        {
            var p = new Vector2(n->Width / 2f, n->Height / 2f); var turn = 0f;
            var up = _owners.Count - 1;
            for (var q = n; q != null;)
            {
                var o = new Vector2(q->OriginX, q->OriginY);
                var v = (p - o) * new Vector2(q->ScaleX, q->ScaleY);
                p = Turned(v, q->Rotation) + o + new Vector2(q->X, q->Y);
                turn += q->Rotation;
                var next = q->ParentNode;
                if (up >= 0 && (next == null || (nint)next == _owners[up])) { next = (AtkResNode*)_owners[up]; up--; }
                q = next;
            }
            return new Spot((nint)n, p, turn);
        }

        private static Vector2 Turned(Vector2 v, float r) { var (s, c) = MathF.SinCos(r); return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c); }

        /// <summary>The game's facing as an angle on a north-up map: clockwise from north.</summary>
        private static float Heading(float rotation) => MathF.PI - rotation;

        // ---------- party members ----------

        private static List<(Vector2 To, float Rot)> Members(IGameObject me)
        {
            var list = new List<(Vector2, float)>();
            var seen = new HashSet<uint> { me.EntityId };
            void Add(IGameObject? o)
            {
                if (o == null || !seen.Add(o.EntityId)) return;
                list.Add((new Vector2(o.Position.X - me.Position.X, o.Position.Z - me.Position.Z), o.Rotation));
            }
            foreach (var m in KingdomHeartsPlugin.Party) Add(m.GameObject);
            foreach (var o in KingdomHeartsPlugin.Ot)
                if (o is ICharacter c && (c.StatusFlags & StatusFlags.PartyMember) != 0) Add(o);
            return list;
        }

        private void TurnDots(IGameObject me, float turn)
        {
            var who = _pin is { } pin ? Match(_dots.ConvertAll(d => d.At - pin.At), Members(me).ConvertAll(x => (Turned(x.To, turn), x.Rot))) : null;
            for (var i = 0; i < _dots.Count; i++)
            {
                if (who == null || who[i] is not { } facing) continue;
                var n = (AtkResNode*)_dots[i].Node;
                if (!_turned.ContainsKey(_dots[i].Node)) _turned[_dots[i].Node] = (n->Rotation, n->OriginX, n->OriginY);
                if (n->OriginX != n->Width / 2f || n->OriginY != n->Height / 2f) n->SetOrigin(n->Width / 2f, n->Height / 2f);
                // our picture points up, so its whole turn (its own and everything it sits in) should come to the facing
                var want = n->Rotation + (Heading(facing) + turn - _dots[i].Turn);
                want = MathF.IEEERemainder(want, MathF.Tau);
                if (MathF.Abs(MathF.IEEERemainder(want - n->Rotation, MathF.Tau)) > 0.01f) n->SetRotation(want);
            }
        }

        /// <summary>
        /// Which dot is which member, by where they are around you. The map's zoom isn't needed: each pairing suggests
        /// one, and the one that puts every dot closest to somebody wins.
        /// </summary>
        internal static float?[] Match(List<Vector2> dots, List<(Vector2 To, float Rot)> members)
        {
            var best = new float?[dots.Count];
            if (members.Count == 0) return best;
            var bestCost = float.MaxValue;
            void Try(float zoom)
            {
                var used = new bool[members.Count]; var pick = new float?[dots.Count]; var cost = 0f;
                for (var round = 0; round < Math.Min(dots.Count, members.Count); round++)
                {
                    int di = -1, mi = -1; var d = float.MaxValue;
                    for (var i = 0; i < dots.Count; i++)
                    {
                        if (pick[i] != null) continue;
                        for (var j = 0; j < members.Count; j++)
                        {
                            if (used[j]) continue;
                            var x = Vector2.Distance(dots[i], members[j].To * zoom);
                            if (x < d) { d = x; di = i; mi = j; }
                        }
                    }
                    if (di < 0) break;
                    used[mi] = true; pick[di] = members[mi].Rot; cost += d;
                }
                if (cost < bestCost) { bestCost = cost; best = pick; }
            }
            foreach (var d in dots)
                foreach (var m in members)
                    if (m.To.Length() > 1f && d.Length() > 1f) Try(d.Length() / m.To.Length());
            if (bestCost == float.MaxValue) Try(1f);
            return best;
        }

        // ---------- the arrows on the edge ----------

        // the six arrows on the minimap sheet (24x24 each): orange, green, blue, red along a row, then white and yellow under the red
        private static readonly Vector3[] Base = { new(255, 158, 68), new(74, 211, 70), new(72, 181, 255), new(215, 58, 57), new(225, 225, 225), new(235, 230, 20) };
        private static readonly Vector3 Red = new(240, 45, 45);
        private static readonly Vector3 Yellow = new(228, 212, 62);   // exactly the player pointer's

        private static int Cell(MinimapPointerArt.Source s)
        {
            if (s.W > 32 || s.H > 32) return -1;
            var x = s.U + s.W / 2 - 352; var y = s.V + s.H / 2 - 96;
            if (x < 0 || x >= 96 || y < 0 || y >= 72) return -1;
            if (y < 24) return x / 24;
            return x >= 72 ? 3 + y / 24 : -1;
        }

        private void Colour((nint Node, Vector2 At, Kind Kind, int Cell) a, IGameObject me, float turn)
        {
            var kind = a.Kind;
            if (kind == Kind.None) kind = Toward(a.At, me, turn);
            var n = (AtkResNode*)a.Node;
            if (kind is Kind.Fate or Kind.Party) { Tint(n, kind == Kind.Fate ? Red : Yellow, Base[a.Cell]); _tinted.Add(a.Node); }
            else if (_tinted.Remove(a.Node)) Tint(n, null, default);
        }

        /// <summary>An arrow the marker list doesn't cover: whichever FATE or party member lies the way it points.</summary>
        private Kind Toward(Vector2 at, IGameObject me, float turn)
        {
            if (_pin is not { } pin) return Kind.None;
            var dir = at - pin.At;
            var best = 0.2f; var kind = Kind.None;   // within about 11 degrees
            void Try(Vector2 to, Kind k)
            {
                if (to.Length() < 1f || dir.Length() < 1f) return;
                var t = Turned(to, turn);
                var off = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(t.Y, t.X) - MathF.Atan2(dir.Y, dir.X), MathF.Tau));
                if (off < best) { best = off; kind = k; }
            }
            var fm = FateManager.Instance();
            if (fm != null)
                foreach (var f in fm->Fates.AsSpan())
                    if (f.Value != null) Try(new Vector2(f.Value->Location.X - me.Position.X, f.Value->Location.Z - me.Position.Z), Kind.Fate);
            // (a member whose dot is on the map that way has no arrow)
            var dotThere = _dots.Exists(d => { var v = d.At - pin.At; return v.Length() > 1f && MathF.Abs(MathF.IEEERemainder(MathF.Atan2(v.Y, v.X) - MathF.Atan2(dir.Y, dir.X), MathF.Tau)) < 0.2f; });
            if (!dotThere) foreach (var m in KingdomHeartsPlugin.Party)
                if (m.EntityId != me.EntityId) Try(new Vector2(m.Position.X - me.Position.X, m.Position.Z - me.Position.Z), Kind.Party);
            return kind;
        }

        /// <summary>Recolour a picture whose main colour is known; null puts it back to plain.</summary>
        private static void Tint(AtkResNode* n, Vector3? want, Vector3 from)
        {
            (byte M, short A) One(float w, float f)
            {
                var m = Math.Clamp(w * 85f / MathF.Max(f, 1f), 0f, 255f);
                return ((byte)m, (short)MathF.Round(w - f * m / 100f));
            }
            var (r, g, b) = want is { } t ? (One(t.X, from.X), One(t.Y, from.Y), One(t.Z, from.Z)) : (((byte)100, (short)0), ((byte)100, (short)0), ((byte)100, (short)0));
            n->MultiplyRed = r.Item1; n->MultiplyGreen = g.Item1; n->MultiplyBlue = b.Item1;
            n->MultiplyRed_2 = r.Item1; n->MultiplyGreen_2 = g.Item1; n->MultiplyBlue_2 = b.Item1;
            n->AddRed = r.Item2; n->AddGreen = g.Item2; n->AddBlue = b.Item2;
            n->AddRed_2 = r.Item2; n->AddGreen_2 = g.Item2; n->AddBlue_2 = b.Item2;
        }

        /// <summary>Each kind of arrow seen, once, so a wrong colour can be looked up instead of guessed at.</summary>
        private static void Log(int cell, Kind kind)
        {
            var line = $"arrow {new[] { "orange", "green", "blue", "red", "white", "yellow" }[cell]}: {((int)kind == -1 ? "another marker" : kind == Kind.None ? "no marker known, going by direction" : kind.ToString())}";
            if (!_logged.Add(line)) return;
            try
            {
                var dir = Path.Combine(KingdomHeartsPlugin.Pi.GetPluginConfigDirectory(), "PointerArt");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "arrow-log.txt"), $"{DateTime.Now:HH:mm:ss}  {line}{Environment.NewLine}");
            }
            catch { /* logging only */ }
        }
    }
}
