using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Holds something that follows a point in the world still on screen. The camera and people's positions are never quite
    /// at rest, and a pixel back and forth every frame looks like shaking. Slow or tiny movement is smoothed a lot, fast movement
    /// hardly at all, so it doesn't trail behind when the camera turns.
    /// </summary>
    public sealed class Steady
    {
        private sealed class Track { public Vector2 At, Speed, Raw; public float X, Y; public double Seen; }
        private readonly Dictionary<ulong, Track> _tracks = new();

        /// <summary>A clock finer than the frame rate (the ordinary tick count only moves every 16 ms).</summary>
        public static double Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        public Vector2 Of(ulong id, Vector2 raw, double nowMs)
        {
            if (_tracks.Count > 60) foreach (var old in _tracks.Where(k => nowMs - k.Value.Seen > 2000).Select(k => k.Key).ToList()) _tracks.Remove(old);
            if (!_tracks.TryGetValue(id, out var t) || nowMs - t.Seen > 300 || Vector2.Distance(raw, t.Raw) > 250f)
            {
                _tracks[id] = new Track { At = raw, Raw = raw, X = MathF.Round(raw.X), Y = MathF.Round(raw.Y), Seen = nowMs };
                return new Vector2(MathF.Round(raw.X), MathF.Round(raw.Y));
            }
            var dt = (float)Math.Clamp((nowMs - t.Seen) / 1000.0, 0.0, 0.1);
            if (dt > 0)
            {
                t.Speed += ((raw - t.Raw) / dt - t.Speed) * Share(2f, dt);
                t.At += (raw - t.At) * new Vector2(Share(1.5f + 0.09f * MathF.Abs(t.Speed.X), dt), Share(1.5f + 0.09f * MathF.Abs(t.Speed.Y), dt));   // across and up/down apart
                t.Raw = raw; t.Seen = nowMs;
            }
            // on whole pixels, and only to the next one when it's clearly there
            if (MathF.Abs(t.At.X - t.X) > 0.9f) t.X = MathF.Round(t.At.X);
            if (MathF.Abs(t.At.Y - t.Y) > 0.9f) t.Y = MathF.Round(t.At.Y);
            return new Vector2(t.X, t.Y);
        }

        private static float Share(float hz, float dt) => 1f - MathF.Exp(-MathF.Tau * hz * dt);
    }
}
