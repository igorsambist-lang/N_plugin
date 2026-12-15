using System;
using System.IO;
using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public class AccountSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nplugin_account_tests_" + Guid.NewGuid().ToString("N"));

    public AccountSessionTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void DefaultApiBaseUrl_УказываетНаNbimPro()
    {
        Assert.Equal("https://nbim.pro", AccountSession.DefaultApiBaseUrl);
    }

    [Fact]
    public void Store_СохраняетСессиюВЗашифрованномВидеИВозвращаетТотЖеПрофиль()
    {
        var path = Path.Combine(_dir, "account.dat");
        var store = new AccountSessionStore(path);
        var session = new AccountSession
        {
            ApiBaseUrl = AccountSession.DefaultApiBaseUrl,
            AccessToken = "secret-account-token",
            RefreshToken = "secret-refresh",
            ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            Profile = new UserProfile
            {
                Id = "u-1",
                FirstName = "Игорь",
                LastName = "Самбист",
                Email = "igor@nbim.pro",
                IsVerified = true,
            },
        };

        store.Save(session);
        var raw = File.ReadAllText(path);
        Assert.DoesNotContain("secret-account-token", raw);
        Assert.DoesNotContain("igor@nbim.pro", raw);

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal("Игорь Самбист", loaded.Profile.FullName);
        Assert.Equal("ИС", loaded.Profile.Initials);
        Assert.True(loaded.Profile.IsVerified);
        Assert.Equal("igor@nbim.pro", loaded.Profile.Email);

        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Profile_ЗапасныеВариантыИмениИИнициалов()
    {
        var emailOnly = new UserProfile { Email = "user@nbim.pro" };
        Assert.Equal("user@nbim.pro", emailOnly.FullName);
        Assert.Equal("U", emailOnly.Initials);

        var empty = new UserProfile { Id = "u-42" };
        Assert.Equal("u-42", empty.FullName);
        Assert.Equal("N", empty.Initials);
    }
}
