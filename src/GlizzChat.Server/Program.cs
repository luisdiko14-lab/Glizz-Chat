using GlizzChat.Server;
using System.Security.Claims;

var dataDirectory = Environment.GetEnvironmentVariable("GLIZZ_DATA_PATH");
if (string.IsNullOrWhiteSpace(dataDirectory))
{
    var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    dataDirectory = Path.Combine(root, "GlizzChat", "ServerData");
}
Directory.CreateDirectory(dataDirectory);

var builder = WebApplication.CreateBuilder(args);
var configuredUrls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
builder.WebHost.UseUrls(string.IsNullOrWhiteSpace(configuredUrls) ? "http://127.0.0.1:5080" : configuredUrls);
builder.Services.AddSingleton(new ChatStore(Path.Combine(dataDirectory, "glizz-chat.db")));
builder.Services.AddSingleton(new TokenService(dataDirectory));
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 64 * 1024;
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
});
builder.Services.AddCors(options => options.AddPolicy("desktop", policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
var store = app.Services.GetRequiredService<ChatStore>();
await store.InitializeAsync();
var tokens = app.Services.GetRequiredService<TokenService>();

app.UseCors("desktop");
app.Use(async (context, next) =>
{
    var authorization = context.Request.Headers["Authorization"].ToString();
    var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? authorization[7..].Trim()
        : context.Request.Path.StartsWithSegments("/hub")
            ? context.Request.Query["access_token"].ToString()
            : string.Empty;

    if (!string.IsNullOrWhiteSpace(token) && tokens.TryValidate(token, out var principal))
        context.User = principal;

    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok", app = "Glizz Chat Server" }));

app.MapPost("/api/auth/register", async (RegisterRequest request) =>
{
    var username = (request.Username ?? string.Empty).Trim();
    var email = (request.Email ?? string.Empty).Trim();
    var password = request.Password ?? string.Empty;
    if (username.Length is < 3 or > 24 || username.Any(char.IsControl))
        return Results.BadRequest(new { error = "Username must be 3–24 characters." });
    if (email.Length is < 5 or > 254 || !email.Contains('@'))
        return Results.BadRequest(new { error = "Enter a valid email address." });
    if (password.Length is < 10 or > 128)
        return Results.BadRequest(new { error = "Password must be at least 10 characters." });

    try
    {
        var user = await store.RegisterAsync(username, email, password);
        if (user is null) return Results.Conflict(new { error = "That username or email is already registered." });
        return Results.Ok(new AuthResponse(tokens.Create(user.Id, user.Username), user));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogError(ex, "Account registration failed.");
        return Results.Problem("Could not create your account.");
    }
});

app.MapPost("/api/auth/login", async (LoginRequest request) =>
{
    var user = await store.AuthenticateAsync((request.UsernameOrEmail ?? string.Empty).Trim(), request.Password ?? string.Empty);
    return user is null
        ? Results.Unauthorized()
        : Results.Ok(new AuthResponse(tokens.Create(user.Id, user.Username), user));
});

app.MapGet("/api/auth/me", async (HttpContext context) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    var user = await store.GetUserAsync(userId);
    return user is null ? Results.Unauthorized() : Results.Ok(user);
});

app.MapGet("/api/users/search", async (HttpContext context, string q) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    q = (q ?? string.Empty).Trim();
    return q.Length < 2 ? Results.Ok(Array.Empty<object>()) : Results.Ok(await store.SearchUsersAsync(q, userId));
});

app.MapGet("/api/servers", async (HttpContext context) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetServersAsync(userId));
});

app.MapPost("/api/servers", async (HttpContext context, CreateServerRequest request) =>
{
    var userId = GetUserId(context);
    var name = (request.Name ?? string.Empty).Trim();
    if (userId is null) return Results.Unauthorized();
    if (name.Length is < 2 or > 48) return Results.BadRequest(new { error = "Server name must be 2–48 characters." });
    var id = await store.CreateServerAsync(userId, name);
    return Results.Ok(new { id, inviteCode = id[..12].ToUpperInvariant() });
});

app.MapPost("/api/servers/join", async (HttpContext context, JoinServerRequest request) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    var code = (request.InviteCode ?? string.Empty).Trim();
    if (code.Length < 8 || !await store.JoinServerAsync(userId, code)) return Results.BadRequest(new { error = "That invite code is invalid." });
    return Results.Ok(new { success = true });
});

app.MapGet("/api/servers/{serverId}/members", async (HttpContext context, string serverId) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetMembersAsync(userId, serverId));
});

app.MapPost("/api/servers/{serverId}/members/{memberId}/role", async (HttpContext context, string serverId, string memberId, AssignRoleRequest request) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    var assigned = await store.AssignRoleAsync(userId, serverId, memberId, request.RoleId ?? string.Empty);
    return assigned ? Results.Ok(new { success = true }) : Results.StatusCode(StatusCodes.Status403Forbidden);
});

app.MapGet("/api/servers/{serverId}/channels", async (HttpContext context, string serverId) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetChannelsAsync(userId, serverId));
});

app.MapPost("/api/servers/{serverId}/channels", async (HttpContext context, string serverId, CreateChannelRequest request) =>
{
    var userId = GetUserId(context);
    var name = NormalizeChannelName(request.Name);
    var type = request.Type == "voice" ? "voice" : "text";
    if (userId is null) return Results.Unauthorized();
    if (name.Length is < 2 or > 48) return Results.BadRequest(new { error = "Channel name must be 2–48 characters." });
    var created = await store.CreateChannelAsync(userId, serverId, name, type);
    return created ? Results.Ok(new { success = true }) : Results.StatusCode(StatusCodes.Status403Forbidden);
});

app.MapGet("/api/servers/{serverId}/roles", async (HttpContext context, string serverId) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetRolesAsync(userId, serverId));
});

app.MapPost("/api/servers/{serverId}/roles", async (HttpContext context, string serverId, CreateRoleRequest request) =>
{
    var userId = GetUserId(context);
    var name = (request.Name ?? string.Empty).Trim();
    var color = request.Color is { Length: 7 } && request.Color.StartsWith('#') ? request.Color : "#8b8cff";
    if (userId is null) return Results.Unauthorized();
    if (name.Length is < 2 or > 32) return Results.BadRequest(new { error = "Role name must be 2–32 characters." });
    var created = await store.CreateRoleAsync(userId, serverId, name, request.Permissions, color);
    return created ? Results.Ok(new { success = true }) : Results.StatusCode(StatusCodes.Status403Forbidden);
});

app.MapGet("/api/conversations", async (HttpContext context) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetConversationsAsync(userId));
});

app.MapPost("/api/conversations", async (HttpContext context, CreateConversationRequest request) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    if (request.Usernames is null || request.Usernames.Length > 24)
        return Results.BadRequest(new { error = "Add between one and 24 other people." });
    var id = await store.CreateConversationAsync(userId, request.Name ?? "Group chat", request.Usernames);
    return id is null
        ? Results.BadRequest(new { error = "No matching members were found. Add at least one registered username." })
        : Results.Ok(new { id });
});

app.MapGet("/api/conversations/{conversationId}/members", async (HttpContext context, string conversationId) =>
{
    var userId = GetUserId(context);
    return userId is null ? Results.Unauthorized() : Results.Ok(await store.GetConversationMembersAsync(userId, conversationId));
});

app.MapGet("/api/messages/{targetType}/{targetId}", async (HttpContext context, string targetType, string targetId) =>
{
    var userId = GetUserId(context);
    if (userId is null) return Results.Unauthorized();
    if (targetType is not ("channel" or "conversation")) return Results.BadRequest();
    if (!await store.CanAccessTargetAsync(userId, targetType, targetId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return Results.Ok(await store.GetMessagesAsync(userId, targetType, targetId));
});

app.MapHub<ChatHub>("/hub");
app.Run();

static string? GetUserId(HttpContext context) =>
    context.User.FindFirstValue(ClaimTypes.NameIdentifier);

static string NormalizeChannelName(string? value) =>
    new((value ?? string.Empty).Trim().ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());

public sealed record RegisterRequest(string? Username, string? Email, string? Password);
public sealed record LoginRequest(string? UsernameOrEmail, string? Password);
public sealed record AuthResponse(string Token, UserRecord User);
public sealed record CreateServerRequest(string? Name);
public sealed record CreateChannelRequest(string? Name, string? Type);
public sealed record CreateRoleRequest(string? Name, int Permissions, string? Color);
public sealed record CreateConversationRequest(string? Name, string[]? Usernames);

public sealed record JoinServerRequest(string? InviteCode);
public sealed record AssignRoleRequest(string? RoleId);
