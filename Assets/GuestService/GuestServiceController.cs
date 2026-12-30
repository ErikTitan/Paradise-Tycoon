using System;
using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace ParadiseTycoon.Guests
{
    public enum ServiceQueueState { Normal, Overloaded, Recovering }

    public sealed class ServiceQueueTracker
    {
        public double DurationSeconds { get; private set; }
        public ServiceQueueState State { get; private set; }
        int previousCount;

        public void Observe(int count, int threshold)
        {
            if (count == 0) State = ServiceQueueState.Normal;
            else if (count >= threshold && (State != ServiceQueueState.Recovering || count > previousCount))
                State = ServiceQueueState.Overloaded;
            previousCount = count;
        }

        public void Advance(float seconds, int waiting)
        {
            if (waiting > 0 && float.IsFinite(seconds) && seconds > 0) DurationSeconds += seconds;
        }

        public void WorkerArrived()
        {
            if (State == ServiceQueueState.Overloaded) State = ServiceQueueState.Recovering;
        }

        public void Restore(double seconds, ServiceQueueState state, int waiting = 0)
        {
            if (!double.IsFinite(seconds) || seconds < 0 || !Enum.IsDefined(typeof(ServiceQueueState), state))
                throw new ArgumentOutOfRangeException(nameof(seconds));
            DurationSeconds = seconds;
            previousCount = waiting;
            State = state;
        }
    }

    public enum GuestRequestState { Pending, Walking, Waiting, InService, Completed }

    [Serializable]
    public sealed class AcceptedGuest
    {
        public string guestId;
        public string[] serviceIds;
        // SCRUM-206: VIP type id (e.g. "investor"); empty or null for an ordinary guest. At most one VIP per ship.
        public string vipType = "";
    }

    public readonly struct GuestRequestResult
    {
        public readonly string GuestId, ServiceId;
        public readonly int RequestIndex;
        public readonly GuestRequestState State;
        public readonly float WaitSeconds;
        public readonly double QueueDurationSeconds;

        internal GuestRequestResult(string guestId, string serviceId, int index, GuestRequestState state, float wait)
            : this(guestId, serviceId, index, state, wait, 0) { }

        internal GuestRequestResult(string guestId, string serviceId, int index, GuestRequestState state, float wait, double queueDurationSeconds)
        {
            GuestId = guestId;
            ServiceId = serviceId;
            RequestIndex = index;
            State = state;
            WaitSeconds = wait;
            QueueDurationSeconds = queueDurationSeconds;
        }
    }

    public sealed partial class GuestServiceController : MonoBehaviour
    {
        [Serializable]
        sealed class Station
        {
            public ResortBuilding building;
            public Transform entrance;
            public TMP_Text label;
            [NonSerialized] public Queue<Guest> waiting = new();
            [NonSerialized] public List<Guest> serving = new();
            [NonSerialized] public int total, completed;

            [NonSerialized] public int shownCompleted = -1, shownTotal = -1;
            [NonSerialized] public ServiceQueueState shownState;
            [NonSerialized] public ServiceQueueTracker queue = new();
            [NonSerialized] public Vector2[] approach;
        }

        sealed class Request
        {
            public Station station;
            public GuestRequestState state;
            public float wait;
        }

        sealed class Guest
        {
            public string id;
            public Request[] requests;
            public int index, waypoint, direction;
            public float work, animation, departureDelay, queueDistance;
            public Vector2[] route;
            public SpriteRenderer sprite;
            public bool returned;
        }

        [SerializeField] Transform pathSegments, harbor, characters;
        [SerializeField] Station[] stations;
        [SerializeField] BuildingUpgradeController upgrades;
        [SerializeField] Sprite[] walkFrames;
        [SerializeField] GameObject progressPanel;
        [SerializeField, Min(.1f)] float walkSpeed = 3.2f;
        [SerializeField, Min(0)] float prototypeDisembarkSeconds = 30;
        [SerializeField, Min(1)] int overloadThreshold = 2;
        [SerializeField, Min(0)] int coinsPerCompletedRequest = 100;
        readonly List<Guest> guests = new();
        readonly HashSet<string> acceptedWaveIds = new(StringComparer.Ordinal);
        IslandGuestPaths paths;
        ResortGameState waveState;
        IReadOnlyList<GuestRequestResult> finalRequests;
        int? pendingReward;
        int pendingReputation;
        int pendingEnergy;
        double nextSettlementAttempt;

        public bool IsRunning { get; private set; }
        // Guests still waiting on the docked ship have a departure delay left (SCRUM-236).
        public int GuestsOffShip => guests.Count(guest => guest.returned || guest.departureDelay <= 0);
        public bool AllGuestsOffShip => IsRunning && GuestsOffShip == guests.Count;
        public int GuestCount => guests.Count;
        public string WaveId { get; private set; }
        internal bool ApplicationSuspended { get; set; }
        // Optional multiplier applied in addition to staffing.
        public Func<string, float> ServiceSpeedMultiplier { get; set; }

        void Awake()
        {
            if (upgrades != null) upgrades.GuestService = this;
        }

        /// <summary>How long the guests of a prototype ship take to leave it (SCRUM-239 forecast).</summary>
        internal float PrototypeDisembarkSeconds => prototypeDisembarkSeconds;

        internal float ServiceSpeed(string buildingId)
        {
            var state = waveState ?? upgrades?.GameState;
            float baseSpeed = state?.StaffedServiceSpeed(buildingId) ?? 1f;
            float modifier = ServiceSpeedMultiplier?.Invoke(buildingId) ?? 1f;
            float speed = baseSpeed * modifier;
            return float.IsFinite(speed) && speed > 0 ? speed : baseSpeed;
        }

        internal void WorkerMoved(string from, string to) => NotifyWorkerMoved(from, to);

        bool CatchingUpAfterMove(Station station, string from, string to)
        {
            string id = station.building.BuildingId;
            return id == to ? station.waiting.Count >= overloadThreshold
                : id != from && station.queue.State == ServiceQueueState.Recovering;
        }

        internal bool IsServiceOverloaded(string buildingId) => IsRunning &&
            stations.Any(station => station.building.BuildingId == buildingId &&
                station.queue.State == ServiceQueueState.Overloaded);

        internal bool CanBoost(ResortBuilding building)
        {
            if (!IsRunning || finalRequests != null || waveState == null || !waveState.SavedWave.HasValue ||
                building.CurrentService == null) return false;
            foreach (var station in stations)
                if (station.building == building) return true;
            return false;
        }

        internal bool TryBoost(ResortBuilding building)
        {
            if (ApplicationSuspended || Time.timeScale <= 0 || !CanBoost(building)) return false;
            var progress = CaptureProgress(out var queueTimes);
            return waveState.TryBoost(WaveId, building.BuildingId, progress, queueTimes);
        }

        // A rewards system can supply the rated payout before the wave is settled.
        public Func<string, IReadOnlyList<GuestRequestResult>, int> CalculateWaveReward { get; set; }
        public Func<string, IReadOnlyList<GuestRequestResult>, int> CalculateWaveReputation { get; set; }
        // SCRUM-241: energy for the finished wave, by its rating. Without it every wave pays the flat reward.
        public Func<string, IReadOnlyList<GuestRequestResult>, int> CalculateWaveEnergy { get; set; }
        public event Action<string, IReadOnlyList<GuestRequestResult>> WaveCompleted;

        /// <summary>Starts service for the exact passengers and ordered requests from an accepted offer.</summary>
        public bool TryStartWave(string waveId, IReadOnlyList<AcceptedGuest> passengers)
        {
            if (Time.timeScale <= 0 || !TryPrepareWave(waveId, passengers, out var incoming) || !BeginWave(waveId))
                return false;

            int departureSlot = 0;
            int walkers = incoming.Count(g => g.requests.Length > 0);
            float interval = waveState?.PrototypeUnlocks == true && walkers > 1
                ? prototypeDisembarkSeconds / (walkers - 1) : .12f;
            foreach (var guest in incoming)
            {
                if (guest.requests.Length == 0) { guest.returned = true; continue; }
                guest.sprite = CreateView(guest.id);
                guest.sprite.enabled = false;
                guest.departureDelay = departureSlot++ * interval;
                Send(guest, harbor.position);
            }
            ActivateWave(waveId, incoming);
            return true;
        }

        /// <summary>
        /// SCRUM-227: extra guests join the wave in progress. They leave the ship one after another over
        /// <paramref name="spreadSeconds"/> and are served and rated like everyone else. Returns false and changes
        /// nothing when the extended wave cannot be saved.
        /// </summary>
        internal bool TryAddRushGuests(IReadOnlyList<AcceptedGuest> extra, float spreadSeconds)
        {
            if (!IsRunning || finalRequests != null || waveState == null || ApplicationSuspended || Time.timeScale <= 0 ||
                extra == null || extra.Count == 0 || !float.IsFinite(spreadSeconds) || spreadSeconds < 0) return false;
            var lookup = stations.ToDictionary(s => s.building.BuildingId, StringComparer.Ordinal);
            var ids = new HashSet<string>(guests.Select(guest => guest.id), StringComparer.Ordinal);
            var added = new List<Guest>(extra.Count);
            foreach (var passenger in extra)
            {
                if (passenger == null || string.IsNullOrWhiteSpace(passenger.guestId) || !ids.Add(passenger.guestId) ||
                    passenger.serviceIds == null || passenger.serviceIds.Length == 0) return false;
                var requests = new List<Request>();
                foreach (string id in passenger.serviceIds)
                {
                    if (string.IsNullOrEmpty(id) || !lookup.TryGetValue(id, out var station) ||
                        station.building.CurrentService == null) return false;
                    requests.Add(new Request { station = station });
                }
                added.Add(new Guest { id = passenger.guestId, requests = requests.ToArray() });
            }

            float interval = added.Count > 1 ? spreadSeconds / (added.Count - 1) : 0;
            for (int i = 0; i < added.Count; i++)
            {
                var guest = added[i];
                guest.sprite = CreateView(guest.id);
                guest.sprite.enabled = false;
                guest.departureDelay = i * interval;
                Send(guest, harbor.position);
                foreach (var request in guest.requests) request.station.total++;
                guests.Add(guest);
            }
            var copies = extra.Select(passenger => new AcceptedGuest
            {
                guestId = passenger.guestId, serviceIds = (string[])passenger.serviceIds.Clone()
            }).ToArray();
            var progress = CaptureProgress(out var queueTimes);
            if (!waveState.TryAddRushGuests(WaveId, copies, progress, queueTimes))
            {
                foreach (var guest in added)
                {
                    guests.Remove(guest);
                    foreach (var request in guest.requests) request.station.total--;
                    Destroy(guest.sprite.transform.parent.gameObject);
                }
                return false;
            }
            Refresh();
            return true;
        }

        bool TryPrepareWave(string waveId, IReadOnlyList<AcceptedGuest> passengers, out List<Guest> incoming)
        {
            incoming = null;
            if (IsRunning || !isActiveAndEnabled || string.IsNullOrWhiteSpace(waveId) ||
                passengers == null || passengers.Count == 0) return false;
            var lookup = stations.ToDictionary(s => s.building.BuildingId, StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            incoming = new List<Guest>(passengers.Count);
            foreach (var passenger in passengers)
            {
                if (passenger == null || string.IsNullOrWhiteSpace(passenger.guestId) ||
                    !ids.Add(passenger.guestId) || passenger.serviceIds == null) return false;
                var requests = new List<Request>();
                foreach (string id in passenger.serviceIds)
                {
                    if (string.IsNullOrEmpty(id) || !lookup.TryGetValue(id, out var station) ||
                        station.building.CurrentService == null) return false;
                    requests.Add(new Request { station = station });
                }
                incoming.Add(new Guest { id = passenger.guestId, requests = requests.ToArray() });
            }

            paths ??= new IslandGuestPaths(pathSegments);
            foreach (var station in stations)
                station.approach ??= paths.Route(station.entrance.position, harbor.position);
            return true;
        }

        bool BeginWave(string waveId)
        {
            var sharedState = upgrades != null ? upgrades.GameState : null;
            if (sharedState != null ? !sharedState.TryBeginWave(waveId) : !acceptedWaveIds.Add(waveId))
                return false;
            waveState = sharedState;
            foreach (var station in stations)
                { station.total = station.completed = 0; station.queue = new ServiceQueueTracker(); }
            return true;
        }

        void ActivateWave(string waveId, List<Guest> incoming)
        {
            guests.Clear();
            guests.AddRange(incoming);
            foreach (var guest in guests)
            foreach (var request in guest.requests)
            {
                request.station.total++;
                if (request.state == GuestRequestState.Completed) request.station.completed++;
            }
            WaveId = waveId;
            IsRunning = true;
            progressPanel.SetActive(true);
            Refresh();
        }

        public IReadOnlyList<GuestRequestResult> CaptureRequests() => guests.SelectMany(g =>
            g.requests.Select((r, i) => new GuestRequestResult(g.id, r.station.building.BuildingId, i, r.state, r.wait, r.station.queue.DurationSeconds))).ToArray();

        /// <summary>Time with a nonempty queue in this wave, regardless of how many guests waited.</summary>
        public float GetQueueSeconds(string buildingId)
        {
            foreach (var station in stations)
                if (station.building.BuildingId == buildingId) return (float)station.queue.DurationSeconds;
            return 0;
        }

        void Update() => Advance(Time.deltaTime);

        internal void Advance(float seconds)
        {
            if (!IsRunning || ApplicationSuspended || !float.IsFinite(seconds) || seconds <= 0 || Time.timeScale <= 0) return;
            if (finalRequests != null)
            {
                if (Time.realtimeSinceStartupAsDouble >= nextSettlementAttempt) SettleWave();
                return;
            }
            foreach (var station in stations)
            {
                station.queue.Advance(seconds, station.waiting.Count);
                foreach (var guest in station.waiting) guest.requests[guest.index].wait += seconds;
                var level = station.building.CurrentService;
                if (level == null) continue;
                string id = station.building.BuildingId;
                float boosted = Mathf.Min(seconds, waveState?.GetBoost(id)?.secondsLeft ?? 0);
                // Only the part of this step before expiry receives the extra speed.
                float work = (seconds + boosted * ((waveState?.EnergySettings.multiplier ?? 2) - 1)) * ServiceSpeed(id) / level.SecondsPerRequest;
                for (int i = station.serving.Count - 1; i >= 0; i--)
                {
                    var guest = station.serving[i];
                    guest.work += work;
                    if (guest.work < 1) continue;
                    station.serving.RemoveAt(i);
                    guest.requests[guest.index++].state = GuestRequestState.Completed;
                    station.completed++;
                    guest.sprite.enabled = true;
                    Send(guest, station.entrance.position);
                }
                Admit(station, level.Capacity);
            }

            waveState?.AdvanceBoosts(seconds);
            foreach (var guest in guests)
            {
                if (guest.returned || guest.route == null) continue;
                float walkSeconds = Mathf.Max(0, seconds - guest.departureDelay);
                guest.departureDelay = Mathf.Max(0, guest.departureDelay - seconds);
                if (walkSeconds <= 0) continue;
                guest.sprite.enabled = true;
                if (!Walk(guest, walkSeconds)) continue;
                guest.route = null;
                if (guest.index == guest.requests.Length)
                {
                    guest.returned = true;
                    continue;
                }
                var request = guest.requests[guest.index];
                request.state = GuestRequestState.Waiting;
                guest.queueDistance = 0;
                request.station.waiting.Enqueue(guest);
            }
            foreach (var station in stations)
            {
                if (station.building.CurrentService is BuildingLevel level) Admit(station, level.Capacity);
                int place = 0;
                foreach (var guest in station.waiting)
                    PlaceInQueue(guest, station, ++place, seconds);
            }

            Refresh();
            if (!guests.All(g => g.returned)) return;
            finalRequests = CaptureRequests();
            SettleWave();
        }

        void SettleWave()
        {
            if (waveState != null)
            {
                if (!pendingReward.HasValue)
                {
                    long reward = CalculateWaveReward != null ? CalculateWaveReward(WaveId, finalRequests)
                        : (long)finalRequests.Count(request => request.State == GuestRequestState.Completed) * coinsPerCompletedRequest;
                    int reputation = CalculateWaveReputation?.Invoke(WaveId, finalRequests) ?? 0;
                    if (reward >= 0 && reward <= int.MaxValue - waveState.Coins &&
                        reputation >= 0 && reputation <= int.MaxValue - waveState.Reputation)
                    {
                        pendingReward = (int)reward;
                        pendingReputation = reputation;
                        pendingEnergy = Math.Max(0, CalculateWaveEnergy?.Invoke(WaveId, finalRequests)
                            ?? waveState.EnergySettings.waveReward);
                    }
                }
                if (!pendingReward.HasValue || !waveState.TryCompleteWave(WaveId, pendingReward.Value, pendingReputation, pendingEnergy))
                {
                    // Keep the wave and its results available until the entire checkpoint can be written.
                    nextSettlementAttempt = Time.realtimeSinceStartupAsDouble + 2;
                    return;
                }
            }
            var results = finalRequests;
            finalRequests = null;
            pendingReward = null;
            pendingReputation = 0;
            pendingEnergy = 0;
            waveState = null;
            foreach (var guest in guests)
                if (guest.sprite != null) Destroy(guest.sprite.transform.parent.gameObject);
            IsRunning = false;
            progressPanel.SetActive(false);
            WaveCompleted?.Invoke(WaveId, results);
        }

        void Admit(Station station, int capacity)
        {
            while (station.serving.Count < capacity && station.waiting.Count > 0)
            {
                var guest = station.waiting.Dequeue();
                guest.requests[guest.index].state = GuestRequestState.InService;
                guest.work = 0;
                guest.sprite.enabled = false;
                guest.sprite.transform.parent.position = station.entrance.position;
                station.serving.Add(guest);
            }
        }

        void PlaceInQueue(Guest guest, Station station, int place, float seconds)
        {
            // Space guests along the existing approach, including bends in longer queues.
            guest.queueDistance = Mathf.MoveTowards(guest.queueDistance, place * .29f, walkSpeed * seconds);
            float remaining = guest.queueDistance;
            var route = station.approach;
            for (int i = 1; i < route.Length; i++)
            {
                float length = Vector2.Distance(route[i-1], route[i]);
                if (remaining <= length || i == route.Length - 1)
                {
                    guest.sprite.transform.parent.position = Vector2.MoveTowards(route[i-1], route[i], remaining);
                    return;
                }
                remaining -= length;
            }
        }

        void Send(Guest guest, Vector2 from)
        {
            Vector2 destination = harbor.position;
            if (guest.index < guest.requests.Length)
            {
                var request = guest.requests[guest.index];
                request.state = GuestRequestState.Walking;
                destination = request.station.entrance.position;
            }
            guest.route = paths.Route(from, destination);
            guest.waypoint = 1;
        }

        bool Walk(Guest guest, float seconds)
        {
            float remaining = walkSpeed * seconds;
            while (guest.waypoint < guest.route.Length)
            {
                Vector2 position = guest.sprite.transform.parent.position;
                Vector2 target = guest.route[guest.waypoint];
                float distance = Vector2.Distance(position,target);
                if (distance > remaining) { MoveView(guest,target,remaining / walkSpeed); return false; }
                MoveView(guest,target,distance / walkSpeed);
                guest.sprite.transform.parent.position = target;
                remaining -= distance;
                guest.waypoint++;
            }
            return true;
        }

        SpriteRenderer CreateView(string id)
        {
            var root = new GameObject("Guest " + id);
            root.transform.SetParent(characters, false);
            root.transform.position = harbor.position;
            root.AddComponent<SortingGroup>().sortingLayerName = "WorldObjects";
            var visual = new GameObject("Visual");
            visual.transform.SetParent(root.transform, false);
            var sprite = visual.AddComponent<SpriteRenderer>();
            sprite.sortingLayerName = "WorldObjects";
            SetFrame(sprite, walkFrames[0]);
            return sprite;
        }

        static void SetFrame(SpriteRenderer view, Sprite frame)
        {
            if (view.sprite == frame) return;
            view.sprite = frame;
            Bounds bounds = frame.bounds;
            float scale = .58f / bounds.size.y;
            view.transform.localScale = Vector3.one * scale;
            view.transform.localPosition = new Vector3(-bounds.center.x, -bounds.min.y, 0) * scale;
        }

        void MoveView(Guest guest, Vector2 target, float seconds)
        {
            var root = guest.sprite.transform.parent;
            Vector2 position = root.position;
            Vector2 delta = target - position;
            if (delta.sqrMagnitude < .000001f || seconds <= 0) return;
            root.position = Vector2.MoveTowards(position, target, walkSpeed * seconds);
            guest.direction = (Mathf.RoundToInt(Mathf.Atan2(delta.y,delta.x) * Mathf.Rad2Deg / 45) + 8) % 8;
            guest.animation += seconds * 12;
            SetFrame(guest.sprite, walkFrames[guest.direction * 8 + (int)guest.animation % 8]);
        }

        public void NotifyWorkerMoved(string sourceBuildingId, string targetBuildingId)
        {
            if (!IsRunning || waveState?.WorkerAllocationEnabled != true || ApplicationSuspended || Time.timeScale <= 0 ||
                sourceBuildingId == targetBuildingId) return;
            var target = stations.FirstOrDefault(s => s.building.BuildingId == targetBuildingId);
            if (target == null) return;
            var source = stations.FirstOrDefault(s => s.building.BuildingId == sourceBuildingId);
            if (source != null)
            {
                source.queue.Restore(source.queue.DurationSeconds, ServiceQueueState.Normal, source.waiting.Count);
                source.queue.Observe(source.waiting.Count, overloadThreshold);
            }
            target.queue.Observe(target.waiting.Count, overloadThreshold);
            target.queue.WorkerArrived();
            Refresh();
        }

        void Refresh()
        {
            int visible = 0;
            foreach (var station in stations)
            {
                var row = (RectTransform)station.label.transform.parent;
                bool hasRequests = station.total > 0;
                if (row.gameObject.activeSelf != hasRequests) row.gameObject.SetActive(hasRequests);
                if (!hasRequests) continue;
                row.anchoredPosition = new Vector2(0, -34 - 21 * visible++);
                station.queue.Observe(station.waiting.Count, overloadThreshold);
                var state = station.queue.State;
                if (station.shownTotal == station.total && station.shownCompleted == station.completed &&
                    station.shownState == state) continue;
                station.shownTotal = station.total;
                station.shownCompleted = station.completed;
                station.shownState = state;
                string status = state == ServiceQueueState.Overloaded ? "Preťažené" :
                    state == ServiceQueueState.Recovering ? "Dobieha" : "V poriadku";
                station.label.enableAutoSizing = true;
                station.label.fontSizeMin = 12;
                station.label.text = $"{station.completed}/{station.total}  {status}";
                station.label.color = state == ServiceQueueState.Overloaded ? new Color(1,.75f,.32f) :
                    state == ServiceQueueState.Recovering ? new Color(.5f,1,.7f) : Color.white;
            }
            ((RectTransform)progressPanel.transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 45 + 21 * visible);
        }
    }
}


