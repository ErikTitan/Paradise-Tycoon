using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Hud;
using ParadiseTycoon.WaveResults;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ParadiseTycoon.GameState.Editor
{
    public sealed class ResortGameStateTests
    {
        Scene scene;
        string directory;
        ResortBuilding[] buildings;
        ResortHud hud;
        string SavePath => Path.Combine(directory, ResortGameState.SaveFileName);

        [SetUp]
        public void OpenIsolatedMainScene()
        {
            directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Main.unity");
            var roots = scene.GetRootGameObjects();
            buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
            hud = roots.SelectMany(root => root.GetComponentsInChildren<ResortHud>(true)).Single();
        }

        [TearDown]
        public void CloseIsolatedMainScene()
        {
            if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            Directory.Delete(directory, true);
        }

        ResortGameState Open(int coins = 10000) => new(directory, buildings, coins, new ResortEconomySettings());

        void CheckHud(int coins, int value)
        {
            var culture = CultureInfo.GetCultureInfo("sk-SK");
            Assert.That(hud.CoinsText, Is.EqualTo(coins.ToString("N0", culture)));
            Assert.That(hud.EnergyText, Is.EqualTo("80 / 100"));
            Assert.That(hud.ResortText, Is.EqualTo(value.ToString("N0", culture)));
        }

        [Test]
        public void VipBonusIsAtomicAndNotRepeatedAfterReloadOrResultReopening()
        {
            var vip = new ServiceWaveStats("hotel", "Hotel", 1, 1, 0);
            var summary = new WaveSummary("vip-persisted", new[] { vip }, "vip", new[] { vip });
            var rules = new WaveRatingRules { VipBonusCoins = 80, VipBonusReputation = 2 };
            var result = WaveRatingCalculator.Evaluate(summary, rules);
            var state = Open(1000);
            string previousSave = File.ReadAllText(SavePath);
            Assert.That(state.TryBeginWave(result.WaveId), Is.True);
            var blocker = Directory.CreateDirectory(SavePath + ".tmp");
            try
            {
                Assert.That(state.TryCompleteWave(result.WaveId, result.Coins, result.Reputation), Is.False);
                Assert.That(state.Coins, Is.EqualTo(1000));
                Assert.That(state.Reputation, Is.Zero);
                Assert.That(state.HasCompletedWave(result.WaveId), Is.False);
                Assert.That(File.ReadAllText(SavePath), Is.EqualTo(previousSave));
            }
            finally { blocker.Delete(); }
            Assert.That(state.TryCompleteWave(result.WaveId, result.Coins, result.Reputation), Is.True);
            var restored = Open();
            Assert.That(restored.Coins, Is.EqualTo(1000 + result.Coins));
            Assert.That(restored.Reputation, Is.EqualTo(result.Reputation));
            Assert.That(restored.CompletedWaves, Is.EqualTo(1));
            Assert.That(restored.TryBeginWave(result.WaveId), Is.False);
            Assert.That(restored.TryCompleteWave(result.WaveId, result.Coins, result.Reputation), Is.False);
            var storeType = typeof(WaveResultsIntegration).GetNestedType("SettledRewardStore",
                System.Reflection.BindingFlags.NonPublic);
            var store = (IWaveRewardStore)Activator.CreateInstance(storeType, new object[] { restored });
            string settledSave = File.ReadAllText(SavePath);
            var flow = new WaveResultsFlow(rules, store, new VipResultView(), () => { });
            Assert.That(flow.CompleteWave(summary).Vip.BonusCoins, Is.EqualTo(80));
            flow.CompleteWave(summary);
            flow.ReturnToIsland();
            flow.CompleteWave(summary);
            Assert.That(restored.Coins, Is.EqualTo(1000 + result.Coins));
            Assert.That(restored.Reputation, Is.EqualTo(result.Reputation));
            Assert.That(File.ReadAllText(SavePath), Is.EqualTo(settledSave));
        }

        sealed class VipResultView : IWaveResultsView
        {
            public void Show(WaveResult result) { }
            public void Hide() { }
        }

        [Test]
        public void PrototypeBungalowRequiresSixWavesAndFullPrice()
        {
            var state = new ResortGameState(directory, buildings, 899, new ResortEconomySettings(),
                prototypeUnlocks: true, workerAllocationEnabled: true);
            for (int wave = 1; wave <= 6; wave++)
            {
                Assert.That(state.BungalowUnlocked, Is.False);
                Assert.That(state.TryBeginWave("test-" + wave), Is.True);
                Assert.That(state.TryCompleteWave("test-" + wave, 0), Is.True);
                Assert.That(state.PoolUnlocked, Is.EqualTo(wave >= 3));
            }
            Assert.That(state.BungalowUnlocked, Is.True);
            Assert.That(state.TryPurchaseBungalow(), Is.False);
            Assert.That(state.Coins, Is.EqualTo(899));
            Assert.That(state.HasWorker("bungalow"), Is.False);
            Assert.That(state.TryBeginWave("funds"), Is.True);
            Assert.That(state.TryCompleteWave("funds", 1), Is.True);
            Assert.That(state.TryPurchaseBungalow(), Is.True);
            Assert.That(state.Coins, Is.Zero);
            Assert.That(state.HasWorker("bungalow"), Is.True);
            Assert.That(state.HasWorker("beach_bar"), Is.False);
        }

        [Test]
        public void MainLayoutPurchaseRewardReloadAndNewGame()
        {
            var state = Open();
            hud.BindState(state);
            Assert.That(buildings.Select(b => b.BuildingId), Is.EquivalentTo(
                new[] { "hotel", "restaurant", "beach_bar", "pool", "bungalow", "spa" }));
            foreach (string id in new[] { "hotel", "restaurant", "beach_bar" })
                Assert.That(state.GetBuildingLevel(id, -1), Is.EqualTo(1));
            foreach (string id in new[] { "pool", "bungalow", "spa" })
                Assert.That(state.GetBuildingLevel(id, -1), Is.Zero);
            Assert.That(state.Gems, Is.Zero);
            CheckHud(10000, 3000);

            Assert.That(state.TryPurchaseUpgrade("hotel", 1, 500), Is.True);
            CheckHud(9500, 3500);
            Assert.That(state.TryBeginWave("boat-1"), Is.True);
            Assert.That(state.TryPurchaseUpgrade("restaurant", 1, 500), Is.False);
            Assert.That(state.TrySaveBetweenWaves(), Is.False);
            Assert.That(state.TryCompleteWave("wrong-boat", 100), Is.False);
            Assert.That(state.TryCompleteWave("boat-1", -1), Is.False);
            Assert.That(state.TryCompleteWave("boat-1", 200), Is.True);
            Assert.That(state.TryCompleteWave("boat-1", 200), Is.False);
            CheckHud(9700, 3500);

            var restored = Open();
            hud.BindState(restored);
            CheckHud(9700, 3500);
            Assert.That(restored.GetBuildingLevel("hotel", -1), Is.EqualTo(2));
            Assert.That(restored.IsWaveActive, Is.False);
            Assert.That(restored.CompletedWaves, Is.EqualTo(1));
            Assert.That(restored.TryBeginWave("boat-1"), Is.False);
            Assert.That(restored.TryNewGame(), Is.True);
            CheckHud(10000, 3000);
            var fresh = Open();
            Assert.That(fresh.GetBuildingLevel("hotel", -1), Is.EqualTo(1));
            Assert.That(fresh.CompletedWaves, Is.Zero);
        }

        [Test]
        public void InvalidPurchasesAndFailedWritesPreserveTheCheckpoint()
        {
            var state = Open(500);
            string original = File.ReadAllText(SavePath);
            Assert.That(state.TryPurchaseUpgrade("hotel", 1, 450), Is.False, "Wrong price.");
            Assert.That(state.TryPurchaseUpgrade("hotel", 1, 1), Is.False);
            Assert.That(state.TryPurchaseUpgrade("pool", 0, 1), Is.False);
            Assert.That(state.TryPurchaseUpgrade("restaurant", 2, 700), Is.False);
            var blocked = Directory.CreateDirectory(SavePath + ".tmp");
            Assert.That(state.TryPurchaseUpgrade("restaurant", 1, 500), Is.False);
            Assert.That(state.Coins, Is.EqualTo(500));
            Assert.That(state.GetBuildingLevel("restaurant", -1), Is.EqualTo(1));
            Assert.That(state.TryBeginWave("retry"), Is.True);
            Assert.That(state.TryCompleteWave("retry", 100), Is.False);
            Assert.That(state.IsWaveActive, Is.True);
            Assert.That(state.CompletedWaves, Is.Zero);
            Assert.That(File.ReadAllText(SavePath), Is.EqualTo(original));
            blocked.Delete();
            Assert.That(state.TryCompleteWave("retry", 100), Is.True);
            Assert.That(Open().Coins, Is.EqualTo(600));
        }

        [Test]
        public void EnergyRewardIsCappedAtomicAndRestoredWithoutDuplication()
        {
            var state = new ResortGameState(directory, buildings, 100,
                new ResortEconomySettings { startingEnergy = 98, maxEnergy = 100 });
            Assert.That(state.TryBeginWave("energy-test"), Is.True);
            Assert.That(state.TryCompleteWave("energy-test", 10, 2, 5), Is.True);
            Assert.That(state.Energy, Is.EqualTo(100));
            Assert.That(state.GrantedEnergy("energy-test"), Is.EqualTo(2));
            Assert.That(state.TryCompleteWave("energy-test", 10, 2, 5), Is.False);
            var restored = Open();
            Assert.That(restored.Energy, Is.EqualTo(100));
            Assert.That(restored.GrantedEnergy("energy-test"), Is.EqualTo(2));
            Assert.That(restored.TryBeginWave("energy-test"), Is.False);
            Assert.That(restored.TryBeginWave("full-energy"), Is.True);
            Assert.That(restored.TryCompleteWave("full-energy", 0, 0, 5), Is.True);
            Assert.That(restored.GrantedEnergy("full-energy"), Is.Zero);
        }

        [Test]
        public void SavedCurrenciesTakePrecedenceOverNewGameDefaults()
        {
            var settings = new ResortEconomySettings { startingEnergy = 27, maxEnergy = 60, startingGems = 11 };
            var state = new ResortGameState(directory, buildings, 123, settings);
            Assert.That(state.TrySaveBetweenWaves(), Is.True);
            // Older version-2 saves have no reputation field.
            File.WriteAllText(SavePath, File.ReadAllText(SavePath).Replace("\"reputation\":0,", ""));
            var restored = Open();
            Assert.That(restored.Coins, Is.EqualTo(123));
            Assert.That(restored.Energy, Is.EqualTo(27));
            Assert.That(restored.MaxEnergy, Is.EqualTo(60));
            Assert.That(restored.Gems, Is.EqualTo(11));
            Assert.That(restored.Reputation, Is.Zero);
        }

        [Test]
        public void PoolPurchaseRequiresReputationCoinsAndABetweenWaveSave()
        {
            var settings = new ResortEconomySettings { poolReputationThreshold = 4, poolPurchaseCost = 900 };
            var state = new ResortGameState(directory, buildings, 899, settings);
            Assert.That(state.TryPurchasePool(), Is.False);
            Assert.That(state.TryBeginWave("unlock"), Is.True);
            Assert.That(state.TryCompleteWave("unlock", 0, 4), Is.True);
            Assert.That(state.TryCompleteWave("unlock", 0, 4), Is.False);
            Assert.That(state.Reputation, Is.EqualTo(4));
            Assert.That(state.TryPurchasePool(), Is.False, "The pool costs one more coin than the balance.");

            Assert.That(state.TryBeginWave("funding"), Is.True);
            Assert.That(state.TryCompleteWave("funding", 1), Is.True);
            Assert.That(state.TryBeginWave("active"), Is.True);
            Assert.That(state.TryPurchasePool(), Is.False, "The active wave locks the purchase.");
            Assert.That(state.TryCompleteWave("active", 0), Is.True);

            var blocked = Directory.CreateDirectory(SavePath + ".tmp");
            Assert.That(state.TryPurchasePool(), Is.False);
            Assert.That(state.Coins, Is.EqualTo(900));
            Assert.That(state.GetBuildingLevel("pool", -1), Is.Zero);
            blocked.Delete();

            Assert.That(state.TryPurchasePool(), Is.True);
            Assert.That(state.TryPurchasePool(), Is.False);
            Assert.That(state.Coins, Is.Zero);
            Assert.That(state.Reputation, Is.EqualTo(4));
            var restored = new ResortGameState(directory, buildings, 899, settings);
            Assert.That(restored.GetBuildingLevel("pool", -1), Is.EqualTo(1));
            Assert.That(restored.FirstPoolWavePending, Is.True);
            Assert.That(restored.Coins, Is.Zero);
            Assert.That(restored.Reputation, Is.EqualTo(4));
        }

        [Test]
        public void ReloadPreservesProgressBeforeAndAfterBothPurchases()
        {
            var state = Open(10000);
            for (int wave = 1; wave <= 6; wave++)
            {
                string id = $"wave-{wave:000}";
                Assert.That(state.TryBeginWave(id), Is.True);
                Assert.That(state.TryCompleteWave(id, 100, 5), Is.True);
                if (wave != 3 && wave != 6) continue;

                string service = wave == 3 ? "pool" : "bungalow";
                state = Open();
                Assert.That(state.CompletedWaves, Is.EqualTo(wave));
                Assert.That(state.Reputation, Is.EqualTo(wave * 5));
                Assert.That(state.GetBuildingLevel(service, -1), Is.Zero);
                int coins = state.Coins;
                Assert.That(state.TryPurchaseBuilding(service, 600, 0), Is.True);
                state = Open();
                Assert.That(state.TryPurchaseBuilding(service, 600, 0), Is.False);
                Assert.That(state.Coins, Is.EqualTo(coins - 600));
                Assert.That(state.GetBuildingLevel(service, -1), Is.EqualTo(1));
                Assert.That(state.TryBeginWave(id), Is.False);
                Assert.That(state.TryCompleteWave(id, 100, 5), Is.False);
            }

            Assert.That(state.TryPurchaseUpgrade("bungalow", 1, 500), Is.True);
            var restored = Open();
            Assert.That(restored.GetBuildingLevel("pool", -1), Is.EqualTo(1));
            Assert.That(restored.GetBuildingLevel("bungalow", -1), Is.EqualTo(2));
            Assert.That(restored.FirstBungalowWavePending, Is.True);
            Assert.That(restored.CompletedWaves, Is.EqualTo(6));
            Assert.That(restored.Coins, Is.EqualTo(8900));
        }

        [Test]
        public void ActiveWaveRestartsAtTheLastBetweenWaveCheckpoint()
        {
            var state = Open();
            Assert.That(state.TryBeginWave("interrupted"), Is.True);
            var restored = Open();
            Assert.That(restored.IsWaveActive, Is.False);
            Assert.That(restored.TryBeginWave("interrupted"), Is.True);
            Assert.That(restored.TryCompleteWave("interrupted", 0), Is.True);
            Assert.That(restored.CompletedWaves, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void VersionTwoKeepsCurrenciesBuildingLevelsAndCompletedWaves(bool purchasedPool)
        {
            string entries = string.Join(",", buildings.Select(building =>
            {
                int level = building.BuildingId switch
                {
                    "hotel" => 2,
                    "pool" when purchasedPool => 1,
                    _ => building.InitialLevel
                };
                return $"{{\"id\":\"{building.BuildingId}\",\"level\":{level}}}";
            }));
            string reputation = purchasedPool ? "\"reputation\":7," : "";
            File.WriteAllText(SavePath, "{\"version\":2,\"coins\":731,\"gems\":11,\"energy\":27,\"maxEnergy\":60," +
                $"{reputation}\"buildings\":[{entries}],\"completedWaveIds\":[\"wave-001\"]}}");

            var state = Open();
            Assert.That(state.Coins, Is.EqualTo(731));
            Assert.That(state.Gems, Is.EqualTo(11));
            Assert.That(state.Energy, Is.EqualTo(27));
            Assert.That(state.MaxEnergy, Is.EqualTo(60));
            Assert.That(state.GetBuildingLevel("hotel", -1), Is.EqualTo(2));
            Assert.That(state.GetBuildingLevel("pool", -1), Is.EqualTo(purchasedPool ? 1 : 0));
            Assert.That(state.Reputation, Is.EqualTo(purchasedPool ? 7 : 0));
            Assert.That(state.HasCompletedWave("wave-001"), Is.True);
            Assert.That(state.IsWaveActive, Is.False);
        }

        [Test]
        public void PoolAndItsDebitAndWaveRewardsSurviveReloadExactlyOnce()
        {
            var state = Open(1000);
            Assert.That(state.TryPurchaseBuilding("pool", 500, 3), Is.False);
            Assert.That(state.TryBeginWave("wave-001"), Is.True);
            Assert.That(state.TryCompleteWave("wave-001", 100, 3), Is.True);
            Assert.That(state.TryPurchaseBuilding("pool", 500, 3), Is.True);

            var loaded = Open();
            Assert.That(loaded.GetBuildingLevel("pool", -1), Is.EqualTo(1));
            Assert.That(loaded.Coins, Is.EqualTo(600));
            Assert.That(loaded.Reputation, Is.EqualTo(3));
            Assert.That(loaded.TryPurchaseBuilding("pool", 500, 3), Is.False);
            Assert.That(loaded.TryBeginWave("wave-001"), Is.False);
            Assert.That(loaded.TryCompleteWave("wave-001", 100, 3), Is.False);
            Assert.That(loaded.Coins, Is.EqualTo(600));
            Assert.That(loaded.Reputation, Is.EqualTo(3));
        }

        [Test]
        public void MigratesThePreviousUpgradeSave()
        {
            string entries = string.Join(",", buildings.Select(b =>
                $"{{\"id\":\"{b.BuildingId}\",\"level\":{(b.BuildingId == "hotel" ? 2 : b.InitialLevel)}}}"));
            string legacy = Path.Combine(directory, "building-upgrades-v1.json");
            File.WriteAllText(legacy, $"{{\"version\":1,\"coins\":731,\"buildings\":[{entries}]}}");
            var migrated = Open();
            Assert.That(migrated.Coins, Is.EqualTo(731));
            Assert.That(migrated.GetBuildingLevel("hotel", -1), Is.EqualTo(2));
            Assert.That(migrated.Energy, Is.EqualTo(80));
            Assert.That(File.Exists(SavePath), Is.True);
            Assert.That(Open().ResortValue, Is.EqualTo(3500));
        }

        [Test]
        public void ReputationAndCoinsAreAtomicAcrossRetriesReloadAndNewGame()
        {
            var state = Open(200);
            Assert.That(state.Reputation, Is.Zero);
            Assert.That(state.TryBeginWave("reputation-1"), Is.True);
            Assert.That(state.TryCompleteWave("reputation-1", 100, -1), Is.False);
            var blocked = Directory.CreateDirectory(SavePath + ".tmp");
            Assert.That(state.TryCompleteWave("reputation-1", 100, 5), Is.False);
            Assert.That(state.Coins, Is.EqualTo(200));
            Assert.That(state.Reputation, Is.Zero);
            Assert.That(state.HasCompletedWave("reputation-1"), Is.False);
            blocked.Delete();
            Assert.That(state.TryCompleteWave("reputation-1", 100, 5), Is.True);
            Assert.That(state.TryCompleteWave("reputation-1", 100, 5), Is.False);
            var restored = Open(200);
            Assert.That(restored.Coins, Is.EqualTo(300));
            Assert.That(restored.Reputation, Is.EqualTo(5));
            Assert.That(restored.TryBeginWave("reputation-1"), Is.False);
            Assert.That(restored.TryBeginWave("weak-wave"), Is.True);
            Assert.That(restored.TryCompleteWave("weak-wave", 10, 0), Is.True);
            Assert.That(restored.Reputation, Is.EqualTo(5));
            Assert.That(restored.TryBeginWave("overflow"), Is.True);
            Assert.That(restored.TryCompleteWave("overflow", 10, int.MaxValue), Is.False);
            Assert.That(restored.Coins, Is.EqualTo(310));
            Assert.That(restored.TryCompleteWave("overflow", 0, 25), Is.True);
            Assert.That(restored.PoolReputationMissing == 0, Is.True);
            Assert.That(restored.Reputation, Is.EqualTo(30));
            Assert.That(restored.TryNewGame(), Is.True);
            Assert.That(Open(200).Reputation, Is.Zero);
            Assert.That(Open(200).Coins, Is.EqualTo(200));
        }

        [Test]
        public void VersionTwoSaveKeepsProgressAndStartsReputationAtZero()
        {
            var state = Open(731);
            Assert.That(state.TryBeginWave("old-wave"), Is.True);
            Assert.That(state.TryCompleteWave("old-wave", 10), Is.True);
            string old = File.ReadAllText(SavePath).Replace("\"version\":3", "\"version\":2")
                .Replace(",\"reputation\":0", "");
            File.WriteAllText(SavePath, old);
            var restored = Open();
            Assert.That(restored.SaveError, Is.Null);
            Assert.That(restored.Coins, Is.EqualTo(741));
            Assert.That(restored.HasCompletedWave("old-wave"), Is.True);
            Assert.That(restored.Reputation, Is.Zero);
            Assert.That(restored.TryBeginWave("new-wave"), Is.True);
            Assert.That(restored.TryCompleteWave("new-wave", 20, 3), Is.True);
            Assert.That(Open().Reputation, Is.EqualTo(3));
            Assert.That(Open().Coins, Is.EqualTo(761));
        }

        [TestCase("{\"version\":99}")]
        [TestCase("{broken")]
        public void IncompatibleOrDamagedSaveIsPreserved(string content)
        {
            File.WriteAllText(SavePath, content);
            var state = Open();
            Assert.That(state.SaveError, Is.Not.Null);
            Assert.That(state.TrySaveBetweenWaves(), Is.False);
            Assert.That(state.TryPurchaseUpgrade("hotel", 1, 450), Is.False);
            Assert.That(File.ReadAllText(SavePath), Is.EqualTo(content));
        }

        [Test]
        public void SavedFourthLevelLoadsAtTheHighestDocumentLevel()
        {
            Open();
            string text = File.ReadAllText(SavePath);
            Assert.That(text, Does.Contain("\"id\":\"hotel\",\"level\":1"));
            File.WriteAllText(SavePath, text.Replace("\"id\":\"hotel\",\"level\":1", "\"id\":\"hotel\",\"level\":4"));
            var state = Open();
            Assert.That(state.SaveError, Is.Null, "An old level-4 building must not make the save unreadable.");
            Assert.That(state.GetBuildingLevel("hotel", -1), Is.EqualTo(3));
        }

        [Test]
        public void EnergyFollowsTheRatingAndTheVideoHelpsOnlyWhenShort()
        {
            var rules = new EnergyRules();
            Assert.That(new[] { 1, 2, 3, 4, 5 }.Select(stars => rules.RewardFor(stars, false)), Is.EqualTo(new[] { 0, 1, 2, 3, 5 }));
            Assert.That(rules.RewardFor(5, true), Is.EqualTo(5));
            var state = new ResortGameState(directory, buildings, 100, new ResortEconomySettings { startingEnergy = 0 });
            Assert.That(state.TryGrantVideoEnergy(), Is.True);
            Assert.That(state.Energy, Is.EqualTo(state.EnergySettings.videoReward));
            Assert.That(state.TryGrantVideoEnergy(), Is.False, "Enough energy for a boost: no more videos.");
            Assert.That(new ResortGameState(directory, buildings, 100, new ResortEconomySettings()).Energy,
                Is.EqualTo(state.EnergySettings.videoReward), "The video energy is saved.");
        }
    }

}
