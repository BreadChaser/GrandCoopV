using System;

namespace GrandCoopV.Protocol
{
    public enum CommandRoute
    {
        Reject = 0,
        HostToPartners = 1,
        PartnerToHost = 2,
        PeerToOthers = 3,
        ServerLogOnly = 4,
        ServerHandled = 5
    }

    public static class CommandPermissions
    {
        public static CommandRoute Authorize(string command, bool senderIsHost, bool devToolsEnabled)
        {
            if (string.IsNullOrWhiteSpace(command))
                return CommandRoute.Reject;

            if (command.StartsWith("DIAG:", StringComparison.Ordinal))
                return CommandRoute.ServerLogOnly;

            switch (command)
            {
                // Host-authoritative session and world control commands
                case "SUMMON":
                case "HEAL":
                case "SKIP_CUTSCENE":
                case "CLEAN_WORLD":
                case "MEDIA_SYNC":
                case "SEAT_IN_HOST_VEH":
                case WingmanReadyMessage.Command:
                case "HOST_SWITCH_REGROUP":
                case "HOST_CONTROL_REGROUP":
                case "CS_OUTFIT":
                case "KILL_DUP_VEH":
                    return senderIsHost ? CommandRoute.HostToPartners : CommandRoute.Reject;

                // Partner-to-Host requests
                case "SPAWN_WINGMAN_RIDE":
                    return senderIsHost ? CommandRoute.Reject : CommandRoute.PartnerToHost;

                // Partner-to-Server authoritative wallet spends
                case "WALLET_SPEND":
                    return senderIsHost ? CommandRoute.Reject : CommandRoute.ServerHandled;

                // Either player may clear the shared wanted level; relayed to the other peers without a sender stamp
                case "CLEAR_WANTED":
                    return CommandRoute.PeerToOthers;

                // Peer-scoped state broadcasts (server stamps authoritative sender ID at arg 1)
                case "COVER_SYNC":
                case "BIKE_SEAT_SYNC":
                case "RADIO_SYNC":
                case "RADIO_REQ":
                case "TAKE_DRIVER_SEAT":
                case "WEP_COMP_SYNC":
                    return CommandRoute.PeerToOthers;

                // Dev-only diagnostic commands (rejected unless explicitly enabled on server)
                case "CAPTURE_SYNC_SNAP":
                    return (senderIsHost && devToolsEnabled) ? CommandRoute.HostToPartners : CommandRoute.Reject;

                default:
                    return CommandRoute.Reject;
            }
        }

        public static bool OverwritesSenderIdAtArg1(string command)
        {
            return command == "COVER_SYNC" ||
                   command == "BIKE_SEAT_SYNC" ||
                   command == "RADIO_SYNC" ||
                   command == "RADIO_REQ" ||
                   command == "TAKE_DRIVER_SEAT" ||
                   command == "WEP_COMP_SYNC";
        }
    }
}
