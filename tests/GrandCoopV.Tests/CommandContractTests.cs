using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GrandCoopV.Protocol;
using Xunit;

namespace GrandCoopV.Tests
{
    public class CommandContractTests
    {
        private enum ExpectedSenderRole
        {
            HostOnly,
            PartnerOnly,
            BothPeers,
            BothPeersUnstamped,
            HostDevOnly
        }

        private static readonly Dictionary<string, ExpectedSenderRole> ClientSenderRoles =
            new Dictionary<string, ExpectedSenderRole>(StringComparer.Ordinal)
            {
                // Host-only sends
                ["SUMMON"] = ExpectedSenderRole.HostOnly,
                ["HEAL"] = ExpectedSenderRole.HostOnly,
                ["SKIP_CUTSCENE"] = ExpectedSenderRole.HostOnly,
                ["CLEAN_WORLD"] = ExpectedSenderRole.HostOnly,
                ["MEDIA_SYNC"] = ExpectedSenderRole.HostOnly,
                ["SEAT_IN_HOST_VEH"] = ExpectedSenderRole.HostOnly,
                ["WINGMAN_READY"] = ExpectedSenderRole.HostOnly,
                ["HOST_SWITCH_REGROUP"] = ExpectedSenderRole.HostOnly,
                ["HOST_CONTROL_REGROUP"] = ExpectedSenderRole.HostOnly,
                ["CS_OUTFIT"] = ExpectedSenderRole.HostOnly,
                ["KILL_DUP_VEH"] = ExpectedSenderRole.HostOnly,

                // Partner-only sends
                ["SPAWN_WINGMAN_RIDE"] = ExpectedSenderRole.PartnerOnly,
                ["WALLET_SPEND"] = ExpectedSenderRole.PartnerOnly,

                // Peer sends (valid for both Host and Partner, server stamps sender ID)
                ["COVER_SYNC"] = ExpectedSenderRole.BothPeers,
                ["BIKE_SEAT_SYNC"] = ExpectedSenderRole.BothPeers,
                ["RADIO_SYNC"] = ExpectedSenderRole.BothPeers,
                ["RADIO_REQ"] = ExpectedSenderRole.BothPeers,
                ["TAKE_DRIVER_SEAT"] = ExpectedSenderRole.BothPeers,
                ["WEP_COMP_SYNC"] = ExpectedSenderRole.BothPeers,

                // Either player may clear the shared wanted level (no sender stamp needed)
                ["CLEAR_WANTED"] = ExpectedSenderRole.BothPeersUnstamped,

                // DevTools-only Host sends
                ["CAPTURE_SYNC_SNAP"] = ExpectedSenderRole.HostDevOnly
            };

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "Version.props")) &&
                    Directory.Exists(Path.Combine(dir, "src", "GrandCoopV.Client")))
                {
                    return dir;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new InvalidOperationException("Could not locate repository root from " + AppContext.BaseDirectory);
        }

        [Fact]
        public void EveryClientCoopCmdLiteralMatchesExpectedSendingRoleRouteOnServer()
        {
            string clientDir = Path.Combine(FindRepoRoot(), "src", "GrandCoopV.Client");
            var sendPattern = new Regex(@"SendCustomEvent\s*\(\s*(?:EVT_COOP_CMD|CoopEvents\.CoopCmd)\s*,\s*""([A-Z0-9_]+)""", RegexOptions.Compiled);
            var typedWalletPattern = new Regex(@"new\s+WalletSpendMessage\s*\(", RegexOptions.Compiled);

            var foundCommands = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(clientDir, "*.cs", SearchOption.AllDirectories))
            {
                string src = File.ReadAllText(file);
                foreach (Match m in sendPattern.Matches(src))
                {
                    foundCommands.Add(m.Groups[1].Value);
                }
                if (typedWalletPattern.IsMatch(src))
                {
                    foundCommands.Add(WalletSpendMessage.CommandName);
                }
            }

            Assert.NotEmpty(foundCommands);
            foreach (string cmd in foundCommands)
            {
                Assert.True(ClientSenderRoles.TryGetValue(cmd, out ExpectedSenderRole expectedRole),
                    $"Client sends undocumented EVT_COOP_CMD '{cmd}'; register its expected sender role in CommandContractTests.");

                CommandRoute hostRoute = CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: false);
                CommandRoute hostDevRoute = CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: true);
                CommandRoute partnerRoute = CommandPermissions.Authorize(cmd, senderIsHost: false, devToolsEnabled: false);

                switch (expectedRole)
                {
                    case ExpectedSenderRole.HostOnly:
                        Assert.Equal(CommandRoute.HostToPartners, hostRoute);
                        Assert.Equal(CommandRoute.Reject, partnerRoute);
                        break;
                    case ExpectedSenderRole.PartnerOnly:
                        Assert.Equal(CommandRoute.Reject, hostRoute);
                        Assert.True(partnerRoute == CommandRoute.PartnerToHost || partnerRoute == CommandRoute.ServerHandled,
                            $"Partner-only command '{cmd}' has unexpected route {partnerRoute}.");
                        break;
                    case ExpectedSenderRole.BothPeers:
                        Assert.Equal(CommandRoute.PeerToOthers, hostRoute);
                        Assert.Equal(CommandRoute.PeerToOthers, partnerRoute);
                        Assert.True(CommandPermissions.OverwritesSenderIdAtArg1(cmd),
                            $"Peer command '{cmd}' must stamp sender ID at arg 1.");
                        break;
                    case ExpectedSenderRole.BothPeersUnstamped:
                        Assert.Equal(CommandRoute.PeerToOthers, hostRoute);
                        Assert.Equal(CommandRoute.PeerToOthers, partnerRoute);
                        break;
                    case ExpectedSenderRole.HostDevOnly:
                        Assert.Equal(CommandRoute.Reject, hostRoute);
                        Assert.Equal(CommandRoute.HostToPartners, hostDevRoute);
                        Assert.Equal(CommandRoute.Reject, partnerRoute);
                        break;
                }
            }
        }
    }
}
