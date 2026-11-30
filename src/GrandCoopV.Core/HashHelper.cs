using System;
using System.Security.Cryptography;
using System.Text;

namespace GrandCoopV.Core
{
    public static class HashHelper
    {
        public static string ComputeSha256Hex(byte[] data, int byteCount = 32, bool upperCase = false)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(data ?? Array.Empty<byte>());
                int take = byteCount <= 0 ? digest.Length : Math.Min(byteCount, digest.Length);
                string fmt = upperCase ? "X2" : "x2";
                var sb = new StringBuilder(take * 2);
                for (int i = 0; i < take; i++)
                {
                    sb.Append(digest[i].ToString(fmt));
                }
                return sb.ToString();
            }
        }
    }
}
