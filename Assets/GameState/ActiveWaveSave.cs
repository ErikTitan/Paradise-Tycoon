using System;
using ParadiseTycoon.Guests;
using UnityEngine;

namespace ParadiseTycoon.GameState
{
    [Serializable]
    internal struct ActiveWaveSave
    {
        public string waveId;
        public int waveNumber;
        public AcceptedGuest[] passengers;
        public float arrivalProgress;
        // Empty while the ship is still arriving. The order matches the accepted passengers.
        public GuestProgress[] guests;
    }

    [Serializable]
    internal struct GuestProgress
    {
        public RequestProgress[] requests;
        public int requestIndex, stationOrder, waypoint, direction;
        public float serviceProgress, departureDelay, queueDistance, animation;
        public Vector3 position;
        public Vector2[] route;
        public bool visible, returned;
    }

    [Serializable]
    internal struct RequestProgress
    {
        public GuestRequestState state;
        public float waitSeconds;
    }
}
