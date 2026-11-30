using System;
using System.IO;

namespace GrandCoopV.Core
{
    public sealed class ServerPaths
    {
        public string ResourceName { get; }
        public string ServerRootDir { get; }
        public string DataDir { get; }
        public string ConfigPath { get; }
        public string ProfilesDir { get; }
        public string ClientResourceDir { get; }
        public string LegacyProfilesDir { get; }

        public ServerPaths(string serverBaseDir, string resourceName, string resourceDataFolder)
        {
            ResourceName = string.IsNullOrWhiteSpace(resourceName) ? "GrandCoopV" : resourceName.Trim();
            string baseDir = string.IsNullOrWhiteSpace(serverBaseDir)
                ? AppDomain.CurrentDomain.BaseDirectory
                : serverBaseDir;
            ServerRootDir = Path.GetFullPath(baseDir);

            string resolvedData = !string.IsNullOrWhiteSpace(resourceDataFolder)
                ? Path.GetFullPath(resourceDataFolder)
                : Path.Combine(ServerRootDir, "Resources", "Server", ResourceName);

            DataDir = resolvedData;
            ConfigPath = Path.Combine(DataDir, "StoryCoopConfig.json");
            ProfilesDir = Path.Combine(DataDir, "profiles");
            ClientResourceDir = Path.Combine(ServerRootDir, "Resources", "Client", ResourceName);
            LegacyProfilesDir = Path.Combine(ServerRootDir, "Resources", "Server", "StoryCoopSync", "profiles");
        }
    }
}
