using System;
using System.Text.Json;

namespace NPlugin.Core.Remote;

/// <summary>
/// Разбор ответа GET https://nbim.pro/index?lang=… текущего сайта Nlib.
/// Возвращает null, если пользователь не вошёл; иначе профиль и признак верификации (status == approved или admin).
/// </summary>
public static class NlibSessionParser
{
    public static UserProfile ParseUser(string indexJson, out bool isAdmin)
    {
        isAdmin = false;
        if (string.IsNullOrWhiteSpace(indexJson))
            return null;

        using var doc = JsonDocument.Parse(indexJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("admin", out var adminEl) && adminEl.ValueKind == JsonValueKind.True)
            isAdmin = true;

        if (!root.TryGetProperty("user", out var userEl) || userEl.ValueKind != JsonValueKind.Object)
            return null;

        var status = ReadString(userEl, "status");
        var email = ReadString(userEl, "email");
        var name = ReadString(userEl, "name");
        var firstName = FirstNonEmpty(ReadString(userEl, "firstName"), ReadString(userEl, "given_name"));
        var lastName = FirstNonEmpty(ReadString(userEl, "lastName"), ReadString(userEl, "family_name"));
        if (string.IsNullOrEmpty(name) && (firstName.Length > 0 || lastName.Length > 0))
            name = (firstName + " " + lastName).Trim();

        return new UserProfile
        {
            Id = FirstNonEmpty(ReadString(userEl, "id"), ReadString(userEl, "sub"), email),
            DisplayName = name,
            FirstName = firstName,
            LastName = lastName,
            Email = email,
            Status = status,
            IsVerified = isAdmin || string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase),
            AvatarUrl = FirstNonEmpty(ReadString(userEl, "picture"), ReadString(userEl, "avatar"), ReadString(userEl, "photo")),
        };
    }

    private static string ReadString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return "";

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return value.GetString() ?? "";
            case JsonValueKind.Number:
                return value.GetRawText();
            default:
                return "";
        }
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        return "";
    }
}
