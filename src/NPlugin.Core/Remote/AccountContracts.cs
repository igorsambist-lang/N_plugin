using System;
using System.IO;

namespace NPlugin.Core.Remote;

public sealed class UserProfile
{
    public string Id { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public bool IsVerified { get; set; }
    public string Status { get; set; } = "";
    public string AvatarUrl { get; set; } = "";

    public string FullName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DisplayName))
                return DisplayName.Trim();
            var name = (FirstName + " " + LastName).Trim();
            return name.Length > 0 ? name : (Email.Length > 0 ? Email : Id);
        }
    }

    public string Initials
    {
        get
        {
            var f = FirstName.Trim();
            var l = LastName.Trim();
            if (f.Length > 0 || l.Length > 0)
                return (f.Length > 0 ? f.Substring(0, 1) : "") + (l.Length > 0 ? l.Substring(0, 1) : "");
            return Email.Length > 0 ? Email.Substring(0, 1).ToUpperInvariant() : "N";
        }
    }
}

public sealed class AccountSession
{
    public const string DefaultApiBaseUrl = "https://nbim.pro";

    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;
    public string AuthKind { get; set; } = "Pkce";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string SessionCookie { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public UserProfile Profile { get; set; } = new UserProfile();
}

public sealed class AccountSessionStore
{
    private readonly string _path;

    public static AccountSessionStore Default { get; } = new AccountSessionStore(
        Path.Combine(Paths.BaseDir, "remote", "account.dat"));

    public AccountSessionStore(string path)
    {
        _path = path;
    }

    public AccountSession Load()
    {
        try
        {
            if (!File.Exists(_path))
                return null;
            return Json.Deserialize<AccountSession>(Dpapi.UnprotectToString(File.ReadAllBytes(_path)));
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot load account session: " + ex.Message);
            return null;
        }
    }

    public void Save(AccountSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var bytes = Dpapi.Protect(Json.Serialize(session));
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        if (File.Exists(_path))
            File.Delete(_path);
        File.Move(temp, _path);
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); }
        catch (Exception ex) { Log.Warn("Cannot clear account session: " + ex.Message); }
    }
}
