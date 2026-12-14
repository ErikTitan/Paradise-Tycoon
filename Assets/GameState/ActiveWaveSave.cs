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
        public ServiceBoost[] boosts;
        // Optional for version 3 saves created before queue durations were tracked.
        public ServiceQueueTime[] queueTimes;
        // SCRUM-227: the sudden rush already added its guests to this wave, so it never happens twice.
        public bool rushDone;
    }

    [Serializable]
    internal struct ServiceQueueTime
    {
        public string buildingId;
        public float seconds;
        public bool catchingUp;
    }

    [Serializable]
    internal struct ServiceBoost
    {
        public const int Cost = 20;
        public const int Duration = 15;
        public const int Multiplier = 2;
        public string buildingId;
        // Keep expired entries until settlement. Each service can be boosted once per wave.
        public float secondsLeft;
    }

    [Serializable]
    internal struct GuestProgress
    {
        public RequestProgress[] requests;
        public int requestIndex, stationOrder, waypoint, direction;
        // departureDelay is the remaining time until this passenger leaves the ship.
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
