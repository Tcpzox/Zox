using System.Runtime.InteropServices;
using System.Text;

namespace Zox.Core.Multi;

/// <summary>
/// Windows DPAPI wrapper (current-user scope). Account cookies are the only
/// thing that can log someone in, so the store file holds them encrypted
/// under the user's Windows profile rather than as plain text.
/// </summary>
public static class SecretProtector
{
    private const int CryptProtectUiForbidden = 0x1;
    private const int CryptProtectLocalMachine = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    /// <summary>Encrypt a string; returns base64 or "" on failure.</summary>
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain))
            return "";
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(plain);
            IntPtr input = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, input, bytes.Length);
                var blobIn = new DataBlob { Size = bytes.Length, Data = input };
                if (!CryptProtectData(ref blobIn, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CryptProtectUiForbidden, out DataBlob blobOut))
                    return "";

                try
                {
                    var output = new byte[blobOut.Size];
                    Marshal.Copy(blobOut.Data, output, 0, blobOut.Size);
                    return Convert.ToBase64String(output);
                }
                finally
                {
                    if (blobOut.Data != IntPtr.Zero)
                        LocalFree(blobOut.Data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input);
            }
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Decrypt base64 produced by <see cref="Protect"/>.</summary>
    public static bool TryUnprotect(string? base64, out string plain)
    {
        plain = "";
        if (string.IsNullOrWhiteSpace(base64))
            return false;
        try
        {
            byte[] encrypted = Convert.FromBase64String(base64);
            IntPtr input = Marshal.AllocHGlobal(encrypted.Length);
            try
            {
                Marshal.Copy(encrypted, 0, input, encrypted.Length);
                var blobIn = new DataBlob { Size = encrypted.Length, Data = input };
                if (!CryptUnprotectData(ref blobIn, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CryptProtectUiForbidden, out DataBlob blobOut))
                    return false;
                try
                {
                    var output = new byte[blobOut.Size];
                    Marshal.Copy(blobOut.Data, output, 0, blobOut.Size);
                    plain = Encoding.UTF8.GetString(output);
                    return true;
                }
                finally
                {
                    if (blobOut.Data != IntPtr.Zero)
                        LocalFree(blobOut.Data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input);
            }
        }
        catch
        {
            return false;
        }
    }
}
