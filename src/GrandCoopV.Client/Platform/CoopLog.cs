using System;
using System.Collections.Generic;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal static class CoopLog
    {
        private static readonly object LockObj = new object();
        private static readonly Dictionary<string, DateTime> LastLoggedByTag =
            new Dictionary<string, DateTime>(StringComparer.Ordinal);

        public static void WarnThrottled(string tag, Exception ex, double intervalSeconds = 30.0)
        {
            if (ex == null) return;
            string key = string.IsNullOrEmpty(tag) ? "general" : tag;
            DateTime now = DateTime.UtcNow;
            bool shouldLog = false;

            lock (LockObj)
            {
                if (!LastLoggedByTag.TryGetValue(key, out DateTime prev) ||
                    (now - prev).TotalSeconds >= intervalSeconds)
                {
                    LastLoggedByTag[key] = now;
                    shouldLog = true;
                }
            }

            if (shouldLog)
            {
                API.Logger?.Warning("[GrandCoopV:" + key + "] " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static void Info(string message)
        {
            API.Logger?.Info("[GrandCoopV] " + message);
        }

        public static void Warning(string message)
        {
            API.Logger?.Warning("[GrandCoopV] " + message);
        }
    }
}
