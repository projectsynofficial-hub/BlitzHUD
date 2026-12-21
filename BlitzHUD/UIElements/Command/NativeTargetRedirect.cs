using Dalamud.Plugin;

namespace KingdomHeartsPlugin.UIElements.Command;

// Redirects the game's two target-cursor UI textures to blank (transparent) ones made for Blitz HUD.
// No permanent collection edits, imports, or modifications to game files.
internal sealed class NativeTargetRedirect : IDisposable
{
    private const string Tag = "BlitzHUD.NativeTargetCursor";
    private const int Priority = 10000;
    private readonly IDalamudPluginInterface pi;
    private readonly Dictionary<string, string> paths;
    private bool applied;
    private bool? lastDesired;
    private long nextAttempt;
    private string? registeredSuffix;
    public string Status { get; private set; } = "Waiting for Penumbra.";

    public NativeTargetRedirect(IDalamudPluginInterface pi, string dir)
    {
        this.pi = pi;
        paths = new()
        {
            ["ui/uld/targetcursor.tex"] = Path.Combine(dir, "NativeTargeting", "targetcursor.tex"),
            ["ui/uld/targetcursor_hr1.tex"] = Path.Combine(dir, "NativeTargeting", "targetcursor_hr1.tex")
        };
    }

    public void Reapply() => nextAttempt = 0;

    // Framework thread, including at the title screen, to register before gameplay UI loads.
    public void Update(bool enabled)
    {
        if (lastDesired != enabled) { lastDesired = enabled; nextAttempt = 0; }
        var now = Environment.TickCount64;
        if (now < nextAttempt) return;
        nextAttempt = now + 3000;
        if (!enabled)
        {
            if (!applied) { Status = "Automatic arrow removal disabled."; return; }
            Remove();
            return;
        }
        if (paths.Values.Any(path => !File.Exists(path)))
        { Status = "Missing NativeTargeting textures. Rebuild Blitz HUD."; return; }
        // The same tag/priority updates the existing temporary mod. Periodic re-registration
        // recovers after Penumbra reloads, without creating duplicate mod entries.
        try
        {
            int result;
            string suffix;
            try
            {
                suffix = ".V5";
                result = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll" + suffix)
                    .InvokeFunc(Tag, paths, string.Empty, Priority);
            }
            catch (Exception)
            {
                suffix = "";
                result = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll" + suffix)
                    .InvokeFunc(Tag, paths, string.Empty, Priority);
            }
            if (result == 0 || result == 1)
            {
                applied = true; registeredSuffix = suffix;
                Status = "Penumbra accepted both native cursor redirects.";
                nextAttempt = now + 30000;
            }
            else Status = $"Penumbra rejected arrow removal (API code {result}).";
        }
        catch (Exception ex)
        { Status = "Waiting for Penumbra IPC: " + ex.Message; }
    }

    private void Remove()
    {
        try
        {
            int result = pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll" + (registeredSuffix ?? ".V5"))
                .InvokeFunc(Tag, Priority);
            if (result == 0 || result == 1)
            { applied = false; Status = "Automatic arrow removal disabled; our redirects removed."; }
            else Status = $"Penumbra could not remove our redirects (API code {result}).";
        }
        catch (Exception ex) { Status = "Could not remove arrow redirect: " + ex.Message; }
    }

    public void Dispose() { if (applied) Remove(); }
}
