using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using GrandCoopV.Core;

namespace GrandCoopV.Client
{
    // One-frame overlap guard strictly for exact same-model stacked duplicate vehicles.
    // Never disables collision on the local player's driven vehicle or between distinct traffic cars.
    internal static class RemoteVehicleCollisionShield
    {
        public static void Apply(
            List<Vehicle> remoteVehs,
            bool isHost,
            Vehicle myCurVeh,
            int myCurVehHandle,
            Vehicle myLastVeh,
            int myLastVehHandle,
            Func<int, bool> isRemoteSyncedVehicle,
            Func<Vehicle, float> getNoColRadius,
            Func<int, bool> isWingman)
        {
            if (remoteVehs == null || remoteVehs.Count == 0) return;

            for (int i = 0; i < remoteVehs.Count; i++)
            {
                Vehicle rvA = remoteVehs[i];
                if (rvA == null || !rvA.Exists() || isWingman(rvA.Handle)) continue;
                bool rvAIsLocalDriven = myCurVehHandle != 0 && rvA.Handle == myCurVehHandle;

                // Never ghost Partner's currently driven vehicle (myCurVeh): it must collide normally with
                // all traffic and Host's cars. Only shield a parked local myLastVeh against an exact same-model stack.
                if (!isHost && myLastVehHandle != 0 && myLastVehHandle != myCurVehHandle && !isWingman(myLastVehHandle))
                {
                    ShieldParkedDuplicatePair(rvA, myLastVeh, myLastVehHandle, rvAIsLocalDriven, isRemoteSyncedVehicle);
                }

                for (int j = i + 1; j < remoteVehs.Count; j++)
                {
                    Vehicle rvB = remoteVehs[j];
                    if (rvB == null || !rvB.Exists() || rvB.Handle == rvA.Handle || isWingman(rvB.Handle)) continue;
                    bool eitherDriven = rvAIsLocalDriven || (myCurVehHandle != 0 && rvB.Handle == myCurVehHandle);
                    bool sameModel = rvA.Model.Hash == rvB.Model.Hash;
                    float dist = rvA.Position.DistanceTo(rvB.Position);
                    if (DuplicateVehiclePolicy.ShouldShieldOverlappingRemotePairThisFrame(sameModel, dist, eitherDriven))
                    {
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rvA.Handle, rvB.Handle, true);
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rvB.Handle, rvA.Handle, true);
                    }
                }
            }
        }

        private static void ShieldParkedDuplicatePair(
            Vehicle remoteVeh,
            Vehicle localVeh,
            int localVehHandle,
            bool remoteIsLocalDriven,
            Func<int, bool> isRemoteSyncedVehicle)
        {
            if (localVeh == null || !localVeh.Exists() || localVehHandle == 0 || remoteVeh.Handle == localVehHandle)
                return;
            if (isRemoteSyncedVehicle(localVehHandle))
                return;

            bool sameModel = remoteVeh.Model.Hash == localVeh.Model.Hash;
            float dist = remoteVeh.Position.DistanceTo(localVeh.Position);
            if (DuplicateVehiclePolicy.ShouldShieldOverlappingRemotePairThisFrame(sameModel, dist, remoteIsLocalDriven))
            {
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, remoteVeh.Handle, localVeh.Handle, true);
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, localVeh.Handle, remoteVeh.Handle, true);
            }
        }
    }
}
