using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    internal sealed class HotReloadController
    {
        private readonly StoryCoopSyncClient _owner;
        private readonly Func<bool> _isRunning;
        private readonly Action _stopOwner;

        private static readonly string CachedAssemblyHash = ComputeAssemblyHash();
        private static string _hotReloadedHashOverride = string.Empty;

        public bool SkipPartnerRestoreOnStop { get; set; }

        public HotReloadController(StoryCoopSyncClient owner, Func<bool> isRunning, Action stopOwner)
        {
            _owner = owner;
            _isRunning = isRunning;
            _stopOwner = stopOwner;
        }

        private static string ComputeAssemblyHash()
        {
            try
            {
                Assembly asm = typeof(StoryCoopSyncClient).Assembly;
                string loc = asm.Location;
                if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                {
                    return ChunkReassembler.ComputeFullSha256Upper(File.ReadAllBytes(loc));
                }
                return HashHelper.ComputeSha256Hex(asm.ManifestModule.ModuleVersionId.ToByteArray(), byteCount: 32, upperCase: true);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("AssemblyHash", ex);
                return string.Empty;
            }
        }

        public static string GetLoadedClientHash()
        {
            return !string.IsNullOrEmpty(_hotReloadedHashOverride) ? _hotReloadedHashOverride : CachedAssemblyHash;
        }

#if GRANDCOOP_DEVTOOLS
        private volatile bool _hotReloadInProgress = false;
        private readonly object _hotReloadRxLock = new object();
        private readonly ChunkReassembler _hotReloadReassembler =
            new ChunkReassembler(maxTotalBytes: 16 * 1024 * 1024, maxChunks: 1024, maxConcurrentBuffers: 4, expirySeconds: 60);

        public static void SetLoadedHashOverride(string hash)
        {
            _hotReloadedHashOverride = hash ?? string.Empty;
        }

        public bool IsSuperseded()
        {
            ClientResource res = _owner.CurrentResource;
            return res != null && res.Scripts != null && !res.Scripts.Contains(_owner);
        }

        public void OnClientHotReloadChunk(CustomEventReceivedArgs e)
        {
            if (!_isRunning() || IsSuperseded() || _hotReloadInProgress) return;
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
                CoopLog.WarnThrottled("HotReload.Base64", ex);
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
            if (!_isRunning() || IsSuperseded())
            {
                _hotReloadInProgress = false;
                return;
            }

            bool stoppedOld = false;
            var startedNew = new List<ClientScript>();
            try
            {
                ClientResource resRef = _owner.CurrentResource;
                Assembly oldAsm = typeof(StoryCoopSyncClient).Assembly;

                Assembly newAsm = Assembly.Load(dllBytes);
                Type[] types = newAsm.GetTypes();
                var newScripts = new List<ClientScript>();

                for (int i = 0; i < types.Length; i++)
                {
                    Type t = types[i];
                    if (t == null || t.IsAbstract || !typeof(ClientScript).IsAssignableFrom(t))
                        continue;

                    ClientScript script = Activator.CreateInstance(t) as ClientScript;
                    if (script == null) continue;

                    RageCoopBridge.SetScriptCurrentResource(script, resRef);
                    MethodInfo setHash = t.GetMethod("SetLoadedHashOverride", BindingFlags.Static | BindingFlags.Public);
                    setHash?.Invoke(null, new object[] { hash });
                    newScripts.Add(script);
                }

                if (newScripts.Count == 0)
                {
                    _hotReloadInProgress = false;
                    Notification.PostTicker("~r~Grand Coop V:~w~ Hot-reload rejected (no ClientScript found in " + dllName + ").", false);
                    return;
                }

                if (resRef != null && resRef.Scripts != null)
                {
                    for (int i = 0; i < newScripts.Count; i++) resRef.Scripts.Add(newScripts[i]);
                }

                for (int i = 0; i < newScripts.Count; i++)
                {
                    newScripts[i].OnStart();
                    startedNew.Add(newScripts[i]);
                }

                stoppedOld = true;
                SkipPartnerRestoreOnStop = true;

                try
                {
                    CoopSessionBus.StopStudio?.Invoke();
                }
                catch (Exception ex)
                {
                    CoopLog.WarnThrottled("HotReload.StopStudio", ex);
                }

                _stopOwner();

                if (resRef != null && resRef.Scripts != null)
                {
                    resRef.Scripts.RemoveAll(s => s != null && s.GetType().Assembly == oldAsm);
                }

                string summary = ReadHotReloadSummary(newAsm);
                string ticker = string.IsNullOrWhiteSpace(summary)
                    ? "~g~Grand Coop V:~w~ Hot-reloaded client live (" + CoopVersion.DisplayVersion + ")"
                    : "~g~Grand Coop V:~w~ Updated live: " + summary;
                PostReloadTicker(ticker);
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
                            CoopLog.WarnThrottled("HotReload.Rollback", stopEx);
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

        private static string ReadHotReloadSummary(Assembly asm)
        {
            if (asm == null) return string.Empty;
            try
            {
                object[] attrs = asm.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false);
                for (int i = 0; i < attrs.Length; i++)
                {
                    if (attrs[i] is AssemblyMetadataAttribute meta &&
                        string.Equals(meta.Key, "HotReloadSummary", StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(meta.Value))
                    {
                        return meta.Value.Trim();
                    }
                }
            }
            catch (Exception ex) { CoopLog.WarnThrottled("HotReload.ReadSummary", ex); }
            return string.Empty;
        }

        private static void PostReloadTicker(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length <= 95)
            {
                Notification.PostTicker(text, false);
                return;
            }
            GTA.Native.Function.Call(GTA.Native.Hash.BEGIN_TEXT_COMMAND_THEFEED_POST, "CELL_EMAIL_BCON");
            for (int pos = 0; pos < text.Length; pos += 95)
            {
                int len = Math.Min(95, text.Length - pos);
                GTA.Native.Function.Call(GTA.Native.Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text.Substring(pos, len));
            }
            GTA.Native.Function.Call(GTA.Native.Hash.END_TEXT_COMMAND_THEFEED_POST_TICKER, false, true);
        }
#else
        public bool IsSuperseded() => false;
#endif
    }
}
