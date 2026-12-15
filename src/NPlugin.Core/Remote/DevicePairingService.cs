using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.Remote;

public sealed class PkceChallenge
{
    public string CodeVerifier { get; set; } = "";
    public string CodeChallenge { get; set; } = "";
    public string State { get; set; } = "";
}

public sealed class PairingOffer
{
    public string Code { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }

    public string ToQrPayload() =>
        $"nbim://pair?code={Uri.EscapeDataString(Code)}&device={Uri.EscapeDataString(DeviceId)}&machine={Uri.EscapeDataString(MachineName)}";
}

/// <summary>PKCE, одноразовые коды привязки и DPAPI-хранилище учётных данных устройства.</summary>
public sealed class DevicePairingService
{
    private static readonly char[] CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();
    private readonly string _credentialsPath;

    public static DevicePairingService Default { get; } = new DevicePairingService(
        Path.Combine(Paths.BaseDir, "remote", "device.dat"));

    public DevicePairingService(string credentialsPath)
    {
        _credentialsPath = credentialsPath;
    }

    public static PkceChallenge CreatePkce()
    {
        var verifier = Base64UrlEncode(RandomBytes(32));
        using var sha = SHA256.Create();
        var challenge = Base64UrlEncode(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        return new PkceChallenge
        {
            CodeVerifier = verifier,
            CodeChallenge = challenge,
            State = Base64UrlEncode(RandomBytes(16)),
        };
    }

    public PairingOffer CreatePairingOffer(string deviceId, TimeSpan? lifetime = null)
    {
        var code = RandomCode(4) + "-" + RandomCode(4);
        return new PairingOffer
        {
            Code = code,
            DeviceId = deviceId,
            MachineName = Environment.MachineName,
            ExpiresAtUtc = DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromMinutes(5)),
        };
    }

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return bytes;
    }

    private static string RandomCode(int length)
    {
        var bytes = RandomBytes(length);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = CodeAlphabet[bytes[i] % CodeAlphabet.Length];
        return new string(chars);
    }

    public static string BuildBrowserLoginUrl(string apiBaseUrl, string clientId, PkceChallenge pkce, string redirectUri)
    {
        var baseUrl = (apiBaseUrl ?? "").TrimEnd('/');
        return baseUrl + "/auth/native?" +
               "client_id=" + Uri.EscapeDataString(clientId) +
               "&response_type=code" +
               "&code_challenge=" + Uri.EscapeDataString(pkce.CodeChallenge) +
               "&code_challenge_method=S256" +
               "&state=" + Uri.EscapeDataString(pkce.State) +
               "&redirect_uri=" + Uri.EscapeDataString(redirectUri);
    }

    public DeviceCredentials LoadCredentials()
    {
        try
        {
            if (!File.Exists(_credentialsPath))
                return null;
            var json = Dpapi.UnprotectToString(File.ReadAllBytes(_credentialsPath));
            return Json.Deserialize<DeviceCredentials>(json);
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read device credentials: " + ex.Message);
            return null;
        }
    }

    public void SaveCredentials(DeviceCredentials credentials)
    {
        if (credentials == null)
            throw new ArgumentNullException(nameof(credentials));

        Directory.CreateDirectory(Path.GetDirectoryName(_credentialsPath));
        var encrypted = Dpapi.Protect(Json.Serialize(credentials));
        var temp = _credentialsPath + ".tmp";
        File.WriteAllBytes(temp, encrypted);
        if (File.Exists(_credentialsPath))
            File.Delete(_credentialsPath);
        File.Move(temp, _credentialsPath);
    }

    public void RevokeLocal()
    {
        try { if (File.Exists(_credentialsPath)) File.Delete(_credentialsPath); }
        catch (Exception ex) { Log.Warn("Cannot delete device credentials: " + ex.Message); }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
