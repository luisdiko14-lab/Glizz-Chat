using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;

namespace GlizzChat.Server;

public sealed class ChatHub(ChatStore store) : Hub
{
    private string UserId => Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new HubException("Sign in before connecting.");
    private string Username => Context.User?.Identity?.Name ?? "User";

    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(UserId));
        await Clients.All.SendAsync("PresenceChanged", new { userId = UserId, username = Username, status = "online" });
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await Clients.All.SendAsync("PresenceChanged", new { userId = UserId, username = Username, status = "offline" });
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinTarget(string targetType, string targetId)
    {
        if (!await store.CanAccessTargetAsync(UserId, targetType, targetId))
            throw new HubException("You do not have access to this conversation.");
        await Groups.AddToGroupAsync(Context.ConnectionId, TargetGroup(targetType, targetId));
    }

    public async Task SendMessage(string targetType, string targetId, string content)
    {
        content = (content ?? string.Empty).Trim();
        if (content.Length == 0 || content.Length > 4000) return;
        var message = await store.SaveMessageAsync(targetType, targetId, UserId, Username, content);
        if (message is null) throw new HubException("You do not have permission to send messages here.");
        await Clients.Group(TargetGroup(targetType, targetId)).SendAsync("ReceiveMessage", message);
    }

    public async Task SendTyping(string targetType, string targetId, bool isTyping)
    {
        if (!await store.CanAccessTargetAsync(UserId, targetType, targetId)) return;
        await Clients.OthersInGroup(TargetGroup(targetType, targetId))
            .SendAsync("TypingChanged", new { userId = UserId, username = Username, isTyping });
    }

    public async Task SetPresence(string status)
    {
        var safeStatus = status is "online" or "idle" or "dnd" ? status : "online";
        await Clients.All.SendAsync("PresenceChanged", new { userId = UserId, username = Username, status = safeStatus });
    }

    public async Task SendCallSignal(string targetUserId, object signal)
    {
        if (!await store.AreConversationPeersAsync(UserId, targetUserId))
            throw new HubException("You can only call someone in a shared direct or group conversation.");
        await Clients.Group(UserGroup(targetUserId)).SendAsync("CallSignal", new
        {
            fromUserId = UserId,
            fromUsername = Username,
            signal
        });
    }

    public async Task JoinVoiceChannel(string channelId)
    {
        if (!await store.CanAccessTargetAsync(UserId, "channel", channelId))
            throw new HubException("You do not have permission to join this voice channel.");
        var group = VoiceGroup(channelId);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        await Clients.OthersInGroup(group).SendAsync("VoicePeerJoined", new { userId = UserId, username = Username });
        await Clients.Caller.SendAsync("VoiceJoined", new { channelId });
    }

    public async Task LeaveVoiceChannel(string channelId)
    {
        var group = VoiceGroup(channelId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
        await Clients.Group(group).SendAsync("VoicePeerLeft", new { userId = UserId });
    }

    public async Task RelayVoiceSignal(string channelId, string targetUserId, object signal)
    {
        if (!await store.CanAccessTargetAsync(UserId, "channel", channelId) ||
            !await store.CanAccessTargetAsync(targetUserId, "channel", channelId)) return;
        await Clients.Group(UserGroup(targetUserId)).SendAsync("VoiceSignal", new
        {
            channelId,
            fromUserId = UserId,
            fromUsername = Username,
            signal
        });
    }

    private static string UserGroup(string id) => "user:" + id;
    private static string VoiceGroup(string id) => "voice:" + id;
    private static string TargetGroup(string type, string id) => type + ":" + id;
}