using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.Ship;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.WaveResults.Editor
{
    public sealed class WaveResultsIntegrationTests
    {
        [Test]
        public void QueueDurationCountsTimeOnceAndRecoversAfterWorkerMove()
        {
            var queue = new ServiceQueueTracker();
            queue.Advance(3, 0);
            queue.Advance(2, 3);
            queue.Advance(4, 1);
            Assert.That(queue.DurationSeconds, Is.EqualTo(6));
            queue.Observe(3, 2);
            Assert.That(queue.State, Is.EqualTo(ServiceQueueState.Overloaded));
            queue.WorkerArrived();
            queue.Observe(3, 2);
            Assert.That(queue.State, Is.EqualTo(ServiceQueueState.Recovering));
            var restored = new ServiceQueueTracker();
            restored.Restore(queue.DurationSeconds, queue.State, 3);
            restored.Observe(3, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Recovering));
            restored.Observe(4, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Overloaded));
            restored.Observe(0, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Normal));
        }

        [Test]
        public void LongestQueueIsIndependentOfSatisfactionLossAndTiesAreStable()
        {
            var summary = new WaveSummary("queue-test", new[] {
                new ServiceWaveStats("a", "A", 10, 10, 12, 12),
                new ServiceWaveStats("b", "B", 10, 10, 600, 2),
                new ServiceWaveStats("c", "C", 10, 10, 12, 12)
            });
            var result = WaveRatingCalculator.Evaluate(summary, new WaveRatingRules());
            Assert.That(result.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("b"));
            Assert.That(result.LongestQueue.ServiceId, Is.EqualTo("a"));
            Assert.That(result.LongestQueue.QueueSeconds, Is.EqualTo(12));
            var empty = WaveRatingCalculator.Evaluate(new WaveSummary("no-queue", new[] {
                new ServiceWaveStats("a", "A", 1, 1, 0)
            }), new WaveRatingRules());
            Assert.That(empty.LongestQueue, Is.Null);
        }

        [Test]
        public void CalculationAndDuplicateDeliveryChecks() => Assert.That(WaveResultsChecks.Run(), Is.GreaterThan(400));

        [UnityTest]
        public IEnumerator TwoShipsOverloadDuplicateResultAndReload()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-WaveResults-" + Guid.NewGuid().ToString("N"));
            Scene scene = default;
            ResortGameState state = null;
            ResortBuilding[] buildings = null;
            GuestServiceController guests = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            ResortHud hud = null;
            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = loaded.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
                state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings(), progression,
                    prototypeUnlocks: progression.prototypeUnlocks, workerAllocationEnabled: progression.workerAllocationEnabled);
                Find<BuildingUpgradeController>().BindState(state);
                guests = Find<GuestServiceController>();
                ships = Find<ShipWaveController>();
                var shipSettings = new UnityEditor.SerializedObject(ships);
                shipSettings.FindProperty("seed").intValue = 162;
                shipSettings.ApplyModifiedPropertiesWithoutUndo();
                boat = Find<ShipVisual>();
                hud = Find<ResortHud>();
            }
            SceneManager.sceneLoaded += BindBeforeStart;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
                var results = guests.GetComponent<WaveResultsController>();
                Assert.That(results, Is.Not.Null);
                Assert.That(state.WorkerAllocationEnabled, Is.False);
                Assert.That(state.ManagerSpeedMultiplier, Is.EqualTo(1.2f).Within(.0001));
                Assert.That(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<WorkerBadge>(true)), Is.Empty);
                var speedMethod = typeof(GuestServiceController).GetMethod("ServiceSpeed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                foreach (string service in new[] { "hotel", "restaurant", "beach_bar" })
                    Assert.That((float)speedMethod.Invoke(guests, new object[] { service }),
                        Is.EqualTo(state.ManagerSpeedMultiplier).Within(.0001));
                var settings = Resources.Load<WaveResultsSettings>("WaveResultsSettings");
                Assert.That(settings, Is.Not.Null);
                Assert.That(settings.successfulWave, Is.Not.Null);
                for (int wave = 1; wave <= 2; wave++)
                {
                    int before = state.Coins;
                    int reputationBefore = state.Reputation;
                    int energyBefore = state.Energy;
                    string id = ships.CurrentOffer.WaveId;
                    Assert.That(ships.Accept(), Is.True);
                    boat.Complete();
                    yield return null;
                    yield return null;
                    Assert.That(guests.IsRunning, Is.True);
                    FinishService(guests);
                    Assert.That(results.Current, Is.Not.Null);
                    Assert.That(results.Current.WaveId, Is.EqualTo(id));
                    var expected = WaveRatingCalculator.Evaluate(GuestWaveSummaryAdapter.Create(id, guests.CaptureRequests()), settings.rating);
                    Assert.That(results.Current.Stars, Is.EqualTo(expected.Stars));
                    Assert.That(state.Coins, Is.EqualTo(before + expected.Coins));
                    Assert.That(state.Reputation, Is.EqualTo(reputationBefore + expected.Reputation));
                    Assert.That(results.Current.Reputation, Is.EqualTo(expected.Reputation));
                    Assert.That(results.Current.Energy, Is.EqualTo(Math.Min(state.EnergySettings.waveReward, state.MaxEnergy - energyBefore)));
                    Assert.That(state.Energy, Is.EqualTo(energyBefore + results.Current.Energy));
                    Assert.That(state.CompletedWaves, Is.EqualTo(wave));
                    Assert.That(hud.CoinsText, Is.EqualTo(state.Coins.ToString("N0", CultureInfo.GetCultureInfo("sk-SK"))));
                    results.RetryPendingResult();
                    results.enabled = false;
                    results.enabled = true;
                    Assert.That(state.Coins, Is.EqualTo(before + expected.Coins));
                    Assert.That(state.Reputation, Is.EqualTo(reputationBefore + expected.Reputation));
                    Assert.That(results.Current.Reputation, Is.EqualTo(expected.Reputation));
                    Assert.That(results.Current.Energy, Is.EqualTo(Math.Min(state.EnergySettings.waveReward, state.MaxEnergy - energyBefore)));
                    Assert.That(state.Energy, Is.EqualTo(energyBefore + results.Current.Energy));
                    var loaded = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings());
                    Assert.That(loaded.Coins, Is.EqualTo(state.Coins));
                    Assert.That(loaded.Reputation, Is.EqualTo(state.Reputation));
                    Assert.That(loaded.HasCompletedWave(id), Is.True);
                    Assert.That(loaded.TryBeginWave(id), Is.False);
                    boat.Complete();
                    Assert.That(ships.AwaitingResultAcknowledgement, Is.True);
                    Assert.That(ships.Accept(), Is.False);
                    results.ReturnToIsland();
                    Assert.That(results.Current, Is.Null);
                    Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered));
                    Assert.That(guests.IsRunning, Is.False);
                    Assert.That(ships.CurrentOffer.WaveId, Is.Not.EqualTo(id));
                }
                var passengers = Enumerable.Range(1, 80).Select(index => new AcceptedGuest {
                    guestId = "overload-" + index, serviceIds = new[] { "hotel" }
                }).ToArray();
                Assert.That(guests.TryStartWave("overload-test", passengers), Is.True);
                FinishService(guests);
                Assert.That(results.Current.Satisfaction, Is.LessThan(1));
                Assert.That(results.Current.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("hotel"));
                Assert.That(results.Current.ServicesByImpact[0].Stats.RequestWaitSeconds.Max(), Is.GreaterThan(settings.rating.PatienceGraceSeconds));
                var panel = UnityEngine.Object.FindObjectsByType<WaveResultsPanel>().Single(p => p.IsVisible);
                var suggestion = panel.GetComponentsInChildren<Text>().Single(t => t.name == "UpgradeSuggestion");
                var detail = panel.GetComponentsInChildren<Button>().Single(b => b.name == "UpgradeDetails");
                var hotel = buildings.Single(b => b.BuildingId == "hotel");
                var next = hotel.GetLevel(hotel.Level + 1);
                Assert.That(suggestion.text, Does.Contain(hotel.DisplayName).And.Contain(next.Cost.ToString()));
                Assert.That(suggestion.text, Does.Contain($"z {hotel.CurrentService.Capacity} na {next.Capacity}"));
                var perfect = new WaveSummary("perfect", new[] { new ServiceWaveStats("hotel", "Hotel", 1, 1, 0) });
                panel.Show(WaveRatingCalculator.Evaluate(perfect, settings.rating));
                Assert.That(detail.gameObject.activeSelf, Is.False);
                Assert.That(suggestion.gameObject.activeSelf, Is.False);
                panel.Show(results.Current);
                int balance = state.Coins;
                detail.onClick.Invoke();
                Assert.That(results.Current, Is.Null);
                var purchase = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<BuildingUpgradePanel>()).Single();
                Assert.That(purchase.GetComponentsInChildren<TMPro.TMP_Text>().Single(t => t.name == "Title").text,
                    Is.EqualTo(hotel.DisplayName));
                detail.onClick.Invoke();
                results.ReturnToIsland();
                Assert.That(state.Coins, Is.EqualTo(balance));
                Assert.That(state.CompletedWaves, Is.EqualTo(3));
            }
            finally
            {
                SceneManager.sceneLoaded -= BindBeforeStart;
                if (scene.IsValid()) SceneManager.UnloadSceneAsync(scene);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return null;
            yield return new ExitPlayMode();
        }

        [Test]
        public void ReputationTracksRatingWithoutPenaltiesOrEmptyRewards()
        {
            var rules = new WaveRatingRules();
            int previous = int.MaxValue;
            for (int wait = 0; wait <= 80; wait++)
            {
                var summary = new WaveSummary("rating", new[] { new ServiceWaveStats("hotel", "Hotel", 10, 10, wait * 10) });
                var result = WaveRatingCalculator.Evaluate(summary, rules);
                Assert.That(result.Reputation, Is.InRange(0, previous));
                previous = result.Reputation;
            }
            var empty = new WaveSummary("empty", new[] { new ServiceWaveStats("hotel", "Hotel", 10, 0, 0) });
            Assert.That(WaveRatingCalculator.Evaluate(empty, rules).Reputation, Is.Zero);
            rules.ReputationPerStar = new[] { 0, 1, 3, 2, 5 };
            Assert.Throws<ArgumentException>(() => WaveRatingCalculator.Evaluate(empty, rules));
        }

        [UnityTest]
        public IEnumerator NewGameProgressionToFirstUpgradeAndPoolPurchase()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Progression-" + Guid.NewGuid().ToString("N"));
            Scene scene = default;
            ResortGameState state = null;
            GuestServiceController guests = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            ResortBuilding[] progressionBuildings = null;
            var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
            Assert.That(progression, Is.Not.Null);
            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = loaded.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                progressionBuildings = buildings;
                state = new ResortGameState(directory, buildings, progression.startingCoins, new ResortEconomySettings(), progression);
                Find<BuildingUpgradeController>().BindState(state);
                guests = Find<GuestServiceController>();
                ships = Find<ShipWaveController>();
                var shipSettings = new UnityEditor.SerializedObject(ships);
                shipSettings.FindProperty("seed").intValue = 162;
                shipSettings.ApplyModifiedPropertiesWithoutUndo();
                boat = Find<ShipVisual>();
            }
            SceneManager.sceneLoaded += BindBeforeStart;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
                int upgradeWave = 0, poolWave = 0;
                var results = guests.GetComponent<WaveResultsController>();
                for (int wave = 1; wave <= 40; wave++)
                {
                    Assert.That(ships.Accept(), Is.True);
                    boat.Complete();
                    yield return null;
                    FinishService(guests);
                    Assert.That(results.Current, Is.Not.Null);
                    boat.Complete();
                    results.ReturnToIsland();
                    if (upgradeWave == 0 && state.Coins >= 300)
                    {
                        Assert.That(state.TryPurchaseUpgrade("beach_bar", 1, 300), Is.True);
                        upgradeWave = wave;
                    }
                    if (upgradeWave > 0 && state.PoolReputationMissing == 0 && state.Coins >= state.PoolPurchaseCost)
                    {
                        int coins = state.Coins;
                        int reputation = state.Reputation;
                        Assert.That(state.TryPurchasePool(), Is.True);
                        Assert.That(state.Coins, Is.EqualTo(coins - progression.poolPrice));
                        Assert.That(state.Reputation, Is.EqualTo(reputation));
                        Assert.That(state.TryPurchasePool(), Is.False);
                        var restored = new ResortGameState(directory, progressionBuildings,
                            progression.startingCoins, new ResortEconomySettings(), progression);
                        Assert.That(restored.GetBuildingLevel("pool", 0), Is.EqualTo(1));
                        Assert.That(restored.GetBuildingLevel("beach_bar", 1), Is.EqualTo(2));
                        Assert.That(restored.Coins, Is.EqualTo(state.Coins));
                        Assert.That(restored.Reputation, Is.EqualTo(reputation));
                        Assert.That(restored.TryPurchasePool(), Is.False);
                        poolWave = wave;
                        break;
                    }
                }
                Assert.That(upgradeWave, Is.GreaterThan(0));
                Assert.That(poolWave, Is.GreaterThanOrEqualTo(upgradeWave));
                Debug.Log($"Progression check: first upgrade after {upgradeWave} waves; pool purchased after {poolWave} waves; coins={state.Coins}, reputation={state.Reputation}.");
            }
            finally
            {
                SceneManager.sceneLoaded -= BindBeforeStart;
                if (scene.IsValid()) SceneManager.UnloadSceneAsync(scene);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return null;
            yield return new ExitPlayMode();
        }

        static void FinishService(GuestServiceController guests)
        {
            for (int step = 0; step < 12000 && guests.IsRunning; step++) guests.SendMessage("Advance", .25f);
            Assert.That(guests.IsRunning, Is.False, "Guest service did not finish or the reward could not be saved.");
        }
    }
}
