using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashAnalysisHash
{
    public static string File(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = System.IO.File.OpenRead(path))
            return Convert.ToBase64String(sha.ComputeHash(stream));
    }

    public static string Text(string text)
    {
        using (var sha = SHA256.Create())
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")));
    }
}
