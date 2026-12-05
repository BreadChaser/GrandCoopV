using System;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    /// <summary>
    /// Host/Partner runtime for bespoke Co-op mini-objectives:
    /// - Bonus Intel / Recon / Supply Stashes (glowing beacon + briefcase prop + real cash payout)
    /// - Water-safe faction patrol boat spawn helpers for river/ocean mission phases
    /// - Shared Co-op bonus cash payout + Partner reward toast/chime relay
    /// </summary>
    internal sealed class PartnerMiniObjectives
    {
        private Prop _hostStashProp;
        private Blip _hostStashBlip;
        private Vector3 _hostStashPos = Vector3.Zero;
        private bool _hostHasStash;
        private int _hostStashCompleted;
        private int _hostStashTargetCount;
        private bool _pendingStashModel;
        private DateTime _pendingStashRequestedAt = DateTime.MinValue;
        private DateTime _lastStashClearedAt = DateTime.MinValue;

        // Partner-side synced mini-objective state
        private bool _partnerHasStash;
        private Vector3 _partnerStashPos = Vector3.Zero;
        private int _partnerStashCompleted;
        private int _partnerStashTargetCount;
        private int _partnerProgressDone;
        private int _partnerProgressTarget;
        private string _partnerProgressUnit = "";

        public string PartnerProgressSummary
        {
            get
            {
                if (_partnerStashTargetCount > 0)
                {
                    if (_partnerStashCompleted >= _partnerStashTargetCount)
                        return _partnerStashCompleted + "/" + _partnerStashTargetCount + " DONE";
                    return _partnerStashCompleted + "/" + _partnerStashTargetCount;
                }
                if (_partnerProgressTarget > 0)
                {
                    if (_partnerProgressDone >= _partnerProgressTarget)
                        return _partnerProgressDone + "/" + _partnerProgressTarget + " " + _partnerProgressUnit + " DONE";
                    return _partnerProgressDone + "/" + _partnerProgressTarget + " " + _partnerProgressUnit;
                }
                return "";
            }
        }

        public void Reset()
        {
            CleanupHostStash();
            _hostStashCompleted = 0;
            _hostStashTargetCount = 0;
            _lastStashClearedAt = DateTime.MinValue;
            ClearPartnerState();
        }

        public void ClearPartnerState()
        {
            _partnerHasStash = false;
            _partnerStashPos = Vector3.Zero;
            _partnerStashCompleted = 0;
            _partnerStashTargetCount = 0;
            _partnerProgressDone = 0;
            _partnerProgressTarget = 0;
            _partnerProgressUnit = "";
        }

        public bool HandlePartnerPacket(string dict, string clip, PartnerMissionSpec activeSpec)
        {
            if (PartnerMissionCatalog.TryDecodeProgressPacket(dict, clip, out int pDone, out int pTarget, out string pUnit))
            {
                bool justCompleted = pDone >= pTarget && _partnerProgressDone < pTarget;
                _partnerProgressDone = pDone;
                _partnerProgressTarget = pTarget;
                _partnerProgressUnit = pUnit;
                if (justCompleted)
                {
                    PartnerMissionBannerUi.PlayChime();
                    PartnerMissionBannerUi.ShowHelpToast(
                        "~g~Co-op Job Complete:~w~ Target reached (" + pDone + "/" + pTarget + " " + pUnit + ")!",
                        5500);
                }
                return true;
            }
            if (PartnerMissionCatalog.TryDecodeStashStatePacket(
                dict, clip, out int done, out int total, out bool hasCoord, out int sx, out int sy, out int sz))
            {
                bool newlySpawned = hasCoord && (!_partnerHasStash ||
                    Math.Abs(_partnerStashPos.X - sx) > 5f || Math.Abs(_partnerStashPos.Y - sy) > 5f);
                _partnerStashCompleted = done;
                _partnerStashTargetCount = total;
                _partnerHasStash = hasCoord;
                _partnerStashPos = hasCoord ? new Vector3(sx, sy, sz) : Vector3.Zero;

                string label = activeSpec != null && !string.IsNullOrEmpty(activeSpec.StashObjectiveLabel)
                    ? activeSpec.StashObjectiveLabel
                    : "Co-op Drop";

                if (newlySpawned)
                {
                    PartnerMissionBannerUi.PlayChime();
                    PartnerMissionBannerUi.ShowHelpToast(
                        "~y~" + label + " (" + (done + 1) + "/" + total + "):~w~ Head to the yellow beacon to collect (+$" +
                        PartnerMissionDirectorPolicy.StashBonusCash + ")!",
                        5500);
                }
                else if (!hasCoord && total > 0 && done >= total)
                {
                    PartnerMissionBannerUi.PlayChime();
                    PartnerMissionBannerUi.ShowHelpToast(
                        "~g~Co-op Job Complete:~w~ All " + total + "/" + total + " " + label + "s secured!",
                        5500);
                }
                return true;
            }

            if (PartnerMissionCatalog.TryDecodePayBonusPacket(dict, clip, out int amount, out string reasonTag))
            {
                PartnerMissionBannerUi.PlayChime();
                string label = FormatPayReason(reasonTag);
                Notification.PostTicker("~g~Co-op Bonus (+$" + amount + "):~w~ " + label, false);
                return true;
            }

            if (PartnerMissionCatalog.TryDecodeBoatAlertPacket(dict, clip, out EnemyFaction boatFaction))
            {
                FactionLoadout loadout = PartnerMissionCatalog.GetFactionLoadout(boatFaction);
                PartnerMissionBannerUi.PlayChime();
                PartnerMissionBannerUi.ShowHelpToast(
                    "~r~" + loadout.DisplayName + " Gunboat:~w~ Patrol boat closing in on the water!",
                    5000);
                return true;
            }

            return false;
        }

        public void DrawPartnerStashBeacon(bool inCutscene, bool menuOpen)
        {
            if (!_partnerHasStash || inCutscene || menuOpen) return;
            try
            {
                // Glowing golden vertical beacon column + floating bobbing chevron above the drop
                Function.Call(
                    Hash.DRAW_MARKER,
                    1,
                    _partnerStashPos.X, _partnerStashPos.Y, _partnerStashPos.Z - 0.6f,
                    0f, 0f, 0f,
                    0f, 0f, 0f,
                    2.6f, 2.6f, 18.0f,
                    255, 205, 40, 110,
                    false, false, 2, false, null, null, false);

                Function.Call(
                    Hash.DRAW_MARKER,
                    2,
                    _partnerStashPos.X, _partnerStashPos.Y, _partnerStashPos.Z + 1.9f,
                    0f, 0f, 0f,
                    0f, 180f, 0f,
                    1.1f, 1.1f, 1.1f,
                    255, 225, 70, 215,
                    true, true, 2, false, null, null, false);
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.DrawPartnerStashBeacon", ex); }
        }

        public void TickHostStash(
            PartnerMissionSpec spec,
            Ped host,
            Ped partner,
            DateTime now,
            bool inCutsceneOrSwitch,
            Action<string> sendRelayPacket,
            Func<int, int> nextRng)
        {
            if (spec == null || spec.ScalingMode != DirectorScalingMode.BonusStash || partner == null || !partner.Exists())
            {
                if (_hostHasStash || _pendingStashModel) CleanupHostStash();
                return;
            }

            int targetCount = spec.StashTargetCount > 0 ? spec.StashTargetCount : 3;
            if (_hostStashTargetCount != targetCount)
            {
                _hostStashTargetCount = targetCount;
                _hostStashCompleted = 0;
            }

            if (inCutsceneOrSwitch) return;
            if (_hostStashCompleted >= targetCount) return;

            if (_hostHasStash)
            {
                Vector3 pPos = partner.Position;
                float dist3D = pPos.DistanceTo(_hostStashPos);
                float dx = pPos.X - _hostStashPos.X;
                float dy = pPos.Y - _hostStashPos.Y;
                float horizDist = (float)Math.Sqrt(dx * dx + dy * dy);
                float vertDelta = pPos.Z - _hostStashPos.Z;
                bool partnerAirborne = partner.IsInVehicle() && partner.CurrentVehicle != null && partner.CurrentVehicle.Exists() &&
                    (partner.CurrentVehicle.IsHelicopter || partner.CurrentVehicle.IsPlane);

                if (PartnerMissionDirectorPolicy.ShouldCollectStash(dist3D, partnerAirborne, horizDist, vertDelta))
                {
                    CleanupHostStash();
                    _hostStashCompleted++;
                    _lastStashClearedAt = now;
                    int payout = PartnerMissionDirectorPolicy.ComputeStashBonusCash(_hostStashCompleted, targetCount);
                    string objLabel = !string.IsNullOrEmpty(spec.StashObjectiveLabel) ? spec.StashObjectiveLabel : "Co-op Drop";
                    string tickerReason = _hostStashCompleted >= targetCount
                        ? objLabel + "s complete (" + _hostStashCompleted + "/" + targetCount + ")"
                        : objLabel + " " + _hostStashCompleted + "/" + targetCount + " secured";
                    AwardBonusCash(host, payout, tickerReason, "stash", sendRelayPacket);
                    sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeStashClearPacket(_hostStashCompleted, targetCount));
                    return;
                }

                // Relocate automatically if mission drove far away from an uncollected drop
                if (dist3D > 215f)
                {
                    CleanupHostStash();
                    _lastStashClearedAt = now.AddSeconds(-PartnerMissionDirectorPolicy.StashSpawnCooldownSeconds);
                }
                return;
            }

            if (_pendingStashModel)
            {
                if ((now - _pendingStashRequestedAt).TotalSeconds > 4.5)
                {
                    ReleasePendingStashModel();
                    return;
                }
                if (!Function.Call<bool>(Hash.HAS_MODEL_LOADED, PartnerMissionCatalog.PropSecurityCase)) return;
                ReleasePendingStashModel();
                SpawnHostStash(spec, host, partner, targetCount, sendRelayPacket, nextRng);
                return;
            }

            if (_lastStashClearedAt != DateTime.MinValue &&
                (now - _lastStashClearedAt).TotalSeconds < PartnerMissionDirectorPolicy.StashSpawnCooldownSeconds)
                return;

            try
            {
                Function.Call(Hash.REQUEST_MODEL, PartnerMissionCatalog.PropSecurityCase);
                _pendingStashModel = true;
                _pendingStashRequestedAt = now;
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.RequestStashModel", ex); }
        }

        public static void AwardBonusCash(
            Ped host,
            int amount,
            string reasonLabel,
            string reasonTag,
            Action<string> sendRelayPacket)
        {
            if (amount <= 0) return;
            try
            {
                if (host != null && host.Exists())
                {
                    Game.Player.Money += amount;
                }
                Notification.PostTicker("~g~Co-op Director:~w~ " + reasonLabel + " (~g~+$" + amount + "~w~)", false);
                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodePayBonusPacket(amount, reasonTag));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.AwardBonusCash", ex); }
        }

        public static bool TryFindWaterSpawnNear(
            Vector3 anchor,
            Vector3 hostPos,
            Func<int, int> nextRng,
            out Vector3 waterPos,
            out float heading)
        {
            waterPos = Vector3.Zero;
            heading = 0f;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                float angle = (float)(nextRng(360) * Math.PI / 180.0);
                float dist = 48f + nextRng(34);
                float cx = anchor.X + (float)Math.Cos(angle) * dist;
                float cy = anchor.Y + (float)Math.Sin(angle) * dist;
                try
                {
                    OutputArgument outZ = new OutputArgument();
                    if (!Function.Call<bool>(Hash.GET_WATER_HEIGHT, cx, cy, anchor.Z + 12f, outZ))
                        continue;
                    float wz = outZ.GetResult<float>();
                    float groundZ = World.GetGroundHeight(new Vector2(cx, cy));
                    // Require real water depth (avoid beaches/riverbanks where boats beach immediately)
                    if (groundZ > wz - 0.6f && groundZ < wz + 25f) continue;

                    Vector3 candidate = new Vector3(cx, cy, wz + 0.35f);
                    if (candidate.DistanceTo(hostPos) < 28f) continue;
                    waterPos = candidate;
                    heading = (float)(Math.Atan2(anchor.Y - cy, anchor.X - cx) * 180.0 / Math.PI) - 90f;
                    return true;
                }
                catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.TryFindWaterSpawnNear", ex); }
            }
            return false;
        }

        private void SpawnHostStash(
            PartnerMissionSpec spec,
            Ped host,
            Ped partner,
            int targetCount,
            Action<string> sendRelayPacket,
            Func<int, int> nextRng)
        {
            Vector3 anchor = partner.Position;
            bool partnerAirborne = partner.IsInVehicle() && partner.CurrentVehicle != null && partner.CurrentVehicle.Exists() &&
                (partner.CurrentVehicle.IsHelicopter || partner.CurrentVehicle.IsPlane);

            Vector3 safePos = Vector3.Zero;
            bool found = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                float angle = (float)(nextRng(360) * Math.PI / 180.0);
                float dist = partnerAirborne ? (70f + nextRng(65)) : (42f + nextRng(48));
                Vector3 candidate = new Vector3(
                    anchor.X + (float)Math.Cos(angle) * dist,
                    anchor.Y + (float)Math.Sin(angle) * dist,
                    anchor.Z + 1.5f);
                if (host != null && host.Exists() && candidate.DistanceTo(host.Position) < 20f) continue;
                Vector3 resolved = PartnerDirectorSpawnHelpers.ResolveSafeGroundPos(candidate, anchor.Z);
                if (partnerAirborne || PartnerMissionDirectorPolicy.IsSpawnElevationSafe(resolved.Z, anchor.Z))
                {
                    safePos = resolved;
                    found = true;
                    break;
                }
            }
            if (!found) return;

            try
            {
                Prop p = World.CreateProp(
                    new Model(PartnerMissionCatalog.PropSecurityCase),
                    safePos + new Vector3(0f, 0f, 0.15f),
                    Vector3.Zero,
                    false,
                    true);
                if (p == null || !p.Exists()) return;

                Function.Call(Hash.PLACE_OBJECT_ON_GROUND_PROPERLY, p.Handle);
                p.IsPositionFrozen = true;
                Blip b = p.AddBlip();
                if (b != null && b.Exists())
                {
                    b.Color = BlipColor.Yellow;
                    b.Scale = 0.85f;
                    b.Name = !string.IsNullOrEmpty(spec.StashObjectiveLabel) ? spec.StashObjectiveLabel : "Co-op Drop";
                }

                _hostStashProp = p;
                _hostStashBlip = b;
                _hostStashPos = p.Position;
                _hostHasStash = true;

                sendRelayPacket?.Invoke(PartnerMissionCatalog.EncodeStashStatePacket(
                    _hostStashCompleted, targetCount,
                    (int)Math.Round(_hostStashPos.X),
                    (int)Math.Round(_hostStashPos.Y),
                    (int)Math.Round(_hostStashPos.Z)));
            }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.SpawnHostStash", ex); }
        }

        private void CleanupHostStash()
        {
            PartnerDirectorSpawnHelpers.RemoveBlipSafe(_hostStashBlip);
            PartnerDirectorSpawnHelpers.DeleteEntitySafe(_hostStashProp);
            _hostStashBlip = null;
            _hostStashProp = null;
            _hostStashPos = Vector3.Zero;
            _hostHasStash = false;
            ReleasePendingStashModel();
        }

        private void ReleasePendingStashModel()
        {
            if (!_pendingStashModel) return;
            _pendingStashModel = false;
            _pendingStashRequestedAt = DateTime.MinValue;
            try { Function.Call(Hash.SET_MODEL_AS_NO_LONGER_NEEDED, PartnerMissionCatalog.PropSecurityCase); }
            catch (Exception ex) { CoopLog.WarnThrottled("PartnerMiniObjectives.ReleasePendingStashModel", ex); }
        }

        private static string FormatPayReason(string reasonTag)
        {
            switch (reasonTag)
            {
                case "stash": return "Objective drop secured";
                case "elk": return "Trophy elk bagged";
                case "coyote": return "Coyote bagged";
                case "air": return "Enemy aircraft downed";
                case "boat": return "Patrol boat crew eliminated";
                default: return "Co-op reinforcement eliminated";
            }
        }
    }
}
