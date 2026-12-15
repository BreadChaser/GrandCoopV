using System.Collections.Generic;
using System.Text;

namespace GrandCoopV.Core
{
    // Splits feed text into the 99-byte pieces ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME accepts,
    // never cutting a UTF-8 character or a surrogate pair in half.
    public static class FeedText
    {
        public const int MaxComponentBytes = 99;

        public static IEnumerable<string> Split(string text, int maxBytes = MaxComponentBytes)
        {
            text = text ?? string.Empty;
            int start = 0;
            while (start < text.Length)
            {
                int len = 0, bytes = 0;
                while (start + len < text.Length)
                {
                    int step = char.IsHighSurrogate(text[start + len]) && start + len + 1 < text.Length ? 2 : 1;
                    int size = Encoding.UTF8.GetByteCount(text.ToCharArray(start + len, step));
                    if (bytes + size > maxBytes) break;
                    bytes += size;
                    len += step;
                }
                if (len == 0) len = 1;
                yield return text.Substring(start, len);
                start += len;
            }
        }
    }
}
