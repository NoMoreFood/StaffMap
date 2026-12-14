using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class StaffMapSigning
{
    private const int CryptAcquireSilent = 0x40;
    private const int CryptAcquireOnlyNCryptKey = 0x40000;
    private const int NCryptPadPkcs1 = 2;
    private const int NCryptSilent = 0x40;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PaddingInfo
    {
        public string Algorithm;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptAcquireCertificatePrivateKey(IntPtr certificate, int flags, IntPtr reserved,
        out IntPtr key, out int keySpec, out bool release);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptSignHash(IntPtr key, ref PaddingInfo padding, byte[] hash, int hashSize,
        [Out] byte[] signature, int size, out int written, int flags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptFreeObject(IntPtr key);

    public static byte[] SignDigest(IntPtr certificate, byte[] digest)
    {
        // Both acquiring the key and signing must fail if the provider needs a PIN dialog.
        IntPtr key;
        int keySpec;
        bool release;
        if (!CryptAcquireCertificatePrivateKey(certificate, CryptAcquireOnlyNCryptKey | CryptAcquireSilent,
            IntPtr.Zero, out key, out keySpec, out release))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            // SignTool supplies a SHA-256 digest of the Authenticode attributes.
            var padding = new PaddingInfo { Algorithm = "SHA256" };
            const int flags = NCryptPadPkcs1 | NCryptSilent;
            int size;
            int error = NCryptSignHash(key, ref padding, digest, digest.Length, null, 0, out size, flags);
            if (error != 0) throw new Win32Exception(error);
            var signature = new byte[size];
            error = NCryptSignHash(key, ref padding, digest, digest.Length, signature, size, out size, flags);
            if (error != 0) throw new Win32Exception(error);
            return signature;
        }
        finally
        {
            if (release) NCryptFreeObject(key);
        }
    }
}
