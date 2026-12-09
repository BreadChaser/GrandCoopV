using System;
using GTA;

namespace GrandCoopV.Client
{
    // Typed in-process session bus replacing AppDomain string keys and cross-script static coupling.
    internal static class CoopSessionBus
    {
        public static Action OpenStudio { get; set; }
        public static Action CloseStudio { get; set; }
        public static Action StopStudio { get; set; }
        public static Action OpenPersonalGarage { get; set; }
        public static Action OpenOnlineShop { get; set; }
        public static bool IsLocalFreemodeActive { get; set; }
        public static bool IsInsidePersonalProperty { get; set; }
        public static Func<int, bool> HasFreemodeProfile { get; set; }
        public static bool AllowDebugSnapshots { get; set; }
        public static Func<int, Ped> ResolveRemotePlayerPed { get; set; }
        public static Action<int, Action, Action<string>> RequestPartnerShopPurchase { get; set; }
        public static Action SavePartnerCoopLoadout { get; set; }
        public static Func<int> GetCoopWalletCash { get; set; }
        public static Action<int> RegisterPersonalVehicleHandle { get; set; }
        public static RoleSessionController RoleSession { get; set; }
        public static event Action<bool, bool, bool, int> RoleChanged;

        public static void NotifyRoleChanged(bool hadRole, bool wasHost, bool isHost, int hostPlayerId)
        {
            RoleChanged?.Invoke(hadRole, wasHost, isHost, hostPlayerId);
        }

        public static void ClearStudioHooks()
        {
            OpenStudio = null;
            CloseStudio = null;
            StopStudio = null;
            OpenPersonalGarage = null;
            OpenOnlineShop = null;
            IsLocalFreemodeActive = false;
            IsInsidePersonalProperty = false;
            HasFreemodeProfile = null;
        }
    }
}
