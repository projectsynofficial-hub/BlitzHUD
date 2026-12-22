using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>
    /// The hotbar lock, on the Playbook's emblem: point at it and a little padlock shows (shut when the bars are locked,
    /// open when they aren't); click and it snaps shut or pops open. It's the game's own Lock Hotbars setting, so it
    /// covers every bar and always shows how things really are.
    /// </summary>
    public sealed class HotbarLock
    {
        private float _show, _open, _vel, _since = 9f, _hold;   // how visible; how open (0 shut, 1 open) and its speed; seconds since a click; how long it stays
        private bool _wasLocked = true, _first = true;

        /// <summary>How much of the emblem shows behind it.</summary>
        public float EmblemAlpha => 1f - .62f * _show;

        private static bool Locked => KingdomHeartsPlugin.Gc.TryGet(Dalamud.Game.Config.UiConfigOption.HotbarLock, out uint v) && v != 0;

        private static uint U(float r, float g, float b, float a) => ImGui.GetColorU32(new Vector4(r, g, b, a));

        public void Draw(ImDrawListPtr dl, Vector2 c, float r)
        {
            var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, .05f);
            bool locked;
            try { locked = Locked; } catch { return; }

            // a small see-through window over the emblem, so the click lands here and not in the game world
            var hov = false;
            ImGui.SetNextWindowPos(c - new Vector2(r + 3));
            ImGui.SetNextWindowSize(new Vector2(r * 2 + 6));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            if (ImGui.Begin("##BlitzHotbarLock", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
                                                 ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove))
            {
                ImGui.SetCursorPos(Vector2.Zero);
                var clicked = ImGui.InvisibleButton("##lock", new Vector2(r * 2 + 6));
                hov = ImGui.IsItemHovered();
                if (hov) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (clicked)
                {
                    try { KingdomHeartsPlugin.Gc.Set(Dalamud.Game.Config.UiConfigOption.HotbarLock, locked ? 0u : 1u); locked = !locked; }
                    catch (Exception e) { KingdomHeartsPlugin.Pl.Error(e, "Hotbar lock"); }
                }
            }
            ImGui.End();
            ImGui.PopStyleVar(2);

            if (_first) { _first = false; _wasLocked = locked; _open = locked ? 0 : 1; }
            if (locked != _wasLocked)   // clicked here, or changed in the game's own settings
            {
                _wasLocked = locked; _since = 0; _hold = 1.1f;
                if (locked) _vel = -5f; else _vel = 7f;
            }
            _since += dt; _hold = MathF.Max(0, _hold - dt);
            var want = hov || _hold > 0 ? 1f : 0f;
            _show += (want - _show) * (1f - MathF.Exp(-(want > _show ? 16f : 7f) * dt));
            if (_show < .01f && want == 0) _show = 0;

            // a spring, so the shackle overshoots a touch and settles
            for (var i = 0; i < 4; i++)
            {
                var h = dt / 4f;
                _vel += ((locked ? 0f : 1f) - _open) * 520f * h - _vel * 20f * h;
                _open += _vel * h;
                if (_open < -.06f) { _open = -.06f; _vel = MathF.Abs(_vel) * .25f; }   // hits the body
            }
            if (_show <= 0) return;
            Padlock(dl, c, r, locked, _open, _show, _since);
        }

        /// <summary>The padlock: silver shackle, rounded body with a keyhole. Gold when shut, sea-blue when open.</summary>
        private static void Padlock(ImDrawListPtr dl, Vector2 c, float r, bool locked, float open, float show, float since)
        {
            var fade = MathF.Exp(-since * 7f);
            var pop = (.72f + .28f * show) * (1f + (since < .6f ? .16f * fade * MathF.Sin(since * 26f) : 0f));
            var u = r * 1.08f * pop;
            var tilt = locked ? 0f : .20f * fade * MathF.Sin(since * 34f);                         // a happy wiggle as it opens
            var drop = locked ? .16f * MathF.Exp(-since * 11f) * MathF.Sin(MathF.Min(since * 22f, MathF.PI)) : 0f;   // a little thud as it shuts
            var (sn, cs) = MathF.SinCos(tilt);
            Vector2 P(float x, float y) { y += drop; return c + new Vector2(x * cs - y * sn, x * sn + y * cs) * u; }
            var a = show;

            // shackle: legs and an arch, lifted and swung on its left leg as it opens
            var lift = -.24f * open; var swing = -.42f * Math.Max(0, open);
            var (ss, sc) = MathF.SinCos(swing);
            Vector2 S(float x, float y) { var dx = x + .30f; var dy = y - .10f; return P(-.30f + dx * sc - dy * ss, .10f + dx * ss + dy * sc + lift); }
            void Arch(float t, uint col)
            {
                dl.PathLineTo(S(-.30f, .10f));
                for (var i = 0; i <= 14; i++) { var g = MathF.PI + MathF.PI * i / 14f; dl.PathLineTo(S(MathF.Cos(g) * .30f, -.26f + MathF.Sin(g) * .30f)); }
                dl.PathLineTo(S(.30f, open > .3f ? -.08f : .10f));
                dl.PathStroke(col, ImDrawFlags.None, t * u);
            }
            Arch(.30f, U(.02f, .05f, .14f, a));
            Arch(.17f, U(.72f, .80f, .90f, a));
            Arch(.06f, U(1f, 1f, 1f, a * .9f));

            // body: outline, two tones, shine
            void Body(float g, uint col, float y0 = -.04f, float y1 = .78f, float w = .54f)
            {
                var k = .15f;
                foreach (var (sx, sy, start) in new[] { (1f, -1f, -.5f), (1f, 1f, 0f), (-1f, 1f, .5f), (-1f, -1f, 1f) })
                    for (var i = 0; i <= 5; i++)
                    {
                        var g2 = (start + i / 10f) * MathF.PI;
                        dl.PathLineTo(P(sx * (w - k) + MathF.Cos(g2) * (k + g), (sy < 0 ? y0 + k : y1 - k) + MathF.Sin(g2) * (k + g)));
                    }
                dl.PathFillConvex(col);
            }
            Body(.075f, U(.02f, .05f, .14f, a));
            if (locked) { Body(0, U(.86f, .56f, .12f, a)); Body(0, U(1f, .80f, .28f, a), -.04f, .46f); }
            else { Body(0, U(.08f, .46f, .78f, a)); Body(0, U(.30f, .78f, .98f, a), -.04f, .46f); }
            dl.AddLine(P(-.36f, .06f), P(.28f, .06f), U(1f, 1f, 1f, .75f * a), .07f * u);
            dl.AddCircleFilled(P(0, .30f), .125f * u, U(.05f, .07f, .16f, a), 14);
            dl.AddQuadFilled(P(-.055f, .32f), P(.055f, .32f), P(.085f, .56f), P(-.085f, .56f), U(.05f, .07f, .16f, a));

            // sparks as it clicks shut, a ripple as it opens
            if (since < .45f)
            {
                var t = since / .45f; var e = 1f - (1f - t) * (1f - t);
                if (locked)
                    for (var i = 0; i < 7; i++)
                    {
                        var g = i * MathF.Tau / 7f - .4f; var d = new Vector2(MathF.Cos(g), MathF.Sin(g));
                        dl.AddLine(c + d * r * (.95f + .55f * e), c + d * r * (1.10f + .75f * e), U(1f, .88f, .45f, (1f - t) * a), MathF.Max(1.2f, .10f * r));
                    }
                else dl.AddCircle(c, r * (.9f + .8f * e), U(.55f, .95f, 1f, (1f - t) * .9f * a), 28, MathF.Max(1.2f, .10f * r * (1f - t)));
            }
        }
    }
}
