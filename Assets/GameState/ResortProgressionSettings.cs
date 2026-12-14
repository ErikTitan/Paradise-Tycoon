using UnityEngine;

namespace ParadiseTycoon.GameState
{
    [System.Serializable]
    public sealed class EnergyRules
    {
        [Min(1)] public int cost = 3;
        [Min(1)] public float multiplier = 2;
        [Min(.1f)] public float duration = 15;
        [Tooltip("Most energy the player can hold; 0 = no limit (build document).")]
        [Min(0)] public int limit;
        [Tooltip("Energy for a wave when no rating is available.")]
        [Min(0)] public int waveReward = 5;
        [Tooltip("Energy for a finished wave by rating: 1★, 2★, 3★, 4★, 5★, Perfect (SCRUM-241).")]
        public int[] rewardByRating = { 0, 1, 2, 3, 5, 5 };
        [Tooltip("Energy for watching a (simulated) video when the player has too little for a boost.")]
        [Min(1)] public int videoReward = 3;

        public bool Unlimited => limit <= 0;

        /// <summary>Energy earned for a finished wave with this rating.</summary>
        public int RewardFor(int stars, bool perfect)
        {
            int tier = perfect ? 6 : stars;
            return rewardByRating != null && rewardByRating.Length == 6 && tier >= 1 && tier <= 6
                ? Mathf.Max(0, rewardByRating[tier - 1]) : waveReward;
        }

        public EnergyRules ValidatedCopy() => new EnergyRules {
            cost = Mathf.Max(1, cost),
            multiplier = float.IsFinite(multiplier) ? Mathf.Max(1, multiplier) : 2,
            duration = float.IsFinite(duration) ? Mathf.Max(.1f, duration) : 15,
            limit = Mathf.Max(0, limit), waveReward = Mathf.Max(0, waveReward),
            rewardByRating = rewardByRating is { Length: 6 } ? (int[])rewardByRating.Clone() : new[] { 0, 1, 2, 3, 5, 5 },
            videoReward = Mathf.Max(1, videoReward)
        };
    }

    [CreateAssetMenu(menuName = "Paradise Tycoon/Progression settings")]
    public sealed class ResortProgressionSettings : ScriptableObject
    {
        [Min(0)] public int startingCoins = 200;
        public EnergyRules energy = new();
        [Min(1)] public int poolReputationRequired = 30;
        [Min(1)] public int poolPrice = 1200;
        [Min(0)] public float managerSpeedBonus = .2f;
        [Min(1)] public int bungalowPrice = 2500;
        public bool prototypeUnlocks = true;
        public bool workerAllocationEnabled;
    }
}
