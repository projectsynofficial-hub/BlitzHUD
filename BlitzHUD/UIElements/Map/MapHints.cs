using System;
using System.Collections.Generic;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// A few maps are painted in a way no rule reads right: a river drawn like a wall, a room with scenery all round it.
    /// The pictures never change, so for those the outline is simply measured. Corners are x, y on a map 1024 across.
    /// </summary>
    internal static class MapHints
    {
        /// <summary>Only what's inside Keep can be ground, nothing inside Off is, and everything inside Fill is.</summary>
        public sealed record Hint(int[]? Keep, int[][] Off, int[][] Fill);

        private static readonly int[] GobletTown =
        {
            357, 428, 362, 411, 378, 409, 385, 417, 412, 419, 440, 402, 455, 396, 451, 377, 477, 371, 471, 340, 508, 329, 516, 357, 519, 339, 560, 344, 588, 356,
            602, 321, 613, 326, 600, 361, 651, 385, 646, 402, 669, 425, 651, 450, 655, 502, 698, 503, 701, 489, 720, 489, 737, 540, 723, 561, 700, 566, 693, 546, 704, 517,
            656, 517, 656, 545, 634, 552, 620, 546, 612, 571, 643, 589, 646, 605, 616, 626, 600, 650, 560, 666, 524, 680, 520, 658, 463, 656, 463, 671, 496, 671, 506, 690,
            500, 713, 480, 714, 480, 722, 425, 722, 425, 679, 451, 678, 451, 657, 425, 656, 425, 626, 444, 619, 418, 612, 394, 591, 389, 560, 383, 535, 382, 499, 364, 482, 356, 455,
        };
        private static readonly int[] GobletPit = { 372, 432, 420, 428, 440, 446, 456, 461, 474, 478, 478, 496, 393, 497, 373, 470 };
        private static readonly int[][] GobletPlots =
        {
            new[] { 478, 345, 503, 339, 510, 362, 485, 370 }, new[] { 540, 435, 553, 425, 568, 440, 552, 452 }, new[] { 608, 468, 632, 462, 640, 485, 615, 490 },
            new[] { 563, 606, 580, 585, 602, 605, 585, 622 }, new[] { 555, 632, 578, 625, 584, 645, 562, 655 }, new[] { 533, 647, 557, 642, 560, 660, 536, 665 },
            new[] { 462, 622, 482, 620, 482, 640, 462, 640 }, new[] { 428, 680, 476, 680, 476, 718, 430, 718 }, new[] { 500, 562, 525, 562, 525, 590, 500, 590 }, new[] { 478, 686, 498, 686, 498, 706, 478, 706 },
            new[] { 536, 436, 548, 436, 548, 450, 536, 450 }, new[] { 578, 472, 592, 472, 592, 484, 578, 484 },
        };

        private static readonly Dictionary<string, Hint> All = new()
        {
            ["w1h102"] = new(GobletTown, new[] { GobletPit }, GobletPlots),                                        // the Goblet, subdivision
            ["w1h101"] = new(Turn(GobletTown), new[] { Turn(GobletPit), new[] { 624, 402, 648, 402, 648, 427, 624, 427 } },         // the Goblet: the same town a quarter turn round
                [.. Array.ConvertAll(GobletPlots, Turn), new[] { 377, 470, 403, 465, 410, 500, 381, 503 }]),
            ["n4t202"] = new(Round(512, 512, 42), Array.Empty<int[]>(), Array.Empty<int[]>()),                     // Eulmore, the Understory
            ["s1t102"] = new(new[] { 484, 512, 487, 500, 489, 491, 495, 488, 503, 491, 511, 493, 511, 502, 508, 510, 507, 521, 505, 533, 498, 537, 489, 533, 484, 521 },
                Array.Empty<int[]>(), new[] { new[] { 492, 500, 502, 500, 503, 526, 492, 526 } }),                 // Limsa Lominsa, the airship landing
            ["y6t100"] = new(null, new[]                                                                          // Tuliyollal: an arrow, and the river
            {
                new[] { 78, 402, 154, 402, 155, 430, 152, 455, 78, 455 },
                new[] { 681, 171, 960, 173, 960, 452, 773, 452, 771, 419, 750, 429, 735, 437, 712, 438, 702, 429, 708, 410, 722, 400, 746, 394, 743, 380, 733, 364, 715, 366, 700, 393, 685, 399, 667, 388, 680, 360, 685, 320, 677, 290, 681, 250 },
            }, Array.Empty<int[]>()),
            ["k5t100"] = new(null, new[] { new[] { 432, 100, 490, 100, 490, 180, 432, 180 } }, Array.Empty<int[]>()),   // Old Sharlayan: an arrow
        };

        /// <summary>What's known about this map: 1 never ground, 2 always, 0 up to the picture. Null for nearly all of them.</summary>
        public static byte[]? For(string gamePath, int w, int h)
        {
            var name = System.IO.Path.GetFileName(gamePath);
            if (name.Length < 6 || !All.TryGetValue(name[..6], out var hint)) return null;
            var known = new byte[w * h];
            if (hint.Keep != null) { Array.Fill(known, (byte)1); Paint(known, w, h, hint.Keep, 0); }
            foreach (var p in hint.Off) Paint(known, w, h, p, 1);
            foreach (var p in hint.Fill) Paint(known, w, h, p, 2);
            return known;
        }

        private static int[] Turn(int[] p) { var o = new int[p.Length]; for (var i = 0; i < p.Length; i += 2) { o[i] = p[i + 1]; o[i + 1] = 1023 - p[i]; } return o; }

        private static int[] Round(int x, int y, int r)
        {
            var o = new int[64];
            for (var i = 0; i < 32; i++) { var a = i * MathF.PI / 16; o[i * 2] = (int)MathF.Round(x + r * MathF.Cos(a)); o[i * 2 + 1] = (int)MathF.Round(y + r * MathF.Sin(a)); }
            return o;
        }

        private static void Paint(byte[] to, int w, int h, int[] p, byte with)
        {
            var cuts = new List<float>(); var n = p.Length / 2; float sx = w / 1024f, sy = h / 1024f;
            for (var y = 0; y < h; y++)
            {
                cuts.Clear(); var at = (y + 0.5f) / sy;
                for (var i = 0; i < n; i++)
                {
                    int j = (i + 1) % n; float ay = p[i * 2 + 1], by = p[j * 2 + 1];
                    if (ay <= at == by <= at) continue;
                    cuts.Add((p[i * 2] + (at - ay) / (by - ay) * (p[j * 2] - p[i * 2])) * sx);
                }
                cuts.Sort();
                for (var i = 0; i + 1 < cuts.Count; i += 2)
                    for (var x = Math.Max(0, (int)MathF.Round(cuts[i])); x < Math.Min(w, (int)MathF.Round(cuts[i + 1])); x++) to[y * w + x] = with;
            }
        }
    }
}
