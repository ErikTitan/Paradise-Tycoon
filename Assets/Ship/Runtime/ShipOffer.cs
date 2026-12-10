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
        public int GuestCount => guestIds.Length;
        public int RequestCount { get; }
        /// <summary>Number of requests per service id, in first-seen order.</summary>
        public IReadOnlyList<KeyValuePair<string, int>> RequestsPerService { get; }

        public ShipOffer(string waveId, IReadOnlyList<string> guestIds, IReadOnlyList<IReadOnlyList<string>> serviceIdsPerGuest)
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
        }

        public IReadOnlyList<string> GetRequests(int guestIndex) => requests[guestIndex];
        public IReadOnlyList<string> GuestIds => guestIds;

        /// <summary>Rebuilds an accepted ship from saved passengers: same ID, guests and requests in the same order.</summary>
        public static ShipOffer FromPassengers(string waveId, IReadOnlyList<AcceptedGuest> passengers) =>
            new(waveId, passengers.Select(guest => guest.guestId).ToArray(),
                passengers.Select(guest => (IReadOnlyList<string>)guest.serviceIds).ToArray());

        /// <summary>Fresh copies for the guest service, so nothing outside can change the stored offer.</summary>
        public List<AcceptedGuest> CreatePassengers()
        {
            var passengers = new List<AcceptedGuest>(guestIds.Length);
            for (int i = 0; i < guestIds.Length; i++)
                passengers.Add(new AcceptedGuest { guestId = guestIds[i], serviceIds = (string[])requests[i].Clone() });
            return passengers;
        }
    }

    /// <summary>Creates ship offers that only ask for services the resort can currently provide.</summary>
    public sealed class ShipOfferGenerator
    {
        readonly Random random;
        readonly int minGuests, maxGuests, maxRequestsPerGuest;

        public ShipOfferGenerator(int seed, int minGuests, int maxGuests, int maxRequestsPerGuest)
        {
            random = new Random(seed);
            this.minGuests = Math.Max(1, minGuests);
            this.maxGuests = Math.Max(this.minGuests, maxGuests);
            this.maxRequestsPerGuest = Math.Max(1, maxRequestsPerGuest);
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
