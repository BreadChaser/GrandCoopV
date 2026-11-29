using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using GTA.UI;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    public partial class StoryCoopSyncClient
    {
        private const int EVT_CLIENT_HOTRELOAD = 0x53430016;
        private const string APPDOMAIN_ACTIVE_GEN_KEY = "StoryCoopSync_ActiveGen";
        private const string APPDOMAIN_LOADED_HASH_KEY = "StoryCoopSync_LoadedHash";
        private const string APPDOMAIN_LOADED_ASM_KEY = "StoryCoopSync_LoadedAsm";

        private int _myGen = 0;
        private volatile bool _hotReloadInProgress = false;
        private readonly object _hotReloadRxLock = new object();
        private readonly Dictionary<string, PendingHotReload> _pendingHotReloads =
            new Dictionary<string, PendingHotReload>(StringComparer.OrdinalIgnoreCase);

        private sealed class PendingHotReload
        {
            public string Hash;
            public string DllName;
            public int TotalBytes;
            public int TotalChunks;
            public byte[][] Chunks;
            public int ReceivedCount;
            public DateTime StartedAt;
        }

        private static int BumpActiveGen()
        {
            int nextGen = 1;
            try
            {
                object cur = AppDomain.CurrentDomain.GetData(APPDOMAIN_ACTIVE_GEN_KEY);
                if (cur is int)
                {
                    nextGen = (int)cur + 1;
                }
                AppDomain.CurrentDomain.SetData(APPDOMAIN_ACTIVE_GEN_KEY, nextGen);
            }
            catch { }
            return nextGen;
        }

        private bool IsSuperseded()
        {
            try
            {
                object g = AppDomain.CurrentDomain.GetData(APPDOMAIN_ACTIVE_GEN_KEY);
                if (g is int && _myGen > 0 && (int)g > _myGen)
                {
                    return true;
                }
                object v = AppDomain.CurrentDomain.GetData("StoryCoopSync_ActiveVer");
                if (v is int && (int)v > SCRIPT_VER)
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static string GetLoadedClientHash()
        {
            try
            {
                object loadedAsm = AppDomain.CurrentDomain.GetData(APPDOMAIN_LOADED_ASM_KEY);
                if (ReferenceEquals(loadedAsm, typeof(StoryCoopSyncClient).Assembly))
                {
                    string h = AppDomain.CurrentDomain.GetData(APPDOMAIN_LOADED_HASH_KEY) as string;
                    return h ?? "";
                }
            }
            catch { }
            return "";
        }

        public static void UnregisterScriptHandlersFromRageCoop(Type scriptType)
        {
            if (scriptType == null) return;
            try
            {
                FieldInfo fi = typeof(API).GetField(
                    "CustomEventHandlers",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi == null) return;

                Dictionary<int, List<Action<CustomEventReceivedArgs>>> dict =
                    fi.GetValue(null) as Dictionary<int, List<Action<CustomEventReceivedArgs>>>;
                if (dict == null) return;

                lock (dict)
                {
                    List<int> keys = new List<int>(dict.Keys);
                    for (int i = 0; i < keys.Count; i++)
                    {
                        List<Action<CustomEventReceivedArgs>> list;
                        if (!dict.TryGetValue(keys[i], out list) || list == null) continue;

                        List<Action<CustomEventReceivedArgs>> filtered =
                            new List<Action<CustomEventReceivedArgs>>(list.Count);
                        bool removedAny = false;
                        for (int j = 0; j < list.Count; j++)
                        {
                            Action<CustomEventReceivedArgs> h = list[j];
                            if (h != null && h.Method != null && h.Method.DeclaringType == scriptType)
                            {
                                removedAny = true;
                                continue;
                            }
                            filtered.Add(h);
                        }

                        if (removedAny)
                        {
                            dict[keys[i]] = filtered;
                        }
                    }
                }
            }
            catch { }
        }

        private static string ComputeShortSha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(16);
                for (int i = 0; i < 8 && i < digest.Length; i++)
                {
                    sb.Append(digest[i].ToString("X2"));
                }
                return sb.ToString();
            }
        }

        private void OnClientHotReloadChunk(CustomEventReceivedArgs e)
        {
            if (!_running || IsSuperseded() || _hotReloadInProgress) return;
            if (e == null || e.Args == null || e.Args.Length < 5) return;

            string hash = e.Args[0] as string;
            if (string.IsNullOrEmpty(hash)) return;
            hash = hash.Trim().ToUpperInvariant();

            if (string.Equals(hash, GetLoadedClientHash(), StringComparison.OrdinalIgnoreCase))
                return;

            int totalBytes;
            int chunkIdx;
            int totalChunks;
            try
            {
                totalBytes = Convert.ToInt32(e.Args[1]);
                chunkIdx = Convert.ToInt32(e.Args[2]);
                totalChunks = Convert.ToInt32(e.Args[3]);
            }
            catch
            {
                return;
            }

            string b64Chunk = e.Args[4] as string;
            string dllName = (e.Args.Length >= 6 ? e.Args[5] as string : null) ?? "GrandCoopV_Client.dll";

            if (totalBytes <= 0 || totalBytes > 16 * 1024 * 1024) return;
            if (totalChunks <= 0 || totalChunks > 1024) return;
            if (chunkIdx < 0 || chunkIdx >= totalChunks) return;
            if (string.IsNullOrEmpty(b64Chunk)) return;

            byte[] chunkBytes;
            try
            {
                chunkBytes = Convert.FromBase64String(b64Chunk);
            }
            catch
            {
                return;
            }

            byte[] assembled = null;
            lock (_hotReloadRxLock)
            {
                if (_hotReloadInProgress) return;

                if (_pendingHotReloads.Count >= 4 && !_pendingHotReloads.ContainsKey(hash))
                {
                    _pendingHotReloads.Clear();
                }

                PendingHotReload pending;
                if (!_pendingHotReloads.TryGetValue(hash, out pending) ||
                    pending.TotalBytes != totalBytes ||
                    pending.TotalChunks != totalChunks)
                {
                    pending = new PendingHotReload
                    {
                        Hash = hash,
                        DllName = dllName,
                        TotalBytes = totalBytes,
                        TotalChunks = totalChunks,
                        Chunks = new byte[totalChunks][],
                        ReceivedCount = 0,
                        StartedAt = DateTime.UtcNow
                    };
                    _pendingHotReloads[hash] = pending;
                }

                if (pending.Chunks[chunkIdx] == null)
                {
                    pending.Chunks[chunkIdx] = chunkBytes;
                    pending.ReceivedCount++;
                }

                if (pending.ReceivedCount < pending.TotalChunks)
                    return;

                _pendingHotReloads.Remove(hash);

                int offset = 0;
                assembled = new byte[totalBytes];
                for (int i = 0; i < pending.TotalChunks; i++)
                {
                    byte[] c = pending.Chunks[i];
                    if (c == null || offset + c.Length > totalBytes)
                    {
                        return;
                    }
                    Buffer.BlockCopy(c, 0, assembled, offset, c.Length);
                    offset += c.Length;
                }

                if (offset != totalBytes)
                    return;

                string computedHash = ComputeShortSha256Hex(assembled);
                if (!string.Equals(computedHash, hash, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _hotReloadInProgress = true;
            }

            byte[] readyBytes = assembled;
            string readyHash = hash;
            string readyName = dllName;
            API.QueueAction(() => PerformLiveHotSwap(readyBytes, readyHash, readyName));
        }

        private void PerformLiveHotSwap(byte[] dllBytes, string hash, string dllName)
        {
            if (!_running || IsSuperseded())
            {
                _hotReloadInProgress = false;
                return;
            }

            try
            {
                ClientResource resRef = CurrentResource;
                Assembly oldAsm = typeof(StoryCoopSyncClient).Assembly;

                // 1. Stop previous Character Studio instance and unregister its handlers
                try
                {
                    Action stopStudio = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_StopAction") as Action;
                    if (stopStudio != null)
                    {
                        stopStudio();
                    }
                }
                catch { }

                // 2. Stop this StoryCoopSyncClient instance (closes menus, clears blips, detaches ticks/handlers)
                this.OnStop();

                // 3. Load the new client assembly directly from memory
                Assembly newAsm = Assembly.Load(dllBytes);
                AppDomain.CurrentDomain.SetData(APPDOMAIN_LOADED_ASM_KEY, newAsm);
                AppDomain.CurrentDomain.SetData(APPDOMAIN_LOADED_HASH_KEY, hash);

                // 4. Instantiate and start every ClientScript in the newly loaded assembly
                Type[] types = newAsm.GetTypes();
                List<ClientScript> newScripts = new List<ClientScript>();
                PropertyInfo curResProp = typeof(ClientScript).GetProperty(
                    "CurrentResource",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                for (int i = 0; i < types.Length; i++)
                {
                    Type t = types[i];
                    if (t == null || t.IsAbstract || !typeof(ClientScript).IsAssignableFrom(t))
                        continue;

                    ClientScript script = Activator.CreateInstance(t) as ClientScript;
                    if (script == null) continue;

                    if (curResProp != null && resRef != null)
                    {
                        try { curResProp.SetValue(script, resRef, null); } catch { }
                    }
                    newScripts.Add(script);
                }

                if (resRef != null && resRef.Scripts != null)
                {
                    try
                    {
                        resRef.Scripts.RemoveAll(s => s != null && s.GetType().Assembly == oldAsm);
                        for (int i = 0; i < newScripts.Count; i++)
                        {
                            resRef.Scripts.Add(newScripts[i]);
                        }
                    }
                    catch { }
                }

                for (int i = 0; i < newScripts.Count; i++)
                {
                    newScripts[i].OnStart();
                }

                Notification.PostTicker("~g~Grand Coop V:~w~ Hot-reloaded client live! (zero restart)", false);
            }
            catch (Exception ex)
            {
                _hotReloadInProgress = false;
                try
                {
                    Notification.PostTicker("~r~Grand Coop V:~w~ Hot-reload failed: " + ex.Message, false);
                }
                catch { }
            }
        }
    }
}
