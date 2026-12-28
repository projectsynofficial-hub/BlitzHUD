using System.Numerics;
using System.Text;
using ChatTwo.Util;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace ChatTwo.Ui;

/// <summary>
/// Somewhere to write a long post. It's laid out as you type into posts that fit, each with its number. A click on the number
/// copies that one; Next puts the next one in the chat box. Nothing's ever sent from here: that's always your own Enter.
/// </summary>
public sealed class ScratchPad : Window, IDisposable
{
    private const string TextId = "##scratch-text";
    private const int Room = 60000;             // bytes: a hundred or so posts

    private sealed class Draft
    {
        public string Text = "";
        public string Prefix = "";
        public string Channel = "";
    }

    private readonly Plugin Plugin;
    private Draft Kept = new();
    private PadText.Page Page = new();
    private string Text = "";
    private string LaidPrefix = "?";
    private float LaidRoom, LaidSize;

    private readonly Dictionary<int, string> Done = [];         // which have been copied or sent, and what they said then
    private (int I, string Line, string? LastSent)? InBox;      // the one Next put in the chat box
    private (int I, long At) Copied = (-1, 0);
    private string? Cleared;                                    // for putting it back
    private string Note = "";
    private long NoteAt;

    private long ChangedAt;                                     // not on disk yet
    private int Cursor, ShowLine = -1;
    private bool Focus, Placed;

    private static string File => Path.Combine(Plugin.Interface.ConfigDirectory.FullName, "scratchpad.json");

    public ScratchPad(Plugin plugin) : base("Scratch Pad##blitz-scratchpad")
    {
        Plugin = plugin;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 170), MaximumSize = new Vector2(2000, 1600) };
        RespectCloseHotkey = false;             // Esc doesn't take it away
        DisableWindowSounds = true;
        Plugin.Commands.Register("/scratchpad", "Opens the Scratch Pad, for writing long posts").Execute += OnCommand;
        try
        {
            if (System.IO.File.Exists(File)) Kept = Newtonsoft.Json.JsonConvert.DeserializeObject<Draft>(System.IO.File.ReadAllText(File)) ?? new Draft();
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Scratch Pad: couldn't read the draft"); }
        Text = Kept.Text;
    }

    public void Dispose()
    {
        Plugin.Commands.Register("/scratchpad").Execute -= OnCommand;
        if (ChangedAt != 0) Save();
    }

    private void OnCommand(string command, string arguments) => Toggle();

    public override void OnOpen() => (Focus, Placed) = (true, false);
    public override void OnClose() { if (ChangedAt != 0) Save(); }

    private void Save()
    {
        ChangedAt = 0;
        try
        {
            Kept.Text = PadText.Plain(Text);
            Plugin.Interface.ConfigDirectory.Create();
            // written beside it first, so stopping halfway can't lose what was there
            System.IO.File.WriteAllText(File + ".new", Newtonsoft.Json.JsonConvert.SerializeObject(Kept));
            System.IO.File.Move(File + ".new", File, true);
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Scratch Pad: couldn't save the draft"); }
    }

    private static float S => ImGuiHelpers.GlobalScale;
    private static uint U(float r, float g, float b, float a) => ImGui.GetColorU32(new Vector4(r, g, b, a));
    private static readonly Vector4 Gold = new(1f, 0.82f, 0.36f, 1f), Pale = new(0.86f, 0.94f, 1f, 1f), Faint = new(0.62f, 0.78f, 0.95f, 0.55f);

    // ---------- the window ----------

    public override void PreDraw()
    {
        if (!Placed)
        {
            // over the chat the first time, as wide as it is; after that it's wherever you leave it
            Placed = true;
            var (at, size) = (Plugin.ChatLog.LastWindowPos, Plugin.ChatLog.LastWindowSize);
            if (size.X > 1)
            {
                var h = Math.Clamp(size.Y * 0.8f, 200 * S, 420 * S);
                var screen = ImGui.GetMainViewport();
                ImGui.SetNextWindowSize(new Vector2(size.X, h), ImGuiCond.FirstUseEver);
                ImGui.SetNextWindowPos(new Vector2(at.X, Math.Max(screen.Pos.Y + 10, at.Y - h - 40 * S)), ImGuiCond.FirstUseEver);
            }
        }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.03f, 0.09f, 0.26f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.94f, 0.97f, 1f, 1f));
        ImGui.PushStyleColor(ImGuiCol.TextSelectedBg, new Vector4(0.36f, 0.3f, 0.95f, 0.6f));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.36f, 0.2f, 0.85f, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.35f, 0.65f, 1f, 0.45f));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(7);
        ImGui.PopStyleVar(3);
    }

    public override void Draw()
    {
        Watch();
        var dl = ImGui.GetWindowDrawList();
        var (min, max) = (ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
        Frame(dl, min, max);

        var from = min + new Vector2(14, 10) * S;
        var right = max.X - 14 * S;
        var h = ImGui.GetTextLineHeight() + 6 * S;

        // along the top: what it is, the channel, and closing it
        dl.AddText(from + new Vector2(0, 3 * S), ImGui.GetColorU32(Gold), "Scratch Pad");
        var x = from.X + ImGui.CalcTextSize("Scratch Pad").X + 18 * S;
        var channel = Kept.Prefix == "" ? "Chat's channel" : Kept.Channel;
        var most = right - 40 * S - x;
        while (channel.Length > 4 && ImGui.CalcTextSize(channel).X + 34 * S > most) channel = channel[..^1];
        if (Plate("##channel", channel, new Vector2(x, from.Y), h, out _, true)) ImGui.OpenPopup("scratch-channel");
        Tip("The channel put in front of each post");
        Channels();
        if (Plate("##close", "", new Vector2(right - 24 * S, from.Y), h, out _, width: 24 * S)) IsOpen = false;
        var (mid, arm) = (new Vector2(right - 12 * S, from.Y + h / 2), 4 * S);
        dl.AddLine(mid - new Vector2(arm), mid + new Vector2(arm), ImGui.GetColorU32(Pale), 1.6f * S);
        dl.AddLine(mid + new Vector2(-arm, arm), mid + new Vector2(arm, -arm), ImGui.GetColorU32(Pale), 1.6f * S);

        // along the bottom: how many, clearing it, and the next one
        var foot = max.Y - 10 * S - h;
        var posts = Page.Posts;
        var next = Next();
        var nx = right;
        if (posts.Count > 0)
        {
            var label = next < 0 ? "All done" : InBox is { } b && b.I == next ? "Press Enter in chat" : posts.Count == 1 ? "Put in chat" : $"Next ({next + 1}/{posts.Count})";
            var w = ImGui.CalcTextSize(label).X + 28 * S;
            nx = right - w;
            if (Plate("##next", label, new Vector2(nx, foot), h, out _, width: w, dim: next < 0) && next >= 0) Put(next);
            Tip(next < 0 ? "Every post has been copied or sent" : "Puts this post in your chat box. Press Enter there to send it");
        }
        var cx = from.X;
        if (Text.Trim() != "")
        {
            if (Plate("##clear", "Clear", new Vector2(cx, foot), h, out var cw)) 
            {
                (Cleared, Text) = (PadText.Plain(Text), "");
                Done.Clear();
                InBox = null;
            }
            cx += cw + 10 * S;
        }
        else if (Cleared != null)
        {
            if (Plate("##undo", "Undo clear", new Vector2(cx, foot), h, out var cw)) (Text, Cleared) = (Cleared, null);
            cx += cw + 10 * S;
        }
        var said = Environment.TickCount64 - NoteAt < 5000 ? Note : posts.Count > 1 ? $"{posts.Count} posts" : "";
        if (said != "" && cx + ImGui.CalcTextSize(said).X < nx - 6 * S) dl.AddText(new Vector2(cx, foot + 3 * S), ImGui.GetColorU32(said == Note ? Gold : Faint), said);

        Body(new Vector2(from.X, from.Y + h + 8 * S), new Vector2(right, foot - 8 * S));

        if (ChangedAt != 0 && Environment.TickCount64 - ChangedAt > 1000) Save();
    }

    /// <summary>The same frame the chat has: deep water, white corners, a royal blue line under it.</summary>
    private static void Frame(ImDrawListPtr dl, Vector2 a, Vector2 b)
    {
        var (i, j) = (a + new Vector2(5) * S, b - new Vector2(5) * S);
        dl.AddRectFilledMultiColor(i, j, U(0.04f, 0.15f, 0.42f, 0.95f), U(0.04f, 0.15f, 0.42f, 0.95f), U(0.01f, 0.04f, 0.17f, 0.97f), U(0.01f, 0.04f, 0.17f, 0.97f));
        dl.AddLine(new Vector2(i.X, j.Y), new Vector2(j.X, j.Y), U(0.13f, 0.27f, 1f, 0.9f), 2 * S);
        var (l, t, c) = (20 * S, 2.5f * S, U(0.88f, 0.95f, 1f, 1f));
        foreach (var (p, dx, dy) in new[] { (a, 1, 1), (new Vector2(b.X, a.Y), -1, 1), (new Vector2(a.X, b.Y), 1, -1), (b, -1, -1) })
        {
            var q = p + new Vector2(dx, dy) * 1.5f * S;
            dl.AddLine(q, q + new Vector2(dx * l, 0), c, t);
            dl.AddLine(q, q + new Vector2(0, dy * l), c, t);
        }
    }

    private static bool Plate(string id, string label, Vector2 at, float h, out float w, bool drops = false, float width = 0, bool dim = false)
    {
        var ts = ImGui.CalcTextSize(label);
        w = width > 0 ? width : ts.X + (drops ? 34 : 20) * S;
        var back = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(at);
        var hit = ImGui.InvisibleButton(id, new Vector2(w, h));
        var hov = !dim && ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        var b = at + new Vector2(w, h);
        dl.AddRectFilledMultiColor(at, b, U(0.2f, 0.16f, 0.72f, dim ? 0.25f : 0.85f), U(0.2f, 0.16f, 0.72f, dim ? 0.25f : 0.85f), U(0.1f, 0.08f, 0.45f, dim ? 0.25f : 0.85f), U(0.1f, 0.08f, 0.45f, dim ? 0.25f : 0.85f));
        dl.AddRect(at, b, hov ? ImGui.GetColorU32(Gold) : U(0.5f, 0.72f, 1f, dim ? 0.2f : 0.55f), 0, ImDrawFlags.None, S);
        dl.AddText(new Vector2(at.X + (drops ? 10 * S : (w - ts.X) / 2), at.Y + (h - ts.Y) / 2), ImGui.GetColorU32(dim ? Faint : hov ? Gold : Pale), label);
        if (drops)
        {
            var c = new Vector2(b.X - 13 * S, at.Y + h / 2);
            dl.AddTriangleFilled(c + new Vector2(-4, -2) * S, c + new Vector2(4, -2) * S, c + new Vector2(0, 3) * S, ImGui.GetColorU32(hov ? Gold : Pale));
        }
        ImGui.SetCursorScreenPos(back);
        return hit;
    }

    private static void Tip(string text) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(text); }

    private void Channels()
    {
        if (!ImGui.BeginPopup("scratch-channel")) return;
        void One(string name, string prefix)
        {
            if (!ImGui.Selectable(name + "##" + prefix, Kept.Prefix == prefix)) return;
            (Kept.Channel, Kept.Prefix) = (name, prefix);
            ChangedAt = Environment.TickCount64;
        }
        One("Chat's channel", "");
        ImGui.Separator();
        foreach (var (name, prefix) in new[] { ("Say", "/s"), ("Emote", "/em"), ("Yell", "/y"), ("Shout", "/sh"), ("Party", "/p"), ("Free Company", "/fc") }) One(name, prefix);
        try
        {
            foreach (var (name, prefix) in Plugin.ChatLog.Shells()) One(name, prefix);
        }
        catch (Exception e) { Plugin.Log.Debug(e, "Scratch Pad: linkshells"); }
        ImGui.EndPopup();
    }

    // ---------- the page ----------

    private void Lay(float room)
    {
        var size = ImGui.CalcTextSize("Mm").X;
        if (Page.Text == Text && LaidPrefix == Kept.Prefix && LaidRoom == room && LaidSize == size) return;
        (LaidPrefix, LaidRoom, LaidSize) = (Kept.Prefix, room, size);
        Page = PadText.Lay(Text, Kept.Prefix, t => ImGui.CalcTextSize(t).X, room);
        if (Page.Text != Text || ChangedAt != 0 || PadText.Plain(Text) != Kept.Text) ChangedAt = Environment.TickCount64;
        Text = Page.Text;
    }

    private unsafe void Body(Vector2 a, Vector2 b)
    {
        if (b.Y - a.Y < 20) return;
        ImGui.SetCursorScreenPos(a);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var open = ImGui.BeginChild("scratch-page", b - a, false, ImGuiWindowFlags.None);
        ImGui.PopStyleVar();
        if (open)
        {
            var gutter = ImGui.CalcTextSize("(88/88)").X + 14 * S;
            var wide = b.X - a.X - 12 * S;                  // clear of the scrollbar
            var pad = new Vector2(10 * S, 5 * S);
            var room = wide - gutter - pad.X * 2 - 2;
            Lay(room);

            var line = ImGui.GetTextLineHeight();
            var o = ImGui.GetCursorScreenPos();
            var lines = Page.Text.AsSpan().Count('\n') + 1;
            var tall = Math.Max(b.Y - a.Y - 2, (lines + 1) * line + pad.Y * 2);
            var dl = ImGui.GetWindowDrawList();
            var next = Next();

            // one box to a post, with just a hair between them
            if (Page.Posts.Count == 0) Box(dl, o, o + new Vector2(wide, line + pad.Y * 2), false, false);
            for (var i = 0; i < Page.Posts.Count; i++)
            {
                var p = Page.Posts[i];
                var top = Page.Text.AsSpan(0, p.Start).Count('\n');
                // down to where the next one starts, so an empty line between them doesn't leave a hole
                var last = i + 1 < Page.Posts.Count ? Page.Text.AsSpan(0, Page.Posts[i + 1].Start).Count('\n') - 1
                    : top + Page.Text.AsSpan(p.Start, p.End - p.Start).TrimEnd('\n').Count('\n');
                var y0 = o.Y + pad.Y + top * line - (i == 0 ? pad.Y : 0) + (i == 0 ? 0 : 1);
                var y1 = o.Y + pad.Y + (last + 1) * line + (i == Page.Posts.Count - 1 ? pad.Y : 0) - 1;
                var done = IsDone(i);
                Box(dl, new Vector2(o.X, y0), new Vector2(o.X + wide, y1), done, i == next && Page.Posts.Count > 1);
                Number(dl, i, new Vector2(o.X + wide - gutter, y0), new Vector2(o.X + wide, y1), line, done);
            }

            ImGui.SetCursorScreenPos(o);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, pad);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
            if (Focus) { ImGui.SetKeyboardFocusHere(); Focus = false; }
            var mine = Text;
            ImGui.InputTextMultiline(TextId, ref Text, Room, new Vector2(wide - gutter, tall), ImGuiInputTextFlags.CallbackAlways | ImGuiInputTextFlags.CallbackCharFilter, Typing);
            // Esc puts a text box back to how it was when you clicked into it. Not this one
            if (Text != mine && ImGui.IsKeyDown(ImGuiKey.Escape)) Text = mine;
            if (Text != mine) Cleared = null;
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
            if (Text == "" && !ImGui.IsItemActive()) dl.AddText(o + pad, ImGui.GetColorU32(Faint), "Write here. Enter starts a new post.");

            // keep what you're typing in sight
            if (ShowLine >= 0)
            {
                var (y, view) = (ShowLine * line, b.Y - a.Y);
                if (y < ImGui.GetScrollY()) ImGui.SetScrollY(y);
                else if (y + line * 2 + pad.Y > ImGui.GetScrollY() + view) ImGui.SetScrollY(y + line * 2 + pad.Y - view);
                ShowLine = -1;
            }
        }
        ImGui.EndChild();
    }

    private static void Box(ImDrawListPtr dl, Vector2 a, Vector2 b, bool done, bool next)
    {
        dl.AddRectFilled(a, b, done ? U(0.02f, 0.05f, 0.14f, 0.7f) : U(0.16f, 0.36f, 0.78f, 0.3f), 3 * S);
        dl.AddRect(a, b, U(0.55f, 0.8f, 1f, done ? 0.08f : 0.2f), 3 * S, ImDrawFlags.None, 1);
        if (next) dl.AddRectFilled(a, new Vector2(a.X + 2.5f * S, b.Y), U(0.55f, 0.92f, 1f, 0.95f));
    }

    /// <summary>The post's number, at its end. All of that side is the button that copies it.</summary>
    private void Number(ImDrawListPtr dl, int i, Vector2 a, Vector2 b, float line, bool done)
    {
        ImGui.SetCursorScreenPos(a);
        if (b.Y - a.Y < 2) return;
        var hit = ImGui.InvisibleButton($"##copy{i}", b - a);
        var hov = ImGui.IsItemHovered();
        if (hit)
        {
            ImGui.SetClipboardText(PadText.Line(Page.Posts, i, Kept.Prefix));
            Done[i] = Page.Posts[i].Body;
            Copied = (i, Environment.TickCount64);
        }
        var just = Copied.I == i && Environment.TickCount64 - Copied.At < 1200;
        var text = just ? "Copied" : hov || Page.Posts.Count == 1 ? "Copy" : $"({i + 1}/{Page.Posts.Count})";
        var ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(b.X - ts.X - 8 * S, Math.Max(a.Y, b.Y - line - 2 * S)), ImGui.GetColorU32(just || hov ? Gold : done ? Faint with { W = 0.35f } : Faint), text);
    }

    private unsafe int Typing(scoped ref ImGuiInputTextCallbackData data)
    {
        if (data.EventFlag == ImGuiInputTextFlags.CallbackCharFilter)
            return data.EventChar == '\n' || Plugin.Functions.Chat.IsCharValid((char) data.EventChar) ? 0 : 1;

        // Enter: an empty line, and a new post after it
        if ((ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)) && data.CursorPos > 0 && data.Buf[data.CursorPos - 1] == '\n' && data.BufTextLen > Encoding.UTF8.GetByteCount(Text))
        {
            var twice = data.CursorPos > 1 && data.Buf[data.CursorPos - 2] == '\n';
            if (data.CursorPos == 1 || twice) data.DeleteChars(data.CursorPos - 1, 1);
            else data.InsertChars(data.CursorPos, "\n");
        }

        var text = Encoding.UTF8.GetString(data.Buf, data.BufTextLen);
        if (text != Page.Text)
        {
            var page = PadText.Lay(text, Kept.Prefix, t => ImGui.CalcTextSize(t).X, LaidRoom);
            if (page.Text != text)
            {
                var bytes = Encoding.UTF8.GetBytes(page.Text);
                if (page.Moved == null && bytes.Length == data.BufTextLen)
                {
                    // only spaces and line ends changed places, so the cursor's still where it was
                    bytes.CopyTo(new Span<byte>(data.Buf, data.BufTextLen));
                    data.BufDirty = 1;
                }
                else
                {
                    var old = Encoding.UTF8.GetBytes(text);
                    int Now(int at)
                    {
                        var c = Math.Min(Encoding.UTF8.GetCharCount(old, 0, Math.Min(at, old.Length)), text.Length);
                        return Encoding.UTF8.GetByteCount(page.Text.AsSpan(0, page.Moved?[c] ?? Math.Min(c, page.Text.Length)));
                    }

                    var (cursor, start, end) = (Now(data.CursorPos), Now(data.SelectionStart), Now(data.SelectionEnd));
                    data.DeleteChars(0, data.BufTextLen);
                    data.InsertChars(0, page.Text);
                    (data.CursorPos, data.SelectionStart, data.SelectionEnd) = (cursor, start, end);
                }
            }
            Page = page;
            (LaidPrefix, ChangedAt) = (Kept.Prefix, Environment.TickCount64);
        }
        if (data.CursorPos != Cursor)
        {
            Cursor = data.CursorPos;
            ShowLine = new ReadOnlySpan<byte>(data.Buf, Math.Min(Cursor, data.BufTextLen)).Count((byte) '\n');
        }
        return 0;
    }

    // ---------- one after another ----------

    private bool IsDone(int i) => Done.TryGetValue(i, out var was) && was == Page.Posts[i].Body;

    private int Next()
    {
        for (var i = 0; i < Page.Posts.Count; i++) if (!IsDone(i)) return i;
        return -1;
    }

    private string? LastSent => Plugin.ChatLog.InputHandler.SendHandler.InputBacklog.LastOrDefault();

    /// <summary>Puts a post in the chat box and goes there. It's only done once you've sent it.</summary>
    private void Put(int i)
    {
        var box = Plugin.ChatLog.InputHandler;
        if (Plugin.CurrentTab.InputDisabled) { Say("You can't type in this chat tab."); return; }
        if (box.ChatInput.Trim() != "" && box.ChatInput != InBox?.Line) { Say("There's something in your chat box already."); return; }
        var line = PadText.Line(Page.Posts, i, Kept.Prefix);
        box.ChatInput = line;
        box.Activate = true;
        ImGui.SetWindowFocus(Plugin.ChatLog.WindowName);
        InBox = (i, line, LastSent);
    }

    /// <summary>Once the chat box is empty again: was it sent, or just wiped?</summary>
    private void Watch()
    {
        if (InBox is not { } b || Plugin.ChatLog.InputHandler.ChatInput.Trim() != "") return;
        if (!ReferenceEquals(LastSent, b.LastSent) && b.I < Page.Posts.Count) Done[b.I] = Page.Posts[b.I].Body;
        InBox = null;
    }

    private void Say(string what) => (Note, NoteAt) = (what, Environment.TickCount64);
}
