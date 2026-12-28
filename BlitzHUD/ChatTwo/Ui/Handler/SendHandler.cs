using System.Text;
using ChatTwo.Code;
using ChatTwo.GameFunctions;
using ChatTwo.GameFunctions.Types;
using ChatTwo.Util;

namespace ChatTwo.Ui.Handler;

public class SendHandler
{
    private readonly Plugin Plugin;

    public List<string> InputBacklog = [];
    public int InputBacklogIdx = -1;

    private string Message = string.Empty;
    private bool TellSpecialUnused;

    public SendHandler(Plugin plugin)
    {
        Plugin = plugin;
    }

    public void SendWithoutContext(string message)
    {
        Message = message;
        SendChatBox(Plugin.CurrentTab, ref Message, ref TellSpecialUnused);
    }

    public void SendChatBox(Tab activeTab, ref string chatInput, ref bool tellSpecial)
    {
        if (!string.IsNullOrWhiteSpace(chatInput))
        {
            var trimmed = chatInput.Trim();
            AddBacklog(trimmed);
            InputBacklogIdx = -1;

            if (HasTranslationCommand(trimmed))
            {
                activeTab.CurrentChannel.ResetTempChannel();
                chatInput = string.Empty;
                return;
            }

            if (tellSpecial)
            {
                var tellBytes = Encoding.UTF8.GetBytes(trimmed);
                AutoTranslate.ReplaceWithPayload(ref tellBytes);
                if (TooLong(tellBytes))
                    return;

                Plugin.Functions.Chat.SendTellUsingCommandInner(tellBytes);
                tellSpecial = false;

                activeTab.CurrentChannel.ResetTempChannel();
                chatInput = string.Empty;
                return;
            }

            if (!trimmed.StartsWith('/'))
            {
                var target = activeTab.TellTarget.IsSet() ? activeTab.TellTarget : activeTab.CurrentChannel.TempTellTarget ?? activeTab.CurrentChannel.TellTarget;
                if (target != null)
                {
                    // ContentId 0 is a case where we can't directly send messages, so we send a /tell formatted message and let the game handle it
                    if (target.ContentId == 0)
                    {
                        trimmed = $"/tell {target.ToTargetString()} {trimmed}";
                        if (!SendLine(trimmed))
                            return;

                        activeTab.CurrentChannel.ResetTempChannel();
                        chatInput = string.Empty;
                        return;
                    }

                    var reason = target.Reason;
                    var world = Sheets.WorldSheet.GetRow(target.World);
                    if (world is { IsPublic: true })
                    {
                        if (reason == TellReason.Reply && GameFunctions.GameFunctions.GetFriends().Any(friend => friend.ContentId == target.ContentId))
                            reason = TellReason.Friend;

                        var tellBytes = Encoding.UTF8.GetBytes(trimmed);
                        AutoTranslate.ReplaceWithPayload(ref tellBytes);
                        if (TooLong(tellBytes))
                            return;

                        Plugin.Functions.Chat.SendTell(reason, target.ContentId, target.Name, (ushort) world.RowId, tellBytes, trimmed);
                    }

                    activeTab.CurrentChannel.ResetTempChannel();
                    chatInput = string.Empty;
                    return;
                }

                if (activeTab.CurrentChannel.UseTempChannel)
                    trimmed = $"{activeTab.CurrentChannel.TempChannel.Prefix()} {trimmed}";
                else
                    trimmed = $"{activeTab.CurrentChannel.Channel.Prefix()} {trimmed}";
            }

            if (!SendLine(trimmed))
                return;
        }

        activeTab.CurrentChannel.ResetTempChannel();
        chatInput = string.Empty;
    }

    /// <summary>What a message would be sent as, with its channel in front.</summary>
    public static string FullLine(Tab activeTab, string text)
    {
        text = text.Trim();
        if (text.StartsWith('/'))
            return text;

        var channel = activeTab.CurrentChannel;
        if (activeTab.TellTarget.IsSet() || channel.TempTellTarget != null || channel.TellTarget != null)
            return text;    // a tell, which has room for 500 without the name

        return $"{(channel.UseTempChannel ? channel.TempChannel : channel.Channel).Prefix()} {text}";
    }

    /// <summary>
    /// Blitz Chat: sends a chat line. Over the game's limit it goes out as several posts in Party, Free Company and linkshells;
    /// anywhere else nothing's sent (false) and it stays in the box to be shortened.
    /// </summary>
    private bool SendLine(string line)
    {
        var parts = Plugin.Config.SplitLongMessages
            ? MessageSplitter.SplitLine(line, Plugin.Config.SplitMarker)
            : null;

        if (parts == null || parts.Count <= 1)
            return SendRaw(line);

        SendRaw(parts[0]);
        foreach (var part in parts.Skip(1))
            ChatQueue.Enqueue(() => SendRaw(part), Plugin.Config.SplitDelayMs);
        return true;
    }

    private static bool SendRaw(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line);
        AutoTranslate.ReplaceWithPayload(ref bytes);
        if (TooLong(bytes))
            return false;

        ChatBox.SendMessageUnsafe(bytes);
        return true;
    }

    private static bool TooLong(byte[] message)
    {
        if (message.Length <= MessageSplitter.MaxBytes)
            return false;

        Plugin.ChatGui.PrintError("That's too long for one post here. Shorten it a little.");
        return true;
    }

    private bool HasTranslationCommand(string trimmed)
    {
        var messageBytes = Encoding.UTF8.GetBytes(trimmed);
        if (AutoTranslate.StartsWithCommand(ref messageBytes))
        {
            ChatBox.SendMessageUnsafe(messageBytes);
            return true;
        }

        return false;
    }

    public void AddBacklog(string message)
    {
        for (var i = 0; i < InputBacklog.Count; i++)
        {
            if (InputBacklog[i] != message)
                continue;

            InputBacklog.RemoveAt(i);
            break;
        }

        InputBacklog.Add(message);
    }
}