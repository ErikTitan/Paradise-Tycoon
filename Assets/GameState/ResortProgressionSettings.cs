using UnityEngine;

namespace ParadiseTycoon.GameState
{
    [System.Serializable]
    public sealed class EnergyRules
    {
        [Min(1)] public int cost = 20;
        [Min(1)] public float multiplier = 2;
        [Min(.1f)] public float duration = 15;
        [Min(1)] public int limit = 100;
        [Min(0)] public int waveReward = 5;

        public EnergyRules ValidatedCopy() => new EnergyRules {
            cost = Mathf.Max(1, cost),
            multiplier = float.IsFinite(multiplier) ? Mathf.Max(1, multiplier) : 2,
            duration = float.IsFinite(duration) ? Mathf.Max(.1f, duration) : 15,
            limit = Mathf.Max(1, limit), waveReward = Mathf.Max(0, waveReward)
        };
    }

    [CreateAssetMenu(menuName = "Paradise Tycoon/Progression settings")]
    public sealed class ResortProgressionSettings : ScriptableObject
    {
        [Min(0)] public int startingCoins = 200;
        public EnergyRules energy = new();
        [Min(1)] public int poolReputationRequired = 30;
        [Min(1)] public int poolPrice = 600;
        [Min(0)] public float managerSpeedBonus = .2f;
        [Min(1)] public int bungalowPrice = 900;
        public bool prototypeUnlocks = true;
        public bool workerAllocationEnabled;
    }
}
