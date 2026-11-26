using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlizzChat.Server;

public sealed class TokenService
{
    private readonly byte[] _key;

    public TokenService(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var keyPath = Path.Combine(dataDirectory, "signing.key");
        if (!File.Exists(keyPath))
        {
            var key = RandomNumberGenerator.GetBytes(64);
            try { File.WriteAllBytes(keyPath, key); }
            catch (IOException) when (File.Exists(keyPath)) { }
        }
        _key = File.ReadAllBytes(keyPath);
        if (_key.Length < 32) throw new InvalidOperationException("The signing key is invalid.");
    }

    public string Create(string userId, string username)
    {
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = userId,
            name = username,
            exp = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()
        }));
        var unsigned = header + "." + payload;
        return unsigned + "." + Encode(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(unsigned)));
    }

    public bool TryValidate(string token, out ClaimsPrincipal principal)
    {
        principal = new ClaimsPrincipal();
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3) return false;
            var unsigned = parts[0] + "." + parts[1];
            var expected = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(unsigned));
            var supplied = Decode(parts[2]);
            if (!CryptographicOperations.FixedTimeEquals(expected, supplied)) return false;

            using var payload = JsonDocument.Parse(Decode(parts[1]));
            var root = payload.RootElement;
            var id = root.GetProperty("sub").GetString();
            var name = root.GetProperty("name").GetString();
            var expiry = root.GetProperty("exp").GetInt64();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) ||
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expiry) return false;

            var identity = new ClaimsIdentity("GlizzBearer");
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));
            identity.AddClaim(new Claim(ClaimTypes.Name, name));
            principal = new ClaimsPrincipal(identity);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Decode(string value)
    {
        value = value.Replace('-', '+').Replace('_', '/');
        value += new string('=', (4 - value.Length % 4) % 4);
        return Convert.FromBase64String(value);
    }
}