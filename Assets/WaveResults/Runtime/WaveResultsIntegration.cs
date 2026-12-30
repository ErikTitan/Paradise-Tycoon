using System;
using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Ship;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ParadiseTycoon.WaveResults
{
    public sealed class WaveResultsIntegration : MonoBehaviour
    {
        GuestServiceController guests;
        ResortGameState state;
        WaveResultsController results;
        WaveRatingRules rules;
        WaveResult calculatedResult;
        Func<string, IReadOnlyList<GuestRequestResult>, int> rewardCalculator;
        Func<string, IReadOnlyList<GuestRequestResult>, int> reputationCalculator;
        Func<string, IReadOnlyList<GuestRequestResult>, int> energyCalculator;
        Dictionary<string, string> names;
        ShipWaveController ship;
        WaveResultsSettings settings;
        Func<string, IReadOnlyList<GuestRequestResult>, AudioClip> completionSound;
        /// <summary>Returns the accepted VIP guest ID for a wave, or null for a regular ship. No guest is selected here.</summary>
        public Func<string, string> VipGuestIdForWave { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInScene(SceneManager.GetActiveScene());
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInScene(scene);

        static void InstallInScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            var roots = scene.GetRootGameObjects();
            var sources = roots.SelectMany(root => root.GetComponentsInChildren<GuestServiceController>(true)).ToArray();
            var upgrades = roots.SelectMany(root => root.GetComponentsInChildren<BuildingUpgradeController>(true)).ToArray();
            if (sources.Length == 0) return;
            if (sources.Length != 1 || upgrades.Length != 1)
            {
                Debug.LogError("Wave results require one guest service and one shared resort state in the scene.");
                return;
            }
            if (sources[0].GetComponent<WaveResultsIntegration>() != null) return;
            sources[0].gameObject.AddComponent<WaveResultsIntegration>();
        }

        void Start()
        {
            var roots = gameObject.scene.GetRootGameObjects();
            var upgrades = roots.SelectMany(root => root.GetComponentsInChildren<BuildingUpgradeController>(true)).Single();
            Initialize(GetComponent<GuestServiceController>(), upgrades, roots);
        }

        void Initialize(GuestServiceController source, BuildingUpgradeController upgrades, GameObject[] roots)
        {
            guests = source;
            state = upgrades.GameState;
            if (state == null || guests.CalculateWaveReward != null || guests.CalculateWaveReputation != null ||
                guests.CalculateWaveEnergy != null)
            {
                Debug.LogError("Wave results could not connect to the shared state or reward calculator.", this);
                enabled = false;
                return;
            }
            names = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true))
                .Where(building => building != null && !string.IsNullOrEmpty(building.BuildingId))
                .GroupBy(building => building.BuildingId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().ServiceName, StringComparer.Ordinal);
            settings = Resources.Load<WaveResultsSettings>("WaveResultsSettings");
            rules = settings != null ? settings.rating : new WaveRatingRules();
            rules.Validate();
            ship = roots.SelectMany(root => root.GetComponentsInChildren<ShipWaveController>(true)).FirstOrDefault();
            results = gameObject.AddComponent<WaveResultsController>();
            results.Bind(guests, new SettledRewardStore(state), ReturnToIsland, DisplayName, rules, ProgressText, upgrades,
                ResolveVipGuestId);
            rewardCalculator = CalculateReward;
            guests.CalculateWaveReward = rewardCalculator;
            reputationCalculator = (id, requests) => EvaluateOnce(id, requests).Reputation;
            guests.CalculateWaveReputation = reputationCalculator;
            energyCalculator = (id, requests) =>
            {
                var result = EvaluateOnce(id, requests);
                return state.EnergySettings.RewardFor(result.Stars, result.IsPerfect);
            };
            guests.CalculateWaveEnergy = energyCalculator;

            if (ship != null && ship.CompletionSound == null)
            {
                completionSound = SelectCompletionSound;
                ship.CompletionSound = completionSound;
            }
        }

        string ResolveVipGuestId(string waveId) => VipGuestIdForWave != null
            ? VipGuestIdForWave(waveId)
            : VipGuestIdFromOffer(waveId, ship != null ? ship.CurrentOffer : null);

        internal static string VipGuestIdFromOffer(string waveId, ShipOffer offer) =>
            offer != null && offer.WaveId == waveId ? offer.Vip?.GuestId : null;

        string DisplayName(string id) => names.TryGetValue(id, out var name) ? name : id;

        int CalculateReward(string waveId, IReadOnlyList<GuestRequestResult> requests)
        {
            var result = EvaluateOnce(waveId, requests);
            if (ship != null) ship.SetResultPending(true);
            return result.Coins;
        }

        WaveResult EvaluateOnce(string waveId, IReadOnlyList<GuestRequestResult> requests)
        {
            if (calculatedResult == null || calculatedResult.WaveId != waveId)
                calculatedResult = WaveRatingCalculator.Evaluate(
                    GuestWaveSummaryAdapter.Create(waveId, requests, DisplayName, guests.GetQueueSeconds,
                        ResolveVipGuestId(waveId)), rules);
            return calculatedResult;
        }

        string ProgressText()
        {
            if (state.PrototypeUnlocks) return "";
            if (state.GetBuildingLevel("pool", 0) > 0)
                return "Celková reputácia: " + state.Reputation;
            return state.PoolReputationMissing == 0
                ? "Reputácia: " + state.Reputation + "    Bazén odomknutý    Cena: " + state.PoolPurchaseCost + " mincí"
                : "Reputácia k bazénu: " + state.Reputation + " / " + state.PoolReputationThreshold;
        }

        void ReturnToIsland()
        {
            if (ship != null) ship.SetResultPending(false);
        }

        AudioClip SelectCompletionSound(string waveId, IReadOnlyList<GuestRequestResult> requests)
        {
            var result = EvaluateOnce(waveId, requests);
            return result.Stars >= 4 && settings != null ? settings.successfulWave : null;
        }

        void OnDestroy()
        {
            if (guests != null && guests.CalculateWaveReward == rewardCalculator) guests.CalculateWaveReward = null;
            if (guests != null && guests.CalculateWaveReputation == reputationCalculator) guests.CalculateWaveReputation = null;
            if (guests != null && guests.CalculateWaveEnergy == energyCalculator) guests.CalculateWaveEnergy = null;
            if (ship != null && ship.CompletionSound == completionSound) ship.CompletionSound = null;
        }

        sealed class SettledRewardStore : IWaveRewardStore
        {
            readonly ResortGameState state;
            public SettledRewardStore(ResortGameState state) => this.state = state;
            public WaveResult ApplyRewardOnce(WaveResult result)
            {
                if (!state.HasCompletedWave(result.WaveId))
                    throw new InvalidOperationException("Wave reward has not been saved by the shared state.");
                return result.WithEnergy(state.GrantedEnergy(result.WaveId));
            }
        }
    }
}
