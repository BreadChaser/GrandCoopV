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
        public static bool IsLocalFreemodeActive { get; set; }
        public static Func<int, bool> HasFreemodeProfile { get; set; }
        public static bool AllowDebugSnapshots { get; set; }
        public static Func<int, Ped> ResolveRemotePlayerPed { get; set; }
        public static Action<int, Action, Action<string>> RequestPartnerShopPurchase { get; set; }

        public static void ClearStudioHooks()
        {
            OpenStudio = null;
            CloseStudio = null;
            StopStudio = null;
            IsLocalFreemodeActive = false;
            HasFreemodeProfile = null;
        }
    }
}
