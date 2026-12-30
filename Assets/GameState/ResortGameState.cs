using System;
using System.Collections.Generic;
using System.IO;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Guests;
using UnityEngine;

namespace ParadiseTycoon.GameState
{
    [Serializable]
    public sealed class ResortEconomySettings
    {
        internal const int DefaultPoolReputationThreshold = 5;
        internal const int DefaultPoolPurchaseCost = 2000;

        [Min(0)] public int startingEnergy = 80;
        [Min(1)] public int maxEnergy = 100;
        [Min(0)] public int startingGems;
        [Min(0)] public int baseValuePerBuilding = 1000;
        [Min(1)] public int poolReputationThreshold = DefaultPoolReputationThreshold;
        [Min(1)] public int poolPurchaseCost = DefaultPoolPurchaseCost;
    }

    /// <summary>Scene-owned game state. Call its operations on the Unity main thread.</summary>
    public sealed class ResortGameState : IBuildingUpgradeState
    {
        public const string SaveFileName = "resort-game-state.json";
        const string LegacyFileName = "building-upgrades-v1.json";
        const int CurrentVersion = 3;

        [Serializable]
        struct SavedBuilding
        {
            public string id;
            public int level;
        }

        [Serializable]
        sealed class Snapshot
        {
            public int version, coins = -1, energy = -1, maxEnergy = -1, gems = -1;
            public int reputation;
            public string energyRewardWaveId;
            public int energyReward;
            public float managerSpeedBonus = -1;
            public bool firstPoolWavePending;
            public bool firstBungalowWavePending;
            // Exactly one built service is vacant. New services therefore start staffed.
            public string vacantService;
            public SavedBuilding[] buildings;
            public string[] completedWaveIds;
            public ActiveWaveSave activeWave;

            // Each operation replaces the arrays it changes before publishing the copy.
            public Snapshot Copy() => (Snapshot)MemberwiseClone();
        }

        readonly string path;
        readonly Dictionary<string, ResortBuilding> catalog = new(StringComparer.Ordinal);
        readonly Snapshot initial;
        readonly int baseBuildingValue;
        Snapshot current;
        bool unreadableSave;
        bool externalWaveActive;

        public event Action Changed;
        public int Coins => current.coins;
        public EnergyRules EnergySettings { get; }
        public int GrantedEnergy(string waveId) => current.energyRewardWaveId == waveId ? current.energyReward : 0;
        public int Energy => current.energy;
        public int MaxEnergy => current.maxEnergy;
        public int Gems => current.gems;
        public int Reputation => current.reputation;
        public float ManagerSpeedMultiplier => 1f + current.managerSpeedBonus;
        public bool FirstPoolWavePending => current.firstPoolWavePending;
        public bool FirstBungalowWavePending => current.firstBungalowWavePending;
        public int PoolReputationThreshold { get; }
        public int PoolReputationMissing => Math.Max(0, PoolReputationThreshold - Reputation);
        public int PoolPurchaseCost { get; }
        public int BungalowPurchaseCost { get; }
        public bool PrototypeUnlocks { get; }
        public bool WorkerAllocationEnabled { get; }
        public const int PoolWave = 3, BungalowWave = 6;
        public bool PoolUnlocked => PrototypeUnlocks ? CompletedWaves >= PoolWave : PoolReputationMissing == 0;
        public bool BungalowUnlocked => CompletedWaves >= BungalowWave;
        public int CompletedWaves => current.completedWaveIds.Length;
        public string ActiveWaveId { get; private set; }
        internal ActiveWaveSave? SavedWave => current.activeWave.waveNumber > 0 ? current.activeWave : null;
        /// <summary>The sudden rush already joined the wave in progress (SCRUM-227).</summary>
        public bool RushDone => current.activeWave.waveNumber > 0 && current.activeWave.rushDone;
        public bool IsWaveActive => ActiveWaveId != null || SavedWave.HasValue || externalWaveActive;
        public string SaveError { get; private set; }

        public long ResortValue
        {
            get
            {
                long value = 0;
                foreach (var entry in current.buildings)
                {
                    if (entry.level == 0) continue;
                    value += baseBuildingValue;
                    var building = catalog[entry.id];
                    for (int level = 2; level <= entry.level; level++)
                        value += building.GetLevel(level).Cost;
                }
                return value;
            }
        }

        public ResortGameState(string directory, ResortBuilding[] buildings, int startingCoins,
            ResortEconomySettings settings, ResortProgressionSettings progression = null,
            bool prototypeUnlocks = false, bool workerAllocationEnabled = false)
        {
            PrototypeUnlocks = prototypeUnlocks;
            WorkerAllocationEnabled = workerAllocationEnabled;
            BungalowPurchaseCost = progression != null ? Math.Max(1, progression.bungalowPrice) : 900;
            path = Path.Combine(directory, SaveFileName);
            baseBuildingValue = Math.Max(0, settings.baseValuePerBuilding);
            PoolReputationThreshold = settings.poolReputationThreshold > 0
                ? settings.poolReputationThreshold : ResortEconomySettings.DefaultPoolReputationThreshold;
            PoolPurchaseCost = settings.poolPurchaseCost > 0
                ? settings.poolPurchaseCost : ResortEconomySettings.DefaultPoolPurchaseCost;
            if (progression != null)
            {
                PoolReputationThreshold = Math.Max(1, progression.poolReputationRequired);
                PoolPurchaseCost = Math.Max(1, progression.poolPrice);
            }
            EnergySettings = (progression != null ? progression.energy : new EnergyRules { limit = settings.maxEnergy })?.ValidatedCopy()
                ?? new EnergyRules();
            // The build document's energy has no upper limit (SCRUM-241).
            int maximumEnergy = EnergySettings.Unlimited ? int.MaxValue : EnergySettings.limit;
            float managerBonus = progression != null ? progression.managerSpeedBonus : 0f;
            initial = new Snapshot
            {
                version = CurrentVersion,
                coins = Math.Max(0, startingCoins),
                energy = Mathf.Clamp(settings.startingEnergy, 0, maximumEnergy),
                maxEnergy = maximumEnergy,
                gems = Math.Max(0, settings.startingGems),
                managerSpeedBonus = float.IsFinite(managerBonus) ? Math.Max(0, managerBonus) : 0f,
                buildings = Array.ConvertAll(buildings, building =>
                {
                    catalog.Add(building.BuildingId, building);
                    return new SavedBuilding { id = building.BuildingId, level = building.InitialLevel };
                }),
                completedWaveIds = Array.Empty<string>()
            };
            if (WorkerAllocationEnabled) EnsureVacancy(initial);
            current = initial;

            try
            {
                var legacyPath = Path.Combine(directory, LegacyFileName);
                if (!File.Exists(path) && !File.Exists(legacyPath))
                {
                    TrySaveBetweenWaves();
                    return;
                }
                bool legacy = !File.Exists(path);
                var saved = new Snapshot();
                JsonUtility.FromJsonOverwrite(File.ReadAllText(legacy ? legacyPath : path), saved);
                if (legacy && saved.version == 1)
                {
                    saved.version = 2;
                    saved.energy = initial.energy;
                    saved.maxEnergy = initial.maxEnergy;
                    saved.gems = initial.gems;
                    saved.completedWaveIds = Array.Empty<string>();
                }
                if (saved.version == 2)
                {
                    saved.version = CurrentVersion;
                    saved.activeWave = default;
                }
                // Saves created before the manager use the starting bonus for this resort.
                if (saved.managerSpeedBonus == -1) saved.managerSpeedBonus = initial.managerSpeedBonus;
                // SCRUM-241: when the rules have no energy limit, an older save's limit is lifted too. Buildings saved
                // at a level that no longer exists (the old fourth level) load at the highest level instead of making
                // the save unreadable.
                if (EnergySettings.Unlimited && saved.maxEnergy >= 1) saved.maxEnergy = initial.maxEnergy;
                if (saved.buildings != null)
                    for (int i = 0; i < saved.buildings.Length; i++)
                        if (saved.buildings[i].id != null && catalog.TryGetValue(saved.buildings[i].id, out var known))
                            saved.buildings[i].level = Math.Min(saved.buildings[i].level, known.MaxLevel);
                Validate(saved);
                if (WorkerAllocationEnabled) EnsureVacancy(saved);
                current = saved;
                if (legacy) TrySaveBetweenWaves();
            }
            catch (Exception error) when (IsStorageError(error) || error is ArgumentException || error is InvalidDataException)
            {
                unreadableSave = true;
                ReportError(error);
            }
        }

        static void EnsureVacancy(Snapshot snapshot)
        {
            if (Array.Exists(snapshot.buildings, b => b.level > 0 && b.id == snapshot.vacantService)) return;
            snapshot.vacantService = Array.Exists(snapshot.buildings, b => b.level > 0 && b.id == "beach_bar")
                ? "beach_bar" : Array.Find(snapshot.buildings, b => b.level > 0).id;
        }

        public bool HasWorker(string id) => WorkerAllocationEnabled && id != current.vacantService &&
            GetBuildingLevel(id, 0) > 0;

        internal float StaffedServiceSpeed(string id) =>
            ManagerSpeedMultiplier * (!WorkerAllocationEnabled || HasWorker(id) ? 1f : .33f);

        internal bool TryMoveWorker(string from, string to, GuestProgress[] progress, ServiceQueueTime[] queueTimes)
        {
            if (!HasWorker(from) || to != current.vacantService || GetBuildingLevel(to, 0) == 0) return false;
            var next = current.Copy();
            next.vacantService = from;
            if (SavedWave.HasValue && ActiveWaveId != null)
            {
                if (progress == null || progress.Length != next.activeWave.passengers.Length) return false;
                next.activeWave.arrivalProgress = 1;
                next.activeWave.guests = progress;
                next.activeWave.queueTimes = queueTimes;
            }
            return Commit(next);
        }

        void Validate(Snapshot saved)
        {
            if (saved.version != CurrentVersion || saved.coins < 0 || saved.gems < 0 || saved.reputation < 0 ||
                !float.IsFinite(saved.managerSpeedBonus) || saved.managerSpeedBonus < 0 ||
                saved.energy < 0 || saved.maxEnergy < 1 || saved.energy > saved.maxEnergy ||
                saved.buildings == null || saved.buildings.Length != catalog.Count || saved.completedWaveIds == null)
                throw new InvalidDataException("Invalid or unsupported resort save.");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in saved.buildings)
                if (string.IsNullOrWhiteSpace(entry.id) || !catalog.TryGetValue(entry.id, out var building) ||
                    !ids.Add(entry.id) || entry.level < building.InitialLevel || entry.level > building.MaxLevel)
                    throw new InvalidDataException("Invalid saved building: " + entry.id);
            ids.Clear();
            foreach (string id in saved.completedWaveIds)
                if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                    throw new InvalidDataException("Invalid completed wave ID.");
            if (saved.activeWave.waveNumber != 0 && !IsValidActiveWave(saved.activeWave, saved.completedWaveIds))
                throw new InvalidDataException("Invalid active wave.");
        }

        bool IsValidActiveWave(ActiveWaveSave wave, string[] completedIds)
        {
            if (wave.waveNumber < 1 || string.IsNullOrWhiteSpace(wave.waveId) ||
                Array.IndexOf(completedIds, wave.waveId) >= 0 || wave.passengers == null || wave.passengers.Length == 0 ||
                !float.IsFinite(wave.arrivalProgress) || wave.arrivalProgress < 0 || wave.arrivalProgress > 1)
                return false;
            if (wave.guests != null && wave.guests.Length > 0 &&
                (wave.guests.Length != wave.passengers.Length || wave.arrivalProgress != 1)) return false;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (wave.queueTimes != null)
            {
                foreach (var time in wave.queueTimes)
                    if (string.IsNullOrEmpty(time.buildingId) || !catalog.ContainsKey(time.buildingId) ||
                        !ids.Add(time.buildingId) || !float.IsFinite(time.seconds) || time.seconds < 0) return false;
                ids.Clear();
            }
            if (wave.boosts != null)
            {
                foreach (var boost in wave.boosts)
                    if (string.IsNullOrEmpty(boost.buildingId) || !catalog.ContainsKey(boost.buildingId) ||
                        !ids.Add(boost.buildingId) || !float.IsFinite(boost.secondsLeft) ||
                        boost.secondsLeft < 0 || boost.secondsLeft > EnergySettings.duration) return false;
                ids.Clear();
            }
            // SCRUM-217: a ship carries at most one VIP; saves made before VIPs have none.
            int vips = 0;
            foreach (var passenger in wave.passengers)
            {
                if (passenger == null || string.IsNullOrWhiteSpace(passenger.guestId) || !ids.Add(passenger.guestId) ||
                    passenger.serviceIds == null || passenger.serviceIds.Length == 0) return false;
                if (!string.IsNullOrEmpty(passenger.vipType) && (string.IsNullOrWhiteSpace(passenger.vipType) || ++vips > 1))
                    return false;
                foreach (string serviceId in passenger.serviceIds)
                    if (string.IsNullOrEmpty(serviceId) || !catalog.ContainsKey(serviceId)) return false;
            }
            return true;
        }

        public int GetBuildingLevel(string buildingId, int initialLevel)
        {
            int index = Array.FindIndex(current.buildings, entry => entry.id == buildingId);
            return index >= 0 ? current.buildings[index].level : initialLevel;
        }

        public bool TryPurchaseUpgrade(string buildingId, int expectedLevel, int cost)
        {
            if (IsWaveActive || string.IsNullOrEmpty(buildingId) || !catalog.TryGetValue(buildingId, out var building) ||
                expectedLevel < 1 || expectedLevel >= building.MaxLevel || cost <= 0 || Coins < cost ||
                building.GetLevel(expectedLevel + 1).Cost != cost) return false;
            return PurchaseLevel(buildingId, expectedLevel, cost);
        }

        public bool TryPurchasePool() =>
            PoolUnlocked && TryPurchaseBuilding(ResortBuilding.PoolId, PoolPurchaseCost,
                PrototypeUnlocks ? 0 : PoolReputationThreshold);

        public bool TryPurchaseBungalow() =>
            BungalowUnlocked && TryPurchaseBuilding(ResortBuilding.BungalowId, BungalowPurchaseCost, 0);

        bool PurchaseLevel(string buildingId, int expectedLevel, int cost)
        {
            int index = Array.FindIndex(current.buildings, entry => entry.id == buildingId);
            if (index < 0 || current.buildings[index].level != expectedLevel) return false;
            return CommitPurchase(index, cost);
        }

        /// <summary>Persists ownership and the debit using the purchase price and threshold from the economy rules.</summary>
        public bool TryPurchaseBuilding(string buildingId, int cost, int requiredReputation)
        {
            if (PrototypeUnlocks && buildingId == ResortBuilding.BungalowId && (!BungalowUnlocked || cost != BungalowPurchaseCost)) return false;
            if (PrototypeUnlocks && buildingId == ResortBuilding.PoolId && (!PoolUnlocked || cost != PoolPurchaseCost)) return false;
            if (IsWaveActive || cost <= 0 || Coins < cost || requiredReputation < 0 || Reputation < requiredReputation ||
                string.IsNullOrEmpty(buildingId) || !catalog.TryGetValue(buildingId, out var building) ||
                building.MaxLevel == 0) return false;

            int index = Array.FindIndex(current.buildings, entry => entry.id == buildingId);
            return index >= 0 && current.buildings[index].level == 0 && CommitPurchase(index, cost);
        }

        bool CommitPurchase(int index, int cost)
        {
            var next = current.Copy();
            next.coins -= cost;
            next.buildings = (SavedBuilding[])current.buildings.Clone();
            next.buildings[index].level++;
            EnsureVacancy(next);
            if (next.buildings[index].level == 1)
            {
                if (next.buildings[index].id == ResortBuilding.PoolId) next.firstPoolWavePending = true;
                if (next.buildings[index].id == ResortBuilding.BungalowId) next.firstBungalowWavePending = true;
            }
            return Commit(next);
        }

        public bool HasCompletedWave(string waveId) => Array.IndexOf(current.completedWaveIds, waveId) >= 0;

        public bool TryBeginWave(string waveId)
        {
            if (unreadableSave || ActiveWaveId != null || string.IsNullOrWhiteSpace(waveId) || HasCompletedWave(waveId) ||
                (SavedWave is ActiveWaveSave saved && saved.waveId != waveId))
                return false;
            // At docking, the guest wave takes over the ship's arrival lock until settlement.
            ActiveWaveId = waveId;
            externalWaveActive = false;
            Changed?.Invoke();
            return true;
        }

        /// <summary>Persists the payout and its stable wave ID in one checkpoint. A failed write can be retried.</summary>
        public bool TryCompleteWave(string waveId, int rewardCoins, int rewardReputation = 0, int rewardEnergy = 0)
        {
            if (ActiveWaveId == null || waveId != ActiveWaveId || rewardCoins < 0 || rewardCoins > int.MaxValue - Coins ||
                rewardReputation < 0 || rewardReputation > int.MaxValue - Reputation || rewardEnergy < 0)
                return false;
            var next = current.Copy();
            next.coins += rewardCoins;
            next.reputation += rewardReputation;
            next.energyReward = Math.Min(rewardEnergy, MaxEnergy - Energy);
            next.energyRewardWaveId = waveId;
            next.energy += next.energyReward;
            next.activeWave = default;
            Array.Resize(ref next.completedWaveIds, CompletedWaves + 1);
            next.completedWaveIds[CompletedWaves] = waveId;
            return Commit(next, finishWave: true);
        }

        /// <summary>
        /// SCRUM-241: a simulated rewarded video for a player who has too little energy for a boost. It is offered only
        /// below the boost cost, so it cannot be repeated for an endless supply.
        /// </summary>
        public bool TryGrantVideoEnergy()
        {
            if (Energy >= EnergySettings.cost || EnergySettings.videoReward > MaxEnergy - Energy) return false;
            var next = current.Copy();
            next.energy += EnergySettings.videoReward;
            return Commit(next);
        }

        internal ServiceBoost? GetBoost(string buildingId)
        {
            if (current.activeWave.boosts != null)
                foreach (var boost in current.activeWave.boosts)
                    if (boost.buildingId == buildingId) return boost;
            return null;
        }

        internal bool TryBoost(string waveId, string buildingId, GuestProgress[] guests, ServiceQueueTime[] queueTimes)
        {
            if (waveId == null || waveId != ActiveWaveId || current.activeWave.waveId != waveId ||
                Energy < EnergySettings.cost || GetBuildingLevel(buildingId, 0) <= 0 ||
                GetBoost(buildingId).HasValue || guests == null || guests.Length == 0) return false;

            // Checkpoint the debit, effect and current guest positions together, even on an abrupt exit.
            var next = current.Copy();
            next.energy -= EnergySettings.cost;
            next.activeWave.arrivalProgress = 1;
            next.activeWave.guests = guests;
            next.activeWave.queueTimes = queueTimes;
            int count = next.activeWave.boosts?.Length ?? 0;
            Array.Resize(ref next.activeWave.boosts, count + 1);
            next.activeWave.boosts[count] = new ServiceBoost { buildingId = buildingId, secondsLeft = EnergySettings.duration };
            return IsValidActiveWave(next.activeWave, next.completedWaveIds) && Commit(next);
        }

        /// <summary>
        /// SCRUM-227: adds the rush guests to the wave in progress. The new passengers, every guest's position and the
        /// rush flag are saved together, so a restart keeps the extra guests and never starts a second rush.
        /// </summary>
        internal bool TryAddRushGuests(string waveId, AcceptedGuest[] extra, GuestProgress[] guests, ServiceQueueTime[] queueTimes)
        {
            var wave = current.activeWave;
            if (waveId == null || waveId != ActiveWaveId || wave.waveId != waveId || wave.rushDone ||
                extra == null || extra.Length == 0 || guests == null || wave.passengers == null ||
                guests.Length != wave.passengers.Length + extra.Length) return false;

            var next = current.Copy();
            var passengers = new AcceptedGuest[wave.passengers.Length + extra.Length];
            wave.passengers.CopyTo(passengers, 0);
            extra.CopyTo(passengers, wave.passengers.Length);
            next.activeWave.passengers = passengers;
            next.activeWave.arrivalProgress = 1;
            next.activeWave.guests = guests;
            next.activeWave.queueTimes = queueTimes;
            next.activeWave.rushDone = true;
            return IsValidActiveWave(next.activeWave, next.completedWaveIds) && Commit(next);
        }

        internal void AdvanceBoosts(float seconds)
        {
            // ShipWaveController saves this clock alongside guest progress on pause/quit.
            var boosts = current.activeWave.boosts;
            if (boosts == null) return;
            for (int i = 0; i < boosts.Length; i++)
                boosts[i].secondsLeft = Mathf.Max(0, boosts[i].secondsLeft - seconds);
        }

        internal bool TrySaveActiveWave(ActiveWaveSave wave)
        {
            if (!IsValidActiveWave(wave, current.completedWaveIds) ||
                (ActiveWaveId != null && ActiveWaveId != wave.waveId) ||
                (SavedWave is ActiveWaveSave saved && saved.waveId != wave.waveId)) return false;

            var next = current.Copy();
            next.activeWave = wave;
            // A purchase may be deferred, or both buildings may be bought between the same two ships.
            if (next.firstPoolWavePending && RequestsService(wave, ResortBuilding.PoolId))
                next.firstPoolWavePending = false;
            if (next.firstBungalowWavePending && RequestsService(wave, ResortBuilding.BungalowId))
                next.firstBungalowWavePending = false;
            return Commit(next, notify: !IsWaveActive);
        }

        static bool RequestsService(ActiveWaveSave wave, string buildingId) =>
            Array.Exists(wave.passengers, passenger => Array.IndexOf(passenger.serviceIds, buildingId) >= 0);

        // Compatibility for a wave owner that only toggles the original upgrade lock.
        internal void SetExternalWaveActive(bool active)
        {
            if (externalWaveActive == active) return;
            externalWaveActive = active;
            Changed?.Invoke();
        }

        public bool TryNewGame() => !IsWaveActive && Commit(initial);
        public bool TrySaveBetweenWaves() => !IsWaveActive && Commit(current, notify: false);

        bool Commit(Snapshot next, bool finishWave = false, bool notify = true)
        {
            if (unreadableSave) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string pending = path + ".tmp";
                File.WriteAllText(pending, JsonUtility.ToJson(next));
                if (File.Exists(path)) File.Replace(pending, path, null);
                else File.Move(pending, path);
            }
            catch (Exception error) when (IsStorageError(error))
            {
                ReportError(error);
                return false;
            }
            current = next;
            if (finishWave) ActiveWaveId = null;
            SaveError = null;
            if (notify) Changed?.Invoke();
            return true;
        }

        static bool IsStorageError(Exception error) => error is IOException || error is UnauthorizedAccessException;

        void ReportError(Exception error)
        {
            if (SaveError != error.Message) Debug.LogWarning("Could not read or write resort progress: " + error.Message);
            SaveError = error.Message;
        }
    }
}
