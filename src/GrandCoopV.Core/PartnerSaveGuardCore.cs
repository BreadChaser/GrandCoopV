using System.Collections.Generic;

namespace GrandCoopV.Core
{
    public sealed class SavedWeaponEntry
    {
        public uint WeaponHash { get; set; }
        public int Ammo { get; set; }
    }

    public sealed class PartnerSaveSnapshot
    {
        public int OriginalModelHash { get; set; }
        public int OriginalMoney { get; set; }
        public List<SavedWeaponEntry> OriginalWeapons { get; set; } = new List<SavedWeaponEntry>();
    }

    public interface IPartnerSaveBackend
    {
        PartnerSaveSnapshot CaptureCurrentState();
        void RestoreState(PartnerSaveSnapshot snapshot);
    }

    // Ensures Partner sessions never mutate permanent story-mode cash stats
    // and cleanly restore the Partner's original model, cash, and weapons on exit.
    public sealed class PartnerSaveGuard
    {
        public PartnerSaveSnapshot ActiveSnapshot { get; private set; }
        public bool IsPartnerActive => ActiveSnapshot != null;
        public int CoopWalletCash { get; private set; } = -1;

        public void EnterPartnerSession(IPartnerSaveBackend backend)
        {
            if (ActiveSnapshot != null || backend == null) return;
            ActiveSnapshot = backend.CaptureCurrentState();
        }

        public void UpdateSyncedHostCash(int hostCash)
        {
            if (hostCash >= 0)
            {
                CoopWalletCash = hostCash;
            }
        }

        public bool TrySpendCoopCash(int price)
        {
            if (price <= 0) return true;
            if (CoopWalletCash >= price)
            {
                CoopWalletCash -= price;
                return true;
            }
            return false;
        }

        public void ExitPartnerSession(IPartnerSaveBackend backend)
        {
            if (ActiveSnapshot == null) return;
            PartnerSaveSnapshot snap = ActiveSnapshot;
            ActiveSnapshot = null;
            CoopWalletCash = -1;
            backend?.RestoreState(snap);
        }
    }
}
