using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Non-blocking restorer for GTA V Story Mode background controller scripts
    /// (mission_triggerer_a..d, randomchar_controller, re_controller, respawn_controller, etc.)
    /// killed while the player was in Partner mode. Runs automatically when switching
    /// Partner -> Host or disconnecting from Partner mode so Story missions start cleanly
    /// without reloading a save.
    /// </summary>
    internal sealed class SpScriptRestorer
    {
        private readonly Queue<RestorableSpScript> _pending = new Queue<RestorableSpScript>();
        private RestorableSpScript? _current;
        private DateTime _currentRequestedAt = DateTime.MinValue;
        private int _restoredCount;
        private bool _notifyOnComplete;
        private bool _deferredUntilFreeRoam;

        public void BeginRestore(bool notifyIfRestored)
        {
            _pending.Clear();
            _current = null;
            _currentRequestedAt = DateTime.MinValue;
            _restoredCount = 0;
            _notifyOnComplete = notifyIfRestored;

            if (Game.IsMissionActive)
            {
                _deferredUntilFreeRoam = true;
                return;
            }
            _deferredUntilFreeRoam = false;
            EnqueueMissingScripts();
        }

        private void EnqueueMissingScripts()
        {
            if (CleanupDuplicateMissionTriggerers())
            {
                _restoredCount++;
            }

            RestorableSpScript[] list = WantedSyncPolicy.HostRestorableSpScripts;
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, list[i].Hash) == 0)
                    {
                        _pending.Enqueue(list[i]);
                    }
                }
                catch (Exception ex) { CoopLog.WarnThrottled("SpScriptRestorer.BeginRestore", ex); }
            }
            FinishIfEmpty();
        }

        private static bool CleanupDuplicateMissionTriggerers()
        {
            try
            {
                int total = 0;
                string[] triggerers = WantedSyncPolicy.MissionTriggererScripts;
                for (int i = 0; i < triggerers.Length; i++)
                {
                    int hash = unchecked((int)WeaponAttachmentCatalog.ComputeJoaat(triggerers[i]));
                    total += Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, hash);
                }
                if (!WantedSyncPolicy.ShouldResetMissionTriggerers(total)) return false;

                for (int i = 0; i < triggerers.Length; i++)
                {
                    Function.Call(Hash.FORCE_CLEANUP_FOR_ALL_THREADS_WITH_THIS_NAME,
                        triggerers[i], WantedSyncPolicy.SpToMpForceCleanupFlag);
                }
                return true;
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("SpScriptRestorer.CleanupDuplicateMissionTriggerers", ex);
                return false;
            }
        }

        /// <summary>
        /// Suppresses local SP ambient/mission scripts on Partner clients. Uses GTA V's graceful
        /// FORCE_CLEANUP_FLAG_SP_TO_MP (2) for mission_triggerer_{a..d} after a short grace window
        /// so Story Mode trigger globals never wedge if this player later switches Partner -> Host.
        /// </summary>
        public static void SuppressPartnerSpScripts(DateTime partnerEnteredAt, DateTime now)
        {
            double secondsInPartner = partnerEnteredAt == DateTime.MinValue
                ? WantedSyncPolicy.PartnerMissionTriggerGraceSeconds
                : (now - partnerEnteredAt).TotalSeconds;
            bool suppressTriggerers = WantedSyncPolicy.ShouldSuppressMissionTriggerersNow(secondsInPartner);

            string[] scripts = WantedSyncPolicy.PartnerSuppressedSpScripts;
            for (int i = 0; i < scripts.Length; i++)
            {
                string name = scripts[i];
                if (WantedSyncPolicy.RequiresGracefulForceCleanup(name))
                {
                    if (!suppressTriggerers) continue;
                    Function.Call(Hash.FORCE_CLEANUP_FOR_ALL_THREADS_WITH_THIS_NAME,
                        name, WantedSyncPolicy.SpToMpForceCleanupFlag);
                }
                else
                {
                    Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, name);
                }
            }
        }

        public void Cancel()
        {
            if (_current.HasValue)
            {
                try { Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, _current.Value.Name); }
                catch (Exception ex) { CoopLog.WarnThrottled("SpScriptRestorer.Cancel", ex); }
                _current = null;
            }
            _pending.Clear();
            _restoredCount = 0;
            _notifyOnComplete = false;
            _deferredUntilFreeRoam = false;
        }

        public void Tick(DateTime now)
        {
            if (_deferredUntilFreeRoam)
            {
                if (Game.IsMissionActive) return;
                _deferredUntilFreeRoam = false;
                EnqueueMissingScripts();
            }

            if (!_current.HasValue && _pending.Count == 0) return;

            if (Game.IsMissionActive)
            {
                _deferredUntilFreeRoam = true;
                _pending.Clear();
                if (_current.HasValue)
                {
                    try { Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, _current.Value.Name); }
                    catch (Exception ex) { CoopLog.WarnThrottled("SpScriptRestorer.Defer", ex); }
                    _current = null;
                }
                return;
            }

            if (!_current.HasValue)
            {
                RestorableSpScript next = _pending.Dequeue();
                try
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, next.Hash) > 0)
                    {
                        FinishIfEmpty();
                        return;
                    }
                    Function.Call(Hash.REQUEST_SCRIPT, next.Name);
                    _current = next;
                    _currentRequestedAt = now;
                }
                catch (Exception ex) { CoopLog.WarnThrottled("SpScriptRestorer.Request", ex); }
                return;
            }

            RestorableSpScript cur = _current.Value;
            try
            {
                if (Function.Call<bool>(Hash.HAS_SCRIPT_LOADED, cur.Name))
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, cur.Hash) == 0)
                    {
                        int tid = Function.Call<int>(Hash.START_NEW_SCRIPT, cur.Name, cur.StackSize);
                        if (tid == 0 && cur.StackSize != WantedSyncPolicy.FallbackSpScriptStackSize)
                        {
                            tid = Function.Call<int>(Hash.START_NEW_SCRIPT, cur.Name, WantedSyncPolicy.FallbackSpScriptStackSize);
                        }
                        if (tid != 0) _restoredCount++;
                    }
                    Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, cur.Name);
                    _current = null;
                    FinishIfEmpty();
                    return;
                }

                if ((now - _currentRequestedAt).TotalSeconds >= 2.5)
                {
                    Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, cur.Name);
                    _current = null;
                    FinishIfEmpty();
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("SpScriptRestorer.Tick", ex);
                _current = null;
                FinishIfEmpty();
            }
        }

        public static void RestoreImmediatelyBestEffort()
        {
            if (Game.IsMissionActive) return;
            RestorableSpScript[] list = WantedSyncPolicy.HostRestorableSpScripts;
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, list[i].Hash) > 0)
                        continue;
                    Function.Call(Hash.REQUEST_SCRIPT, list[i].Name);
                    if (Function.Call<bool>(Hash.HAS_SCRIPT_LOADED, list[i].Name))
                    {
                        int tid = Function.Call<int>(Hash.START_NEW_SCRIPT, list[i].Name, list[i].StackSize);
                        if (tid == 0 && list[i].StackSize != WantedSyncPolicy.FallbackSpScriptStackSize)
                        {
                            Function.Call<int>(Hash.START_NEW_SCRIPT, list[i].Name, WantedSyncPolicy.FallbackSpScriptStackSize);
                        }
                        Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, list[i].Name);
                    }
                }
                catch (Exception ex) { CoopLog.WarnThrottled("SpScriptRestorer.RestoreImmediately", ex); }
            }
        }

        private void FinishIfEmpty()
        {
            if (_pending.Count == 0 && !_current.HasValue && _notifyOnComplete)
            {
                _notifyOnComplete = false;
                if (_restoredCount > 0)
                {
                    Notification.PostTicker(
                        "~g~Grand Coop V:~w~ Restored " + _restoredCount + " Story mission trigger(s) — missions are ready!",
                        false);
                }
            }
        }
    }
}
