using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.Utilities
{
    /// <summary>
    /// Our overlays are drawn on top of the game's own windows, so a right-click menu opened over them ends up underneath.
    /// While such a menu (or a hover tooltip) is open, any overlay that overlaps it is faded right down so it can be read and clicked.
    /// </summary>
    public static unsafe class OverlayYield
    {
        private static readonly string[] Menus =
            { "ContextMenu", "AddonContextMenuTitle", "ContextMenuTitle", "ContextIconMenu", "AddonContextSub", "SelectString", "SelectIconString", "SelectYesno",
              "ActionDetail", "ItemDetail", "Tooltip" };   // hover tooltips for actions, items and buttons

        private const float Faded = 0.12f;
        private static int _frame = -1;
        private static Vector4 _rect;
        private static bool _open;

        /// <summary>Screen rectangle (x1, y1, x2, y2) covering every open menu, refreshed once per frame.</summary>
        private static bool MenuRect(out Vector4 rect)
        {
            var f = ImGui.GetFrameCount();
            if (f != _frame)
            {
                _frame = f; _open = false;
                var r = new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
                foreach (var name in Menus)
                {
                    var u = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(name, 1).Address;
                    if (u == null || !u->IsVisible || u->RootNode == null) continue;
                    var n = u->RootNode; var s = u->Scale;
                    var x1 = n->ScreenX; var y1 = n->ScreenY; var x2 = x1 + n->Width * s; var y2 = y1 + n->Height * s;
                    if (x2 <= x1 || y2 <= y1) continue;
                    r = new Vector4(System.MathF.Min(r.X, x1), System.MathF.Min(r.Y, y1), System.MathF.Max(r.Z, x2), System.MathF.Max(r.W, y2));
                    _open = true;
                }
                _rect = r;
            }
            rect = _rect;
            return _open;
        }

        /// <summary>Fades what was drawn into <paramref name="dl"/> since vertex <paramref name="start"/> if it overlaps an open menu.</summary>
        public static void Apply(ImDrawListPtr dl, int start)
        {
            if (!MenuRect(out var m)) return;
            var v = dl.VtxBuffer.Data; var n = dl.VtxBuffer.Size;
            if (n <= start) return;
            var min = new Vector2(float.MaxValue); var max = new Vector2(float.MinValue);
            for (var i = start; i < n; i++) { min = Vector2.Min(min, v[i].Pos); max = Vector2.Max(max, v[i].Pos); }
            if (max.X < m.X || min.X > m.Z || max.Y < m.Y || min.Y > m.W) return;   // not under the menu
            for (var i = start; i < n; i++)
            {
                var c = v[i].Col;
                var a = (uint)((c >> 24) * Faded);
                v[i].Col = (c & 0x00FFFFFFu) | (a << 24);
            }
        }
    }
}
