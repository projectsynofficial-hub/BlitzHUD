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
                        SendLine(trimmed);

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

                        // Blitz Chat: long tells go out as several posts.
                        var tellParts = Plugin.Config.SplitLongMessages && MessageSplitter.Bytes(trimmed) > MessageSplitter.MaxBytes
                            ? MessageSplitter.SplitBody(trimmed, MessageSplitter.MaxBytes, Plugin.Config.SplitMarker)
                            : [trimmed];

                        var functions = Plugin.Functions;
                        var contentId = target.ContentId;
                        var name = target.Name;
                        var worldId = (ushort) world.RowId;
                        for (var i = 0; i < tellParts.Count; i++)
                        {
                            var part = tellParts[i];
                            void SendPart()
                            {
                                var tellBytes = Encoding.UTF8.GetBytes(part);
                                AutoTranslate.ReplaceWithPayload(ref tellBytes);
                                functions.Chat.SendTell(reason, contentId, name, worldId, tellBytes, part);
                            }

                            if (i == 0)
                                SendPart();
                            else
                                ChatQueue.Enqueue(SendPart, Plugin.Config.SplitDelayMs);
                        }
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

            SendLine(trimmed);
        }

        activeTab.CurrentChannel.ResetTempChannel();
        chatInput = string.Empty;
    }

    /// <summary>Blitz Chat: sends a chat line, splitting it into several posts when it is over the game's limit.</summary>
    private void SendLine(string line)
    {
        var parts = Plugin.Config.SplitLongMessages
            ? MessageSplitter.SplitLine(line, Plugin.Config.SplitMarker)
            : null;

        if (parts == null || parts.Count <= 1)
        {
            SendRaw(line);
            return;
        }

        SendRaw(parts[0]);
        foreach (var part in parts.Skip(1))
            ChatQueue.Enqueue(() => SendRaw(part), Plugin.Config.SplitDelayMs);
    }

    private static void SendRaw(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line);
        AutoTranslate.ReplaceWithPayload(ref bytes);
        ChatBox.SendMessageUnsafe(bytes);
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