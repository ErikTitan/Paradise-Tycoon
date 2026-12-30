using System;
using System.Collections.Generic;
using System.Linq;

namespace ParadiseTycoon.WaveResults
{
    /// <summary>
    /// Wave rating from the build document (§4.4, §4.8). Every request is rated by its own waiting time, from joining
    /// the queue until it is seated; service time does not count. Default tuning can be changed in the
    /// WaveResultsSettings asset.
    /// </summary>
    [Serializable]
    public sealed class WaveRatingRules
    {
        // Waiting up to the grace period keeps full satisfaction; it then falls linearly to the unit floor.
        public double PatienceGraceSeconds = 10;
        public double PatienceFloorAfterSeconds = 30;
        // A request never counts for less than the unit floor; a wave never rates below the wave floor (1★).
        public double UnitFloor = .25;
        public double WaveFloor = .40;
        // Minimum satisfaction for 2★, 3★, 4★ and 5★. Perfect means every request was seated within the grace period.
        public double[] StarThresholds = { .55, .70, .80, .90 };
        public int CoinsPerUnit = 16;
        // 1★, 2★, 3★, 4★, 5★ and Perfect.
        public double[] RewardMultipliers = { .4, .6, .8, 1, 1.2, 1.3 };
        // Ocean View is a premium need with a low volume and a higher weight.
        public string OceanViewServiceId = "bungalow";
        public double OceanViewWeight = 1.5;
        // Applied only to requests belonging to the designated VIP, in addition to the service weight.
        public double VipWeight = 2;
        public double VipBonusMinimumSatisfaction = .90;
        public int VipBonusCoins = 100;
        public int VipBonusReputation = 0;
        public int[] ReputationPerStar = { 0, 1, 2, 3, 5 };

        public void Validate()
        {
            CalculateReputation(1, 0);
            if (!Finite(PatienceGraceSeconds) || PatienceGraceSeconds < 0
                || !Finite(PatienceFloorAfterSeconds) || PatienceFloorAfterSeconds <= PatienceGraceSeconds)
                throw new ArgumentException("Patience thresholds must be finite, nonnegative and increasing.");
            if (StarThresholds == null || StarThresholds.Length != 4)
                throw new ArgumentException("Four star thresholds (2★ to 5★) are required.");
            double previous = WaveFloor;
            foreach (double value in StarThresholds)
            {
                if (!Finite(value) || value <= previous || value > 1)
                    throw new ArgumentException("Star thresholds must increase above the wave floor within (0, 1].");
                previous = value;
            }
            // WR1: otherwise a wave in which the player does nothing still earns a decent rating.
            if (!Finite(UnitFloor) || !Finite(WaveFloor) || UnitFloor < 0 || UnitFloor >= WaveFloor ||
                WaveFloor >= StarThresholds[1])
                throw new ArgumentException("The floors must satisfy unit floor < wave floor < 3★ threshold.");
            if (!Finite(OceanViewWeight) || OceanViewWeight <= 0)
                throw new ArgumentException("The Ocean View weight must be positive.");
            if (!Finite(VipWeight) || VipWeight <= 1)
                throw new ArgumentException("The VIP weight must be finite and greater than one.");
            if (!Finite(VipBonusMinimumSatisfaction) || VipBonusMinimumSatisfaction < 0 ||
                VipBonusMinimumSatisfaction > 1 || VipBonusCoins < 0 || VipBonusReputation < 0)
                throw new ArgumentException("VIP bonus amounts must be nonnegative and satisfaction must be within [0, 1].");
            if (CoinsPerUnit < 0 || RewardMultipliers == null || RewardMultipliers.Length != 6)
                throw new ArgumentException("A nonnegative coin rate and six multipliers (1★ to Perfect) are required.");
            previous = 0;
            foreach (double value in RewardMultipliers)
            {
                if (!Finite(value) || value < previous)
                    throw new ArgumentException("Reward multipliers must be finite, nonnegative and nondecreasing.");
                previous = value;
            }
        }

        /// <summary>Contribution of one request, from its waiting time before it was seated.</summary>
        public double UnitSatisfaction(double waitSeconds)
        {
            if (waitSeconds <= PatienceGraceSeconds) return 1;
            if (waitSeconds >= PatienceFloorAfterSeconds) return UnitFloor;
            double progress = (waitSeconds - PatienceGraceSeconds) / (PatienceFloorAfterSeconds - PatienceGraceSeconds);
            return 1 - (1 - UnitFloor) * progress;
        }

        public double Weight(string serviceId) =>
            StringComparer.Ordinal.Equals(serviceId, OceanViewServiceId) ? OceanViewWeight : 1;

        public int CalculateReputation(int stars, int completed)
        {
            if (ReputationPerStar == null || ReputationPerStar.Length != 5)
                throw new ArgumentException("Five reputation rewards are required.");
            int previous = 0;
            foreach (int value in ReputationPerStar)
            {
                if (value < previous)
                    throw new ArgumentException("Reputation rewards must be nonnegative and nondecreasing.");
                previous = value;
            }
            if (stars < 1 || stars > 5 || completed < 0) throw new ArgumentOutOfRangeException();
            return completed == 0 ? 0 : ReputationPerStar[stars - 1];
        }

        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public static class WaveRatingCalculator
    {
        public static WaveResult Evaluate(WaveSummary summary, WaveRatingRules rules)
        {
            if (summary == null) throw new ArgumentNullException(nameof(summary));
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            rules.Validate();
            int requested = 0, completed = 0;
            double weightedPoints = 0, totalWeight = 0;
            double pointsWithoutModifier = 0, weightWithoutModifier = 0, vipPoints = 0, vipUnits = 0;
            int vipRequested = 0, vipCompleted = 0;
            var vipByService = summary.VipServices.ToDictionary(stats => stats.ServiceId, StringComparer.Ordinal);
            bool perfect = true;
            var services = new List<ServiceRating>();
            foreach (var stats in summary.Services)
            {
                requested = checked(requested + stats.RequestedCount);
                completed = checked(completed + stats.CompletedCount);
                double points = 0;
                foreach (double wait in stats.RequestWaitSeconds)
                {
                    points += rules.UnitSatisfaction(wait);
                    perfect &= wait <= rules.PatienceGraceSeconds;
                }
                // A request that was never served counts at the unit floor (WR4); in a real wave every queue drains.
                int unserved = stats.RequestedCount - stats.CompletedCount;
                points += unserved * rules.UnitFloor;
                perfect &= unserved == 0;
                double weight = rules.Weight(stats.ServiceId);
                pointsWithoutModifier += points * weight;
                weightWithoutModifier += stats.RequestedCount * weight;
                double extraPoints = 0, extraUnits = 0;
                if (vipByService.TryGetValue(stats.ServiceId, out var vipStats))
                {
                    double contribution = vipStats.RequestWaitSeconds.Sum(rules.UnitSatisfaction)
                        + (vipStats.RequestedCount - vipStats.CompletedCount) * rules.UnitFloor;
                    vipPoints += contribution * weight;
                    vipUnits += vipStats.RequestedCount * weight;
                    vipRequested = checked(vipRequested + vipStats.RequestedCount);
                    vipCompleted = checked(vipCompleted + vipStats.CompletedCount);
                    extraPoints = contribution * (rules.VipWeight - 1);
                    extraUnits = vipStats.RequestedCount * (rules.VipWeight - 1);
                }
                weightedPoints += (points + extraPoints) * weight;
                totalWeight += (stats.RequestedCount + extraUnits) * weight;
                if (stats.RequestedCount > 0)
                    services.Add(extraUnits == 0 ? new ServiceRating(stats, points / stats.RequestedCount, weight) :
                        new ServiceRating(stats, points / stats.RequestedCount, weight,
                            (stats.RequestedCount - points + extraUnits - extraPoints) * weight));
            }
            if (!double.IsFinite(weightedPoints) || !double.IsFinite(totalWeight) ||
                !double.IsFinite(pointsWithoutModifier) || !double.IsFinite(weightWithoutModifier))
                throw new OverflowException("Rating weights exceed the supported range.");
            double satisfaction = Math.Max(rules.WaveFloor, Math.Min(1, weightedPoints / totalWeight));
            perfect &= completed > 0;
            if (perfect) satisfaction = 1;
            int stars = StarsFor(satisfaction, rules);
            VipRating vip = null;
            if (summary.VipGuestId != null)
            {
                double withoutModifier = Math.Max(rules.WaveFloor, Math.Min(1,
                    pointsWithoutModifier / weightWithoutModifier));
                double vipSatisfaction = Math.Min(1, vipPoints / vipUnits);
                bool successful = vipCompleted == vipRequested && vipSatisfaction >= rules.VipBonusMinimumSatisfaction;
                vip = new VipRating(summary.VipGuestId, vipRequested, vipCompleted, vipSatisfaction,
                    rules.VipWeight, withoutModifier, StarsFor(withoutModifier, rules),
                    rules.VipBonusMinimumSatisfaction, successful ? rules.VipBonusCoins : 0,
                    successful ? rules.VipBonusReputation : 0);
            }
            double multiplier = rules.RewardMultipliers[perfect ? 5 : stars - 1];
            double reward = Math.Floor((double)completed * rules.CoinsPerUnit * multiplier);
            if (double.IsInfinity(reward) || reward > int.MaxValue)
                throw new OverflowException("Coin reward exceeds the supported range.");
            services.Sort((a, b) => {
                int byImpact = b.LostSatisfactionPoints.CompareTo(a.LostSatisfactionPoints);
                return byImpact != 0 ? byImpact : StringComparer.Ordinal.Compare(a.Stats.ServiceId, b.Stats.ServiceId);
            });
            int totalCoins = checked((int)reward + (vip?.BonusCoins ?? 0));
            int totalReputation = checked(rules.CalculateReputation(stars, completed) + (vip?.BonusReputation ?? 0));
            return new WaveResult(summary.WaveId, requested, completed, satisfaction, stars, totalCoins, services,
                totalReputation, perfect: perfect, vip: vip);
        }

        static int StarsFor(double satisfaction, WaveRatingRules rules)
        {
            int stars = 1;
            foreach (double threshold in rules.StarThresholds)
                if (satisfaction >= threshold) stars++;
            return stars;
        }
    }
}
