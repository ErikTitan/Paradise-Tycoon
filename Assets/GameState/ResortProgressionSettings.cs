using UnityEngine;

namespace ParadiseTycoon.GameState
{
    [CreateAssetMenu(menuName = "Paradise Tycoon/Progression settings")]
    public sealed class ResortProgressionSettings : ScriptableObject
    {
        [Min(0)] public int startingCoins = 200;
        [Min(1)] public int poolReputationRequired = 30;
        [Min(1)] public int poolPrice = 600;
        [Min(0)] public float managerSpeedBonus = .2f;
        [Min(1)] public int bungalowPrice = 900;
        public bool prototypeUnlocks = true;
        public bool workerAllocationEnabled;
    }
}
