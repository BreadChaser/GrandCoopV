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
        public void EveryClientCoopCmdLiteralHasValidNonRejectRouteOnServer()
        {
            string clientDir = Path.Combine(FindRepoRoot(), "src", "GrandCoopV.Client");
            var sendPattern = new Regex(@"SendCustomEvent\s*\(\s*(?:EVT_COOP_CMD|CoopEvents\.CoopCmd)\s*,\s*""([A-Z0-9_]+)""", RegexOptions.Compiled);

            var foundCommands = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(clientDir, "*.cs", SearchOption.AllDirectories))
            {
                string src = File.ReadAllText(file);
                foreach (Match m in sendPattern.Matches(src))
                {
                    foundCommands.Add(m.Groups[1].Value);
                }
            }

            Assert.NotEmpty(foundCommands);
            Assert.Contains("TAKE_DRIVER_SEAT", foundCommands);
            Assert.Contains("WALLET_SPEND", foundCommands);

            foreach (string cmd in foundCommands)
            {
                CommandRoute hostRoute = CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: true);
                CommandRoute partnerRoute = CommandPermissions.Authorize(cmd, senderIsHost: false, devToolsEnabled: false);
                bool hasValidRoute = hostRoute != CommandRoute.Reject || partnerRoute != CommandRoute.Reject;
                Assert.True(hasValidRoute, $"Client sends EVT_COOP_CMD '{cmd}' but server CommandPermissions rejects it for every role.");
            }
        }

        [Fact]
        public void PeerCommandsArePermittedForBothHostAndPartnerAndStampSenderId()
        {
            string[] peerCommands = { "COVER_SYNC", "BIKE_SEAT_SYNC", "RADIO_SYNC", "RADIO_REQ", "TAKE_DRIVER_SEAT" };
            foreach (string cmd in peerCommands)
            {
                Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize(cmd, senderIsHost: true, devToolsEnabled: false));
                Assert.Equal(CommandRoute.PeerToOthers, CommandPermissions.Authorize(cmd, senderIsHost: false, devToolsEnabled: false));
                Assert.True(CommandPermissions.OverwritesSenderIdAtArg1(cmd), $"Peer command '{cmd}' must overwrite sender ID at arg 1.");
            }
        }

        [Fact]
        public void WalletSpendIsAllowedForPartnerOnlyAndHandledByServer()
        {
            Assert.Equal(CommandRoute.ServerHandled, CommandPermissions.Authorize("WALLET_SPEND", senderIsHost: false, devToolsEnabled: false));
            Assert.Equal(CommandRoute.Reject, CommandPermissions.Authorize("WALLET_SPEND", senderIsHost: true, devToolsEnabled: false));
        }
    }
}
