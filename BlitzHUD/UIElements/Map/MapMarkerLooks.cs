using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Utilities;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// Party members and edge arrows on the maps, one of these per map window.
    /// Party members (game icon 060421, a blue dot) get our small yellow pointer, turned the way each one faces. The
    /// dot's own picture is made invisible and the pointer is drawn here, over it. (Turning the game's picture doesn't
    /// work: the game keeps swapping which one is yours and which is theirs, and the turn shows on the wrong person
    /// for a frame.)
    /// The arrows on the minimap's edge that point the way of a FATE are red.
    /// </summary>
    internal sealed unsafe class MapMarkerLooks
    {
        private readonly HashSet<nint> _tinted = new();
        private static readonly HashSet<string> _logged = new();
        private nint _addon;

        /// <summary>A party dot that's still showing its own picture was seen: the swap still has to take.</summary>
        public bool SawPlainDot;

        private enum Kind { None, Fate }

        private readonly record struct Spot(nint Node, Vector2 At, float Turn, float Scale, int Alpha = 255);

        private readonly List<Spot> _dots = new();
        private readonly List<(nint Node, Vector2 At, Kind Kind, int Cell)> _arrows = new();
        private Spot? _pin;
        private readonly List<nint> _owners = new();
        private readonly Dictionary<nint, Kind> _markers = new();

        /// <summary>Before the map draws. Off puts everything back.</summary>
        public void Update(AtkUnitBase* a, AddonNaviMap* nav, bool arrows, bool pointers)
        {
            if (a == null) return;
            if (_addon != (nint)a) { _tinted.Clear(); _whose.Clear(); _toward.Clear(); _addon = (nint)a; }   // window rebuilt: forget old nodes
            SawPlainDot = false;
            if (!arrows && !pointers && _tinted.Count == 0) { _show.Clear(); return; }

            _dots.Clear(); _arrows.Clear(); _show.Clear(); _clip = null; _pin = null; _owners.Clear(); _markers.Clear();
            if (nav != null && arrows) ReadMarkers(nav);
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Walk(m->NodeList[i], true, Kind.None, arrows, pointers);

            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null) return;
            var turn = nav == null ? 0f : MapTurn(nav);   // (the big map always has north up)
            if (_dots.Count > 0) TurnDots(me, nav, ref turn);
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
                _markers[(nint)k.ComponentNode] = fates.Contains(k.IconId) || (k.SecondaryIconId != 0 && fates.Contains(k.SecondaryIconId)) ? Kind.Fate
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
            var arrow = false;
            if (shown)
                foreach (var s in MinimapPointerArt.SourcesOf(n))
                {
                    if (s.File.EndsWith("/060443.tex") || s.File.EndsWith("/060443_hr1.tex")) _pin = Place(n);
                    else if (s.File.EndsWith("/060421.tex") || s.File.EndsWith("/060421_hr1.tex"))
                    {
                        if (!pointers) continue;
                        if (!MinimapPointerArt.IsOurs(s) || !s.Disk.Replace('\\', '/').Contains("/clear/", StringComparison.OrdinalIgnoreCase)) SawPlainDot = true;   // still its own picture (until the next zone, or without Penumbra): ours goes on top all the same
                        var box = _owners.Count > 1 ? ((AtkResNode*)_owners[^1])->Color.A : 255;
                        _dots.Add(Place(n) with { Alpha = n->Color.A * box / 255 });
                        _clip ??= MapBox();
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
            if (!arrow && _tinted.Remove((nint)n)) Tint(n, null, default);
        }

        /// <summary>The visible part of the map the dots sit on: the smallest big box around them.</summary>
        private (Vector2 Min, Vector2 Max)? MapBox()
        {
            for (var i = _owners.Count - 1; i >= 0; i--)
            {
                var b = (AtkResNode*)_owners[i];
                if (b->Width < 150 || b->Height < 150) continue;
                var c = Place(b, i - 1);
                var half = new Vector2(b->Width, b->Height) * c.Scale / 2f;
                return (c.At - half, c.At + half);
            }
            return null;
        }

        /// <summary>Middle of a picture on screen, how far it's turned and how big it's shown.</summary>
        private Spot Place(AtkResNode* n) => Place(n, _owners.Count - 1);

        private Spot Place(AtkResNode* n, int up)
        {
            var p = new Vector2(n->Width / 2f, n->Height / 2f); var turn = 0f; var scale = 1f;
            for (var q = n; q != null;)
            {
                var o = new Vector2(q->OriginX, q->OriginY);
                var v = (p - o) * new Vector2(q->ScaleX, q->ScaleY);
                p = Turned(v, q->Rotation) + o + new Vector2(q->X, q->Y);
                turn += q->Rotation; scale *= q->ScaleX;
                var next = q->ParentNode;
                if (up >= 0 && (next == null || (nint)next == _owners[up])) { next = (AtkResNode*)_owners[up]; up--; }
                q = next;
            }
            return new Spot((nint)n, p, turn, scale);
        }

        private static Vector2 Turned(Vector2 v, float r) { var (s, c) = MathF.SinCos(r); return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c); }

        /// <summary>The game's facing as an angle on a north-up map: clockwise from north.</summary>
        private static float Heading(float rotation) => MathF.PI - rotation;

        private int _way;

        /// <summary>
        /// The ways the minimap can be turned from north-up. Never read from your own pointer: everyone else's would
        /// move with it. North locked or turning with the camera comes first; which one is right is settled by where
        /// the party's dots really are (TurnDots).
        /// </summary>
        private static float[] Ways(AddonNaviMap* nav)
        {
            var ring = nav->NaviMap.CompassFrame != null ? nav->NaviMap.CompassFrame->Rotation : 0f;
            var cams = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
            var cam = cams != null && cams->GetActiveCamera() != null ? cams->GetActiveCamera()->DirH : 0f;
            return nav->NaviMap.NorthLockedUp ? new[] { 0f, -cam, ring, -ring, cam, MathF.PI - cam, cam - MathF.PI }
                                              : new[] { -cam, 0f, ring, -ring, cam, MathF.PI - cam, cam - MathF.PI };
        }

        private float MapTurn(AddonNaviMap* nav)
        {
            if (_locked != nav->NaviMap.NorthLockedUp) { _locked = nav->NaviMap.NorthLockedUp; _way = 0; Array.Clear(_off); }
            return Ways(nav)[_way];
        }

        private bool _locked;
        private readonly float[] _off = new float[7];   // how badly each way has fitted the dots lately

        private static float Apart(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, MathF.Tau));

        // ---------- party members ----------

        /// <summary>
        /// You and your party: where from you, and which way each faces. Someone too far for the game to show keeps
        /// the last facing it had (null if never seen). You're in it because the game can put a dot under your pointer.
        /// </summary>
        private List<Who> Members(IGameObject me)
        {
            var list = new List<Who> { new(Vector2.Zero, me.Rotation, me.EntityId) };
            var seen = new HashSet<uint> { me.EntityId };
            void Add(uint id, Vector3 at, IGameObject? o)
            {
                if (id is 0 or 0xE0000000 || !seen.Add(id)) return;
                if (o != null) at = o.Position;
                list.Add(new Who(new Vector2(at.X - me.Position.X, at.Z - me.Position.Z), o != null ? Eased(o) : _eased.TryGetValue(id, out var last) ? last.Rot : null, id));
            }
            foreach (var m in KingdomHeartsPlugin.Party) Add(m.EntityId, m.Position, m.GameObject);
            foreach (var o in KingdomHeartsPlugin.Ot)
                if (o is IPlayerCharacter c && (c.StatusFlags & StatusFlags.PartyMember) != 0) Add(o.EntityId, o.Position, o);
            return list;
        }

        internal readonly record struct Who(Vector2 To, float? Rot, uint Id);
        internal readonly record struct Dot(Vector2 At, bool Far, uint Before);

        private readonly Dictionary<uint, (float Rot, long At)> _eased = new();
        private readonly Dictionary<nint, uint> _whose = new();   // which member each dot was last frame
        private float _zoom;

        /// <summary>A member's facing, easing over a moment: other players turn in jumps as the game hears about them.</summary>
        private float Eased(IGameObject o)
        {
            var now = Environment.TickCount64;
            var rot = o.Rotation;
            if (_eased.TryGetValue(o.EntityId, out var was) && now - was.At < 500)
                rot = was.Rot + MathF.IEEERemainder(o.Rotation - was.Rot, MathF.Tau) * (1f - MathF.Exp(-(now - was.At) / 70f));
            if (_eased.Count > 64) _eased.Clear();
            _eased[o.EntityId] = (rot, now);
            return rot;
        }

        private readonly List<(Vector2 At, float Turn, float Size)> _show = new();
        private (Vector2 Min, Vector2 Max)? _clip;
        private long _shownAt;

        /// <summary>The party's pointers: the player's own pointer, smaller and without the ring.</summary>
        public void Draw()
        {
            if (_show.Count == 0 || KingdomHeartsPlugin.Gui.GameUiHidden || Environment.TickCount64 - _shownAt > 100) return;   // the map stopped drawing
            var dl = ImGui.GetBackgroundDrawList();
            var menu = MenuOpen();
            var col = ImGui.GetColorU32(new Vector4(Yellow / 255f, 1f));
            foreach (var (at, turn, size) in _show)
            {
                var start = dl.VtxBuffer.Size; var istart = dl.IdxBuffer.Size;
                var s = size * 0.72f;
                dl.AddTriangleFilled(at + Turned(new Vector2(0, -0.27f * s), turn), at + Turned(new Vector2(0.165f * s, 0.235f * s), turn), at + Turned(new Vector2(-0.165f * s, 0.235f * s), turn), col);
                if (menu) OverlayYield.Apply(dl, start, istart);   // fade under an open menu
            }
        }

        // (not the little name tooltip: pointing at someone on the map brings that up, and it shouldn't fade them)
        private static readonly string[] Menus = { "ContextMenu", "AddonContextMenuTitle", "ContextMenuTitle", "ContextIconMenu", "AddonContextSub", "SelectString", "SelectIconString", "SelectYesno", "ActionDetail", "ItemDetail" };

        private static bool MenuOpen()
        {
            foreach (var name in Menus)
            {
                var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                if (a != null && a->IsVisible) return true;
            }
            return false;
        }

        private void TurnDots(IGameObject me, AddonNaviMap* nav, ref float turn)
        {
            if (_pin is not { } pin) return;
            var who = Members(me);
            var half = nav != null && nav->MapBase != null ? Math.Min(((AtkResNode*)nav->MapBase)->Width, ((AtkResNode*)nav->MapBase)->Height) / 2f : 0f;
            // a faded dot out toward the edge is someone off the map: only its direction means anything
            var dots = _dots.ConvertAll(d => new Dot(d.At - pin.At, nav != null && d.Alpha < 250 && (d.At - pin.At).Length() > half * 0.5f, _whose.GetValueOrDefault(d.Node)));

            Who?[]? pick = null;
            if (nav == null) (pick, _) = Match(dots, who, ref _zoom);
            else
            {
                // the way the map is turned is whichever one puts the dots where the people are
                var ways = Ways(nav);
                var best = 0; var z = new float[ways.Length]; var picks = new Who?[ways.Length][];
                for (var i = 0; i < ways.Length; i++)
                {
                    z[i] = _zoom;
                    var w = ways[i];
                    (picks[i], var cost) = Match(dots, who.ConvertAll(x => x with { To = Turned(x.To, w) }), ref z[i]);
                    _off[i] += (MathF.Min(cost, 200f) - _off[i]) * 0.1f;
                    if (_off[i] < _off[best]) best = i;
                }
                if (_off[_way] > _off[best] + 2f) _way = best;
                pick = picks[_way]; _zoom = z[_way]; turn = ways[_way];
            }

            _whose.Clear();
            _shownAt = Environment.TickCount64;
            var root = ((AtkUnitBase*)_addon)->RootNode;   // from the map window's own numbers to the screen
            var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) : Vector2.Zero;
            for (var i = 0; i < _dots.Count; i++)
            {
                var it = pick?[i];
                if (it != null) _whose[_dots[i].Node] = it.Value.Id;
                if (it?.Id == me.EntityId) continue;   // the dot under your own pointer
                // the way they face; off the minimap (Far is only ever set there), or never seen near you: toward them
                var on = !dots[i].Far && it?.Rot is { } facing ? Heading(facing) + turn : MathF.Atan2(dots[i].At.X, -dots[i].At.Y);
                if (nav == null && _clip is { } c && (_dots[i].At.X < c.Min.X || _dots[i].At.Y < c.Min.Y || _dots[i].At.X > c.Max.X || _dots[i].At.Y > c.Max.Y)) continue;   // scrolled out of the big map
                _show.Add((_dots[i].At + shift, on, 32f * _dots[i].Scale / (dots[i].Far ? 1.6f : 1f)));   // (the game blows up the icon of someone off the map by 1.6: ours stays the one size)
            }
        }

        /// <summary>
        /// Which dot is which person, by where they are around you. The map's zoom isn't needed: each pairing suggests
        /// one, and the one that puts every dot closest to somebody wins. The zoom that worked last time is kept while
        /// it still fits, and a dot stays with the same person unless another is clearly closer, so nothing flickers.
        /// </summary>
        internal static (Who?[] Pick, float Cost) Match(List<Dot> dots, List<Who> people, ref float zoomWas)
        {
            var best = new Who?[dots.Count];
            var bestCost = float.MaxValue; var bestZoom = 0f;
            void Try(float zoom)
            {
                var used = new bool[people.Count]; var pick = new Who?[dots.Count]; var cost = 0f;
                for (var round = 0; round < Math.Min(dots.Count, people.Count); round++)
                {
                    int di = -1, mi = -1; float d = float.MaxValue, real = 0f;
                    for (var i = 0; i < dots.Count; i++)
                    {
                        if (pick[i] != null) continue;
                        for (var j = 0; j < people.Count; j++)
                        {
                            if (used[j]) continue;
                            var off = Off(dots[i], people[j].To, zoom);
                            var x = off - (dots[i].Before == people[j].Id ? 4f : 0f);
                            if (x < d) { d = x; real = off; di = i; mi = j; }
                        }
                    }
                    if (di < 0) break;
                    used[mi] = true; pick[di] = people[mi]; cost += real;
                }
                if (cost < bestCost) { bestCost = cost; best = pick; bestZoom = zoom; }
            }
            if (zoomWas > 0f) { Try(zoomWas); if (bestCost < 2.5f * dots.Count) return (best, bestCost); }
            foreach (var d in dots)
                foreach (var m in people)
                    if (!d.Far && m.To.Length() > 1f && d.At.Length() > 3f) Try(d.At.Length() / m.To.Length());
            if (bestCost == float.MaxValue) Try(1f); else zoomWas = bestZoom;
            return (best, bestCost);
        }

        /// <summary>How far a dot is from where somebody should show, in map pixels.</summary>
        private static float Off(Dot dot, Vector2 to, float zoom)
        {
            if (!dot.Far) return Vector2.Distance(dot.At, to * zoom);
            if (to.Length() < 1f) return 1000f;
            return dot.At.Length() * Apart(MathF.Atan2(dot.At.Y, dot.At.X), MathF.Atan2(to.Y, to.X));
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
            if (kind == Kind.None)
            {
                kind = Toward(a.At, me, turn, _toward.GetValueOrDefault(a.Node));
                if (_toward.Count > 256) _toward.Clear();
                _toward[a.Node] = kind;
            }
            var n = (AtkResNode*)a.Node;
            if (kind == Kind.Fate) { Tint(n, Red, Base[a.Cell]); _tinted.Add(a.Node); }
            else if (_tinted.Remove(a.Node)) Tint(n, null, default);
        }

        /// <summary>An arrow the marker list doesn't cover: is there a FATE the way it points?</summary>
        private readonly Dictionary<nint, Kind> _toward = new();

        private Kind Toward(Vector2 at, IGameObject me, float turn, Kind before)
        {
            if (_pin is not { } pin) return Kind.None;
            var dir = at - pin.At;
            var best = 0.2f; var kind = Kind.None;   // within about 11 degrees
            void Try(Vector2 to, Kind k)
            {
                if (to.Length() < 1f || dir.Length() < 1f) return;
                var t = Turned(to, turn);
                var off = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(t.Y, t.X) - MathF.Atan2(dir.Y, dir.X), MathF.Tau));
                if (k == before) off -= 0.08f;   // keeps its colour unless something else is clearly the better fit
                if (off < best) { best = off; kind = k; }
            }
            var fm = FateManager.Instance();
            if (fm != null)
                foreach (var f in fm->Fates.AsSpan())
                    if (f.Value != null) Try(new Vector2(f.Value->Location.X - me.Position.X, f.Value->Location.Z - me.Position.Z), Kind.Fate);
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
