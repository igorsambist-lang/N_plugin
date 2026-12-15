using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NPlugin.Core.Remote;

/// <summary>Шифрование per-user через Windows DPAPI (CryptProtectData / CryptUnprotectData).</summary>
public static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pPlainText, string szDescription,
        IntPtr pEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pCipherText);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pCipherText, StringBuilder pszDescription,
        IntPtr pEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pPlainText);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] Protect(string plainText)
    {
        var bytes = Encoding.UTF8.GetBytes(plainText ?? "");
        return Protect(bytes);
    }

    public static byte[] Protect(byte[] bytes)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        var ptr = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            input.cbData = bytes.Length;
            input.pbData = ptr;
            if (!CryptProtectData(ref input, "NPlugin.Remote", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
            if (output.pbData != IntPtr.Zero)
                LocalFree(output.pbData);
        }
    }

    public static string UnprotectToString(byte[] cipherBytes)
    {
        var bytes = Unprotect(cipherBytes);
        return Encoding.UTF8.GetString(bytes);
    }

    public static byte[] Unprotect(byte[] cipherBytes)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        var ptr = Marshal.AllocHGlobal(Math.Max(1, cipherBytes.Length));
        try
        {
            Marshal.Copy(cipherBytes, 0, ptr, cipherBytes.Length);
            input.cbData = cipherBytes.Length;
            input.pbData = ptr;
            if (!CryptUnprotectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
            if (output.pbData != IntPtr.Zero)
                LocalFree(output.pbData);
        }
    }
}
