using System;
using System.Collections.Generic;
using System.Reflection;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace StoryCoopSync
{
    public partial class StoryCoopSyncClient
    {
        private bool _skipPartnerRestoreOnStop = false;

#if GRANDCOOP_DEVTOOLS
        private const string APPDOMAIN_ACTIVE_GEN_KEY = "StoryCoopSync_ActiveGen";
        private const string APPDOMAIN_LOADED_HASH_KEY = "StoryCoopSync_LoadedHash";
        private const string APPDOMAIN_LOADED_ASM_KEY = "StoryCoopSync_LoadedAsm";

        private int _myGen = 0;
        private volatile bool _hotReloadInProgress = false;
        private readonly object _hotReloadRxLock = new object();
        private readonly ChunkReassembler _hotReloadReassembler =
            new ChunkReassembler(maxTotalBytes: 16 * 1024 * 1024, maxChunks: 1024, maxConcurrentBuffers: 4, expirySeconds: 60);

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
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] BumpActiveGen failed: " + ex.Message);
            }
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
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] IsSuperseded check failed: " + ex.Message);
            }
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
                    return h ?? string.Empty;
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] GetLoadedClientHash failed: " + ex.Message);
            }
            return string.Empty;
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
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] Failed unregistering handlers: " + ex.Message);
            }
        }

        private void OnClientHotReloadChunk(CustomEventReceivedArgs e)
        {
            if (!_running || IsSuperseded() || _hotReloadInProgress) return;
            if (e == null || e.Args == null || e.Args.Length < 5) return;

            if (!SafeArgs.TryGetString(e.Args, 0, out string rawHash, 128) || string.IsNullOrWhiteSpace(rawHash)) return;
            string hash = rawHash.Trim().ToUpperInvariant();
            if (string.Equals(hash, GetLoadedClientHash(), StringComparison.OrdinalIgnoreCase)) return;

            if (!SafeArgs.TryGetInt(e.Args, 1, out int totalBytes, 1, 16 * 1024 * 1024)) return;
            if (!SafeArgs.TryGetInt(e.Args, 2, out int chunkIdx, 0, 1023)) return;
            if (!SafeArgs.TryGetInt(e.Args, 3, out int totalChunks, 1, 1024)) return;
            if (!SafeArgs.TryGetString(e.Args, 4, out string b64Chunk, 64 * 1024) || string.IsNullOrEmpty(b64Chunk)) return;

            SafeArgs.TryGetString(e.Args, 5, out string dllName, 128);
            if (string.IsNullOrWhiteSpace(dllName)) dllName = "GrandCoopV_Client.dll";

            byte[] chunkBytes;
            try
            {
                chunkBytes = Convert.FromBase64String(b64Chunk);
            }
            catch (FormatException ex)
            {
                API.Logger?.Warning("[GrandCoopV] Invalid base64 hot-reload chunk: " + ex.Message);
                return;
            }

            byte[] assembled;
            lock (_hotReloadRxLock)
            {
                if (_hotReloadInProgress) return;
                if (!_hotReloadReassembler.AddChunk(hash, totalBytes, chunkIdx, totalChunks, chunkBytes, hash, DateTime.UtcNow, out assembled))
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

            bool stoppedOld = false;
            var startedNew = new List<ClientScript>();
            try
            {
                ClientResource resRef = CurrentResource;
                Assembly oldAsm = typeof(StoryCoopSyncClient).Assembly;

                // 1. Validate, load, instantiate, and start replacement scripts BEFORE stopping the live client.
                Assembly newAsm = Assembly.Load(dllBytes);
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
                        curResProp.SetValue(script, resRef, null);
                    }
                    newScripts.Add(script);
                }

                if (newScripts.Count == 0)
                {
                    _hotReloadInProgress = false;
                    Notification.PostTicker("~r~Grand Coop V:~w~ Hot-reload rejected (no ClientScript found in " + dllName + ").", false);
                    return;
                }

                AppDomain.CurrentDomain.SetData(APPDOMAIN_LOADED_ASM_KEY, newAsm);
                AppDomain.CurrentDomain.SetData(APPDOMAIN_LOADED_HASH_KEY, hash);

                for (int i = 0; i < newScripts.Count; i++)
                {
                    newScripts[i].OnStart();
                    startedNew.Add(newScripts[i]);
                }

                // 2. Replacement scripts are running -> now stop the old instance without restoring Partner inventory.
                stoppedOld = true;
                _skipPartnerRestoreOnStop = true;

                try
                {
                    Action stopStudio = AppDomain.CurrentDomain.GetData("StoryCoopCharStudio_StopAction") as Action;
                    if (stopStudio != null) stopStudio();
                }
                catch (Exception ex)
                {
                    API.Logger?.Warning("[GrandCoopV] Error stopping previous Character Studio: " + ex.Message);
                }

                this.OnStop();

                if (resRef != null && resRef.Scripts != null)
                {
                    resRef.Scripts.RemoveAll(s => s != null && s.GetType().Assembly == oldAsm);
                    for (int i = 0; i < newScripts.Count; i++)
                    {
                        resRef.Scripts.Add(newScripts[i]);
                    }
                }

                Notification.PostTicker("~g~Grand Coop V:~w~ Hot-reloaded client live (" + CoopVersion.DisplayVersion + ")", false);
            }
            catch (Exception ex)
            {
                _hotReloadInProgress = false;
                if (!stoppedOld)
                {
                    for (int i = 0; i < startedNew.Count; i++)
                    {
                        try { startedNew[i].OnStop(); }
                        catch (Exception stopEx)
                        {
                            API.Logger?.Warning("[GrandCoopV] Rollback stop failed: " + stopEx.Message);
                        }
                    }
                    API.Logger?.Error("[GrandCoopV] Live hot-reload aborted before stopping previous client: " + ex.Message);
                }
                else
                {
                    API.Logger?.Error("[GrandCoopV] Live hot-reload failed after stopping previous client (reconnect to recover): " + ex.Message);
                }
                Notification.PostTicker("~r~Grand Coop V:~w~ Hot-reload failed: " + ex.Message, false);
            }
        }
#else
        private static readonly string CachedReleaseBuildHash = ComputeReleaseAssemblyHash();

        private static string ComputeReleaseAssemblyHash()
        {
            try
            {
                var asm = typeof(StoryCoopSyncClient).Assembly;
                string loc = asm.Location;
                if (!string.IsNullOrEmpty(loc) && System.IO.File.Exists(loc))
                {
                    return ChunkReassembler.ComputeFullSha256Upper(System.IO.File.ReadAllBytes(loc));
                }
                return HashHelper.ComputeSha256Hex(asm.ManifestModule.ModuleVersionId.ToByteArray(), byteCount: 32, upperCase: true);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("ReleaseBuildHash", ex);
                return string.Empty;
            }
        }

        private bool IsSuperseded() => false;
        private static string GetLoadedClientHash() => CachedReleaseBuildHash;
#endif
    }
}
