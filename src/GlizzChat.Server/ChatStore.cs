using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace GlizzChat.Server;

public sealed class ChatStore
{
    private readonly string _connectionString;

    public ChatStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task InitializeAsync()
    {
        await using var db = await OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = """
        PRAGMA journal_mode=WAL;
        PRAGMA foreign_keys=ON;
        CREATE TABLE IF NOT EXISTS Users(
          Id TEXT PRIMARY KEY, Username TEXT NOT NULL COLLATE NOCASE UNIQUE,
          Email TEXT NOT NULL COLLATE NOCASE UNIQUE, PasswordHash TEXT NOT NULL,
          CreatedAt TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS Servers(
          Id TEXT PRIMARY KEY, Name TEXT NOT NULL, OwnerId TEXT NOT NULL, InviteCode TEXT NOT NULL,
          CreatedAt TEXT NOT NULL, FOREIGN KEY(OwnerId) REFERENCES Users(Id)
        );
        CREATE TABLE IF NOT EXISTS Roles(
          Id TEXT PRIMARY KEY, ServerId TEXT NOT NULL, Name TEXT NOT NULL,
          Permissions INTEGER NOT NULL, Color TEXT NOT NULL DEFAULT '#8b8cff',
          FOREIGN KEY(ServerId) REFERENCES Servers(Id) ON DELETE CASCADE,
          UNIQUE(ServerId, Name)
        );
        CREATE TABLE IF NOT EXISTS ServerMembers(
          ServerId TEXT NOT NULL, UserId TEXT NOT NULL, RoleId TEXT NOT NULL,
          PRIMARY KEY(ServerId, UserId),
          FOREIGN KEY(ServerId) REFERENCES Servers(Id) ON DELETE CASCADE,
          FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE CASCADE,
          FOREIGN KEY(RoleId) REFERENCES Roles(Id)
        );
        CREATE TABLE IF NOT EXISTS Channels(
          Id TEXT PRIMARY KEY, ServerId TEXT NOT NULL, Name TEXT NOT NULL,
          Type TEXT NOT NULL DEFAULT 'text', Position INTEGER NOT NULL DEFAULT 0,
          FOREIGN KEY(ServerId) REFERENCES Servers(Id) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS Conversations(
          Id TEXT PRIMARY KEY, Name TEXT NOT NULL, CreatedBy TEXT NOT NULL,
          CreatedAt TEXT NOT NULL, FOREIGN KEY(CreatedBy) REFERENCES Users(Id)
        );
        CREATE TABLE IF NOT EXISTS ConversationMembers(
          ConversationId TEXT NOT NULL, UserId TEXT NOT NULL,
          PRIMARY KEY(ConversationId, UserId),
          FOREIGN KEY(ConversationId) REFERENCES Conversations(Id) ON DELETE CASCADE,
          FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS Messages(
          Id TEXT PRIMARY KEY, TargetType TEXT NOT NULL, TargetId TEXT NOT NULL,
          AuthorId TEXT NOT NULL, AuthorName TEXT NOT NULL, Content TEXT NOT NULL,
          CreatedAt TEXT NOT NULL,
          FOREIGN KEY(AuthorId) REFERENCES Users(Id) ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS IX_Messages_Target ON Messages(TargetType, TargetId, CreatedAt);
        CREATE INDEX IF NOT EXISTS IX_ServerMembers_User ON ServerMembers(UserId);
        CREATE INDEX IF NOT EXISTS IX_ConversationMembers_User ON ConversationMembers(UserId);
        """;
        await command.ExecuteNonQueryAsync();
    }

    public async Task<UserRecord?> RegisterAsync(string username, string email, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA256, 32);
        var passwordHash = Convert.ToBase64String(salt) + "." + Convert.ToBase64String(hash);
        var user = new UserRecord(Guid.NewGuid().ToString("N"), username, email);
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO Users(Id,Username,Email,PasswordHash,CreatedAt) VALUES($id,$name,$email,$hash,$created)";
        cmd.Parameters.AddWithValue("$id", user.Id);
        cmd.Parameters.AddWithValue("$name", username);
        cmd.Parameters.AddWithValue("$email", email);
        cmd.Parameters.AddWithValue("$hash", passwordHash);
        cmd.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
        try { await cmd.ExecuteNonQueryAsync(); }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return null; }
        return user;
    }

    public async Task<UserRecord?> AuthenticateAsync(string usernameOrEmail, string password)
    {
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Username,Email,PasswordHash FROM Users WHERE Username=$value OR Email=$value COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$value", usernameOrEmail);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        var saltAndHash = reader.GetString(3).Split('.');
        if (saltAndHash.Length != 2) return null;
        try
        {
            var salt = Convert.FromBase64String(saltAndHash[0]);
            var expected = Convert.FromBase64String(saltAndHash[1]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA256, expected.Length);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual)) return null;
            return new UserRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }
        catch (FormatException) { return null; }
    }

    public async Task<UserRecord?> GetUserAsync(string id)
    {
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Username,Email FROM Users WHERE Id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? new UserRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    public async Task<IReadOnlyList<object>> SearchUsersAsync(string query, string exceptUserId)
    {
        var results = new List<object>();
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Username FROM Users WHERE Username LIKE $q AND Id<>$me ORDER BY Username LIMIT 20";
        cmd.Parameters.AddWithValue("$q", "%" + query + "%");
        cmd.Parameters.AddWithValue("$me", exceptUserId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            results.Add(new { id = reader.GetString(0), username = reader.GetString(1) });
        return results;
    }

    public async Task<string> CreateServerAsync(string ownerId, string name)
    {
        var id = Guid.NewGuid().ToString("N");
        var ownerRole = Guid.NewGuid().ToString("N");
        var adminRole = Guid.NewGuid().ToString("N");
        var memberRole = Guid.NewGuid().ToString("N");
        await using var db = await OpenAsync();
        await using var tx = db.BeginTransaction();
        var inviteCode = id[..12].ToUpperInvariant();
        await ExecuteInTransaction(db, tx, "INSERT INTO Servers(Id,Name,OwnerId,InviteCode,CreatedAt) VALUES($id,$name,$owner,$invite,$date)",
            ("$id", id), ("$name", name), ("$owner", ownerId), ("$invite", inviteCode), ("$date", DateTimeOffset.UtcNow.ToString("O")));
        await ExecuteInTransaction(db, tx, "INSERT INTO Roles(Id,ServerId,Name,Permissions,Color) VALUES($id,$server,'Owner',15,'#f5c66e'),($admin,$server,'Admin',15,'#a78bfa'),($member,$server,'Member',3,'#8b8cff')",
            ("$id", ownerRole), ("$admin", adminRole), ("$member", memberRole), ("$server", id));
        await ExecuteInTransaction(db, tx, "INSERT INTO ServerMembers(ServerId,UserId,RoleId) VALUES($server,$user,$role)",
            ("$server", id), ("$user", ownerId), ("$role", ownerRole));
        await ExecuteInTransaction(db, tx, "INSERT INTO Channels(Id,ServerId,Name,Type,Position) VALUES($id,$server,'general','text',0),($voice,$server,'Lounge','voice',1)",
            ("$id", Guid.NewGuid().ToString("N")), ("$voice", Guid.NewGuid().ToString("N")), ("$server", id));
        await tx.CommitAsync();
        return id;
    }

    public async Task<bool> JoinServerAsync(string userId, string inviteCode)
    {
        await using var db = await OpenAsync();
        await using var lookup = db.CreateCommand();
        lookup.CommandText = "SELECT Id FROM Servers WHERE InviteCode=$code";
        lookup.Parameters.AddWithValue("$code", inviteCode.Trim().ToUpperInvariant());
        var serverId = await lookup.ExecuteScalarAsync() as string;
        if (serverId is null) return false;
        await using var roleLookup = db.CreateCommand();
        roleLookup.CommandText = "SELECT Id FROM Roles WHERE ServerId=$server AND Name='Member'";
        roleLookup.Parameters.AddWithValue("$server", serverId);
        var roleId = await roleLookup.ExecuteScalarAsync() as string;
        if (roleId is null) return false;
        await using var insert = db.CreateCommand();
        insert.CommandText = "INSERT OR IGNORE INTO ServerMembers(ServerId,UserId,RoleId) VALUES($server,$user,$role)";
        insert.Parameters.AddWithValue("$server", serverId);
        insert.Parameters.AddWithValue("$user", userId);
        insert.Parameters.AddWithValue("$role", roleId);
        await insert.ExecuteNonQueryAsync();
        return true;
    }

    public async Task<IReadOnlyList<object>> GetMembersAsync(string userId, string serverId)
    {
        var items = new List<object>();
        if (!await IsServerMemberAsync(userId, serverId)) return items;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT u.Id,u.Username,r.Name,r.Color FROM ServerMembers m JOIN Users u ON u.Id=m.UserId JOIN Roles r ON r.Id=m.RoleId WHERE m.ServerId=$server ORDER BY u.Username";
        cmd.Parameters.AddWithValue("$server", serverId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new { id = reader.GetString(0), username = reader.GetString(1), role = reader.GetString(2), color = reader.GetString(3) });
        return items;
    }

    public async Task<bool> AssignRoleAsync(string actorId, string serverId, string memberId, string roleId)
    {
        if (!await HasPermissionAsync(actorId, serverId, 8)) return false;
        if (await ScalarAsync("SELECT COUNT(*) FROM Roles WHERE Id=$role AND ServerId=$server", ("$role", roleId), ("$server", serverId)) == 0)
            return false;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE ServerMembers SET RoleId=$role WHERE ServerId=$server AND UserId=$member";
        cmd.Parameters.AddWithValue("$role", roleId);
        cmd.Parameters.AddWithValue("$server", serverId);
        cmd.Parameters.AddWithValue("$member", memberId);
        return await cmd.ExecuteNonQueryAsync() == 1;
    }

    public async Task<IReadOnlyList<object>> GetServersAsync(string userId)
    {
        var items = new List<object>();
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT s.Id,s.Name,s.OwnerId,s.InviteCode FROM Servers s JOIN ServerMembers m ON m.ServerId=s.Id WHERE m.UserId=$user ORDER BY s.Name";
        cmd.Parameters.AddWithValue("$user", userId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new { id = reader.GetString(0), name = reader.GetString(1), ownerId = reader.GetString(2), inviteCode = reader.GetString(3) });
        return items;
    }

    public async Task<IReadOnlyList<object>> GetChannelsAsync(string userId, string serverId)
    {
        var items = new List<object>();
        if (!await HasPermissionAsync(userId, serverId, 1)) return items;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Name,Type,Position FROM Channels WHERE ServerId=$server ORDER BY Position,Name";
        cmd.Parameters.AddWithValue("$server", serverId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new { id = reader.GetString(0), name = reader.GetString(1), type = reader.GetString(2), position = reader.GetInt32(3) });
        return items;
    }

    public async Task<bool> CreateChannelAsync(string userId, string serverId, string name, string type)
    {
        if (!await HasPermissionAsync(userId, serverId, 4)) return false;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO Channels(Id,ServerId,Name,Type,Position) VALUES($id,$server,$name,$type,(SELECT COALESCE(MAX(Position),-1)+1 FROM Channels WHERE ServerId=$server))";
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$server", serverId);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$type", type);
        await cmd.ExecuteNonQueryAsync();
        return true;
    }

    public async Task<IReadOnlyList<object>> GetRolesAsync(string userId, string serverId)
    {
        var items = new List<object>();
        if (!await IsServerMemberAsync(userId, serverId)) return items;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Name,Permissions,Color FROM Roles WHERE ServerId=$server ORDER BY Permissions DESC,Name";
        cmd.Parameters.AddWithValue("$server", serverId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new { id = reader.GetString(0), name = reader.GetString(1), permissions = reader.GetInt32(2), color = reader.GetString(3) });
        return items;
    }

    public async Task<bool> CreateRoleAsync(string userId, string serverId, string name, int permissions, string color)
    {
        if (!await HasPermissionAsync(userId, serverId, 8)) return false;
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO Roles(Id,ServerId,Name,Permissions,Color) VALUES($id,$server,$name,$permissions,$color)";
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$server", serverId);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$permissions", permissions & 15);
        cmd.Parameters.AddWithValue("$color", color);
        try { await cmd.ExecuteNonQueryAsync(); return true; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; }
    }

    public async Task<bool> IsServerMemberAsync(string userId, string serverId) =>
        await ScalarAsync("SELECT COUNT(*) FROM ServerMembers WHERE UserId=$user AND ServerId=$server", ("$user", userId), ("$server", serverId)) > 0;

    public async Task<bool> IsChannelMemberAsync(string userId, string channelId) =>
        await ScalarAsync("SELECT COUNT(*) FROM Channels c JOIN ServerMembers m ON m.ServerId=c.ServerId WHERE c.Id=$channel AND m.UserId=$user",
            ("$channel", channelId), ("$user", userId)) > 0;

    public async Task<bool> HasPermissionAsync(string userId, string serverId, int permission) =>
        (await ScalarAsync("SELECT COALESCE(r.Permissions,0) FROM ServerMembers m JOIN Roles r ON r.Id=m.RoleId WHERE m.UserId=$user AND m.ServerId=$server",
            ("$user", userId), ("$server", serverId)) & permission) == permission;

    public async Task<string?> CreateConversationAsync(string creatorId, string name, IEnumerable<string> usernames)
    {
        var memberIds = new HashSet<string>(StringComparer.Ordinal) { creatorId };
        await using (var db = await OpenAsync())
        {
            foreach (var username in usernames.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await using var find = db.CreateCommand();
                find.CommandText = "SELECT Id FROM Users WHERE Username=$name COLLATE NOCASE";
                find.Parameters.AddWithValue("$name", username.Trim());
                var value = await find.ExecuteScalarAsync();
                if (value is string id) memberIds.Add(id);
            }
            if (memberIds.Count < 2) return null;
            var idConversation = Guid.NewGuid().ToString("N");
            await using var tx = await db.BeginTransactionAsync();
            await ExecuteInTransaction(db, tx, "INSERT INTO Conversations(Id,Name,CreatedBy,CreatedAt) VALUES($id,$name,$creator,$date)",
                ("$id", idConversation), ("$name", string.IsNullOrWhiteSpace(name) ? "Group chat" : name.Trim()), ("$creator", creatorId), ("$date", DateTimeOffset.UtcNow.ToString("O")));
            foreach (var memberId in memberIds)
                await ExecuteInTransaction(db, tx, "INSERT INTO ConversationMembers(ConversationId,UserId) VALUES($conversation,$user)",
                    ("$conversation", idConversation), ("$user", memberId));
            await tx.CommitAsync();
            return idConversation;
        }
    }

    public async Task<IReadOnlyList<object>> GetConversationsAsync(string userId)
    {
        var items = new List<object>();
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
          SELECT c.Id,c.Name,
            (SELECT group_concat(u.Username, ', ') FROM ConversationMembers cm2 JOIN Users u ON u.Id=cm2.UserId WHERE cm2.ConversationId=c.Id AND cm2.UserId<>$user) Members
          FROM Conversations c JOIN ConversationMembers cm ON cm.ConversationId=c.Id
          WHERE cm.UserId=$user ORDER BY c.CreatedAt DESC
          """;
        cmd.Parameters.AddWithValue("$user", userId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new { id = reader.GetString(0), name = reader.GetString(1), members = reader.IsDBNull(2) ? "" : reader.GetString(2) });
        return items;
    }

    public async Task<bool> IsConversationMemberAsync(string userId, string conversationId) =>
        await ScalarAsync("SELECT COUNT(*) FROM ConversationMembers WHERE UserId=$user AND ConversationId=$conversation",
            ("$user", userId), ("$conversation", conversationId)) > 0;

    public async Task<bool> CanAccessTargetAsync(string userId, string targetType, string targetId)
    {
        if (targetType == "channel")
        {
            var serverId = await ScalarStringAsync("SELECT ServerId FROM Channels WHERE Id=$channel", ("$channel", targetId));
            return serverId is not null && await HasPermissionAsync(userId, serverId, 1);
        }
        if (targetType == "conversation") return await IsConversationMemberAsync(userId, targetId);
        return false;
    }

    public async Task<bool> AreConversationPeersAsync(string userA, string userB) =>
        userA != userB && await ScalarAsync(
            "SELECT COUNT(*) FROM ConversationMembers a JOIN ConversationMembers b ON b.ConversationId=a.ConversationId WHERE a.UserId=$a AND b.UserId=$b",
            ("$a", userA), ("$b", userB)) > 0;

    public async Task<ChatMessage?> SaveMessageAsync(string targetType, string targetId, string userId, string username, string content)
    {
        if (!await CanAccessTargetAsync(userId, targetType, targetId)) return null;
        if (targetType == "channel")
        {
            var serverId = await ScalarStringAsync("SELECT ServerId FROM Channels WHERE Id=$channel", ("$channel", targetId));
            if (serverId is null || !await HasPermissionAsync(userId, serverId, 2)) return null;
        }
        var message = new ChatMessage(Guid.NewGuid().ToString("N"), targetType, targetId, userId, username, content, DateTimeOffset.UtcNow);
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO Messages(Id,TargetType,TargetId,AuthorId,AuthorName,Content,CreatedAt) VALUES($id,$type,$target,$user,$name,$content,$date)";
        cmd.Parameters.AddWithValue("$id", message.Id);
        cmd.Parameters.AddWithValue("$type", targetType);
        cmd.Parameters.AddWithValue("$target", targetId);
        cmd.Parameters.AddWithValue("$user", userId);
        cmd.Parameters.AddWithValue("$name", username);
        cmd.Parameters.AddWithValue("$content", content);
        cmd.Parameters.AddWithValue("$date", message.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
        return message;
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string userId, string targetType, string targetId)
    {
        if (!await CanAccessTargetAsync(userId, targetType, targetId)) return Array.Empty<ChatMessage>();
        var items = new List<ChatMessage>();
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
          SELECT Id,TargetType,TargetId,AuthorId,AuthorName,Content,CreatedAt FROM
            (SELECT * FROM Messages WHERE TargetType=$type AND TargetId=$target)
          ORDER BY CreatedAt DESC LIMIT 100
          """;
        cmd.Parameters.AddWithValue("$type", targetType);
        cmd.Parameters.AddWithValue("$target", targetId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(new ChatMessage(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6))));
        items.Reverse();
        return items;
    }

    public async Task<IReadOnlyList<object>> GetConversationMembersAsync(string userId, string conversationId)
    {
        if (!await IsConversationMemberAsync(userId, conversationId)) return Array.Empty<object>();
        var items = new List<object>();
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT u.Id,u.Username FROM ConversationMembers cm JOIN Users u ON u.Id=cm.UserId WHERE cm.ConversationId=$id AND cm.UserId<>$user";
        cmd.Parameters.AddWithValue("$id", conversationId);
        cmd.Parameters.AddWithValue("$user", userId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) items.Add(new { id = reader.GetString(0), username = reader.GetString(1) });
        return items;
    }

    private async Task<string?> ScalarStringAsync(string sql, params (string Name, object Value)[] values)
    {
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var item in values) cmd.Parameters.AddWithValue(item.Name, item.Value);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToString(result);
    }

    private async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] values)
    {
        await using var db = await OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var item in values) cmd.Parameters.AddWithValue(item.Name, item.Value);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? 0 : Convert.ToInt64(result);
    }

    private static async Task ExecuteInTransaction(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] values)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var item in values) cmd.Parameters.AddWithValue(item.Name, item.Value);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed record UserRecord(string Id, string Username, string Email);
public sealed record ChatMessage(string Id, string TargetType, string TargetId, string AuthorId,
    string AuthorName, string Content, DateTimeOffset CreatedAt);