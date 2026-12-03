using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    public partial class StoryCoopSyncClient
    {
        // ============================================================
        // HOST: VERSION-INDEPENDENT DIALOGUE GLOBAL AUTO-DISCOVERY
        // ============================================================
        private void DiscoverDialogueGlobals()
        {
            if (_dialogueDiscoveryDone) return;
            _dialogueDiscoveryDone = true;

            try
            {
                // Exact Rockstar dialogue_handler.ysc array-length fingerprint:
                // base - 421 == 70 (line labels), base == 16 (active speakers),
                // base + 165 == 16 (queued speakers), base + 336 == 30, base + 517 == 30
                for (int b = 18000; b <= 26500; b++)
                {
                    if (ReadGlobalInt(b) != 16) continue;
                    if (ReadGlobalInt(b + 165) != 16) continue;
                    if (ReadGlobalInt(b - 421) == 70 &&
                        ReadGlobalInt(b + 336) == 30 &&
                        ReadGlobalInt(b + 517) == 30)
                    {
                        _dialogueBase = b;
                        if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Auto-discovered dialogue_handler base global = " + b);
                        return;
                    }
                }
                // Secondary fallback if only 16 / 16 / -99 matches
                for (int b = 18000; b <= 26500; b++)
                {
                    if (ReadGlobalInt(b) == 16 &&
                        ReadGlobalInt(b + 165) == 16 &&
                        ReadGlobalInt(b + 161) == -99)
                    {
                        _dialogueBase = b;
                        if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Fallback dialogue_handler base global = " + b);
                        return;
                    }
                }
                if (API.Logger != null) API.Logger.Warning("[StoryCoopSync] Could not auto-discover dialogue_handler global base");
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.DiscoverDialogueGlobals", coopEx); }
        }

        private static int ReadGlobalInt(int index)
        {
            try
            {
                GlobalVariable gv = GlobalVariable.Get(index);
                if (gv.MemoryAddress == IntPtr.Zero) return 0;
                return gv.Read<int>();
            }
            catch { return 0; }
        }

        private static string ReadGlobalString(int index, int maxLen)
        {
            try
            {
                GlobalVariable gv = GlobalVariable.Get(index);
                IntPtr addr = gv.MemoryAddress;
                if (addr == IntPtr.Zero) return "";
                StringBuilder sb = new StringBuilder(maxLen);
                for (int i = 0; i < maxLen; i++)
                {
                    byte b = Marshal.ReadByte(addr, i);
                    if (b == 0) break;
                    if (b < 32 || b > 126) return "";
                    sb.Append((char)b);
                }
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        // ============================================================
        // HOST: PER-FRAME CUTSCENE TRANSITIONS & 200ms DIALOGUE CAPTURE
        // ============================================================
        private void TickHostCutsceneState()
        {
            bool csPlaying = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            if (csPlaying)
            {
                if (!_hostCutsceneActive)
                {
                    _hostCutsceneActive = true;
                    _hostWaitControlAfterCutscene = false;
                    _hostControlRegainedAt = DateTime.MinValue;
                    _hostCutsceneSentName = "";
                    _hostCutsceneStartTime = DateTime.UtcNow;
                    SnapshotHostPreCutsceneRemoteVehicles();
                    _outfitSync.SyncHostLiveCutsceneOutfits(true);
                }
                HideSyncedEntitiesDuringCutscene();
            }
            else if (_hostCutsceneActive)
            {
                _hostCutsceneActive = false;
                _hostCutsceneEndedAt = DateTime.UtcNow;
                RestoreHiddenCutsceneEntities();
                _hostCutsceneSentName = "";
                _outfitSync.ClearHostCutsceneOutfitSigs();
                SendHostCutsceneStop();
                _hostWaitControlAfterCutscene = true;
                _hostControlRegainedAt = DateTime.MinValue;
                ProtectHostAllyMissionVehicles();
                GuardHostAgainstDuplicateRemoteVehicles();
            }
            else if (_hiddenForCutscene.Count > 0)
            {
                RestoreHiddenCutsceneEntities();
            }
        }

        private void CheckHostDialogueAndCutscene()
        {
            // 1. Cutscene name resolution + periodic outfit sync (transitions handled per-frame in TickHostCutsceneState)
            if (_hostCutsceneActive)
            {
                _outfitSync.SyncHostLiveCutsceneOutfits(false);

                if (string.IsNullOrEmpty(_hostCutsceneSentName) && (DateTime.UtcNow - _hostCutsceneStartTime).TotalSeconds <= 4.0)
                {
                    bool playing = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
                    if (playing || (DateTime.UtcNow - _hostCutsceneStartTime).TotalSeconds >= 1.2)
                    {
                        for (int i = 0; i < CutsceneNames.All.Length; i++)
                        {
                            string cname = CutsceneNames.All[i];
                            if (!Function.Call<bool>(Hash.HAS_THIS_CUTSCENE_LOADED, cname)) continue;
                            int sec = playing ? Function.Call<int>(Hash.GET_CUTSCENE_SECTION_PLAYING) : 0;
                            _hostCutsceneSentName = cname;
                            _lastHostCutsceneSec = sec;
                            _outfitSync.SyncHostLiveCutsceneOutfits(true);
                            string payload = CutsceneSectionPolicy.EncodeStartPayload(cname, sec, false);
                            API.SendCustomEvent(EVT_CUTSCENE_START, payload);
                            if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Captured cutscene: " + payload);
                            break;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(_hostCutsceneSentName) && Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
                {
                    int curSec = Function.Call<int>(Hash.GET_CUTSCENE_SECTION_PLAYING);
                    if (CutsceneSectionPolicy.ShouldJumpCutsceneSection(_lastHostCutsceneSec, curSec))
                        API.SendCustomEvent(EVT_CUTSCENE_START, CutsceneSectionPolicy.EncodeStartPayload(_hostCutsceneSentName, curSec, true));
                    if (curSec >= 0) _lastHostCutsceneSec = curSec;
                }
            }

            // 2. Mission Dialogue Audio + Subtitles capture (scripted conversations AND cellphone calls)
            bool isPhoneCall = Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING);
            bool convOngoing = isPhoneCall || Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING);
            long nowMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            if (convOngoing)
            {
                if (!_dialogueDiscoveryDone) DiscoverDialogueGlobals();
                if (_dialogueBase > 0)
                {
                    string textBlock = ReadGlobalString(_dialogueBase + 787, 24);
                    string rootLabel = ReadGlobalString(_dialogueBase + 330, 24);

                    // Same textBlock|rootLabel is sent at most once per cooldown (repeating banter roots flicker between lines).
                    if (!string.IsNullOrEmpty(textBlock) && !string.IsNullOrEmpty(rootLabel) &&
                        _dialogueGate.OnOngoing(textBlock + "|" + rootLabel, nowMs))
                    {
                        SendHostDialogueStart(textBlock, rootLabel, isPhoneCall);
                    }
                }
            }
            else if (_dialogueGate.OnIdle(nowMs))
            {
                API.SendCustomEvent(EVT_DIALOGUE_STOP);
            }
        }

        private void SendHostDialogueStart(string textBlock, string rootLabel, bool isPhoneCall)
        {
            // Gather active speakers (slots 0..15)
            StringBuilder spkSb = new StringBuilder();
            for (int i = 0; i <= 15; i++)
            {
                int entry = _dialogueBase + 1 + i * 10;
                if (ReadGlobalInt(entry + 7) == 1)
                {
                    string voice = ReadGlobalString(entry + 1, 24);
                    if (!string.IsNullOrEmpty(voice))
                    {
                        if (spkSb.Length > 0) spkSb.Append('|');
                        spkSb.Append(i).Append(':').Append(voice);
                    }
                }
            }

            // Gather resolved line labels from Global_21293 (base - 421)
            StringBuilder lineSb = new StringBuilder();
            for (int j = 0; j < 40; j++)
            {
                string lbl = ReadGlobalString(_dialogueBase - 421 + 1 + j * 6, 24);
                if (string.IsNullOrEmpty(lbl) || lbl == "END") break;
                if (lineSb.Length > 0) lineSb.Append('|');
                lineSb.Append(lbl);
            }

            // The optional 5th argument keeps non-phone dialogue byte-compatible with older clients.
            _lastSyncedDialogueTag = textBlock + ":" + rootLabel;
            if (isPhoneCall) API.SendCustomEvent(EVT_DIALOGUE_START, textBlock, rootLabel, spkSb.ToString(), lineSb.ToString(), true);
            else API.SendCustomEvent(EVT_DIALOGUE_START, textBlock, rootLabel, spkSb.ToString(), lineSb.ToString());
            if (API.Logger != null) API.Logger.Info("[StoryCoopSync] Captured " + (isPhoneCall ? "phone call: " : "dialogue: ") + textBlock + " / " + rootLabel + " (" + spkSb + ")");
        }

        // ============================================================
        // BUDDY: NATIVE DIALOGUE & CUTSCENE REPLAY HANDLERS
        // ============================================================
        private void OnDialogueStartReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !_mediaSyncEnabled || e.Args == null || e.Args.Length < 3) return;
            string block = e.Args[0] as string ?? "";
            string root = e.Args[1] as string ?? "";
            string speakers = e.Args[2] as string ?? "";
            string lines = e.Args.Length >= 4 ? (e.Args[3] as string ?? "") : "";
            if (string.IsNullOrEmpty(block) || string.IsNullOrEmpty(root)) return;
            _lastSyncedDialogueTag = block + ":" + root;
            bool hostSawPhone = SafeArgs.TryGetBool(e.Args, 4, out bool phoneFlag) && phoneFlag;
            bool isPhone = DialogueSyncPolicy.IsPhoneCall(hostSawPhone, root);

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingDlg = true;
                _pendingDlgBlock = block;
                _pendingDlgRoot = root;
                _pendingDlgSpeakers = speakers;
                _pendingDlgLines = lines;
                _pendingDlgPhone = isPhone;
                _pendingDlgSlot = 7;
                _pendingDlgRequestedAt = DateTime.UtcNow;

                Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, block, 7);
            });
        }

        private void OnDialogueStopReceived(CustomEventReceivedArgs e)
        {
            if (!_running) return;
            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingDlg = false;
                if (Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING))
                {
                    Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
                }
            });
        }

        private void TickPendingDialogue()
        {
            if (!_pendingDlg || _isHost) return;

            double elapsed = (DateTime.UtcNow - _pendingDlgRequestedAt).TotalMilliseconds;
            bool loaded = Function.Call<bool>(Hash.HAS_ADDITIONAL_TEXT_LOADED, _pendingDlgSlot);

            if (!loaded)
            {
                // Fallback to slot 6 if slot 7 didn't load within 700ms
                if (elapsed > 700 && _pendingDlgSlot == 7)
                {
                    _pendingDlgSlot = 6;
                    Function.Call(Hash.REQUEST_ADDITIONAL_TEXT, _pendingDlgBlock, 6);
                }
                else if (elapsed > 3500)
                {
                    _pendingDlg = false;
                    SendTelemetry("DLG_TIMEOUT block=" + _pendingDlgBlock + " root=" + _pendingDlgRoot);
                }
                return;
            }

            _pendingDlg = false;

            try
            {
                if (Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING))
                {
                    Function.Call(Hash.STOP_SCRIPTED_CONVERSATION, false);
                }

                Function.Call(Hash.CREATE_NEW_SCRIPTED_CONVERSATION);

                int defaultSpeaker = 0;
                bool hasDefaultSpeaker = false;
                if (!string.IsNullOrEmpty(_pendingDlgSpeakers))
                {
                    string[] spkParts = _pendingDlgSpeakers.Split('|');
                    for (int i = 0; i < spkParts.Length; i++)
                    {
                        int colon = spkParts[i].IndexOf(':');
                        if (colon <= 0) continue;
                        int slot;
                        if (!int.TryParse(spkParts[i].Substring(0, colon), out slot)) continue;
                        string voice = spkParts[i].Substring(colon + 1);
                        if (string.IsNullOrEmpty(voice)) continue;

                        Function.Call(Hash.ADD_PED_TO_CONVERSATION, slot, 0, voice);
                        if (!hasDefaultSpeaker)
                        {
                            defaultSpeaker = slot;
                            hasDefaultSpeaker = true;
                        }
                    }
                }

                string slData = "";
                string slLabel = _pendingDlgRoot + "SL";
                if (Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, slLabel))
                {
                    slData = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, slLabel) ?? "";
                }

                int added = 0;
                List<string> lineLabels = new List<string>();
                if (!string.IsNullOrEmpty(_pendingDlgLines))
                {
                    string[] rawLines = _pendingDlgLines.Split('|');
                    for (int i = 0; i < rawLines.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(rawLines[i])) lineLabels.Add(rawLines[i]);
                    }
                }

                if (lineLabels.Count > 0)
                {
                    for (int i = 0; i < lineLabels.Count; i++)
                    {
                        string lbl = lineLabels[i];
                        string audioLbl = lbl + "A";
                        if (!Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, audioLbl)) continue;

                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, audioLbl);
                        if (string.IsNullOrEmpty(audioFile)) continue;

                        int spk = GetSlIndex(slData, i * 3, defaultSpeaker);
                        int lst = GetSlIndex(slData, i * 3 + 1, 0);
                        int aud = GetSlIndex(slData, i * 3 + 2, 1);
                        string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, lbl) ? lbl : audioFile;

                        AddConversationLine(spk, audioFile, sub, lst, aud, false, _pendingDlgPhone);
                        added++;
                    }
                }

                if (added == 0)
                {
                    // Standard numbered lines: ROOT_1A, ROOT_2A, ...
                    for (int i = 0; i < 40; i++)
                    {
                        string lbl = _pendingDlgRoot + "_" + (i + 1);
                        string audioLbl = lbl + "A";
                        if (!Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, audioLbl)) break;

                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, audioLbl);
                        if (string.IsNullOrEmpty(audioFile)) break;

                        int spk = GetSlIndex(slData, i * 3, defaultSpeaker);
                        int lst = GetSlIndex(slData, i * 3 + 1, 0);
                        int aud = GetSlIndex(slData, i * 3 + 2, 1);
                        string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, lbl) ? lbl : audioFile;

                        AddConversationLine(spk, audioFile, sub, lst, aud, false, _pendingDlgPhone);
                        added++;
                    }
                }

                if (added == 0)
                {
                    // Single-line conversation: ROOTA
                    string singleAudioLbl = _pendingDlgRoot + "A";
                    if (Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, singleAudioLbl))
                    {
                        string audioFile = Function.Call<string>(Hash.GET_FILENAME_FOR_AUDIO_CONVERSATION, singleAudioLbl);
                        if (!string.IsNullOrEmpty(audioFile))
                        {
                            int spk = GetSlIndex(slData, 0, defaultSpeaker);
                            int lst = GetSlIndex(slData, 1, 0);
                            int aud = GetSlIndex(slData, 2, 1);
                            string sub = Function.Call<bool>(Hash.DOES_TEXT_LABEL_EXIST, _pendingDlgRoot) ? _pendingDlgRoot : audioFile;

                            AddConversationLine(spk, audioFile, sub, lst, aud, true, _pendingDlgPhone);
                            added++;
                        }
                    }
                }

                if (added > 0)
                {
                    // Phone calls need the phone pipeline: START_SCRIPT_CONVERSATION would play 3D speech from ped 0 at (0,0,0).
                    if (_pendingDlgPhone) Function.Call(Hash.START_SCRIPT_PHONE_CONVERSATION, true, true);
                    else Function.Call(Hash.START_SCRIPT_CONVERSATION, true, true, false, false);
                }
                SendTelemetry("DLG_REPLAY block=" + _pendingDlgBlock + " root=" + _pendingDlgRoot + " slot=" + _pendingDlgSlot + " added=" + added + " slLen=" + slData.Length + (_pendingDlgPhone ? " phone=1" : ""));
            }
            catch (Exception ex) { SendTelemetry("DLG_ERR: " + ex.Message); }
        }

        // headset + pad-call flags route the line through the phone/headset path instead of world-space speech.
        private static void AddConversationLine(int spk, string audioFile, string sub, int lst, int aud, bool single, bool phone)
        {
            Function.Call(Hash.ADD_LINE_TO_CONVERSATION, spk, audioFile, sub, lst, aud, single, phone, phone, false, 0, false, false, false);
        }

        private static int GetSlIndex(string sl, int pos, int fallback)
        {
            if (string.IsNullOrEmpty(sl) || pos < 0 || pos >= sl.Length) return fallback;
            char c = sl[pos];
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'Z') return 10 + (c - 'A');
            if (c >= 'a' && c <= 'z') return 10 + (c - 'a');
            return fallback;
        }

        private void SnapshotHostPreCutsceneRemoteVehicles()
        {
            _hostPreCutsceneRemoteVehIds.Clear();
            _hostCutsceneSpawnedRemoteVehIds.Clear();
            if (!_isHost || _vehsByIdField == null) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null) return;
                foreach (KeyValuePair<int, SyncedVehicle> kv in dv)
                {
                    if (kv.Value != null && !kv.Value.IsLocal)
                    {
                        _hostPreCutsceneRemoteVehIds.Add(kv.Key);
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.SnapshotHostPreCutsceneRemoteVehicles", coopEx); }
        }

        private void HideSyncedEntitiesDuringCutscene()
        {
            try
            {
                // Hide floating RAGECOOP player nametags during cutscenes on BOTH Host & Buddy
                SetPlayerNameTagsVisible(false);

                if (_isHost)
                {
                    // On HOST: hide ALL remote synced peds coming back from Buddies (remote players + cutscene actors!)
                    // using cutscene visibility + alpha=0 so Host NEVER sees doubled cutscene actors,
                    // and alpha resets cleanly on the exact frame the cutscene ends!
                    if (_pedsByIdField != null)
                    {
                        Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                        if (d != null)
                        {
                            foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
                            {
                                if (sp != null && !sp.IsLocal && sp.MainPed != null && sp.MainPed.Exists())
                                {
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, sp.MainPed.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_ALPHA, sp.MainPed.Handle, 0, false);
                                    if (!_hiddenForCutscene.Contains(sp.MainPed))
                                        _hiddenForCutscene.Add(sp.MainPed);
                                }
                            }
                        }
                    }
                    // Also hide, ghost, and fire/explosion-proof remote synced vehicles from Buddy during Host cutscenes
                    // so Buddy's cutscene vehicles can NEVER clip into or detonate Host's cutscene planes/vehicles!
                    if (_vehsByIdField != null)
                    {
                        Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                        if (dv != null)
                        {
                            foreach (SyncedVehicle sv in new List<SyncedVehicle>(dv.Values))
                            {
                                if (sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                                {
                                    Vehicle rv = sv.MainVehicle;
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, rv.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                                    Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                                    Function.Call(Hash.SET_ENTITY_PROOFS, rv.Handle, true, true, true, true, true, true, true, true);
                                    if (!_hostPreCutsceneRemoteVehIds.Contains(sv.ID) && !_activeWingmanSyncIds.Contains(sv.ID))
                                    {
                                        // Spawned BY Buddy's cutscene -> guaranteed duplicate! Freeze & banish immediately; NEVER restore collision!
                                        _hostCutsceneSpawnedRemoteVehIds.Add(sv.ID);
                                        rv.IsPositionFrozen = true;
                                        rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                                    }
                                    else
                                    {
                                        if (!_hiddenForCutscene.Contains(rv))
                                            _hiddenForCutscene.Add(rv);
                                        if (!_collisionDisabledCutsceneVehs.Contains(rv))
                                            _collisionDisabledCutsceneVehs.Add(rv);
                                    }
                                }
                            }
                        }
                    }
                    return;
                }

                // On BUDDY: hide synced PED clones from Host so cutscene actors don't double,
                // while KEEPING synced vehicles visible inside the cutscene!
                if (_pedsByIdField != null)
                {
                    Dictionary<int, SyncedPed> d = _pedsByIdField.GetValue(null) as Dictionary<int, SyncedPed>;
                    if (d != null)
                    {
                        foreach (SyncedPed sp in new List<SyncedPed>(d.Values))
                        {
                            if (sp != null && !sp.IsLocal && sp.MainPed != null && sp.MainPed.Exists())
                            {
                                if (sp.MainPed.IsVisible)
                                {
                                    sp.MainPed.IsVisible = false;
                                    _hiddenForCutscene.Add(sp.MainPed);
                                }
                            }
                        }
                    }
                }
                if (_vehsByIdField != null)
                {
                    Dictionary<int, SyncedVehicle> d = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (d != null)
                    {
                        foreach (SyncedVehicle sv in new List<SyncedVehicle>(d.Values))
                        {
                            if (sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                // Hide remote synced world vehicles during cutscenes so they NEVER double-up
                                // on top of the cutscene's own animated vehicles!
                                if (sv.MainVehicle.IsVisible)
                                {
                                    sv.MainVehicle.IsVisible = false;
                                    Function.Call(Hash.SET_ENTITY_VISIBLE_IN_CUTSCENE, sv.MainVehicle.Handle, false, false);
                                    _hiddenForCutscene.Add(sv.MainVehicle);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.HideSyncedEntitiesDuringCutscene", coopEx); }
        }

        private void RestoreHiddenCutsceneEntities()
        {
            SetPlayerNameTagsVisible(true);

            // On HOST: FIRST purge every remote vehicle that was spawned by Buddy's cutscene BEFORE restoring any collision!
            // Re-enabling collision on cutscene-cloned planes (like Cuban 800s in Nervous Ron) detonated Ron's plane on frame 0!
            if (_isHost && _vehsByIdField != null && _hostCutsceneSpawnedRemoteVehIds.Count > 0)
            {
                try
                {
                    Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                    if (dv != null)
                    {
                        foreach (int csId in new List<int>(_hostCutsceneSpawnedRemoteVehIds))
                        {
                            SyncedVehicle sv;
                            if (dv.TryGetValue(csId, out sv) && sv != null && !sv.IsLocal && sv.MainVehicle != null && sv.MainVehicle.Exists())
                            {
                                Vehicle rv = sv.MainVehicle;
                                int mHash = rv.Model.Hash;
                                Function.Call(Hash.SET_ENTITY_COLLISION, rv.Handle, false, false);
                                Function.Call(Hash.SET_ENTITY_ALPHA, rv.Handle, 0, false);
                                rv.IsPositionFrozen = true;
                                rv.PositionNoOffset = new Vector3(0f, 0f, -500f);
                                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, rv.Handle, true, true);
                                rv.Delete();
                                _delVehsCount++;
                                _dupVehKillsCount++;
                                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", csId);
                                SendDiag("CS_DUP_PURGE", string.Format(CultureInfo.InvariantCulture,
                                    "rvId={0} model=0x{1:X} total={2}", csId, mHash, _dupVehKillsCount), 0.5);
                            }
                            else
                            {
                                API.SendCustomEvent(EVT_COOP_CMD, "KILL_DUP_VEH", csId);
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RestoreHiddenCutsceneEntities.UnhidePeds", coopEx); }
            }

            // Build list of nearby local Host mission vehicles so we apply pairwise no-collision BEFORE restoring world collision
            List<Vehicle> hostMissionVehs = null;
            if (_isHost)
            {
                try
                {
                    Ped me = Game.Player.Character;
                    if (me != null && me.Exists())
                    {
                        Vehicle[] allNear = World.GetNearbyVehicles(me.Position, 160f);
                        if (allNear != null && allNear.Length > 0)
                        {
                            hostMissionVehs = new List<Vehicle>();
                            for (int k = 0; k < allNear.Length; k++)
                            {
                                Vehicle lv = allNear[k];
                                if (lv == null || !lv.Exists() || IsRemoteSyncedVehicle(lv.Handle)) continue;
                                if (Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, lv.Handle))
                                    hostMissionVehs.Add(lv);
                            }
                        }
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RestoreHiddenCutsceneEntities.UnhideVehs", coopEx); }
            }

            for (int i = 0; i < _hiddenForCutscene.Count; i++)
            {
                try
                {
                    if (_hiddenForCutscene[i] != null && _hiddenForCutscene[i].Exists())
                    {
                        Function.Call(Hash.RESET_ENTITY_ALPHA, _hiddenForCutscene[i].Handle);
                        _hiddenForCutscene[i].IsVisible = true;
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RestoreHiddenCutsceneEntities.ReshowNametags", coopEx); }
            }
            for (int i = 0; i < _collisionDisabledCutsceneVehs.Count; i++)
            {
                try
                {
                    Vehicle cv = _collisionDisabledCutsceneVehs[i];
                    if (cv != null && cv.Exists())
                    {
                        // Pre-apply pairwise no-collision against EVERY Host mission vehicle BEFORE turning world collision back on!
                        if (hostMissionVehs != null)
                        {
                            for (int m = 0; m < hostMissionVehs.Count; m++)
                            {
                                Vehicle lv = hostMissionVehs[m];
                                if (lv != null && lv.Exists() && lv.Handle != cv.Handle)
                                {
                                    float noColRad = Math.Max(GetVehicleNoColRadius(cv), GetVehicleNoColRadius(lv));
                                    if (cv.Position.DistanceTo(lv.Position) < noColRad + 6f)
                                    {
                                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, cv.Handle, lv.Handle, true);
                                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, lv.Handle, cv.Handle, true);
                                    }
                                }
                            }
                        }
                        Function.Call(Hash.SET_ENTITY_PROOFS, cv.Handle, false, false, false, false, false, false, false, false);
                        Function.Call(Hash.SET_ENTITY_COLLISION, cv.Handle, true, true);
                    }
                }
                catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RestoreHiddenCutsceneEntities.CleanupStandIns", coopEx); }
            }
            _collisionDisabledCutsceneVehs.Clear();
            _hiddenForCutscene.Clear();
            _outfitSync.CleanupCutsceneStandInPeds();
            try
            {
                Ped me = Game.Player.Character;
                if (me != null && me.Exists()) me.IsVisible = true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.RestoreHiddenCutsceneEntities.RestoreLocalVis", coopEx); }
        }

        private void OnCutsceneStartReceived(CustomEventReceivedArgs e)
        {
            if (!_running || !_mediaSyncEnabled || e.Args == null || e.Args.Length < 1) return;
            if (!CutsceneSectionPolicy.TryParsePayload(e.Args[0] as string ?? "", out string cname, out int startSec, out bool isJump)) return;
            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                int mask = CutsceneSectionPolicy.ComputePlaybackListMaskFromSection(startSec);
                if (isJump)
                {
                    if (!_buddyPlayingCutscene || cname != _activeCutsceneName || mask == 0 ||
                        Function.Call<int>(Hash.GET_CUTSCENE_SECTION_PLAYING) >= startSec) return;
                    _buddyPlayingCutscene = false;
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                    Function.Call(Hash.REMOVE_CUTSCENE);
                    _pendingCutscene = cname;
                    _pendingCutsceneRequestedAt = DateTime.UtcNow;
                    Function.Call(Hash.REQUEST_CUTSCENE_WITH_PLAYBACK_LIST, cname, mask, 8);
                    return;
                }
                if (cname == _pendingCutscene || (_buddyPlayingCutscene && cname == _activeCutsceneName) ||
                    (cname == _activeCutsceneName && (DateTime.UtcNow - _lastCutsceneStartAt).TotalSeconds < 10.0)) return;
                _pendingCutscene = cname;
                _pendingCutsceneRequestedAt = DateTime.UtcNow;
                _outfitSync.PreloadCutsceneStandInModels();
                if (mask != 0) Function.Call(Hash.REQUEST_CUTSCENE_WITH_PLAYBACK_LIST, cname, mask, 8);
                else Function.Call(Hash.REQUEST_CUTSCENE, cname, 8);
            });
        }

        private void GetHostPositionAndVehicleSyncInfo(out Vector3 pos, out bool inVeh, out int vehSyncId, out int freeSeatIdx)
        {
            pos = Vector3.Zero;
            inVeh = false;
            vehSyncId = 0;
            freeSeatIdx = -1;

            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            pos = me.Position;
            if (me.IsInVehicle() && me.CurrentVehicle != null && me.CurrentVehicle.Exists())
            {
                inVeh = true;
                Vehicle v = me.CurrentVehicle;
                VehicleSeat freeSeat;
                if (TryFindFreePassengerSeat(v, out freeSeat))
                {
                    freeSeatIdx = (int)freeSeat;
                    v.LockStatus = VehicleLockStatus.Unlocked;
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, v.Handle, 1);
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED_FOR_ALL_PLAYERS, v.Handle, false);
                }
                if (_getVehicleByHandle != null)
                {
                    try
                    {
                        SyncedVehicle sv = _getVehicleByHandle.Invoke(null, new object[] { v.Handle }) as SyncedVehicle;
                        if (sv != null && sv.ID != 0)
                        {
                            ForceSendVehicleFullSyncNow(sv);
                            vehSyncId = sv.ID;
                        }
                    }
                    catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.GetHostPositionAndVehicleSyncInfo", coopEx); }
                }
            }
        }

        private static bool IsPedInAircraftOrParachute(Ped p)
        {
            if (p == null || !p.Exists()) return false;
            try
            {
                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                {
                    Vehicle v = p.CurrentVehicle;
                    if (v.IsPlane || v.IsHelicopter) return true;
                }
                int chute = Function.Call<int>(Hash.GET_PED_PARACHUTE_STATE, p.Handle);
                if (chute > 0) return true;
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.IsPedInAircraftOrParachute", coopEx); }
            return false;
        }

        private static bool TryFindSafeGroundZ(Vector3 refPos, bool allowDeepDrop, out float groundZ)
        {
            groundZ = refPos.Z;
            float[] offsets = allowDeepDrop
                ? new float[] { 2.5f, 12.0f, 50.0f, 200.0f, 600.0f }
                : new float[] { 2.5f, 10.0f, 30.0f };

            for (int i = 0; i < offsets.Length; i++)
            {
                float probeZ = refPos.Z + offsets[i];
                if (probeZ > 1200f) probeZ = 1200f;
                OutputArgument outZ = new OutputArgument();
                bool ok = Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, refPos.X, refPos.Y, probeZ, outZ, false);
                if (ok)
                {
                    float gz = outZ.GetResult<float>();
                    if (Math.Abs(gz) < 0.001f && Math.Abs(refPos.Z) > 6.0f) continue;
                    if (gz > -180f && gz < 1200f)
                    {
                        if (!allowDeepDrop && Math.Abs(gz - refPos.Z) > 15f) continue;
                        groundZ = gz;
                        return true;
                    }
                }
            }

            if (allowDeepDrop)
            {
                OutputArgument outHigh = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, refPos.X, refPos.Y, 900.0f, outHigh, false))
                {
                    float gz = outHigh.GetResult<float>();
                    if (Math.Abs(gz) >= 0.001f && gz > -180f && gz < 1200f)
                    {
                        groundZ = gz;
                        return true;
                    }
                }
            }

            return false;
        }

        private void SendHostCutsceneStop()
        {
            if (!_isHost || !_running) return;
            Vector3 pos;
            bool inVeh;
            int vehSyncId;
            int freeSeatIdx;
            GetHostPositionAndVehicleSyncInfo(out pos, out inVeh, out vehSyncId, out freeSeatIdx);

            // Guard against transient cutscene staging Z up in the sky if Host is on foot / ground car
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && !IsPedInAircraftOrParachute(me) && !inVeh)
            {
                float hAbove = Function.Call<float>(Hash.GET_ENTITY_HEIGHT_ABOVE_GROUND, me.Handle);
                if (hAbove > 4.0f || Function.Call<bool>(Hash.IS_ENTITY_IN_AIR, me.Handle))
                {
                    float gz;
                    if (TryFindSafeGroundZ(pos, true, out gz))
                    {
                        pos.Z = gz + 0.25f;
                    }
                }
            }

            API.SendCustomEvent(EVT_CUTSCENE_STOP, pos.X, pos.Y, pos.Z, inVeh, vehSyncId, freeSeatIdx);
        }

        private static bool IsStoryProtagonistModel(int modelHash)
        {
            return modelHash == unchecked((int)PedHash.Michael) ||
                   modelHash == unchecked((int)PedHash.Franklin) ||
                   modelHash == unchecked((int)PedHash.Trevor);
        }

        private void CheckHostProtagonistSwitch()
        {
            if (!_isHost || !_running) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;

            if (me.IsDead)
            {
                _lastHostTrackPos = Vector3.Zero;
                _pendingHostSwitchRegroup = false;
                return;
            }

            // Cutscenes handle their own smooth post-cutscene regroup via EVT_CUTSCENE_STOP
            if (Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING))
            {
                _lastHostTrackModelHash = me.Model.Hash;
                _lastHostTrackPos = me.Position;
                _pendingHostSwitchRegroup = false;
                return;
            }

            // Wait for sky-zoom character switch transition to finish landing on the new protagonist
            if (Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS))
            {
                _pendingHostSwitchRegroup = true;
                return;
            }

            // Wait until Host ACTUALLY regains gameplay control after a cutscene (handles fades, teleports,
            // North Yankton -> Los Santos jumps, interior exits) and snap Partner RIGHT NEXT TO HOST!
            if (_hostWaitControlAfterCutscene)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _hostCutsceneEndedAt).TotalSeconds > 18.0)
                {
                    _hostWaitControlAfterCutscene = false;
                    _hostControlRegainedAt = DateTime.MinValue;
                }
                else
                {
                    bool hasControl = Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player.Handle) &&
                                      !Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) &&
                                      !Function.Call<bool>(Hash.IS_SCREEN_FADING_OUT) &&
                                      !Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) &&
                                      !Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS);
                    if (hasControl)
                    {
                        if (_hostControlRegainedAt == DateTime.MinValue)
                        {
                            _hostControlRegainedAt = now;
                        }
                        else if ((now - _hostControlRegainedAt).TotalMilliseconds >= 260.0)
                        {
                            _hostWaitControlAfterCutscene = false;
                            _hostControlRegainedAt = DateTime.MinValue;
                            Vector3 sendPos;
                            bool inVeh;
                            int vehSyncId;
                            int freeSeatIdx;
                            GetHostPositionAndVehicleSyncInfo(out sendPos, out inVeh, out vehSyncId, out freeSeatIdx);
                            if (sendPos.LengthSquared() > 1f)
                            {
                                if (!inVeh && !IsPedInAircraftOrParachute(me))
                                {
                                    float gz;
                                    if (TryFindSafeGroundZ(sendPos, true, out gz)) sendPos.Z = gz + 0.20f;
                                }
                                API.SendCustomEvent(EVT_COOP_CMD, "HOST_CONTROL_REGROUP", sendPos.X, sendPos.Y, sendPos.Z, inVeh, vehSyncId, freeSeatIdx);
                                SendDiag("HOST_CTRL_REGROUP", string.Format(CultureInfo.InvariantCulture,
                                    "pos=({0:F0},{1:F0},{2:F1}) inVeh={3} seat={4}",
                                    sendPos.X, sendPos.Y, sendPos.Z, inVeh ? 1 : 0, freeSeatIdx), 0.5);
                            }
                        }
                    }
                    else
                    {
                        _hostControlRegainedAt = DateTime.MinValue;
                    }
                }
            }

            int curModel = me.Model.Hash;
            Vector3 curPos = me.Position;

            bool switchedProtagonist = _lastHostTrackModelHash != 0 &&
                                       curModel != _lastHostTrackModelHash &&
                                       IsStoryProtagonistModel(_lastHostTrackModelHash) &&
                                       IsStoryProtagonistModel(curModel);

            bool missionTeleport = Game.IsMissionActive &&
                                   _lastHostTrackPos.LengthSquared() > 1f &&
                                   curPos.DistanceTo(_lastHostTrackPos) > 180f;

            if (_pendingHostSwitchRegroup || switchedProtagonist || missionTeleport)
            {
                _pendingHostSwitchRegroup = false;
                DateTime now = DateTime.UtcNow;
                if ((now - _lastHostSwitchRegroupSentAt).TotalSeconds >= 2.5 && curPos.LengthSquared() > 1f)
                {
                    _lastHostSwitchRegroupSentAt = now;
                    Vector3 sendPos;
                    bool inVeh;
                    int vehSyncId;
                    int freeSeatIdx;
                    GetHostPositionAndVehicleSyncInfo(out sendPos, out inVeh, out vehSyncId, out freeSeatIdx);
                    API.SendCustomEvent(EVT_COOP_CMD, "HOST_SWITCH_REGROUP", sendPos.X, sendPos.Y, sendPos.Z, inVeh, vehSyncId, freeSeatIdx);
                    SendTelemetry("HOST_SWITCH_REGROUP model=" + curModel + " warp=" + (missionTeleport ? 1 : 0) + " inVeh=" + (inVeh ? 1 : 0));
                }
            }

            _lastHostTrackModelHash = curModel;
            _lastHostTrackPos = curPos;
        }

        private void HandleKillDupVehCommand(int syncId)
        {
            if (_isHost || !_running || syncId == 0 || _vehsByIdField == null) return;
            if (syncId == _buddyMyWingmanSyncId) return;
            try
            {
                Dictionary<int, SyncedVehicle> dv = _vehsByIdField.GetValue(null) as Dictionary<int, SyncedVehicle>;
                if (dv == null || !dv.ContainsKey(syncId)) return;
                SyncedVehicle sv = dv[syncId];
                if (sv == null || !sv.IsLocal) return;
                Vehicle v = sv.MainVehicle;
                if (v == null || !v.Exists()) return;

                Ped me = Game.Player.Character;
                if (me != null && me.Exists() && me.IsInVehicle() && me.CurrentVehicle == v) return;

                Function.Call(Hash.SET_ENTITY_COLLISION, v.Handle, false, false);
                Function.Call(Hash.SET_ENTITY_ALPHA, v.Handle, 0, false);
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, v.Handle, true, true);
                v.Delete();
                _delVehsCount++;
                SendDiag("BUDDY_KILL_DUP", "id=" + syncId + " m=0x" + v.Model.Hash.ToString("X"), 0.5);
            }
            catch (Exception coopEx) { CoopLog.WarnThrottled("StoryCoopSyncClient.HandleKillDupVehCommand", coopEx); }
        }

        private void OnCutsceneStopReceived(CustomEventReceivedArgs e)
        {
            if (!_running) return;

            CutsceneStopMessage msg = CutsceneStopMessage.Decode(e?.Args);
            bool hasCoords = msg.HasCoords;
            Vector3 hostPos = hasCoords ? new Vector3(msg.X, msg.Y, msg.Z) : Vector3.Zero;
            bool hostInVeh = msg.HostInVehicle;
            int hostVehSyncId = msg.HostVehSyncId;
            int freeSeatIdx = msg.FreeSeatIdx;

            API.QueueAction(() =>
            {
                if (_isHost || !_running) return;
                _pendingCutscene = "";
                _buddyRegroupAt = DateTime.MinValue;

                bool wasInCutscene = _buddyPlayingCutscene ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_ACTIVE) ||
                                     Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);

                if (wasInCutscene)
                {
                    _buddyPlayingCutscene = false;
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                    Function.Call(Hash.REMOVE_CUTSCENE);
                    RestoreHiddenCutsceneEntities();
                }

                Vector3 targetPos = hostPos.LengthSquared() > 1f ? hostPos : _lastSeenHostPos;
                Ped me = Game.Player.Character;
                bool farFromHost = me != null && me.Exists() && targetPos.LengthSquared() > 1f && me.Position.DistanceTo(targetPos) > 10f;
                bool shouldSeat = hostInVeh && freeSeatIdx >= 0 && (me == null || !me.Exists() || !me.IsInVehicle());

                if (wasInCutscene || _protectedForHostCutscene || farFromHost || shouldSeat)
                {
                    _protectedForHostCutscene = false;
                    BeginSmoothRegroup(targetPos, hostInVeh, hostVehSyncId, freeSeatIdx, "cutscene_stop");
                }
            });
        }
    }
}
