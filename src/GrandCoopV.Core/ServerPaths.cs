using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GrandCoopV.Core
{
    public sealed class ServerPaths
    {
        public string ResourceName { get; }
        public string ServerRootDir { get; }
        public string DataDir { get; }
        public string ConfigPath { get; }
        public string ProfilesDir { get; }
        public string GaragesDir { get; }
        public string ClientResourceDir { get; }
        public string LegacyProfilesDir { get; }
        public string[] LegacyConfigPaths { get; }

        public ServerPaths(string serverBaseDir, string resourceName, string resourceDataFolder)
        {
            ResourceName = string.IsNullOrWhiteSpace(resourceName) ? "GrandCoopV" : resourceName.Trim();
            string baseDir = string.IsNullOrWhiteSpace(serverBaseDir)
                ? AppDomain.CurrentDomain.BaseDirectory
                : serverBaseDir;
            ServerRootDir = Path.GetFullPath(baseDir);

            // RAGECOOP stores per-resource persistent data under Resources/Server/data/<ResourceName>/
            string resolvedData = !string.IsNullOrWhiteSpace(resourceDataFolder)
                ? Path.GetFullPath(resourceDataFolder)
                : Path.Combine(ServerRootDir, "Resources", "Server", "data", ResourceName);

            DataDir = resolvedData;
            ConfigPath = Path.Combine(DataDir, "StoryCoopConfig.json");
            ProfilesDir = Path.Combine(DataDir, "profiles");
            GaragesDir = Path.Combine(DataDir, "garages");
            ClientResourceDir = Path.Combine(ServerRootDir, "Resources", "Client", ResourceName);
            LegacyProfilesDir = Path.Combine(ServerRootDir, "Resources", "Server", "StoryCoopSync", "profiles");
            LegacyConfigPaths = new string[]
            {
                Path.Combine(ServerRootDir, "Resources", "Server", ResourceName, "StoryCoopConfig.json"),
                Path.Combine(ServerRootDir, "Resources", "Server", "StoryCoopSync", "StoryCoopConfig.json")
            };
        }
    }

    public static class ServerDataMigration
    {
        public static bool MigrateConfigIfNeeded(ServerPaths paths, out string migratedFrom)
        {
            migratedFrom = null;
            if (paths == null || File.Exists(paths.ConfigPath)) return false;

            for (int i = 0; i < paths.LegacyConfigPaths.Length; i++)
            {
                string candidate = paths.LegacyConfigPaths[i];
                if (string.Equals(candidate, paths.ConfigPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!File.Exists(candidate))
                    continue;

                string raw = File.ReadAllText(candidate, Encoding.UTF8);
                ProfileStorage.WriteTextAtomically(paths.ConfigPath, raw);
                migratedFrom = candidate;
                return true;
            }

            return false;
        }

        // Migrates legacy profiles from Resources/Server/StoryCoopSync/profiles and normalizes
        // any slug-only <slug>.json files inside DataDir/profiles/ into canonical <slug>_<hash>.json.
        public static int MigrateLegacyProfiles(ServerPaths paths, Action<string> onWarning = null)
        {
            if (paths == null) return 0;
            Directory.CreateDirectory(paths.ProfilesDir);

            int migrated = 0;

            if (!string.Equals(paths.LegacyProfilesDir, paths.ProfilesDir, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(paths.LegacyProfilesDir))
            {
                string[] legacyFiles = Directory.GetFiles(paths.LegacyProfilesDir, "*.json");
                for (int i = 0; i < legacyFiles.Length; i++)
                {
                    if (TryMigrateSingleProfileFile(legacyFiles[i], paths.ProfilesDir, deleteSourceOnSuccess: false, onWarning))
                    {
                        migrated++;
                    }
                }
            }

            // Consolidate any slug-only legacy files already inside DataDir/profiles/ into canonical hashed filenames
            string[] existingInData = Directory.GetFiles(paths.ProfilesDir, "*.json");
            for (int i = 0; i < existingInData.Length; i++)
            {
                string file = existingInData[i];
                string fileName = Path.GetFileName(file);
                if (IsCanonicalHashedFileName(fileName)) continue;
                if (TryMigrateSingleProfileFile(file, paths.ProfilesDir, deleteSourceOnSuccess: true, onWarning))
                {
                    migrated++;
                }
            }

            return migrated;
        }

        private static bool IsCanonicalHashedFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            int underscore = stem.LastIndexOf('_');
            if (underscore <= 0 || stem.Length - underscore - 1 != 8)
                return false;
            for (int i = underscore + 1; i < stem.Length; i++)
            {
                char c = stem[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return false;
            }
            return true;
        }

        private static bool TryMigrateSingleProfileFile(string sourcePath, string targetProfilesDir, bool deleteSourceOnSuccess, Action<string> onWarning)
        {
            try
            {
                string raw = File.ReadAllText(sourcePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return false;

                string username = ExtractUsernameOrStem(sourcePath, raw);
                string canonicalName = ProfileStorage.BuildProfileFileName(username);
                string destPath = Path.Combine(targetProfilesDir, canonicalName);

                if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!File.Exists(destPath))
                {
                    ProfileStorage.WriteTextAtomically(destPath, raw);
                }

                if (deleteSourceOnSuccess && File.Exists(sourcePath))
                {
                    File.Delete(sourcePath);
                }
                return true;
            }
            catch (Exception ex)
            {
                onWarning?.Invoke($"Skipped migrating profile '{sourcePath}': {ex.Message}");
                return false;
            }
        }

        private static string ExtractUsernameOrStem(string path, string rawContent)
        {
            string trimmed = rawContent.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                string parsed = TryExtractJsonStringField(trimmed, "Username")
                             ?? TryExtractJsonStringField(trimmed, "username");
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    return parsed.Trim();
                }
            }
            return Path.GetFileNameWithoutExtension(path);
        }

        private static string TryExtractJsonStringField(string json, string fieldName)
        {
            string needle = "\"" + fieldName + "\"";
            int keyIdx = json.IndexOf(needle, StringComparison.Ordinal);
            if (keyIdx < 0) return null;

            int colon = json.IndexOf(':', keyIdx + needle.Length);
            if (colon < 0) return null;

            int startQuote = json.IndexOf('"', colon + 1);
            if (startQuote < 0) return null;

            var sb = new StringBuilder();
            bool escaped = false;
            for (int i = startQuote + 1; i < json.Length; i++)
            {
                char ch = json[i];
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }
                if (ch == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (ch == '"')
                {
                    return sb.ToString();
                }
                sb.Append(ch);
            }
            return null;
        }
    }
}
