using System;
using System.IO;
using GTA.UI;
using GrandCoopV.Core;
using GrandCoopV.Protocol;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Standalone owner of Partner save protection, crash-recovery heartbeats/retries, and server-approved shop purchases.
    internal sealed class PartnerSessionController
    {
        private const double PurchasePruneIntervalSeconds = 1.0;
        private const double RestoreRetryIntervalSeconds = 2.0;
        private const double BaselineHeartbeatIntervalSeconds = 60.0;

        private readonly PartnerSaveGuard _saveGuard;
        private readonly IPartnerSaveBackend _backend;
        private readonly PendingPurchaseTracker _pendingPurchases = new PendingPurchaseTracker(timeoutSeconds: 8);

        private bool _checkedCrashBaselineOnConnect;
        private DateTime _lastPurchasePruneAt = DateTime.MinValue;
        private DateTime _lastRestoreRetryAt = DateTime.MinValue;
        private DateTime _lastHeartbeatAt = DateTime.MinValue;

        public PartnerSessionController()
            : this(new GtaPartnerSaveBackend(), BuildPartnerBaselinePath())
        {
        }

        internal PartnerSessionController(IPartnerSaveBackend backend, string baselineFilePath)
        {
            _backend = backend;
            _saveGuard = new PartnerSaveGuard(baselineFilePath, msg => CoopLog.Warning(msg));
        }

        public bool IsPartnerActive => _saveGuard.IsPartnerActive;
        public int CoopWalletCash => _saveGuard.CoopWalletCash;

        public void EvaluateCrashBaselineOnFirstRole(DateTime nowUtc)
        {
            if (_checkedCrashBaselineOnConnect) return;
            _checkedCrashBaselineOnConnect = true;

            BaselineRecoveryOutcome outcome = _saveGuard.RecoverOrDiscardStaleBaseline(_backend, nowUtc, out string recNotice);
            if (outcome != BaselineRecoveryOutcome.None)
            {
                CoopLog.Info("CrashBaseline[" + outcome + "]: " + (recNotice ?? "completed"));
            }
            if (!string.IsNullOrEmpty(recNotice))
            {
                Notification.PostTicker("~y~Grand Coop V:~w~ " + recNotice, false);
            }
        }

        public void EnterPartnerSession(DateTime nowUtc)
        {
            _saveGuard.EnterPartnerSession(_backend, nowUtc);
            _lastHeartbeatAt = nowUtc;
            RestoreSavedCoopLoadout();
        }

        public void ExitPartnerSession(bool skipRestore)
        {
            if (_saveGuard.IsPartnerActive)
            {
                SaveCoopLoadout();
            }
            if (!_saveGuard.ExitPartnerSession(_backend, skipRestore: skipRestore, out string failNotice) &&
                !string.IsNullOrEmpty(failNotice))
            {
                CoopLog.Warning("ExitPartnerSession: " + failNotice);
                Notification.PostTicker("~r~Grand Coop V:~w~ " + failNotice, false);
            }
        }

        public void SaveCoopLoadout()
        {
            if (!_saveGuard.IsPartnerActive) return;
            try
            {
                string path = BuildPartnerLoadoutPath();
                if (string.IsNullOrWhiteSpace(path)) return;
                GTA.Ped me = GTA.Game.Player.Character;
                if (me == null || !me.Exists()) return;
                System.Collections.Generic.List<SavedWeaponEntry> snap = PlayerModelService.SnapshotPedWeapons(me);
                if (snap != null && snap.Count > 0)
                {
                    PartnerLoadoutPersistence.SaveToFile(path, snap);
                }
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSessionController.SaveCoopLoadout", ex);
            }
        }

        private void RestoreSavedCoopLoadout()
        {
            try
            {
                string path = BuildPartnerLoadoutPath();
                if (string.IsNullOrWhiteSpace(path)) return;
                System.Collections.Generic.List<SavedWeaponEntry> saved = PartnerLoadoutPersistence.LoadFromFile(path);
                if (saved == null || saved.Count == 0) return;
                GTA.Ped me = GTA.Game.Player.Character;
                if (me == null || !me.Exists()) return;
                uint curSel = GTA.Native.Function.Call<uint>(GTA.Native.Hash.GET_SELECTED_PED_WEAPON, me.Handle);
                PlayerModelService.GiveWeaponsToPed(me, saved, curSel);
                CoopLog.Info("Restored Partner co-op loadout (" + saved.Count + " weapons with attachments)");
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSessionController.RestoreSavedCoopLoadout", ex);
            }
        }

        public void Tick(DateTime nowUtc)
        {
            if ((nowUtc - _lastPurchasePruneAt).TotalSeconds >= PurchasePruneIntervalSeconds)
            {
                _lastPurchasePruneAt = nowUtc;
                _pendingPurchases.PruneExpired(nowUtc);
            }

            if (_saveGuard.IsPartnerActive && (nowUtc - _lastHeartbeatAt).TotalSeconds >= BaselineHeartbeatIntervalSeconds)
            {
                _lastHeartbeatAt = nowUtc;
                _saveGuard.RecordSessionHeartbeat(_backend, nowUtc);
            }

            // Never run restore retries while an active Partner session is running
            if (!_saveGuard.IsPartnerActive &&
                _saveGuard.HasPendingRestoreRetry &&
                (nowUtc - _lastRestoreRetryAt).TotalSeconds >= RestoreRetryIntervalSeconds)
            {
                _lastRestoreRetryAt = nowUtc;
                bool ok = _saveGuard.TryRetryPendingRestore(_backend, out string retryNotice);
                if (!string.IsNullOrEmpty(retryNotice))
                {
                    if (ok) CoopLog.Info("CrashBaseline[RetrySucceeded]: " + retryNotice);
                    else CoopLog.Warning("CrashBaseline[RetryExhausted]: " + retryNotice);
                    Notification.PostTicker("~y~Grand Coop V:~w~ " + retryNotice, false);
                }
            }
        }

        public void RequestShopPurchase(bool isRunning, int price, Action onApproved, Action<string> onDenied)
        {
            if (price <= 0)
            {
                onApproved?.Invoke();
                return;
            }
            if (!isRunning)
            {
                onDenied?.Invoke("Not connected to Grand Coop V session.");
                return;
            }
            int knownBalance = _saveGuard.CoopWalletCash;
            if (knownBalance >= 0 && knownBalance < price)
            {
                onDenied?.Invoke("Have $" + knownBalance + " / Need $" + price);
                return;
            }
            int reqId = _pendingPurchases.Register(price, onApproved, onDenied, DateTime.UtcNow);
            API.SendCustomEvent(CoopEvents.CoopCmd, new WalletSpendMessage(reqId, price).Encode());
        }

        public void SyncInitialWalletFromHost(int hostMoney)
        {
            if (hostMoney >= 0 && _saveGuard.CoopWalletCash < 0)
            {
                _saveGuard.UpdateAuthoritativeWalletBalance(hostMoney);
            }
        }

        public void OnWalletSync(int balance)
        {
            _saveGuard.UpdateAuthoritativeWalletBalance(balance);
        }

        public void OnWalletSpendApproved(int reqId, int newBalance)
        {
            _saveGuard.UpdateAuthoritativeWalletBalance(newBalance);
            _pendingPurchases.ResolveApproved(reqId);
        }

        public void OnWalletSpendDenied(int reqId, int currentBalance, string reason)
        {
            _saveGuard.UpdateAuthoritativeWalletBalance(currentBalance);
            _pendingPurchases.ResolveDenied(
                reqId,
                string.IsNullOrEmpty(reason) ? "Insufficient shared co-op wallet funds." : reason);
        }

        public void GrantSessionWeapon(uint weaponHash, int ammo)
        {
            _saveGuard.GrantSessionWeapon(_backend, weaponHash, ammo);
        }

        private static string BuildPartnerBaselinePath()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
                return Path.Combine(root, "GrandCoopV", "partner-baseline.dat");
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSessionController.BuildPartnerBaselinePath", ex);
                return null;
            }
        }

        private static string BuildPartnerLoadoutPath()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
                return Path.Combine(root, "GrandCoopV", "partner-coop-loadout.dat");
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("PartnerSessionController.BuildPartnerLoadoutPath", ex);
                return null;
            }
        }
    }
}
