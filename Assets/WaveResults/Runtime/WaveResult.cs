using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ParadiseTycoon.WaveResults
{
    public sealed class ServiceWaveStats
    {
        public string ServiceId { get; }
        public string DisplayName { get; }
        public int RequestedCount { get; }
        public int CompletedCount { get; }
        public double CompletedRequestWaitSeconds { get; }
        public double QueueSeconds { get; }
        /// <summary>Waiting time of each completed request. Without per-request data, each one waited the average.</summary>
        public ReadOnlyCollection<double> RequestWaitSeconds { get; }

        public ServiceWaveStats(string serviceId, string displayName, int requestedCount,
            int completedCount, double completedRequestWaitSeconds, double queueSeconds = 0,
            IEnumerable<double> requestWaitSeconds = null)
        {
            if (string.IsNullOrWhiteSpace(serviceId)) throw new ArgumentException("Service ID is required.");
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("Service name is required.");
            if (requestedCount < 0 || completedCount < 0 || completedCount > requestedCount)
                throw new ArgumentOutOfRangeException(nameof(completedCount));
            if (double.IsNaN(completedRequestWaitSeconds) || double.IsInfinity(completedRequestWaitSeconds)
                || completedRequestWaitSeconds < 0 || (completedCount == 0 && completedRequestWaitSeconds != 0))
                throw new ArgumentOutOfRangeException(nameof(completedRequestWaitSeconds));
            if (!double.IsFinite(queueSeconds) || queueSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(queueSeconds));
            QueueSeconds = queueSeconds;
            ServiceId = serviceId;
            DisplayName = displayName;
            RequestedCount = requestedCount;
            CompletedCount = completedCount;
            CompletedRequestWaitSeconds = completedRequestWaitSeconds;
            var waits = requestWaitSeconds?.ToArray() ?? Enumerable.Repeat(
                completedCount == 0 ? 0 : completedRequestWaitSeconds / completedCount, completedCount).ToArray();
            if (waits.Length != completedCount || waits.Any(wait => !double.IsFinite(wait) || wait < 0))
                throw new ArgumentOutOfRangeException(nameof(requestWaitSeconds));
            RequestWaitSeconds = Array.AsReadOnly(waits);
        }
    }

    public sealed class WaveSummary
    {
        public string WaveId { get; }
        public ReadOnlyCollection<ServiceWaveStats> Services { get; }
        public string VipGuestId { get; }
        public ReadOnlyCollection<ServiceWaveStats> VipServices { get; }

        public WaveSummary(string waveId, IEnumerable<ServiceWaveStats> services,
            string vipGuestId = null, IEnumerable<ServiceWaveStats> vipServices = null)
        {
            if (string.IsNullOrWhiteSpace(waveId)) throw new ArgumentException("Wave ID is required.");
            if (services == null) throw new ArgumentNullException(nameof(services));
            var items = new List<ServiceWaveStats>(services);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            long requested = 0, completed = 0;
            foreach (var item in items)
            {
                if (item == null || !ids.Add(item.ServiceId)) throw new ArgumentException("Services must have unique IDs.");
                requested += item.RequestedCount;
                completed += item.CompletedCount;
            }
            if (requested == 0 || requested > int.MaxValue || completed > int.MaxValue)
                throw new ArgumentException("Wave must contain a supported number of requests.");
            items.Sort((a, b) => StringComparer.Ordinal.Compare(a.ServiceId, b.ServiceId));
            WaveId = waveId;
            Services = items.AsReadOnly();
            if (vipGuestId == null && vipServices == null)
            {
                VipServices = Array.AsReadOnly(Array.Empty<ServiceWaveStats>());
                return;
            }
            if (string.IsNullOrWhiteSpace(vipGuestId) || vipServices == null)
                throw new ArgumentException("VIP identity and request statistics must be supplied together.");
            var vip = new WaveSummary(waveId, vipServices);
            foreach (var stats in vip.Services)
            {
                var all = items.Find(item => item.ServiceId == stats.ServiceId);
                if (all == null || stats.RequestedCount > all.RequestedCount ||
                    stats.CompletedCount > all.CompletedCount ||
                    stats.RequestedCount - stats.CompletedCount > all.RequestedCount - all.CompletedCount)
                    throw new ArgumentException("VIP requests must be part of the wave totals.");
                var remainingWaits = all.RequestWaitSeconds.ToList();
                foreach (double wait in stats.RequestWaitSeconds)
                    if (!remainingWaits.Remove(wait))
                        throw new ArgumentException("VIP waiting times must be part of the completed wave requests.");
            }
            VipGuestId = vipGuestId;
            VipServices = vip.Services;
        }
    }

    public sealed class ServiceRating
    {
        public ServiceWaveStats Stats { get; }
        public double Satisfaction { get; }
        public double LostSatisfactionPoints { get; }
        public double AverageWaitSeconds => Stats.CompletedCount == 0 ? 0 :
            Stats.CompletedRequestWaitSeconds / Stats.CompletedCount;

        internal ServiceRating(ServiceWaveStats stats, double satisfaction, double weight = 1, double? lostPoints = null)
        {
            Stats = stats;
            Satisfaction = satisfaction;
            LostSatisfactionPoints = lostPoints ?? stats.RequestedCount * (1 - satisfaction) * weight;
        }
    }

    public sealed class VipRating
    {
        public string GuestId { get; }
        public int RequestedCount { get; }
        public int CompletedCount { get; }
        public int UnfulfilledCount => RequestedCount - CompletedCount;
        public double Satisfaction { get; }
        public double Weight { get; }
        public double SatisfactionWithoutModifier { get; }
        public int StarsWithoutModifier { get; }
        public double BonusMinimumSatisfaction { get; }
        public int BonusCoins { get; }
        public int BonusReputation { get; }
        public bool IsSuccessful => UnfulfilledCount == 0 && Satisfaction >= BonusMinimumSatisfaction;

        internal VipRating(string guestId, int requested, int completed, double satisfaction,
            double weight, double satisfactionWithoutModifier, int starsWithoutModifier,
            double bonusMinimumSatisfaction, int bonusCoins, int bonusReputation)
        {
            GuestId = guestId;
            RequestedCount = requested;
            CompletedCount = completed;
            Satisfaction = satisfaction;
            Weight = weight;
            SatisfactionWithoutModifier = satisfactionWithoutModifier;
            StarsWithoutModifier = starsWithoutModifier;
            BonusMinimumSatisfaction = bonusMinimumSatisfaction;
            BonusCoins = bonusCoins;
            BonusReputation = bonusReputation;
        }
    }

    public sealed class WaveResult
    {
        public string WaveId { get; }
        public int RequestedCount { get; }
        public int CompletedCount { get; }
        public double Satisfaction { get; }
        public int Stars { get; }
        public int Coins { get; }
        public int Reputation { get; }
        public int Energy { get; }
        public VipRating Vip { get; }
        /// <summary>Every request was seated within the grace period; the tier above 5★.</summary>
        public bool IsPerfect { get; }
        public ReadOnlyCollection<ServiceRating> ServicesByImpact { get; }
        public ServiceWaveStats LongestQueue { get; }

        internal WaveResult WithEnergy(int energy) => new WaveResult(WaveId, RequestedCount, CompletedCount,
            Satisfaction, Stars, Coins, new List<ServiceRating>(ServicesByImpact), Reputation, energy, IsPerfect, Vip);

        internal WaveResult(string waveId, int requested, int completed, double satisfaction,
            int stars, int coins, List<ServiceRating> services, int reputation = 0, int energy = 0, bool perfect = false, VipRating vip = null)
        {
            Vip = vip;
            IsPerfect = perfect;
            WaveId = waveId;
            RequestedCount = requested;
            CompletedCount = completed;
            Satisfaction = satisfaction;
            Stars = stars;
            Coins = coins;
            Reputation = reputation;
            Energy = energy;
            ServicesByImpact = services.AsReadOnly();
            foreach (var service in services)
            {
                var stats = service.Stats;
                if (stats.QueueSeconds <= 0) continue;
                if (LongestQueue == null || stats.QueueSeconds > LongestQueue.QueueSeconds ||
                    (stats.QueueSeconds == LongestQueue.QueueSeconds &&
                     StringComparer.Ordinal.Compare(stats.ServiceId, LongestQueue.ServiceId) < 0))
                    LongestQueue = stats;
            }
        }
    }
}
