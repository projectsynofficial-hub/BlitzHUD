using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KingdomHeartsPlugin.Configuration;

namespace KingdomHeartsPlugin.UIElements.Map
{
    /// <summary>
    /// Drag the minimap's corner to make it bigger or smaller. A small grip sits on the corner away from the
    /// screen edge the minimap is near (bottom-left for a minimap on the right), and that far edge stays put
    /// while it grows. The size is remembered; double-click the grip to go back to the HUD Layout size.
    /// </summary>
    public sealed unsafe class MinimapResize
    {
        private bool _dragging;
        private float _startScale;
        private Vector2 _startMouse;
        private float _startW;
        private float _anchorX;          // the edge that stays put (screen x)
        private bool _anchorRight;

        private static Settings Cfg => KingdomHeartsPlugin.Ui.Configuration;

        public void Draw()
        {
            if (KingdomHeartsPlugin.Gui.GameUiHidden) return;
            var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName("_NaviMap", 1).Address;
            if (a == null || !a->IsVisible || a->RootNode == null) return;

            // keep the chosen size (the game puts the HUD Layout size back after loading screens)
            if (!_dragging && Cfg.MinimapScale > 0 && MathF.Abs(a->Scale - Cfg.MinimapScale) > 0.001f) Apply(a, Cfg.MinimapScale, Right(a), RightEdge(a));

            var s = a->Scale;
            var min = new Vector2(a->X, a->Y) + Utilities.Scr.Off;
            var size = new Vector2(a->RootNode->Width * s, a->RootNode->Height * s);
            var right = _dragging ? _anchorRight : Right(a);
            var g = 26f;
            // the grip sits on the corner of the square frame you see (the game's minimap window is wider than it)
            var fresh = Environment.TickCount64 - MatchClock.FrameAt < 250;
            var fMin = fresh ? MatchClock.FrameMin : min;
            var fMax = fresh ? MatchClock.FrameMax : min + size;
            var gp = right ? new Vector2(fMin.X - g * 0.5f, fMax.Y - g * 0.5f) : new Vector2(fMax.X - g * 0.5f, fMax.Y - g * 0.5f);

            ImGui.SetNextWindowPos(gp);
            ImGui.SetNextWindowSize(new Vector2(g, g));
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
                                           ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            if (ImGui.Begin("##BlitzMinimapGrip", flags))
            {
                ImGui.SetCursorPos(Vector2.Zero);
                ImGui.InvisibleButton("##grip", new Vector2(g, g));
                var hov = ImGui.IsItemHovered();
                if (ImGui.IsItemActivated())
                {
                    _dragging = true; _startScale = s; _startMouse = ImGui.GetMousePos(); _startW = size.X;
                    _anchorRight = right; _anchorX = (right ? min.X + size.X : min.X) - Utilities.Scr.Off.X;
                }
                if (hov && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                {
                    _dragging = false;
                    Cfg.MinimapScale = 0;
                    var keep = RightEdge(a); var wasRight = Right(a);
                    a->SetScaleToHudLayoutScale();
                    if (wasRight) a->SetPosition((short)(keep - a->RootNode->Width * a->Scale), a->Y);
                }
                if (_dragging)
                {
                    if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        var d = ImGui.GetMousePos() - _startMouse;
                        var grow = (_anchorRight ? -d.X : d.X) + d.Y;   // drag out and down to grow
                        var ns = Math.Clamp(_startScale * (1f + grow / MathF.Max(60f, _startW)), 0.6f, 3f);
                        Apply(a, ns, _anchorRight, _anchorX);
                    }
                    else { _dragging = false; Cfg.MinimapScale = a->Scale; }
                }
                if (hov || _dragging)
                {
                    ImGui.SetTooltip("Drag to resize the minimap. Double-click for the HUD Layout size.");
                    ImGui.SetMouseCursor(_anchorRight || right ? ImGuiMouseCursor.ResizeNesw : ImGuiMouseCursor.ResizeNwse);
                }
                // the grip: three short diagonal lines in the corner, only while the mouse is over the minimap
                var m = ImGui.GetMousePos();
                var overMap = m.X >= fMin.X - g && m.X <= fMax.X + g && m.Y >= fMin.Y - g && m.Y <= fMax.Y + g;
                if (!(overMap || hov || _dragging)) { ImGui.End(); ImGui.PopStyleVar(); return; }
                var dl = ImGui.GetForegroundDrawList();
                var col = ImGui.GetColorU32(hov || _dragging ? new Vector4(1f, 0.82f, 0.25f, 1f) : new Vector4(0.55f, 0.88f, 1f, 0.85f));
                for (var i = 1; i <= 3; i++)
                {
                    var o = i * 5f;
                    if (right) dl.AddLine(new Vector2(gp.X + 3, gp.Y + g - 3 - o), new Vector2(gp.X + 3 + o, gp.Y + g - 3), col, 1.6f);
                    else dl.AddLine(new Vector2(gp.X + g - 3, gp.Y + g - 3 - o), new Vector2(gp.X + g - 3 - o, gp.Y + g - 3), col, 1.6f);
                }
            }
            ImGui.End();
            ImGui.PopStyleVar();
        }

        private static bool Right(AtkUnitBase* a) => a->X + a->RootNode->Width * a->Scale / 2f > ImGui.GetIO().DisplaySize.X / 2f;
        private static float RightEdge(AtkUnitBase* a) => a->X + a->RootNode->Width * a->Scale;

        private static void Apply(AtkUnitBase* a, float scale, bool anchorRight, float anchorX)
        {
            a->SetScale(scale, true);
            if (anchorRight) a->SetPosition((short)(anchorX - a->RootNode->Width * scale), a->Y);
        }
    }
}
