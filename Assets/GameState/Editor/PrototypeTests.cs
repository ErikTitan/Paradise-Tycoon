using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Ship;
using ParadiseTycoon.WaveResults;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.GameState.Editor
{
    public sealed class PrototypeTests
    {
        [Test]
        public void LongestQueueIgnoresImpactAndBreaksTiesByServiceId()
        {
            var summary = new WaveSummary("queues", new[] {
                new ServiceWaveStats("restaurant", "Restaurant", 20, 20, 400, 10),
                new ServiceWaveStats("hotel", "Hotel", 20, 20, 14, 14),
                new ServiceWaveStats("pool", "Pool", 20, 20, 18, 14)
            });
            var result = WaveRatingCalculator.Evaluate(summary, new WaveRatingRules());
            Assert.That(result.LongestQueue.ServiceId, Is.EqualTo("hotel"));
            Assert.That(result.LongestQueue.QueueSeconds, Is.EqualTo(14));
            Assert.That(result.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("restaurant"));
        }

        [UnityTest]
        public IEnumerator MoveDuringQueueThenUnlockAndPurchaseBothServices()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "PT-Workers-" + Guid.NewGuid().ToString("N"));
            Scene scene = default;
            ResortGameState state = null;
            ResortBuilding[] buildings = null;
            BuildingUpgradeController upgrades = null;
            GuestServiceController guests = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            BuildingUpgradePanel purchase = null;
            float originalTime = Time.timeScale;
            ResortGameState Load() => new(directory, buildings, 10000,
                new ResortEconomySettings { startingEnergy = 0 }, prototypeUnlocks: true, workerAllocationEnabled: true);
            void Bind(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = loaded.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(r => r.GetComponentsInChildren<T>(true)).Single();
                buildings = roots.SelectMany(r => r.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                state = Load();
                upgrades = Find<BuildingUpgradeController>();
                upgrades.BindState(state);
                purchase = Find<BuildingUpgradePanel>();
                guests = Find<GuestServiceController>();
                ships = Find<ShipWaveController>();
                boat = Find<ShipVisual>();
            }
            int Workers() => buildings.Count(b => state.HasWorker(b.BuildingId));
            void Tap(string id) => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<WorkerBadge>())
                .Single(x => x.name == "Worker-" + id).GetComponent<Button>().onClick.Invoke();
            void Press(Component panel, string name) =>
                panel.GetComponentsInChildren<Button>().Single(x => x.name == name).onClick.Invoke();
            bool Status(string text) => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<TMP_Text>())
                .Any(label => label.text.Contains(text));
            SceneManager.sceneLoaded += Bind;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
                Assert.That(Workers(), Is.EqualTo(2));
                Tap("hotel");
                Tap("hotel");
                Assert.That(state.HasWorker("hotel"), Is.True);
                Tap("hotel");
                upgrades.SendMessage("SelectWorker", buildings.Single(b => b.BuildingId == "pool"));
                Assert.That(state.HasWorker("pool"), Is.False);
                Tap("hotel");
                Tap("beach_bar");
                Assert.That(Load().HasWorker("hotel"), Is.False);
                Assert.That(state.TryPurchasePool(), Is.False);
                var group = Enumerable.Range(1, 28).Select(n => new AcceptedGuest {
                    guestId = "guest-" + n, serviceIds = new[] { "hotel" }
                }).ToArray();
                // SCRUM-195: the first ship is wave 1 of the prototype table.
                Assert.That(ships.CurrentOffer.RequestCount, Is.EqualTo(22));
                Assert.That(ships.CurrentOffer.GuestCount, Is.EqualTo(12));
                var arrival = new UnityEditor.SerializedObject(guests);
                arrival.FindProperty("prototypeDisembarkSeconds").floatValue = 12;
                arrival.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(guests.TryStartWave("workers", group), Is.True);
                for (int step = 0; step < 300 && !Status("Preťažené"); step++) guests.SendMessage("Advance", .25f);
                Assert.That(Status("Preťažené"), Is.True);
                double Queued() => guests.GetQueueSeconds("hotel");
                double before = Queued();
                Time.timeScale = 0;
                guests.SendMessage("Advance", 1f);
                Assert.That(Queued(), Is.EqualTo(before));
                Time.timeScale = 1;
                guests.SendMessage("Advance", .25f);
                Assert.That(Queued() - before, Is.EqualTo(.25).Within(.0001));
                Tap("beach_bar");
                Tap("hotel");
                Assert.That(Status("Dobieha"), Is.True, "Worker arrival must refresh the warning before time advances.");
                Assert.That(guests.CaptureRequests().Any(request => request.State == GuestRequestState.Waiting), Is.True,
                    "The recovering warning must appear while the queue still exists.");
                Assert.That(state.HasWorker("hotel"), Is.True);
                Assert.That(Workers(), Is.EqualTo(2));
                Assert.That(state.Energy, Is.Zero);
                bool returnedToNormal = false;
                for (int step = 0; step < 2000 && guests.IsRunning; step++)
                {
                    guests.SendMessage("Advance", .25f);
                    returnedToNormal |= Status("V poriadku");
                }
                Assert.That(guests.IsRunning, Is.False);
                Assert.That(guests.CaptureRequests().All(request => request.State == GuestRequestState.Completed), Is.True);
                Assert.That(Status("Dobieha"), Is.False);
                Assert.That(Status("Preťažené"), Is.False);
                Assert.That(returnedToNormal, Is.True, "The queue must return to normal before its panel closes.");
                var results = UnityEngine.Object.FindObjectsByType<WaveResultsPanel>().Single(x => x.IsVisible);
                Assert.That(results.GetComponentsInChildren<Text>().Any(t => t.text.Contains("rad trval")), Is.True);
                Press(results, "ReturnToIsland");

                for (int wave = 2; wave <= 6; wave++)
                {
                    Assert.That(state.TryPurchaseBungalow(), Is.False);
                    Assert.That(ships.Accept(), Is.True);
                    boat.Complete();
                    yield return null;
                    yield return null;
                    Assert.That(guests.IsRunning, Is.True);
                    // 12 s per guest and an unstaffed building at a third of the speed make later waves longer.
                    for (int step = 0; step < 8000 && guests.IsRunning; step++) guests.SendMessage("Advance", .25f);
                    Assert.That(guests.IsRunning, Is.False, $"Wave {wave} did not finish.");
                    boat.Complete();
                    Press(results, "ReturnToIsland");
                    if (wave != 3 && wave != 6) continue;
                    bool pool = wave == 3;
                    var site = buildings.Single(b => b.BuildingId == (pool ? "pool" : "bungalow"));
                    Press(results, "ViewPurchase");
                    int coins = state.Coins;
                    int cost = pool ? state.PoolPurchaseCost : state.BungalowPurchaseCost;
                    Press(purchase, "Buy");
                    Press(purchase, "Close");
                    Assert.That(state.Coins, Is.EqualTo(coins));
                    Assert.That(site.Level, Is.Zero);
                    upgrades.SendMessage("Open", site);
                    Press(purchase, "Buy");
                    Press(purchase, "Buy");
                    Assert.That(state.Coins, Is.EqualTo(coins - cost));
                    Assert.That(site.Level, Is.EqualTo(1));
                    Assert.That(Load().HasWorker(site.BuildingId), Is.True);
                    Assert.That(ships.IntroducedServiceId, Is.EqualTo(site.BuildingId));
                    Assert.That(ships.CurrentOffer.RequestsPerService.Any(r => r.Key == site.BuildingId), Is.True);
                    Assert.That(pool ? state.TryPurchasePool() : state.TryPurchaseBungalow(), Is.False);
                    Assert.That(state.TryPurchaseUpgrade(site.BuildingId, 1, site.GetLevel(2).Cost), Is.True);
                    Assert.That(Workers(), Is.EqualTo(pool ? 3 : 4));
                }
            }
            finally
            {
                SceneManager.sceneLoaded -= Bind;
                Time.timeScale = originalTime;
                if (scene.IsValid()) SceneManager.UnloadSceneAsync(scene);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return null;
            yield return new ExitPlayMode();
        }
    }
}
