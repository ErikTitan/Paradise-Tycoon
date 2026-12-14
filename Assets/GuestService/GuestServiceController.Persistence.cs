using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.GameState;
using UnityEngine;

namespace ParadiseTycoon.Guests
{
    public sealed partial class GuestServiceController
    {
        internal GuestProgress[] CaptureProgress(out ServiceQueueTime[] queueTimes, string workerFrom = null, string workerTo = null)
        {
            queueTimes = stations.Select(station => new ServiceQueueTime
            {
                buildingId = station.building.BuildingId,
                seconds = (float)station.queue.DurationSeconds,
                catchingUp = CatchingUpAfterMove(station, workerFrom, workerTo)
            }).Where(time => time.seconds > 0 || time.catchingUp).ToArray();
            var stationOrders = new Dictionary<Guest, int>();
            foreach (var station in stations)
            {
                int order = 0;
                foreach (var guest in station.waiting) stationOrders.Add(guest, order++);
                for (int i = 0; i < station.serving.Count; i++) stationOrders.Add(station.serving[i], i);
            }

            return guests.Select(guest => new GuestProgress
            {
                requests = guest.requests.Select(request => new RequestProgress
                {
                    state = request.state,
                    waitSeconds = request.wait
                }).ToArray(),
                requestIndex = guest.index,
                stationOrder = stationOrders.TryGetValue(guest, out int order) ? order : -1,
                waypoint = guest.waypoint,
                direction = guest.direction,
                serviceProgress = guest.work,
                departureDelay = guest.departureDelay,
                queueDistance = guest.queueDistance,
                animation = guest.animation,
                position = guest.sprite != null ? guest.sprite.transform.parent.position : default,
                route = guest.route,
                visible = guest.sprite != null && guest.sprite.enabled,
                returned = guest.returned
            }).ToArray();
        }

        internal bool TryRestoreWave(ActiveWaveSave wave)
        {
            var progress = wave.guests;
            if (!TryPrepareWave(wave.waveId, wave.passengers, out var incoming) || progress.Length != incoming.Count)
                return false;

            var stationOrders = new HashSet<(Station, GuestRequestState, int)>();
            for (int i = 0; i < incoming.Count; i++)
                if (!RestoreGuest(incoming[i], progress[i], stationOrders)) return false;
            if (!BeginWave(wave.waveId)) return false;

            for (int i = 0; i < incoming.Count; i++)
            {
                var guest = incoming[i];
                if (guest.requests.Length == 0) continue;
                var saved = progress[i];
                guest.sprite = CreateView(guest.id);
                guest.sprite.transform.parent.position = saved.position;
                guest.sprite.enabled = saved.visible;
                SetFrame(guest.sprite, walkFrames[guest.direction * 8 + (int)(guest.animation % 8)]);
            }
            foreach (int i in Enumerable.Range(0, incoming.Count).OrderBy(i => progress[i].stationOrder))
            {
                if (progress[i].stationOrder < 0) continue;
                var guest = incoming[i];
                var request = guest.requests[guest.index];
                if (request.state == GuestRequestState.Waiting) request.station.waiting.Enqueue(guest);
                else request.station.serving.Add(guest);
            }
            if (wave.queueTimes != null)
                foreach (var time in wave.queueTimes)
                {
                    var station = stations.FirstOrDefault(s => s.building.BuildingId == time.buildingId);
                    if (station == null) continue;
                    var state = waveState?.WorkerAllocationEnabled == true && time.catchingUp
                        ? ServiceQueueState.Recovering : ServiceQueueState.Normal;
                    station.queue.Restore(time.seconds, state, station.waiting.Count);
                }
            ActivateWave(wave.waveId, incoming);
            return true;
        }

        static bool RestoreGuest(Guest guest, GuestProgress saved,
            HashSet<(Station, GuestRequestState, int)> stationOrders)
        {
            if (saved.requests == null || saved.requests.Length != guest.requests.Length ||
                saved.requestIndex < 0 || saved.requestIndex > guest.requests.Length ||
                saved.direction < 0 || saved.direction >= 8 || !IsNonnegative(saved.animation) ||
                !IsNonnegative(saved.departureDelay) || !IsNonnegative(saved.queueDistance) ||
                !IsNonnegative(saved.serviceProgress) || !float.IsFinite(saved.position.x) ||
                !float.IsFinite(saved.position.y) || !float.IsFinite(saved.position.z)) return false;

            bool walking = saved.route is { Length: > 0 };
            if (walking && (saved.waypoint < 1 || saved.waypoint > saved.route.Length ||
                saved.route.Any(point => !float.IsFinite(point.x) || !float.IsFinite(point.y)))) return false;
            if (saved.requestIndex == guest.requests.Length && (saved.returned == walking || saved.stationOrder != -1))
                return false;
            if (saved.requestIndex < guest.requests.Length && saved.returned) return false;

            for (int i = 0; i < guest.requests.Length; i++)
            {
                var request = guest.requests[i];
                var savedRequest = saved.requests[i];
                if (!IsNonnegative(savedRequest.waitSeconds)) return false;
                if (i < saved.requestIndex && savedRequest.state != GuestRequestState.Completed) return false;
                if (i > saved.requestIndex && savedRequest.state != GuestRequestState.Pending) return false;
                if (i == saved.requestIndex)
                {
                    switch (savedRequest.state)
                    {
                        case GuestRequestState.Walking when walking && saved.stationOrder == -1:
                            break;
                        case GuestRequestState.Waiting or GuestRequestState.InService when !walking && saved.stationOrder >= 0:
                            if (!stationOrders.Add((request.station, savedRequest.state, saved.stationOrder)) ||
                                (savedRequest.state == GuestRequestState.InService && saved.serviceProgress >= 1)) return false;
                            break;
                        default:
                            return false;
                    }
                }
                request.state = savedRequest.state;
                request.wait = savedRequest.waitSeconds;
            }

            guest.index = saved.requestIndex;
            guest.waypoint = saved.waypoint;
            guest.direction = saved.direction;
            guest.work = saved.serviceProgress;
            guest.departureDelay = saved.departureDelay;
            guest.queueDistance = saved.queueDistance;
            guest.animation = saved.animation;
            guest.route = walking ? saved.route : null;
            guest.returned = saved.returned;
            return true;
        }

        static bool IsNonnegative(float value) => float.IsFinite(value) && value >= 0;
    }
}
