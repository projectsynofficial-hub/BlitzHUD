using System;
using System.Collections.Generic;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// Finds the ground you can walk on in one of the game's painted maps, for the Final Fantasy X look. The painters put
    /// a dark shadow around all of it, crisp on the inside and fading out into the paper on the outside. So: find the
    /// shadow, find where the picture jumps from dark to light, and grow the ground from there while the outside grows
    /// from the shadow, until they meet. Works at half size, which is plenty for flat shapes and four times quicker.
    /// </summary>
    internal static class MapTrace
    {
        /// <summary>
        /// How much of each half-size pixel is ground (0 to 1, soft at the edges), or null when the map isn't painted
        /// like that (region and world maps, some interiors). <paramref name="t"/> is brightness, 0 dark to 1 light;
        /// <paramref name="known"/> is what's already known about this map (see <see cref="MapHints"/>).
        /// </summary>
        public static float[]? Ground(float[] t, int w, int h, byte[]? known = null)
        {
            var n = w * h;
            var g = Blur(t, w, h, 1);
            var dark = new bool[n];
            for (var i = 0; i < n; i++) dark[i] = g[i] < 0.43f;
            var halo = Open(dark, w, h, 2);                      // the shadow: solid dark, not lettering or thin lines
            var pits = (bool[])halo.Clone();                     // (before the small ones go: rocks and pits in the middle of the ground)
            DropSmall(halo, w, h, 250);

            // where it jumps to light within a few pixels of the shadow
            var near = Grow(halo, w, h, 3);
            var low = Min(g, w, h, 2);
            var edge = new bool[n];
            for (var i = 0; i < n; i++) edge[i] = near[i] && !halo[i] && g[i] - low[i] > 0.23f;
            DropSmall(edge, w, h, 36);

            // many maps have a paler shadow than that, all round or in places. What gives it away is its shape: a sudden step
            // down from the ground, then slowly lighter again further out (a drawn line is light on both sides; a dark floor stays dark)
            var pale = new bool[n]; var lit = new bool[n];
            Steps(g, w, h, lit, pale);
            DropSmall(pale, w, h, 150);
            var strong = (bool[])edge.Clone();
            var shade = new bool[n];
            for (var i = 0; i < n; i++) shade[i] = halo[i] || pale[i];

            // (town maps have a dark frame around the paper, some with plain black round that: start inside it)
            var inset = 0;
            while (inset < w * 2 / 5 && Dark(g, w, h, inset + 3) > 0.9f) inset++;
            var framed = inset > 0 || Framed(g, w, h);
            if (framed) inset += (w - 2 * inset) * 4 / 100;

            // the open spaces, away from every shadow. Which are ground and which are paper shows in the edges around them:
            // crisp ones for ground, soft for paper. One with plenty of both has run through a gap in the shadow, so it's cut
            // at its narrow places until the parts agree
            var byPale = Grow(pale, w, h, 3);
            for (var i = 0; i < n; i++) if (lit[i] && byPale[i] && !halo[i] && !pale[i]) edge[i] = true;
            // (scenery and lettering have crisp edges too, but no proper shadow)
            var big = (bool[])pale.Clone(); DropSmall(big, w, h, 700); for (var i = 0; i < n; i++) big[i] |= halo[i];
            var byHalo = Grow(big, w, h, 3);
            foreach (var piece in Pieces(edge, w, h))
            {
                if (piece.Count >= 400) continue;
                var by = 0; foreach (var p in piece) if (byHalo[p]) by++;
                if (piece.Count < 36 || by < piece.Count * 0.4f) foreach (var p in piece) edge[p] = false;
            }
            for (var i = 0; framed && i < n; i++) if (Math.Min(Math.Min(i % w, w - 1 - i % w), Math.Min(i / w, h - 1 - i / w)) <= inset + 10) edge[i] = false;
            if (framed) Title(g, halo, edge, pale, w, h);
            var core = Spaces(shade, halo, edge, w, h, inset, framed || Framed(g, w, h, 0.12f));

            // a map whose shadow has no gaps needs none of that: its paper is simply everything outside the shadow
            var plain = Plain(halo, g, w, h);
            int ran = 0, open = 0; for (var i = 0; i < n; i++) if (core[i] == 2) { open++; if (plain[i]) ran++; }
            var whole = (ran < 0.045f * open || ran < n / 700 || ran > n / 5) && inset < w / 5 && known == null;
            if (whole) { edge = strong; shade = halo; }

            // both sides grow at once, from those and from either side of the edges; steep changes in the picture are slow to cross
            var side = new byte[n];   // 0 nobody's yet, 1 outside, 2 ground
            var paper = new bool[n]; for (var i = 0; i < n; i++) paper[i] = core[i] == 1;
            var byPaper = Grow(paper, w, h, 15);
            for (var i = 0; i < n; i++)
                side[i] = Math.Min(Math.Min(i % w, w - 1 - i % w), Math.Min(i / w, h - 1 - i / w)) <= inset ? (byte)1 : core[i] != 0 ? core[i] : halo[i] ? (byte)1 : edge[i] ? (byte)2 : pale[i] && byPaper[i] ? (byte)1 : (byte)0;
            for (var i = 0; known != null && i < n; i++) if (known[i] != 0) side[i] = known[i];
            if (whole) for (var i = 0; i < n; i++) side[i] = edge[i] && !(framed && i < n / 10) ? (byte)2 : halo[i] || plain[i] ? (byte)1 : (byte)0;
            Compete(side, g, w, h);
            var ground = new bool[n];
            for (var i = 0; i < n; i++) ground[i] = side[i] == 2;

            var far = whole ? plain : Grow(paper, w, h, 5); if (!whole) for (var i = 0; i < n; i++) far[i] &= !ground[i];   // the paper beyond the shadow

            // (a real hole has a shadow just inside its rim)
            if (!whole)
            {
                var byShade = Grow(shade, w, h, 2);
                foreach (var hole in Pieces(Not(ground), w, h))
                {
                    int edgeOf = 0, by = 0; var outer = false;
                    foreach (var p in hole)
                    {
                        int x = p % w, y = p / w; if (x == 0 || y == 0 || x == w - 1 || y == h - 1) { outer = true; break; }
                        if (!ground[p - 1] && !ground[p + 1] && !ground[p - w] && !ground[p + w]) continue;
                        edgeOf++; if (byShade[p]) by++;
                    }
                    if (!outer && by < edgeOf * 0.8f) foreach (var p in hole) ground[p] = true;
                }
            }

            // tidy: specks and the outlines of lettering go, but a thin piece that joins two others (a bridge) stays
            var solid = Open(ground, w, h, 2);
            KeepJoins(ground, solid, w, h);
            solid = Close(solid, w, h, 2);
            Bridges(solid, t, far, w, h);
            DropOdd(solid, shade, edge, w, h, framed ? inset : -1);
            FillHoles(solid, w, h, 40);
            Rest(solid, g, w, h);
            foreach (var pit in Pieces(pits, w, h))
            {
                if (pit.Count < 34 || pit.Count >= 250) continue;
                int left = w, right = 0, top = h, bottom = 0;
                foreach (var p in pit) { left = Math.Min(left, p % w); right = Math.Max(right, p % w); top = Math.Min(top, p / w); bottom = Math.Max(bottom, p / w); }
                // a blob, not lettering that ran together
                int wide = right - left + 1, tall = bottom - top + 1;
                if (pit.Count > wide * tall * 0.55f && wide < tall * 2.5f && tall < wide * 2.5f) foreach (var p in pit) solid[p] = false;
            }

            for (var i = 0; known != null && i < n; i++) if (known[i] != 0) solid[i] = known[i] == 2;
            var count = 0;
            for (var i = 0; i < n; i++) if (solid[i]) count++;
            if (count < 130 || count > n * 0.75f) return null;

            var soft = new float[n];
            for (var i = 0; i < n; i++) soft[i] = solid[i] ? 1f : 0f;
            soft = Blur(Blur(soft, w, h, 1), w, h, 1);
            for (var i = 0; i < n; i++) soft[i] = Math.Clamp((soft[i] - 0.5f) * 2.2f + 0.5f, 0f, 1f);
            return soft;
        }

        /// <summary>
        /// The floor that got away: a room inside its own ring of walkways, or the middle of a wide square. It's as bright as the
        /// ground that was found, joined to it, and there's a shadow round what's left of its edge.
        /// </summary>
        private static void Rest(bool[] ground, float[] g, int w, int h)
        {
            var n = w * h;
            // how bright this map's ground is, away from its edges
            var inner = Shrink(ground, w, h, 3); var shades = new List<float>();
            for (var i = 0; i < n; i++) if (inner[i]) shades.Add(g[i]);
            if (shades.Count < 300) return;
            shades.Sort();
            var least = MathF.Max(0.70f, shades[shades.Count / 4] - 0.10f);

            // only what joins a main piece of it: there are bright rocks out in the water too
            var main = new bool[n]; var all = 0; foreach (var b in ground) if (b) all++;
            foreach (var piece in Pieces(ground, w, h)) if (piece.Count > Math.Min(all / 50, 900)) foreach (var p in piece) main[p] = true;
            var beside = Grow(main, w, h, 2);

            var bright = new bool[n]; for (var i = 0; i < n; i++) bright[i] = g[i] > least && !ground[i];
            var low = Min(g, w, h, 4); var at = new int[n]; var id = 0; var add = new List<int>();
            foreach (var piece in Pieces(bright, w, h))
            {
                id++;
                if (piece.Count < 40 || piece.Count > n * 0.08f) continue;
                int joined = 0, rim = 0, shadow = 0;
                foreach (var p in piece) { at[p] = id; if (beside[p]) joined++; }
                if (joined < 3) continue;
                foreach (var p in piece)
                {
                    int x = p % w, y = p / w;
                    for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        var q = ny * w + nx; if (at[q] == id || at[q] == -id || ground[q]) continue;
                        at[q] = -id; rim++; if (low[q] < least - 0.28f) shadow++;
                    }
                }
                if (rim == 0 || shadow >= rim * (piece.Count < 250 ? 0.8f : 0.5f)) add.AddRange(piece);
            }
            if (add.Count == 0) return;
            foreach (var p in add) ground[p] = true;
            // the seam between the two, and the lettering on it
            var shut = Close(ground, w, h, 1); var by = new bool[n]; foreach (var p in add) by[p] = true; by = Grow(by, w, h, 3);
            for (var i = 0; i < n; i++) if (by[i] && shut[i]) ground[i] = true;
            FillHoles(ground, w, h, 40);
        }

        /// <summary>The two sides of every edge with a soft shadow beyond it.</summary>
        private static void Steps(float[] g, int w, int h, bool[] lit, bool[] pale)
        {
            var o = new int[9];
            for (var d = 0; d < 16; d++)
            {
                var a = d * MathF.PI / 8; float ax = MathF.Cos(a), ay = MathF.Sin(a);
                for (var k = 0; k < 9; k++) o[k] = (int)MathF.Round(ay * k) * w + (int)MathF.Round(ax * k);
                for (var y = 9; y < h - 9; y++)
                    for (var x = 9; x < w - 9; x++)
                    {
                        var p = y * w + x; var top = MathF.Min(g[p], g[p - o[1]]);
                        if (top - g[p + o[3]] < 0.13f) continue;
                        float deep = 9f, high = 0f;
                        for (var k = 2; k <= 6; k++) { var v = g[p + o[k]]; if (v < deep) deep = v; if (v > high) high = v; }
                        if (top - high < 0.10f || g[p + o[8]] - deep < 0.03f) continue;
                        lit[p] = true;
                        for (var k = 3; k <= 6; k++) pale[p + o[k]] = true;
                    }
            }
        }

        // ---------- shapes ----------

        private static float[] Blur(float[] a, int w, int h, int r)
        {
            var b = new float[a.Length]; var c = new float[a.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    float s = 0; for (var k = -r; k <= r; k++) s += a[y * w + Math.Clamp(x + k, 0, w - 1)];
                    b[y * w + x] = s / (2 * r + 1);
                }
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    float s = 0; for (var k = -r; k <= r; k++) s += b[Math.Clamp(y + k, 0, h - 1) * w + x];
                    c[y * w + x] = s / (2 * r + 1);
                }
            return c;
        }

        private static float[] Min(float[] a, int w, int h, int r)
        {
            var b = new float[a.Length]; var c = new float[a.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var s = 9f; for (var k = Math.Max(0, x - r); k <= Math.Min(w - 1, x + r); k++) s = MathF.Min(s, a[y * w + k]);
                    b[y * w + x] = s;
                }
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var s = 9f; for (var k = Math.Max(0, y - r); k <= Math.Min(h - 1, y + r); k++) s = MathF.Min(s, b[k * w + x]);
                    c[y * w + x] = s;
                }
            return c;
        }

        /// <summary>Every pixel within r of a set one (counted with running totals, so a big r costs no more).</summary>
        private static bool[] Grow(bool[] a, int w, int h, int r)
        {
            var b = new bool[a.Length]; var c = new bool[a.Length];
            for (var y = 0; y < h; y++)
            {
                var last = -99999;
                for (var x = 0; x < w; x++) { if (a[y * w + x]) last = x; b[y * w + x] = x - last <= r; }
                last = 99999;
                for (var x = w - 1; x >= 0; x--) { if (a[y * w + x]) last = x; b[y * w + x] |= last - x <= r; }
            }
            for (var x = 0; x < w; x++)
            {
                var last = -99999;
                for (var y = 0; y < h; y++) { if (b[y * w + x]) last = y; c[y * w + x] = y - last <= r; }
                last = 99999;
                for (var y = h - 1; y >= 0; y--) { if (b[y * w + x]) last = y; c[y * w + x] |= last - y <= r; }
            }
            return c;
        }

        private static bool[] Not(bool[] a) { var b = new bool[a.Length]; for (var i = 0; i < a.Length; i++) b[i] = !a[i]; return b; }
        private static bool[] Shrink(bool[] a, int w, int h, int r) => Not(Grow(Not(a), w, h, r));
        private static bool[] Open(bool[] a, int w, int h, int r) => Grow(Shrink(a, w, h, r), w, h, r);
        private static bool[] Close(bool[] a, int w, int h, int r) => Shrink(Grow(a, w, h, r), w, h, r);

        /// <summary>Every joined-up group of set pixels in turn.</summary>
        private static IEnumerable<List<int>> Pieces(bool[] a, int w, int h)
        {
            var seen = new bool[a.Length]; var list = new List<int>();
            for (var s = 0; s < a.Length; s++)
            {
                if (!a[s] || seen[s]) continue;
                list.Clear(); list.Add(s); seen[s] = true;
                for (var i = 0; i < list.Count; i++)
                {
                    int p = list[i], x = p % w, y = p / w;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            var q = ny * w + nx; if (!a[q] || seen[q]) continue;
                            seen[q] = true; list.Add(q);
                        }
                }
                yield return list;
            }
        }

        private static void DropSmall(bool[] a, int w, int h, int least)
        {
            foreach (var piece in Pieces(a, w, h)) if (piece.Count < least) foreach (var p in piece) a[p] = false;
        }

        private static void FillHoles(bool[] a, int w, int h, int most)
        {
            foreach (var hole in Pieces(Not(a), w, h)) if (hole.Count < most) foreach (var p in hole) a[p] = true;
        }

        /// <summary>How much of the ring this far in from the map's border is dark.</summary>
        private static float Dark(float[] g, int w, int h, int at)
        {
            int dark = 0, all = 0;
            void See(int p) { all++; if (g[p] < 0.4f) dark++; }
            for (var x = at; x < w - at; x++) { See(at * w + x); See((h - 1 - at) * w + x); }
            for (var y = at; y < h - at; y++) { See(y * w + at); See(y * w + w - 1 - at); }
            return dark / (float)all;
        }

        private static bool Framed(float[] g, int w, int h, float least = 0.4f)
        {
            var rim = 0; for (var i = 0; i < w; i++) for (var k = 1; k < 6; k++) { if (g[k * w + i] < 0.4f) rim++; if (g[(h - 1 - k) * w + i] < 0.4f) rim++; }
            return rim > w * 10 * least;
        }

        /// <summary>The paper of a map with a solid shadow all round its ground.</summary>
        private static bool[] Plain(bool[] halo, float[] g, int w, int h)
        {
            var framed = Framed(g, w, h);
            var far = Grow(Flood(Grow(halo, w, h, 9), w, h, framed ? w * 7 / 100 : 0), w, h, 5);   // a thick wall, so it can't slip in through a small gap
            if (framed) for (var y = 0; y < h / 10; y++) for (var x = 0; x < w; x++) far[y * w + x] = true;
            return far;
        }

        // where the title banner can be: left, right, top, bottom
        private static readonly float[][] Banners = { new[] { 0.35f, 0.65f, 0f, 0.115f }, new[] { 0.65f, 0.95f, 0.905f, 1f }, new[] { 0.03f, 0.27f, 0f, 0.09f } };

        /// <summary>Takes the title off a town map: the banner with the most black in it.</summary>
        private static void Title(float[] g, bool[] halo, bool[] edge, bool[] pale, int w, int h)
        {
            float[]? best = null; var most = 0.08f;
            foreach (var b in Banners)
            {
                int dark = 0, all = 0;
                for (var y = (int)((b[2] == 0 ? 0.03f : b[2]) * h); y < Math.Min(b[3], 0.97f) * h; y++) for (var x = (int)(b[0] * w); x < b[1] * w; x++) { all++; if (g[y * w + x] < 0.3f) dark++; }
                if (dark <= most * all) continue;
                most = dark / (float)all; best = b;
            }
            if (best == null) return;
            for (var y = (int)(best[2] * h); y < best[3] * h; y++) for (var x = (int)(best[0] * w); x < best[1] * w; x++) { var p = y * w + x; edge[p] = pale[p] = false; halo[p] = true; }
        }

        private static readonly int[] Widths = { 9, 13, 18, 24, 32, 42, 56 };

        /// <summary>The open spaces between the shadows: 1 paper, 2 ground, 0 for what's too near an edge to say.</summary>
        private static byte[] Spaces(bool[] shade, bool[] halo, bool[] edge, int w, int h, int inset, bool town)
        {
            var n = w * h; var kind = new byte[n]; var away = new int[n]; var sort = new byte[n]; var todo = new Queue<int>();
            var crisp = Grow(edge, w, h, 1);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var p = y * w + x; away[p] = -1;
                    var out_ = x <= inset || y <= inset || x >= w - 1 - inset || y >= h - 1 - inset;
                    if (out_) { away[p] = 0; sort[p] = 3; todo.Enqueue(p); }
                    else if (edge[p]) { away[p] = 0; sort[p] = 2; todo.Enqueue(p); }
                    else if (shade[p]) { away[p] = 0; if (!crisp[p]) { sort[p] = 1; todo.Enqueue(p); } }
                }
            // how far from the nearest edge, and which side of it
            while (todo.Count > 0)
            {
                int p = todo.Dequeue(), x = p % w, y = p / w;
                for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    var q = ny * w + nx; if (away[q] >= 0) continue;
                    away[q] = away[p] + 1; sort[q] = sort[p]; todo.Enqueue(q);
                }
            }
            var open = new bool[n]; for (var i = 0; i < n; i++) open[i] = true;
            for (var k = 0; k < Widths.Length; k++)
            {
                var least = Widths[k]; var next = new bool[n]; var more = false;
                for (var i = 0; i < n; i++) open[i] &= away[i] > least;
                foreach (var space in Pieces(open, w, h))
                {
                    int soft = 0, sharp = 0, rim = 0;
                    foreach (var p in space) if (away[p] <= least + 2) { if (sort[p] == 2) sharp++; else { soft++; if (sort[p] == 3) rim++; } }
                    var major = Math.Max(soft, sharp);
                    if (major < (soft + sharp) * 0.85f && k < Widths.Length - 1 && space.Count > 400) { more = true; foreach (var p in space) next[p] = true; continue; }
                    // (touching the map's border counts for a lot, and no ground is most of a town map. A small soft space is as likely
                    // a building or a rock in the ground: left open)
                    var paper = soft + rim * 7 > sharp || town && space.Count > n / 4;
                    if (paper && rim == 0 && space.Count < 1200) continue;
                    foreach (var p in space) kind[p] = paper ? (byte)1 : (byte)2;
                }
                if (!more) break;
                open = next;
            }
            return kind;
        }

        /// <summary>From the map's border, everywhere that can be reached without crossing the wall.</summary>
        private static bool[] Flood(bool[] wall, int w, int h, int inset)
        {
            var got = new bool[wall.Length]; var todo = new Stack<int>();
            void Add(int p) { if (!wall[p] && !got[p]) { got[p] = true; todo.Push(p); } }
            for (var x = inset; x < w - inset; x++) { Add(inset * w + x); Add((h - 1 - inset) * w + x); }
            for (var y = inset; y < h - inset; y++) { Add(y * w + inset); Add(y * w + w - 1 - inset); }
            while (todo.Count > 0)
            {
                int p = todo.Pop(), x = p % w, y = p / w;
                if (x > 0) Add(p - 1); if (x < w - 1) Add(p + 1); if (y > 0) Add(p - w); if (y < h - 1) Add(p + w);
            }
            return got;
        }

        private static void Compete(byte[] side, float[] g, int w, int h)
        {
            var steps = new Queue<int>[64];   // a ring of queues: what's reached after this many steps
            for (var i = 0; i < 64; i++) steps[i] = new Queue<int>();
            for (var i = 0; i < side.Length; i++) if (side[i] != 0) steps[0].Enqueue(i);
            var left = steps[0].Count; var at = 0;
            var owner = new byte[side.Length]; var best = new int[side.Length];
            for (var i = 0; i < side.Length; i++) { best[i] = side[i] != 0 ? 0 : int.MaxValue; owner[i] = side[i]; side[i] = 0; }
            for (; left > 0; at++)
                while (steps[at & 63].Count > 0)
                {
                    var p = steps[at & 63].Dequeue(); left--;
                    if (side[p] != 0) continue;
                    side[p] = owner[p];
                    int x = p % w, y = p / w;
                    void To(int q)
                    {
                        if (side[q] != 0) return;
                        var cost = at + 1 + Math.Min(50, (int)(MathF.Abs(g[q] - g[p]) * 160f));
                        if (cost >= best[q]) return;
                        best[q] = cost; owner[q] = side[p]; steps[cost & 63].Enqueue(q); left++;
                    }
                    if (x > 0) To(p - 1); if (x < w - 1) To(p + 1); if (y > 0) To(p - w); if (y < h - 1) To(p + w);
                }
        }

        /// <summary>Puts back the thin pieces that tidying took off, when they touch what's left in two separate places.</summary>
        private static void KeepJoins(bool[] all, bool[] solid, int w, int h)
        {
            var id = new int[all.Length]; var k = 0;
            foreach (var piece in Pieces(solid, w, h)) { k++; if (piece.Count >= 60) foreach (var p in piece) id[p] = k; }
            var thin = new bool[all.Length];
            for (var i = 0; i < all.Length; i++) thin[i] = all[i] && !solid[i];
            var back = new List<int>();
            foreach (var piece in Pieces(thin, w, h))
            {
                if (piece.Count < 4) continue;
                var touch = new HashSet<int>();
                foreach (var p in piece)
                {
                    int x = p % w, y = p / w;
                    for (var dy = -2; dy <= 2; dy++) for (var dx = -2; dx <= 2; dx++)
                    {
                        int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        if (id[ny * w + nx] is > 0 and var t) touch.Add(t);
                    }
                }
                if (touch.Count >= 2) back.AddRange(piece);
            }
            foreach (var p in back)   // a little wider than it's painted, or it would be a hair on the minimap
                for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = p % w + dx, ny = p / w + dy; if (nx >= 0 && ny >= 0 && nx < w && ny < h) solid[ny * w + nx] = true;
                }
        }

        /// <summary>
        /// Bridges and roads over a gap: narrow strips as bright as a road, with ground at two places well apart. The
        /// light outline around lettering is a hair thinner than any of them.
        /// </summary>
        private static void Bridges(bool[] solid, float[] t, bool[] far, int w, int h)
        {
            var bright = new bool[solid.Length];
            for (var i = 0; i < bright.Length; i++) bright[i] = t[i] > 0.62f && !far[i];
            // at least two wide in some direction, all along
            var strip = new bool[solid.Length];
            for (var y = 0; y < h - 1; y++)
                for (var x = 0; x < w - 1; x++)
                {
                    var p = y * w + x;
                    if (bright[p] && bright[p + 1] && bright[p + w] && bright[p + w + 1]) strip[p] = strip[p + 1] = strip[p + w] = strip[p + w + 1] = true;
                }
            strip = Close(strip, w, h, 2);   // (a place name painted across one cuts it in two)
            for (var i = 0; i < strip.Length; i++) strip[i] &= !solid[i];
            var add = new List<int>();
            foreach (var piece in Pieces(strip, w, h))
            {
                if (piece.Count < 14 || piece.Count > 1500) continue;
                int first = -1; var apart = 0f;
                foreach (var p in piece)
                {
                    int x = p % w, y = p / w; var by = false;
                    for (var dy = -3; dy <= 3 && !by; dy++) for (var dx = -3; dx <= 3; dx++)
                    {
                        int nx = x + dx, ny = y + dy; if (nx >= 0 && ny >= 0 && nx < w && ny < h && solid[ny * w + nx]) { by = true; break; }
                    }
                    if (!by) continue;
                    if (first < 0) first = p;
                    apart = MathF.Max(apart, MathF.Abs(x - first % w) + MathF.Abs(y - first / w));
                }
                if (apart >= 9f) add.AddRange(piece);
            }
            foreach (var p in add)
                for (var dy = -2; dy <= 2; dy++) for (var dx = -2; dx <= 2; dx++)
                {
                    int nx = p % w + dx, ny = p / w + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    if (Math.Abs(dx) + Math.Abs(dy) <= 1 || NearBoth(solid, strip, nx, ny, w, h)) solid[ny * w + nx] = true;
                }
        }

        /// <summary>The little gap where a bridge meets the ground.</summary>
        private static bool NearBoth(bool[] ground, bool[] strip, int x, int y, int w, int h)
        {
            bool a = false, b = false;
            for (var dy = -2; dy <= 2; dy++) for (var dx = -2; dx <= 2; dx++)
            {
                int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                a |= ground[ny * w + nx]; b |= strip[ny * w + nx];
            }
            return a && b;
        }

        /// <summary>Ground has the shadow along its edge. The map's title, its frame and bits of paper don't.</summary>
        private static void DropOdd(bool[] a, bool[] halo, bool[] edge, int w, int h, int frame)
        {
            var near = Grow(halo, w, h, 4); var crisp = Grow(edge, w, h, 2);
            foreach (var piece in Pieces(a, w, h))
            {
                int rim = 0, by = 0, sharp = 0, top = h, left = w, right = 0, bottom = 0;
                foreach (var p in piece)
                {
                    int x = p % w, y = p / w; top = Math.Min(top, y); bottom = Math.Max(bottom, y); left = Math.Min(left, x); right = Math.Max(right, x);
                    if (x > 0 && x < w - 1 && y > 0 && y < h - 1 && a[p - 1] && a[p + 1] && a[p - w] && a[p + w]) continue;
                    rim++; if (near[p]) by++; if (crisp[p]) sharp++;
                }
                var title = bottom < h * 0.1f && left > w * 0.25f && right < w * 0.75f;
                if (piece.Count < 60 || by < rim * 0.5f || (piece.Count < 1500 && sharp < rim * 0.7f) || title || left < 8 || top < 8 || right > w - 9 || bottom > h - 9) foreach (var p in piece) a[p] = false;
            }
        }
    }
}
