using ChatTwo.Code;
using Dalamud.Plugin.Ipc;

namespace ChatTwo.Ipc;

using ChatInputState = (bool InputVisible, bool InputFocused, bool HasText, bool IsTyping, int TextLength, ChatType ChannelType);

public sealed class TypingIpc : IDisposable
{
    private Plugin Plugin { get; }

    private ICallGateProvider<ChatInputState> StateQueryGate { get; }
    private ICallGateProvider<ChatInputState, object?> StateChangedGate { get; }

    private ChatInputState LastState;
    private bool HasState;

    public TypingIpc(Plugin plugin)
    {
        Plugin = plugin;

        StateQueryGate = Plugin.Interface.GetIpcProvider<ChatInputState>("ChatTwo.GetChatInputState");
        StateChangedGate = Plugin.Interface.GetIpcProvider<ChatInputState, object?>("ChatTwo.ChatInputStateChanged");

        StateQueryGate.RegisterFunc(GetState);
    }

    private ChatInputState BuildState()
    {
        var log = Plugin.ChatLog;

        var usedChannel = Plugin.CurrentTab.CurrentChannel;
        var inputChannel = usedChannel.UseTempChannel ? usedChannel.TempChannel : usedChannel.Channel;
        var channelType = inputChannel.ToChatType();

        return (InputVisible: !log.IsHidden,
            log.InputHandler.InputFocused,
            HasText: log.InputHandler.ChatInput.Length > 0,
            IsTyping: log.InputHandler is { InputFocused: true, ChatInput.Length: > 0 },
            TextLength: log.InputHandler.ChatInput.Length,
            ChannelType: channelType);
    }

    private ChatInputState GetState()
        => BuildState();

    public void Update()
    {
        var state = BuildState();
        global::KingdomHeartsPlugin.Utilities.TypingLine.Mine(state.IsTyping ? Where(state.ChannelType) : "");
        if (HasState && state.Equals(LastState))
            return;

        HasState = true;
        LastState = state;
        StateChangedGate.SendMessage(state);
    }

    /// <summary>For "is typing": the channel, and who it's to if it's a tell. Never what's written.</summary>
    private string Where(ChatType channel)
    {
        var text = Plugin.ChatLog.InputHandler.ChatInput.TrimStart();
        if (text.StartsWith('/')) return global::KingdomHeartsPlugin.Utilities.TypingLine.Slash(text);
        var tab = Plugin.CurrentTab;
        var to = tab.TellTarget.IsSet() ? tab.TellTarget : tab.CurrentChannel.TempTellTarget ?? tab.CurrentChannel.TellTarget;
        if (to == null || !to.IsSet()) return channel == ChatType.TellOutgoing ? "" : $"{(int)channel}|";
        return Sheets.WorldSheet.TryGetRow(to.World, out var world) ? $"12|{to.Name}@{world.Name}" : "";
    }

    public void Dispose()
    {
        StateQueryGate.UnregisterFunc();
    }
}
