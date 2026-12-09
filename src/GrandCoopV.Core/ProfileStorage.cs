using System;
using System.IO;
using System.Text;

namespace GrandCoopV.Core
{
    public static class ProfileStorage
    {
        public const int CurrentSchemaVersion = 2;
        // Appearance-only serialized Freemode profile cap (generous headroom for heritage, overlays, clothing, props).
        public const int MaxProfileLength = 8192;

        public static string BuildProfileFileName(string username)
        {
            string normalized = (username ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(normalized))
                normalized = "player";

            string slug = SanitizeSlug(normalized);
            string suffix = HashHelper.ComputeSha256Hex(Encoding.UTF8.GetBytes(normalized), byteCount: 4, upperCase: false);
            return slug + "_" + suffix + ".json";
        }

        public static string BuildLegacyProfileFileName(string username)
        {
            string normalized = (username ?? string.Empty).Trim().ToLowerInvariant();
            string slug = SanitizeSlug(normalized);
            return slug + ".json";
        }

        public static string SanitizeSlug(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
                return "player";

            var sb = new StringBuilder(username.Length);
            for (int i = 0; i < username.Length && sb.Length < 40; i++)
            {
                char ch = username[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                    (ch >= '0' && ch <= '9') || ch == '_' || ch == '-')
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
                else
                {
                    sb.Append('_');
                }
            }

            string result = sb.ToString().Trim('_', '-');
            return string.IsNullOrEmpty(result) ? "player" : result;
        }

        public static void WriteTextAtomically(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(content ?? string.Empty);
                    sw.Flush();
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, null);
                }
                else
                {
                    File.Move(tempPath, path);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch (Exception cleanupEx) when (cleanupEx is IOException || cleanupEx is UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine("Temp cleanup failed: " + cleanupEx.Message);
                }
                throw;
            }
        }

        // Strips weapon/ammo fields (wp=...) so firing bullets never alters the appearance hash
        // or triggers head-blend re-application on remote peers.
        public static string ExtractAppearanceOnly(string serializedProfile)
        {
            if (string.IsNullOrWhiteSpace(serializedProfile))
                return string.Empty;

            string[] parts = serializedProfile.Split(';');
            var sb = new StringBuilder(serializedProfile.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (string.IsNullOrEmpty(part)) continue;
                if (part.StartsWith("wp=", StringComparison.OrdinalIgnoreCase)) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(part);
            }
            return sb.ToString();
        }

        public static int ComputeAppearanceHash(string serializedProfile)
        {
            string appearanceOnly = ExtractAppearanceOnly(serializedProfile);
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < appearanceOnly.Length; i++)
                {
                    hash = hash * 31 + appearanceOnly[i];
                }
                return hash;
            }
        }

        public static bool IsProfileEnabled(string serializedProfile)
        {
            if (string.IsNullOrWhiteSpace(serializedProfile))
                return false;

            string[] parts = serializedProfile.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.StartsWith("en=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = part.Substring(3).Trim();
                    return val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }

        public static bool TryExtractVoiceToken(string serializedProfile, out string token)
        {
            token = string.Empty;
            if (string.IsNullOrWhiteSpace(serializedProfile)) return false;
            string[] parts = serializedProfile.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.StartsWith("vc=", StringComparison.OrdinalIgnoreCase) && part.Length > 3)
                {
                    token = part;
                    return true;
                }
            }
            return false;
        }

        // Prevents an older cached client (predating vc=) from wiping a player's saved voice on reconnect
        // before the server pushes the hot-reloaded client DLL.
        public static string PreserveVoiceIfOmitted(string existingProfile, string incomingProfile)
        {
            if (string.IsNullOrWhiteSpace(incomingProfile)) return incomingProfile ?? string.Empty;
            if (TryExtractVoiceToken(incomingProfile, out _)) return incomingProfile;
            if (!TryExtractVoiceToken(existingProfile, out string existingToken)) return incomingProfile;
            return incomingProfile.EndsWith(";", StringComparison.Ordinal)
                ? incomingProfile + existingToken
                : incomingProfile + ";" + existingToken;
        }

        public static string SerializeVoicePreference(int voiceIndex, int maxVoiceIndex)
        {
            int clamped = voiceIndex < 0 ? 0 : (voiceIndex > maxVoiceIndex ? maxVoiceIndex : voiceIndex);
            return clamped.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool TryParseVoicePreference(string raw, int maxVoiceIndex, out int voiceIndex)
        {
            voiceIndex = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (!int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
                return false;
            if (parsed < 0 || parsed > maxVoiceIndex) return false;
            voiceIndex = parsed;
            return true;
        }
    }
}
