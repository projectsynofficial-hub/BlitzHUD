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
using GameMap = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;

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

        /// <summary>The way to your active quest as a red pointer in a ring on the map's edge. (FATEs keep the game's arrow, in red.)</summary>
        public bool Ringed;
        private readonly List<(Vector2 At, float Turn, float Size)> _ways = new();

        /// <summary>The ways into other areas as plain green squares, the way Final Fantasy X marks them.</summary>
        public bool Squares;
        public (Vector2 Min, Vector2 Max)? Area;   // where the map is showing: a square at its edge is cut off there
        public bool AreaRound;

        /// <summary>
        /// Where the line toward something far away crosses the map's edge: the pointer sits right on it, half in and
        /// half out, as in Final Fantasy X.
        /// </summary>
        internal static Vector2 OnEdge(Vector2 at, Vector2 min, Vector2 max, bool round)
        {
            var mid = (min + max) / 2f; var half = (max - min) / 2f; var d = at - mid;
            if (d.Length() < 1f) return at;
            if (round) return mid + d / d.Length() * MathF.Min(half.X, half.Y);
            return mid + d * MathF.Min(half.X / MathF.Max(MathF.Abs(d.X), 0.001f), half.Y / MathF.Max(MathF.Abs(d.Y), 0.001f));
        }
        private readonly List<(Vector2 At, float Size)> _exits = new();
        private static readonly string[] ExitIcons = { "/060441", "/060446", "/060447", "/060457" };   // an arrow and stairs up and down; and what the minimap has: a dotted line with an arrow

        private static bool IsExit(string file)
        {
            foreach (var e in ExitIcons) if (file.EndsWith(e + ".tex") || file.EndsWith(e + "_hr1.tex")) return true;
            return false;
        }

        /// <summary>Our own is drawn in its place. (Not quite 0, or it couldn't be found again.)</summary>
        private void Faint(AtkResNode* n) { _faint[(nint)n] = Alpha(n); n->Color.A = 1; n->Alpha_2 = 0; }
        private void Unfaint(AtkResNode* n) { if (_faint.Remove((nint)n, out var was)) { n->Color.A = was; n->Alpha_2 = was; } }
        private readonly Dictionary<nint, byte> _faint = new();

        /// <summary>How solid the game has it, whatever we've done to it.</summary>
        private byte Alpha(AtkResNode* n) => n->Color.A == 1 && _faint.TryGetValue((nint)n, out var was) ? was : n->Color.A;

        /// <summary>The icons and names on the map right now, on screen: the grid leaves them clear.</summary>
        public readonly List<MapGrid.Cover> Covers = new();

        private enum Kind { None, Fate, Quest }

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
            if (_addon != (nint)a) { _tinted.Clear(); _faint.Clear(); _whose.Clear(); _toward.Clear(); _addon = (nint)a; }   // window rebuilt: forget old nodes
            SawPlainDot = false;
            _ways.Clear(); _stand = null; _exits.Clear(); Covers.Clear();
            if (!arrows && !pointers && !Squares && _tinted.Count == 0 && _faint.Count == 0) { _show.Clear(); return; }

            _dots.Clear(); _arrows.Clear(); _show.Clear(); _clip = null; _pin = null; _owners.Clear(); _markers.Clear(); _questIcons.Clear(); _questMarks.Clear(); _quests.Clear(); _signIcons.Clear(); _signs.Clear(); _anyQuest.Clear(); _anyMarks.Clear(); _icons.Clear(); _stands.Clear();
            if (Ringed && nav != null) ReadQuests();
            if (nav != null && arrows) ReadMarkers(nav);
            var m = &a->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Walk(m->NodeList[i], true, Kind.None, arrows, pointers);

            if (Covers.Count > 0 && a->RootNode != null)
            {
                var by = new Vector2(a->RootNode->ScreenX - a->RootNode->X, a->RootNode->ScreenY - a->RootNode->Y) + Scr.Off;
                for (var i = 0; i < Covers.Count; i++) Covers[i] = Covers[i] with { Min = Covers[i].Min + by, Max = Covers[i].Max + by };
            }
            if (_exits.Count > 0)
            {
                _shownAt = Environment.TickCount64;
                var root = a->RootNode;
                var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) + Scr.Off : Vector2.Zero;
                for (var i = 0; i < _exits.Count; i++) _exits[i] = (_exits[i].At + shift, _exits[i].Size);
            }

            var me = KingdomHeartsPlugin.Ot.LocalPlayer;
            if (me == null) return;
            var turn = nav == null ? 0f : MapTurn(nav);   // (the big map always has north up)
            if (_dots.Count > 0) TurnDots(me, nav, ref turn);
            _me = new Vector2(me.Position.X, me.Position.Z);
            foreach (var arrow in _arrows) Colour(arrow, me, turn);
            if (nav != null) FarQuests(turn);
            StoryQuests(turn, nav == null);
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
                if (Ringed && (IsQuest(k.IconId) || IsQuest(k.SecondaryIconId))) _questIcons.Add((nint)k.ComponentNode);
                if (!Ringed) continue;
                if (IsSign(k.IconId) || IsSign(k.SecondaryIconId)) _signIcons.Add((nint)k.ComponentNode);
                else if (k.IconId is >= 71001 and <= 71999) _anyQuest.Add((nint)k.ComponentNode);
            }
        }

        private void Walk(AtkResNode* n, bool shown, Kind kind, bool arrows, bool pointers)
        {
            if (n == null || _owners.Count > 5) return;
            shown &= n->IsVisible();
            if (n->Type == NodeType.Image) { Picture(n, shown, kind, arrows, pointers); return; }
            if (n->Type == NodeType.Text && Squares && shown && _owners.Count > 0 && n->Color.A > 30 && n->Width is > 4 and < 260) Clear(n, 1f, false);
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            if (_markers.TryGetValue((nint)n, out var k)) kind = k == Kind.None ? (Kind)(-1) : k;   // (-1: a marker, but not one of ours)
            _owners.Add((nint)n);
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) Walk(cm->NodeList[j], shown, kind, arrows, pointers);
            _owners.RemoveAt(_owners.Count - 1);
        }

        private void Clear(AtkResNode* n, float part, bool round)
        {
            var p = Place(n);
            var half = new Vector2(n->Width, n->Height) * p.Scale * part / 2f;
            if (half.X > 60f && round) return;   // an area's circle, not an icon
            Covers.Add(new MapGrid.Cover(p.At - half, p.At + half, round));
        }

        private void Picture(AtkResNode* n, bool shown, Kind kind, bool arrows, bool pointers)
        {
            var arrow = false; var exit = false; var gone = false;
            if (shown)
                foreach (var s in MinimapPointerArt.SourcesOf(n))
                {
                    if (Ringed && n->Width <= 64 && IconOf(s.File) is var number && (IsMain((uint)number) || (_quests.Count > 0 && number is >= 71001 and <= 71999)))
                    {
                        var put = Place(n); _clip ??= MapBox();
                        _icons.Add(((nint)n, put.At, (uint)number, put.Scale));
                    }
                    if (_questIcons.Count > 0 && s.File.StartsWith("ui/icon/"))
                        foreach (var o in _owners)   // a quest's icon: where its middle is
                            if (_questIcons.Contains(o) && !_questMarks.Exists(q => q.Node == o)) _questMarks.Add((o, Place(n).At));
                    if (_signIcons.Count > 0 && s.File.StartsWith("ui/icon/"))
                        foreach (var o in _owners)   // a "your quest is this way" sign
                            if (_signIcons.Contains(o) && !_signs.Exists(q => q.Node == o)) _signs.Add((o, Place(n).At));
                    if (_anyQuest.Count > 0 && n->Width <= 64 && s.File.StartsWith("ui/icon/"))
                        foreach (var o in _owners)
                            if (_anyQuest.Contains(o) && !_anyMarks.Exists(q => q.Node == o)) _anyMarks.Add((o, Place(n).At));
                    if (Squares && n->Width <= 64 && n->Color.A > 30 && !IsExit(s.File))
                    {
                        if (s.File.EndsWith("/060443.tex") || s.File.EndsWith("/060443_hr1.tex")) Clear(n, 0.47f, true);   // your pointer: the lines run through its ring
                        else if (s.File.StartsWith("ui/icon/") && !s.Disk.Contains("clear", StringComparison.OrdinalIgnoreCase)) Clear(n, 0.86f, true);
                        else if (s.File.Contains("navimap") && Cell(s) >= 0) Clear(n, 0.8f, true);
                    }
                    if (Squares && IsExit(s.File))
                    {
                        exit = true; Faint(n);
                        var spot = Place(n);
                        _clip ??= MapBox();
                        if (_clip is { } c && (spot.At.X < c.Min.X || spot.At.Y < c.Min.Y || spot.At.X > c.Max.X || spot.At.Y > c.Max.Y)) continue;   // past the edge of the map
                        _exits.Add((spot.At, 10f * spot.Scale));   // in Final Fantasy X they're just under a third of the ring around you
                    }
                    else if (s.File.EndsWith("/060443.tex") || s.File.EndsWith("/060443_hr1.tex")) _pin = Place(n);
                    else if (s.File.EndsWith("/060421.tex") || s.File.EndsWith("/060421_hr1.tex"))
                    {
                        if (!pointers) continue;
                        if (!MinimapPointerArt.IsOurs(s) || !s.Disk.Replace('\\', '/').Contains("/clear/", StringComparison.OrdinalIgnoreCase)) SawPlainDot = true;   // still its own picture (until the next zone, or without Penumbra): ours goes on top all the same
                        var box = _owners.Count > 1 ? ((AtkResNode*)_owners[^1])->Color.A : 255;
                        _dots.Add(Place(n) with { Alpha = Alpha(n) * box / 255 });
                        _clip ??= MapBox();
                        // never the game's own dot, whether or not its picture has been swapped yet: a texture already loaded keeps
                        // showing until the next zone, and that's the faded blue diamond that kept coming back
                        gone = true; Faint(n);
                    }
                    else if (arrows && s.File.Contains("navimap") && Cell(s) is >= 0 and var cell)
                    {
                        Log(cell, kind);
                        if ((int)kind == -1) continue;                              // a quest's or something else's: leave it
                        if (kind == Kind.None && cell != 2 && !Ringed) continue;    // no marker known: only the blue one can be a FATE's
                        arrow = true; _arrows.Add(((nint)n, Place(n).At, kind, cell));
                    }
                }
            // the game reuses these pictures for other markers: anything that stopped being ours goes back at once
            if (!arrow && _tinted.Remove((nint)n)) Tint(n, null, default);
            if (!arrow && !exit && !gone) Unfaint(n);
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

        internal float MapTurn(AddonNaviMap* nav)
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
            if (_show.Count + _ways.Count + _exits.Count + _stands.Count + (_stand != null ? 1 : 0) == 0 || KingdomHeartsPlugin.Gui.GameUiHidden || Environment.TickCount64 - _shownAt > 100) return;   // the map stopped drawing
            var dl = ImGui.GetBackgroundDrawList();
            var menu = MenuOpen();
            var col = ImGui.GetColorU32(new Vector4(Yellow / 255f, 1f));
            var green = ImGui.GetColorU32(new Vector4(0.33f, 0.88f, 0.30f, 1f));
            if (_exits.Count > 0 && Area is { } area) dl.PushClipRect(area.Min, area.Max, true);
            foreach (var (at, size) in _exits)
            {
                if ((_stand is { } st && Vector2.Distance(st.At, at) < size) || _stands.Exists(s => Vector2.Distance(s.At, at) < size)) continue;   // the pointer stands there instead
                var start = dl.VtxBuffer.Size; var istart = dl.IdxBuffer.Size;
                var a = new Vector2(MathF.Round(at.X - size / 2), MathF.Round(at.Y - size / 2));
                dl.AddRectFilled(a, a + new Vector2(MathF.Max(5f, MathF.Round(size))), green);
                if (menu) OverlayYield.Apply(dl, start, istart);
            }
            if (_exits.Count > 0 && Area != null) dl.PopClipRect();
            var grown = Grown(Environment.TickCount64);
            var red = ImGui.GetColorU32(new Vector4(Vector3.Lerp(Fresh, Spread, grown), 1f)); var pink = ImGui.GetColorU32(new Vector4(1f, 0.55f, 0.85f, 1f));
            var ways = new List<(Vector2 At, float Turn, float Size)>();
            foreach (var w in _ways) ways.Add(w with { At = Area is { } edge ? OnEdge(w.At, edge.Min, edge.Max, AreaRound) : w.At });
            if (_stand is { } stand) ways.Add(stand);
            ways.AddRange(_stands);
            foreach (var (at, turn, size) in ways)
            {
                var start = dl.VtxBuffer.Size; var istart = dl.IdxBuffer.Size;
                // Final Fantasy X's: the same arrow as yours, with a ring spreading out from its middle
                Vector2 P(float x, float y) => at + Turned(new Vector2(x, y) * size, turn);
                dl.AddTriangleFilled(P(0, -MinimapPointerArt.Tip), P(MinimapPointerArt.Side, MinimapPointerArt.Back), P(-MinimapPointerArt.Side, MinimapPointerArt.Back), red);
                if (grown > 0.04f) dl.AddCircle(at, size * MinimapPointerArt.RingR * grown, pink, 36, MathF.Max(0.9f, size * MinimapPointerArt.RingW * (0.35f + 0.65f * grown)));
                if (menu) OverlayYield.Apply(dl, start, istart);
            }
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
            var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) + Scr.Off : Vector2.Zero;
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
                kind = Toward(a.At, me, turn, _toward.GetValueOrDefault(a.Node), a.Cell == 2);
                if (_toward.Count > 256) _toward.Clear();
                _toward[a.Node] = kind;
            }
            var n = (AtkResNode*)a.Node;
            if (kind == Kind.Quest)
            {
                if (_tinted.Remove(a.Node)) Tint(n, null, default);
                if (_pin is { } me2) { Way(a.At, me2); if (a.Cell != 2) _pointed.Add(a.At - me2.At); Faint(n); return; }
            }
            if (kind == Kind.Fate)
            {
                Tint(n, Red, Base[a.Cell]); _tinted.Add(a.Node);
            }
            else if (_tinted.Remove(a.Node)) Tint(n, null, default);
            Unfaint(n);
        }

        // timed from Final Fantasy X itself: the ring starts as a dot in the arrow, grows evenly to the size of your own ring and
        // starts over, every 32 frames of 60 a second; the arrow goes from orange to deep red with it
        private const double Ripple = 32000.0 / 60.0;
        private static readonly Vector3 Fresh = new(0.92f, 0.42f, 0.20f), Spread = new(0.86f, 0.35f, 0.40f);

        /// <summary>How far the ring has spread: 0 a dot, 1 full size.</summary>
        internal static float Grown(long now) => (float)(now % Ripple / Ripple);

        /// <summary>A red pointer on the map's edge, the way of this spot. One for each direction.</summary>
        private void Way(Vector2 at, Spot pin)
        {
            var root = ((AtkUnitBase*)_addon)->RootNode;
            var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) + Scr.Off : Vector2.Zero;
            var d = at - pin.At;
            var on = MathF.Atan2(d.X, -d.Y);
            foreach (var w in _ways) if (Apart(w.Turn, on) < 0.06f) return;
            _ways.Add((at + shift, on, 32f * pin.Scale));
            _shownAt = Environment.TickCount64;
        }

        // ---------- the active quest, when it's too far away to be on the minimap (Final Fantasy X look) ----------

        /// <summary>How big the minimap shows one step in the world (0: not known yet).</summary>
        public float PerStep;
        private Vector2 _me;
        private readonly List<(uint Icon, Vector2 At)> _quests = new();          // your active quest: where it is in this zone
        private readonly List<Vector2> _others = new();                          // your other quests
        private readonly List<uint> _goals = new();                              // the maps it's on, when that's not this one
        private List<Vector2> _route = new();                                    // the exits on the way there
        private (Vector2 At, float Turn, float Size)? _stand;                    // the pointer standing at an exit you can see
        private float _standTurn;
        private bool _elsewhere;                                                 // the active one is in another area
        private string _active = ""; private long _activeAt;
        private readonly HashSet<nint> _questIcons = new();                      // the minimap markers that could be its
        private readonly List<(nint Node, Vector2 At)> _questMarks = new();      // and where those show
        private readonly List<Vector2> _pointed = new();                         // the ways the game's own quest arrows point
        private bool _far;
        private readonly HashSet<nint> _signIcons = new();                       // the game's "a quest of yours is this way" signs, at ways out
        private readonly List<(nint Node, Vector2 At)> _signs = new();
        private readonly HashSet<nint> _anyQuest = new();                        // any quest's icon
        private readonly List<(nint Node, Vector2 At)> _anyMarks = new();

        private readonly List<(nint Node, Vector2 At, uint Icon, float Scale)> _icons = new(); // every quest picture on the minimap, by the picture itself
        private readonly List<(uint Icon, Vector2 At)> _rest = new();             // where quests other than the active one really are, taken or not
        private readonly List<(Vector2 At, float Turn, float Size)> _stands = new();

        /// <summary>An icon's number, from its picture's file.</summary>
        private static int IconOf(string file)
        {
            if (!file.StartsWith("ui/icon/")) return 0;
            var at = file.LastIndexOf('/') + 1;
            return file.Length >= at + 6 && int.TryParse(file.AsSpan(at, 6), out var n) ? n : 0;
        }

        /// <summary>
        /// The story's own icons, the flaming ring: not taken yet, on it, ready to hand in, each of those locked, and with an arrow
        /// on it for one in another area.
        /// </summary>
        internal static bool IsMain(uint icon) => icon is >= 71000 and <= 71019 or >= 70961 and <= 70964;

        private bool _roleplay, _nowhere;                                          // it's Commsphere's quest, and: it isn't anywhere in particular
        private readonly List<Vector2> _story = new();                            // where the story's quests are in this zone, taken or not

        /// <summary>
        /// The story's icon never shows on either map, whichever quest is the active one: a red pointer stands where it was. One the
        /// game only slid along the minimap's edge just goes, since the arrow on the edge says the same.
        /// </summary>
        private void StoryQuests(float turn, bool big)
        {
            if (!Ringed || _icons.Count == 0) return;
            var root = ((AtkUnitBase*)_addon)->RootNode;
            var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) + Scr.Off : Vector2.Zero;
            foreach (var (node, at, icon, size) in _icons)
            {
                if (!IsMain(icon)) continue;
                Faint((AtkResNode*)node);
                if (RpQuest.On) continue;   // the pointer's for the roleplay quest while there is one
                var scale = size;
                if (big)
                {
                    if (_clip is { } c && (at.X < c.Min.X || at.Y < c.Min.Y || at.X > c.Max.X || at.Y > c.Max.Y)) continue;   // scrolled out of the map
                    Note($"story icon {icon} on the big map: hidden, pointer in its place");
                }
                else
                {
                    if (IsSign(icon) || _pin is not { } mine) continue;   // (the way to another area has its own pointer already)
                    scale = mine.Scale;
                    if (Area is { } area && Outside(at + shift, area, -4f * scale)) continue;
                    var there = _story.Count == 0 || PerStep <= 0f;
                    foreach (var q in _story) there |= Vector2.Distance(Turned(q - _me, turn) * PerStep, at - mine.At) < 14f * scale;
                    Note($"story icon {icon} on the minimap: hidden{(there ? ", pointer in its place" : ", it was slid in from off the map")}");
                    if (!there) continue;
                }
                var spot = at + shift;
                if ((_stand is { } st && Vector2.Distance(st.At, spot) < 14f * scale) || _stands.Exists(s => Vector2.Distance(s.At, spot) < 14f * scale)) continue;
                var d = _pin is { } me ? at - me.At : Vector2.Zero;   // facing away from you, toward it
                var on = d.Length() > 10f ? MathF.Atan2(d.X, -d.Y) : 0f;
                if (_ways.Exists(w => Apart(w.Turn, on) < 0.12f)) continue;   // the edge already points to it: one arrow, not two
                _stands.Add((spot, on, 32f * scale));
            }
            if (_stands.Count > 0) _shownAt = Environment.TickCount64;
        }

        private static bool IsSign(uint icon) => icon is >= 70961 and <= 70999;

        private void ReadQuests()
        {
            _pointed.Clear(); _others.Clear(); _rest.Clear(); _goals.Clear(); _route = new(); _elsewhere = false;
            var map = GameMap.Instance();
            if (map == null) return;
            if (Environment.TickCount64 - _activeAt > 500) { _activeAt = Environment.TickCount64; _active = Active(map); }
            _story.Clear();
            var here = KingdomHeartsPlugin.Cs.TerritoryType; var floor = KingdomHeartsPlugin.Cs.MapId;
            // a roleplay quest from Commsphere comes before all of the game's: it's the one the arrow's for
            _roleplay = RpQuest.On; _nowhere = false;
            RpQuest.Shown(true);
            if (_roleplay)
            {
                _active = RpQuest.Name;
                if (RpQuest.Goal is not { } g) _nowhere = true;
                else if (g.Zone == here) _quests.Add((0, g.At));
                else if (g.Map != 0) _goals.Add(g.Map);
            }
            foreach (ref var q in map->QuestMarkers)
            {
                var spots = q.MarkerData.AsSpan();
                if (spots.Length == 0) continue;
                var named = !_roleplay && _active != "" && NameOf(ref q) == _active;
                foreach (ref var d in spots)
                {
                    if (d.IconId == 0) continue;
                    var it = !_roleplay && (named || (_active == "" && IsMain(d.IconId)));   // (none found in the duty list: the story's)
                    if (d.TerritoryTypeId != here || (d.MapId != 0 && d.MapId != floor)) { if (it && d.MapId != 0 && !_goals.Contains(d.MapId)) _goals.Add(d.MapId); continue; }
                    var at = new Vector2(d.Position.X, d.Position.Z);
                    if (IsMain(d.IconId)) _story.Add(at);
                    if (it) _quests.Add((d.IconId, at)); else if (_active != "") { _others.Add(at); _rest.Add((d.IconId, at)); }
                }
            }
            var free = _active == "" && _quests.Count == 0 && _goals.Count == 0;   // on no quest at all: the next one of the story is the one to go to
            foreach (ref var q in map->UnacceptedQuestMarkers)
                foreach (ref var d in q.MarkerData.AsSpan())
                {
                    if (d.IconId == 0 || d.TerritoryTypeId != here || (d.MapId != 0 && d.MapId != floor)) continue;
                    var at = new Vector2(d.Position.X, d.Position.Z);
                    if (IsMain(d.IconId)) _story.Add(at);
                    if (free && IsMain(d.IconId)) _quests.Add((d.IconId, at)); else _rest.Add((d.IconId, at));
                }
            _elsewhere = _quests.Count == 0 && (_active != "" || _goals.Count > 0);
            if (!_elsewhere) return;
            _route = MapRoute.Toward(floor, _goals);
            if (MapRoute.Exits != null) Note($"{_active}: on map {string.Join(", ", _goals)}, from map {floor} by {_route.Count} exit(s)");
        }

        private static string NameOf(ref FFXIVClientStructs.FFXIV.Client.Game.UI.MarkerInfo q)
        {
            fixed (void* p = &q.Label) return Read(p);
        }

        private static string Read(void* p)
        {
            try { return Dalamud.Memory.MemoryHelper.ReadSeString((FFXIVClientStructs.FFXIV.Client.System.String.Utf8String*)p).TextValue.Trim(); } catch { return ""; }
        }

        /// <summary>The active quest: the one highest up in your duty list.</summary>
        private static string Active(GameMap* map)
        {
            var list = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_ToDoList", 1).Address;
            if (list == null) return "";
            var names = new HashSet<string>();
            foreach (ref var q in map->QuestMarkers) if (q.MarkerData.AsSpan().Length > 0) { var s = NameOf(ref q); if (s.Length > 1) names.Add(s); }
            var best = ""; var top = float.MaxValue;
            void Look(AtkResNode* n, int depth)
            {
                if (n == null || depth > 5 || !n->IsVisible()) return;
                if (n->Type == NodeType.Text)
                {
                    if (n->ScreenY >= top) return;
                    var s = Read(&((AtkTextNode*)n)->NodeText);
                    if (s.Length == 0) return;
                    foreach (var name in names) if (s == name || (s.Length < name.Length + 6 && s.Contains(name))) { best = name; top = n->ScreenY; break; }   // (the list can put an icon before it)
                    return;
                }
                if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
                var cm = &((AtkComponentNode*)n)->Component->UldManager;
                for (var j = 0; j < cm->NodeListCount; j++) Look(cm->NodeList[j], depth + 1);
            }
            var m = &list->UldManager;
            for (var i = 0; i < m->NodeListCount; i++) Look(m->NodeList[i], 0);
            Note(best != "" ? $"active quest: {best}" : $"no active quest found among: {string.Join(" | ", names)}");
            return best;
        }

        /// <summary>The active quest's icon, or a way to another area for a quest when that's where it is (icons 070961 and on: a quest with an arrow on it).</summary>
        private bool IsQuest(uint icon)
        {
            if (_elsewhere) return icon is >= 70961 and <= 70999;
            foreach (var q in _quests) if (q.Icon == icon) return true;
            return false;
        }

        /// <summary>
        /// The active quest, when it isn't on the part of the map you can see: a red pointer on the edge, and the game's
        /// own icon for it there goes. One pointer, for the nearest place it wants you. In another area, it's the way there that counts,
        /// if only one is marked.
        /// </summary>
        private void FarQuests(float turn)
        {
            if (!Ringed || _pin is not { } pin || Area is not { } area) { _far = false; return; }
            var root = ((AtkUnitBase*)_addon)->RootNode;
            var shift = root != null ? new Vector2(root->ScreenX - root->X, root->ScreenY - root->Y) + Scr.Off : Vector2.Zero;
            var slack = _far ? -4f : 0f;   // (so one right on the edge doesn't flicker)
            Clamped(turn, pin, shift, area);
            // the game's own signs for quests in other areas never show: there's one red arrow, and when the quest you're on (or, with
            // none in this area, any of them) is that way it stands exactly where the sign was
            var signs = _signs.Count;
            foreach (var (node, _) in _signs) FaintAll((AtkResNode*)node, 0);
            if (_nowhere) { _far = false; return; }
            if (signs > 0 && _quests.Count == 0 && (!_roleplay || _goals.Count > 0))
            {
                var pick = _signs[0].At;
                Vector2? exitAt = null;
                if (_route.Count > 0 && PerStep > 0f)
                {
                    var exit = _route[0];
                    foreach (var e in _route) if (Vector2.Distance(e, _me) < Vector2.Distance(exit, _me)) exit = e;
                    exitAt = pin.At + Turned(exit - _me, turn) * PerStep;
                }
                // by direction as well as place, since the game slides the ones that are too far along its edge
                float Fit(Vector2 at) => exitAt is { } want ? Same(want - pin.At, at - pin.At) ? 0f : Vector2.Distance(want, at) : Vector2.Distance(at, pin.At);
                foreach (var (_, at) in _signs) if (Fit(at) < Fit(pick)) pick = at;
                var d = pick - pin.At;
                _far = Outside(pick + shift, area, -10f * pin.Scale);
                if (d.Length() > 10f) _standTurn = MathF.Atan2(d.X, -d.Y);
                if (_far) Way(pick, pin);
                else { _stand = (pick + shift, _standTurn, 32f * pin.Scale); _shownAt = Environment.TickCount64; }
                return;
            }
            if (_elsewhere && _route.Count > 0 && PerStep > 0f)
            {
                // the exit to take, on every map along the way
                var exit = _route[0];
                foreach (var e in _route) if (Vector2.Distance(e, _me) < Vector2.Distance(exit, _me)) exit = e;
                var to = Turned(exit - _me, turn) * PerStep;
                _far = Outside(pin.At + shift + to, area, slack);
                if (to.Length() > 10f) _standTurn = MathF.Atan2(to.X, -to.Y);
                if (_far) Way(pin.At + to, pin);
                else { _stand = (pin.At + to + shift, _standTurn, 32f * pin.Scale); _shownAt = Environment.TickCount64; }
                // the game's own icon for "a quest is this way" there
                foreach (var (node, at) in _questMarks)
                    if (_far ? Same(to, at - pin.At) && (at - pin.At).Length() > 40f * pin.Scale : Vector2.Distance(at - pin.At, to) < 22f * pin.Scale) FaintAll((AtkResNode*)node, 0);
                return;
            }
            if (_elsewhere)
            {
                if (_questMarks.Count != 1) { _far = false; return; }
                var (node, at) = _questMarks[0]; var d = at - pin.At;
                _far = Outside(at + shift, area, slack);
                foreach (var p in _pointed) _far |= Same(p, d) && d.Length() > p.Length() * 0.7f;
                if (_far) { Way(at, pin); FaintAll((AtkResNode*)node, 0); }
                return;
            }
            if (_quests.Count == 0 || PerStep <= 0f) { _far = false; return; }
            var near = _quests[0].At;
            foreach (var q in _quests) if (Vector2.Distance(q.At, _me) < Vector2.Distance(near, _me)) near = q.At;
            var real = Turned(near - _me, turn) * PerStep;
            _far = Outside(pin.At + shift + real, area, slack);
            if (real.Length() > 10f) _standTurn = MathF.Atan2(real.X, -real.Y);
            // one pointer: the game's own arrow toward it shows as soon as it's past the round map's edge, which the square one reaches beyond
            _ways.Clear();
            // the active quest's icon never shows: the red pointer is on the edge toward it, or stands right where it is
            foreach (var (node, at, icon, _) in _icons)
            {
                var d = at - pin.At;
                var other = false;
                foreach (var q in _rest) other |= q.Icon == icon && Vector2.Distance(Turned(q.At - _me, turn) * PerStep, d) < 10f * pin.Scale;
                var its = false; var there = false;
                foreach (var q in _quests)
                {
                    var spot = Turned(q.At - _me, turn) * PerStep;
                    var close = Vector2.Distance(spot, d) < 12f * pin.Scale;
                    there |= close; its |= close || q.Icon == icon || (Same(spot, d) && d.Length() < spot.Length());
                }
                Note($"quest icon {icon} on the minimap: {(other ? "another quest's, stays" : !its ? "not the active quest's, stays" : there ? "the active quest's, hidden" : "the active quest's, slid in from off the map, hidden")}");
                if (other || !its) continue;
                Faint((AtkResNode*)node);
                if (!_far && there) _stands.Add((at + shift, d.Length() > 10f ? MathF.Atan2(d.X, -d.Y) : _standTurn, 32f * pin.Scale));
            }
            if (_far) Way(pin.At + real, pin);
            else
            {
                if (_stands.Count == 0) _stands.Add((pin.At + real + shift, _standTurn, 32f * pin.Scale));
                _shownAt = Environment.TickCount64;
            }
        }

        /// <summary>
        /// Quest icons the game has slid along the map's edge, for places that aren't on it: those go. One that's really there, close
        /// to the edge, stays.
        /// </summary>
        private void Clamped(float turn, Spot pin, Vector2 shift, (Vector2 Min, Vector2 Max) area)
        {
            if (PerStep <= 0f) return;
            foreach (var (node, at) in _anyMarks)
            {
                if (!Outside(at + shift, area, -16f * pin.Scale)) continue;
                var there = false;
                foreach (var q in _quests) there |= Vector2.Distance(pin.At + Turned(q.At - _me, turn) * PerStep, at) < 8f * pin.Scale;
                foreach (var q in _others) there |= Vector2.Distance(pin.At + Turned(q - _me, turn) * PerStep, at) < 8f * pin.Scale;
                if (!there && Known(at, pin, turn)) FaintAll((AtkResNode*)node, 0);
            }
        }

        /// <summary>It's one of yours, off the map that way. (Quests nobody's given you yet have icons too, and are always where they show.)</summary>
        private bool Known(Vector2 at, Spot pin, float turn)
        {
            foreach (var q in _quests) if (Same(Turned(q.At - _me, turn), at - pin.At)) return true;
            foreach (var q in _others) if (Same(Turned(q - _me, turn), at - pin.At)) return true;
            return false;
        }

        private static bool Same(Vector2 a, Vector2 b) => a.Length() > 6f && b.Length() > 6f && Apart(MathF.Atan2(a.Y, a.X), MathF.Atan2(b.Y, b.X)) < 0.12f;

        /// <summary>Is one of your other quests right where this icon is? Then the icon is that one's.</summary>
        private bool Taken(Vector2 at, float turn)
        {
            foreach (var q in _others) if (Vector2.Distance(Turned(q - _me, turn) * PerStep, at) < 6f) return true;
            return false;
        }

        private bool Outside(Vector2 at, (Vector2 Min, Vector2 Max) area, float slack)
        {
            if (AreaRound) return Vector2.Distance(at, (area.Min + area.Max) / 2f) > (area.Max.X - area.Min.X) / 2f + slack;
            return at.X < area.Min.X - slack || at.Y < area.Min.Y - slack || at.X > area.Max.X + slack || at.Y > area.Max.Y + slack;
        }

        private void FaintAll(AtkResNode* n, int depth)
        {
            if (n == null || depth > 3) return;
            if (n->Type == NodeType.Image) { if (n->IsVisible() && n->Color.A != 0) Faint(n); return; }
            if ((ushort)n->Type < 1000 || ((AtkComponentNode*)n)->Component == null) return;
            var cm = &((AtkComponentNode*)n)->Component->UldManager;
            for (var j = 0; j < cm->NodeListCount; j++) FaintAll(cm->NodeList[j], depth + 1);
        }

        /// <summary>An arrow the marker list doesn't cover: is there a FATE the way it points?</summary>
        private readonly Dictionary<nint, Kind> _toward = new();

        private Kind Toward(Vector2 at, IGameObject me, float turn, Kind before, bool fates)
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
            if (fm != null && fates)
                foreach (var f in fm->Fates.AsSpan())
                    if (f.Value != null) Try(new Vector2(f.Value->Location.X - me.Position.X, f.Value->Location.Z - me.Position.Z), Kind.Fate);
            if (kind == Kind.Fate) return kind;   // a FATE's arrow stays its own, even with the quest the same way
            foreach (var q in _quests) Try(q.At - _me, Kind.Quest);
            if (_quests.Count == 0 && _questMarks.Count == 1) Try(Turned(_questMarks[0].At - pin.At, -turn), Kind.Quest);   // (the way to it, when it's in another area)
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
            Note(line);
        }

        private static void Note(string line)
        {
            if (_logged.Count > 80 || !_logged.Add(line)) return;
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
