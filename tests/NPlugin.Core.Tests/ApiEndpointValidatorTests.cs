using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public class ApiEndpointValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyUrl_FallsBackToOfficialNbimPro(string raw)
    {
        Assert.True(ApiEndpointValidator.TryNormalize(raw, out var normalized, out var error));
        Assert.Equal("https://nbim.pro", normalized);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("https://nbim.pro/", "https://nbim.pro")]
    [InlineData("NBIM.PRO", "https://nbim.pro")]
    [InlineData("https://nbim.pro:443/", "https://nbim.pro")]
    [InlineData("https://staging.nbim.pro/api/", "https://staging.nbim.pro/api")]
    [InlineData("http://localhost:8080/", "http://localhost:8080")]
    [InlineData("http://127.0.0.1:5000", "http://127.0.0.1:5000")]
    [InlineData("http://[::1]:5000/", "http://[::1]:5000")]
    public void ValidUrl_IsNormalized(string raw, string expected)
    {
        Assert.True(ApiEndpointValidator.TryNormalize(raw, out var normalized, out var error));
        Assert.Equal(expected, normalized);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("http://nbim.pro", "HttpsRequired")]
    [InlineData("http://staging.nbim.pro", "HttpsRequired")]
    [InlineData("javascript:alert(1)", "InvalidUrl")]
    [InlineData("file:///C:/temp", "InvalidUrl")]
    [InlineData("https://user:secret@nbim.pro", "InvalidUrl")]
    [InlineData("https://nbim.pro/?token=abc", "InvalidUrl")]
    [InlineData("https://nbim.pro/#fragment", "InvalidUrl")]
    [InlineData("not a url at all", "InvalidUrl")]
    public void UnsafeOrMalformedUrl_IsRejected(string raw, string expectedError)
    {
        Assert.False(ApiEndpointValidator.TryNormalize(raw, out _, out var error));
        Assert.Equal(expectedError, error);
    }

    [Theory]
    [InlineData("https://nbim.pro/", true)]
    [InlineData("https://nbim.pro/auth/native?client_id=nbim-windows", true)]
    [InlineData("https://NBIM.PRO/index?lang=ru", true)]
    [InlineData("https://nbim.pro.evil.com/", false)]
    [InlineData("https://evil-nbim.pro/", false)]
    [InlineData("http://nbim.pro/", false)]
    [InlineData("https://nbim.pro:8443/", false)]
    public void IsSameServer_UsesStrictHostSchemeAndPort(string url, bool expected)
    {
        Assert.Equal(expected, ApiEndpointValidator.IsSameServer(url, "https://nbim.pro"));
    }

    [Theory]
    [InlineData("https://nbim.pro/pair", true)]
    [InlineData("https://nbim.pro.evil.com/pair", false)]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth", true)]
    [InlineData("https://lh3.googleusercontent.com/avatar.jpg", true)]
    [InlineData("https://google.com.evil.com/", false)]
    [InlineData("http://accounts.google.com/", false)]
    [InlineData("https://evil.com/nbim.pro", false)]
    public void IsTrustedAuthPopup_AllowsOnlyConfiguredServerAndGoogle(string url, bool expected)
    {
        Assert.Equal(expected, ApiEndpointValidator.IsTrustedAuthPopup(url, "https://nbim.pro"));
    }

    [Fact]
    public void IsTrustedAuthPopup_RespectsCustomStagingServer()
    {
        Assert.True(ApiEndpointValidator.IsTrustedAuthPopup("https://staging.nbim.pro/login", "https://staging.nbim.pro"));
        Assert.False(ApiEndpointValidator.IsTrustedAuthPopup("https://staging.nbim.pro.evil.com/login", "https://staging.nbim.pro"));
    }
}
