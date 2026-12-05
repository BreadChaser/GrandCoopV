using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;

namespace GrandCoopV.Client
{
    // Per-frame no-collision shield between overlapping remote synced vehicles
    // and between remote synced vehicles and Partner's local/parked vehicles.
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

                if (!isHost)
                {
                    if (!isWingman(myCurVehHandle))
                        ShieldLocalPair(rvA, myCurVeh, myCurVehHandle, isRemoteSyncedVehicle, getNoColRadius);
                    if (myLastVehHandle != myCurVehHandle && !isWingman(myLastVehHandle))
                    {
                        ShieldLocalPair(rvA, myLastVeh, myLastVehHandle, isRemoteSyncedVehicle, getNoColRadius);
                    }
                }

                for (int j = i + 1; j < remoteVehs.Count; j++)
                {
                    Vehicle rvB = remoteVehs[j];
                    if (rvB == null || !rvB.Exists() || rvB.Handle == rvA.Handle || isWingman(rvB.Handle)) continue;
                    if (rvA.Position.DistanceTo(rvB.Position) < 3.4f)
                    {
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rvA.Handle, rvB.Handle, false);
                        Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, rvB.Handle, rvA.Handle, false);
                    }
                }
            }
        }

        private static void ShieldLocalPair(
            Vehicle remoteVeh,
            Vehicle localVeh,
            int localVehHandle,
            Func<int, bool> isRemoteSyncedVehicle,
            Func<Vehicle, float> getNoColRadius)
        {
            if (localVeh == null || !localVeh.Exists() || localVehHandle == 0 || remoteVeh.Handle == localVehHandle)
                return;
            if (isRemoteSyncedVehicle(localVehHandle))
                return;

            float rad = Math.Max(getNoColRadius(remoteVeh), getNoColRadius(localVeh));
            if (remoteVeh.Position.DistanceTo(localVeh.Position) < rad)
            {
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, remoteVeh.Handle, localVeh.Handle, false);
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, localVeh.Handle, remoteVeh.Handle, false);
            }
        }
    }
}
