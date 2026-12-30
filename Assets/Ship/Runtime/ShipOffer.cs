using System;
using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.Guests;

namespace ParadiseTycoon.Ship
{
    /// <summary>
    /// One ship offer: a fixed group of guests and their ordered service requests.
    /// The data is immutable, so the group accepted by the player is exactly the group that was shown.
    /// </summary>
    public sealed class ShipOffer
    {
        readonly string[] guestIds;
        readonly string[][] requests;

        public string WaveId { get; }
        /// <summary>SCRUM-206: the one VIP passenger of this ship, or null for an ordinary ship.</summary>
        public VipGuest Vip { get; }
        public int GuestCount => guestIds.Length;
        public int RequestCount { get; }
        /// <summary>Number of requests per service id, in first-seen order.</summary>
        public IReadOnlyList<KeyValuePair<string, int>> RequestsPerService { get; }

        public ShipOffer(string waveId, IReadOnlyList<string> guestIds, IReadOnlyList<IReadOnlyList<string>> serviceIdsPerGuest,
            int vipIndex = -1, string vipType = null)
        {
            if (string.IsNullOrWhiteSpace(waveId)) throw new ArgumentException("Wave id is required.", nameof(waveId));
            if (guestIds == null || serviceIdsPerGuest == null || guestIds.Count != serviceIdsPerGuest.Count || guestIds.Count == 0)
                throw new ArgumentException("Every guest needs a request list.");
            WaveId = waveId;
            this.guestIds = guestIds.ToArray();
            requests = serviceIdsPerGuest.Select(r => r.ToArray()).ToArray();
            RequestCount = requests.Sum(r => r.Length);
            var counts = new List<KeyValuePair<string, int>>();
            foreach (string id in requests.SelectMany(r => r))
            {
                int index = counts.FindIndex(c => c.Key == id);
                if (index < 0) counts.Add(new KeyValuePair<string, int>(id, 1));
                else counts[index] = new KeyValuePair<string, int>(id, counts[index].Value + 1);
            }
            RequestsPerService = counts;
            if (vipIndex >= 0)
            {
                if (vipIndex >= this.guestIds.Length || string.IsNullOrWhiteSpace(vipType))
                    throw new ArgumentException("A VIP needs a passenger and a type.");
                Vip = new VipGuest(vipIndex, this.guestIds[vipIndex], vipType, requests[vipIndex]);
            }
        }

        /// <summary>The same ship with one passenger marked as the VIP; guests and requests stay exactly the same.</summary>
        public ShipOffer WithVip(int guestIndex, string vipType) =>
            new(WaveId, guestIds, requests.Select(r => (IReadOnlyList<string>)r).ToArray(), guestIndex, vipType);

        public IReadOnlyList<string> GetRequests(int guestIndex) => requests[guestIndex];
        public IReadOnlyList<string> GuestIds => guestIds;

        /// <summary>Rebuilds an accepted ship from saved passengers: same ID, guests and requests in the same order.</summary>
        /// The VIP comes back as the same passenger with the same type (SCRUM-217); it is never drawn again.
        public static ShipOffer FromPassengers(string waveId, IReadOnlyList<AcceptedGuest> passengers)
        {
            int vip = -1;
            for (int i = 0; i < passengers.Count; i++)
                if (!string.IsNullOrEmpty(passengers[i].vipType)) { vip = i; break; }
            return new(waveId, passengers.Select(guest => guest.guestId).ToArray(),
                passengers.Select(guest => (IReadOnlyList<string>)guest.serviceIds).ToArray(),
                vip, vip >= 0 ? passengers[vip].vipType : null);
        }

        /// <summary>Fresh copies for the guest service, so nothing outside can change the stored offer.</summary>
        public List<AcceptedGuest> CreatePassengers()
        {
            var passengers = new List<AcceptedGuest>(guestIds.Length);
            for (int i = 0; i < guestIds.Length; i++)
                passengers.Add(new AcceptedGuest
                {
                    guestId = guestIds[i], serviceIds = (string[])requests[i].Clone(),
                    vipType = Vip != null && Vip.Index == i ? Vip.TypeId : ""
                });
            return passengers;
        }
    }

    /// <summary>SCRUM-206: the VIP passenger of a ship. The requests are the passenger's own, in visiting order.</summary>
    public sealed class VipGuest
    {
        public int Index { get; }
        public string GuestId { get; }
        public string TypeId { get; }
        public IReadOnlyList<string> Requests { get; }

        internal VipGuest(int index, string guestId, string typeId, IReadOnlyList<string> requests)
        {
            Index = index;
            GuestId = guestId;
            TypeId = typeId;
            Requests = requests.ToArray();
        }
    }

    /// <summary>
    /// A VIP type (GDD §7.4) and the services it prefers. A VIP only asks for services the resort owns, so the
    /// preferences decide which passenger becomes the VIP, never what is requested.
    /// </summary>
    [Serializable]
    public sealed class VipProfile
    {
        public string id;
        public string displayName;
        public string[] preferredServices = Array.Empty<string>();

        public static VipProfile[] DefaultTable() => new[]
        {
            Profile("travel_blogger", "Cestovateľský bloger", "beach_bar", "pool"),
            Profile("wedding_couple", "Svadobný pár", "restaurant", "bungalow", "spa"),
            Profile("investor", "Investor", "hotel", "restaurant"),
            Profile("influencer", "Influencerka", "pool", "spa", "beach_bar")
        };

        static VipProfile Profile(string id, string name, params string[] services) =>
            new() { id = id, displayName = name, preferredServices = services };
    }

    /// <summary>
    /// One row of the prototype wave table (build document §4.8): requests per service and the number of guests
    /// who carry them. A service the player has not bought yet is left out of the wave (WR9).
    /// </summary>
    [Serializable]
    public sealed class ScriptedWave
    {
        [UnityEngine.Min(1)] public int guests = 1;
        [UnityEngine.Min(0)] public int hotel, beachBar, restaurant, pool, bungalow;

        public int Demand(string serviceId) => serviceId switch
        {
            "hotel" => hotel,
            "beach_bar" => beachBar,
            "restaurant" => restaurant,
            "pool" => pool,
            "bungalow" => bungalow,
            _ => 0
        };

        public int Total => hotel + beachBar + restaurant + pool + bungalow;

        /// <summary>The eight example waves of the prototype: calm start, two unlock debuts, full finale.</summary>
        public static ScriptedWave[] PrototypeTable() => new[]
        {
            Row(12, 8, 8, 6, 0, 0),
            Row(18, 12, 16, 10, 0, 0),
            Row(24, 16, 18, 14, 0, 0),
            Row(26, 16, 18, 14, 8, 0),
            Row(34, 20, 22, 18, 16, 0),
            Row(40, 25, 28, 22, 20, 0),
            Row(42, 25, 28, 22, 20, 10),
            Row(52, 31, 35, 28, 25, 16)
        };

        static ScriptedWave Row(int guests, int rooms, int drinks, int food, int relax, int oceanView) => new()
        {
            guests = guests, hotel = rooms, beachBar = drinks, restaurant = food, pool = relax, bungalow = oceanView
        };
    }

    /// <summary>Creates ship offers that only ask for services the resort can currently provide.</summary>
    public sealed class ShipOfferGenerator
    {
        readonly Random random;
        // SCRUM-215: a separate sequence, so VIPs never change which guests and requests a seed produces.
        readonly Random vipRandom;
        readonly int minGuests, maxGuests, maxRequestsPerGuest;

        public ShipOfferGenerator(int seed, int minGuests, int maxGuests, int maxRequestsPerGuest)
        {
            random = new Random(seed);
            vipRandom = new Random(unchecked(seed * 31 + 7));
            this.minGuests = Math.Max(1, minGuests);
            this.maxGuests = Math.Max(this.minGuests, maxGuests);
            this.maxRequestsPerGuest = Math.Max(1, maxRequestsPerGuest);
        }

        /// <summary>
        /// SCRUM-215: with the given chance, marks one passenger as a VIP of a random type. The VIP is a guest with at
        /// least two requests whose services best match the type's preferences, so it only asks for owned services
        /// and the wave keeps its size. A guest carrying the newly introduced service is never chosen, so that service
        /// keeps its mild debut demand. Returns the offer unchanged when there is no VIP.
        /// </summary>
        public ShipOffer WithVip(ShipOffer offer, IReadOnlyList<VipProfile> profiles, double chance, string newServiceId = null)
        {
            if (offer == null || offer.Vip != null || profiles == null || profiles.Count == 0) return offer;
            if (vipRandom.NextDouble() >= chance) return offer;
            var profile = profiles[vipRandom.Next(profiles.Count)];
            if (profile == null || string.IsNullOrWhiteSpace(profile.id)) return offer;
            var preferred = profile.preferredServices ?? Array.Empty<string>();
            var candidates = Enumerable.Range(0, offer.GuestCount)
                .Where(i => offer.GetRequests(i).Count >= 2 && (newServiceId == null || !offer.GetRequests(i).Contains(newServiceId)))
                .ToArray();
            if (candidates.Length == 0) return offer;
            int Match(int guest) => offer.GetRequests(guest).Count(preferred.Contains);
            int best = candidates.Max(Match);
            var top = candidates.Where(i => Match(i) == best).ToArray();
            return offer.WithVip(top[vipRandom.Next(top.Length)], profile.id);
        }

        /// <summary>The stable ID of a wave number, e.g. wave-003. Saved progress refers to waves by this ID.</summary>
        public static string WaveId(int waveNumber) => $"wave-{Math.Max(1, waveNumber):000}";

        /// <summary>
        /// Returns null when no service is available yet. The wave number is only consumed when a wave
        /// really starts, so rejected offers do not advance the player's progress.
        /// </summary>
        public ShipOffer Next(IReadOnlyCollection<string> availableServiceIds, int waveNumber, string requiredService = null)
        {
            var services = availableServiceIds?.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
            if (services == null || services.Length == 0) return null;

            string waveId = WaveId(waveNumber);
            int guestCount = random.Next(minGuests, maxGuests + 1);
            var guestIds = new List<string>(guestCount);
            var guestRequests = new List<string[]>(guestCount);
            for (int i = 0; i < guestCount; i++)
            {
                int count = random.Next(1, Math.Min(maxRequestsPerGuest, services.Length) + 1);
                guestIds.Add($"{waveId}-guest-{i + 1}");
                // Distinct services per guest, in a random visiting order.
                guestRequests.Add(services.OrderBy(_ => random.Next()).Take(count).ToArray());
            }
            // Keep the offer size and each guest's request count when introducing a new service.
            if (requiredService != null && services.Contains(requiredService) &&
                !guestRequests.Any(requests => requests.Contains(requiredService)))
                guestRequests[random.Next(guestCount)][0] = requiredService;

            return new ShipOffer(waveId, guestIds, guestRequests);
        }

        /// <summary>
        /// A ship from the wave table (SCRUM-195). Only owned services are asked for. A service bought later than the
        /// table expects still debuts at about half of the other services' volume. Every guest asks for a service at
        /// most once and guests carry nearly the same number of requests. Returns null when no owned service is in the row.
        /// </summary>
        public ShipOffer FromScript(ScriptedWave wave, IReadOnlyCollection<string> availableServiceIds, int waveNumber,
            string introducedService = null)
        {
            var services = availableServiceIds?.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
            if (wave == null || services == null || services.Length == 0) return null;
            var demand = services.ToDictionary(id => id, id => Math.Max(0, wave.Demand(id)), StringComparer.Ordinal);
            if (introducedService != null && demand.ContainsKey(introducedService))
            {
                var others = demand.Where(d => d.Key != introducedService && d.Value > 0).Select(d => d.Value).ToArray();
                int half = others.Length == 0 ? 1 : Math.Max(1, (int)Math.Round(others.Average() / 2, MidpointRounding.AwayFromZero));
                demand[introducedService] = demand[introducedService] > 0 ? Math.Min(demand[introducedService], half) : half;
            }
            var order = demand.Where(d => d.Value > 0).OrderByDescending(d => d.Value)
                .ThenBy(d => d.Key, StringComparer.Ordinal).ToArray();
            int total = order.Sum(d => d.Value);
            if (total == 0) return null;

            // Fewer services owned than the table expects means proportionally fewer guests.
            int guestCount = (int)Math.Round(wave.guests * (double)total / Math.Max(1, wave.Total), MidpointRounding.AwayFromZero);
            guestCount = Math.Min(total, Math.Max(Math.Max(1, guestCount), order[0].Value));

            // Deal the requests round the guests; a service never needs more guests than there are, so nobody gets it twice.
            var requests = Enumerable.Range(0, guestCount).Select(_ => new List<string>()).ToArray();
            int slot = random.Next(guestCount);
            foreach (var service in order)
                for (int i = 0; i < service.Value; i++) requests[slot++ % guestCount].Add(service.Key);

            string waveId = WaveId(waveNumber);
            var guestIds = Enumerable.Range(1, guestCount).Select(n => $"{waveId}-guest-{n}").ToArray();
            var shuffled = requests.OrderBy(_ => random.Next())
                .Select(r => (IReadOnlyList<string>)r.OrderBy(_ => random.Next()).ToArray()).ToArray();
            return new ShipOffer(waveId, guestIds, shuffled);
        }

        /// <summary>
        /// First ship after a service was bought (SCRUM-174): the other services get an ordinary offer, exactly as
        /// before the purchase, and the new service is added on top at about half of the usual demand per service.
        /// Returns null when the new service is not one of the available ones.
        /// </summary>
        public ShipOffer NextIntroduction(IReadOnlyCollection<string> availableServiceIds, string newServiceId, int waveNumber)
        {
            if (string.IsNullOrEmpty(newServiceId) || availableServiceIds == null || !availableServiceIds.Contains(newServiceId))
                return null;
            var others = availableServiceIds.Where(id => id != newServiceId).ToArray();
            var usual = Next(others.Length > 0 ? others : new[] { newServiceId }, waveNumber);
            if (others.Length == 0) return usual;

            // Usual demand per service = requests in this offer divided by the services it asks for.
            float perService = usual.RequestCount / (float)usual.RequestsPerService.Count;
            int introCount = Math.Min(usual.GuestCount, Math.Max(1, (int)Math.Round(perService / 2, MidpointRounding.AwayFromZero)));

            var requests = Enumerable.Range(0, usual.GuestCount).Select(i => usual.GetRequests(i).ToList()).ToArray();
            // Give the new service to the guests with the fewest stops, so no visit gets much longer.
            var chosen = Enumerable.Range(0, usual.GuestCount)
                .OrderBy(i => requests[i].Count).ThenBy(_ => random.Next()).Take(introCount);
            foreach (int guest in chosen) requests[guest].Add(newServiceId);
            return new ShipOffer(usual.WaveId, usual.GuestIds, requests);
        }
    }
}
