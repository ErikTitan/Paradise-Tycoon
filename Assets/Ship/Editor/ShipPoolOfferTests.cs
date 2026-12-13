using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.WaveResults;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.Ship.Editor
{
    /// <summary>SCRUM-161: ship offers follow the owned services and introduce a bought pool gently.</summary>
    public sealed class ShipPoolOfferTests
    {
        const string Main = "Assets/Scenes/Main.unity";
        static readonly string[] BaseServices = { "hotel", "restaurant", "beach_bar" };

        static int PoolRequests(ShipOffer offer) =>
            offer.RequestsPerService.Where(entry => entry.Key == "pool").Sum(entry => entry.Value);

        static int ExpectedIntroRequests(ShipOffer offer)
        {
            var others = offer.RequestsPerService.Where(entry => entry.Key != "pool").ToArray();
            float perService = others.Sum(entry => entry.Value) / (float)others.Length;
            return Math.Min(offer.GuestCount, Math.Max(1, (int)Math.Round(perService / 2, MidpointRounding.AwayFromZero)));
        }

        [Test]
        public void IntroductionKeepsTheOtherServicesAndAddsAboutHalfTheUsualDemand()
        {
            for (int seed = 1; seed <= 50; seed++)
            {
                var usual = new ShipOfferGenerator(seed, 3, 6, 2).Next(BaseServices, 4);
                var intro = new ShipOfferGenerator(seed, 3, 6, 2)
                    .NextIntroduction(BaseServices.Append("pool").ToArray(), "pool", 4);

                Assert.That(intro.WaveId, Is.EqualTo(usual.WaveId));
                Assert.That(intro.GuestIds, Is.EqualTo(usual.GuestIds), "The intro ship carries the same guests.");
                for (int guest = 0; guest < usual.GuestCount; guest++)
                    Assert.That(intro.GetRequests(guest).Where(id => id != "pool"), Is.EqualTo(usual.GetRequests(guest)),
                        "Demand for the other services stays as it would be without the pool.");
                Assert.That(PoolRequests(intro), Is.EqualTo(ExpectedIntroRequests(intro)));
                Assert.That(intro.GuestIds.Select((_, i) => intro.GetRequests(i).Count(id => id == "pool")).Max(), Is.EqualTo(1));
            }
        }

        [UnityTest]
        public IEnumerator PoolIsOfferedOnlyAfterPurchaseAndItsFirstShipIsGentle()
        {
            yield return new EnterPlayMode();
            var game = new Game();
            try
            {
                foreach (var step in game.Load(reputationForPool: true)) yield return step;
                var ships = game.Ships;

                // SCRUM-172: enough reputation, but the pool is not bought, so nobody asks for it.
                Assert.That(game.State.Reputation, Is.GreaterThanOrEqualTo(game.State.PoolReputationThreshold));
                for (int offer = 0; offer < 40; offer++)
                {
                    Assert.That(PoolRequests(ships.CurrentOffer), Is.Zero, "Pool requested before it was bought.");
                    Assert.That(ships.IntroducedServiceId, Is.Null);
                    Assert.That(ships.Reject(), Is.True);
                }

                // SCRUM-173: buying with an offer on screen replaces it before the player can accept.
                string shownBefore = game.Panel.ServicesText;
                game.BuyPool();
                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered));
                Assert.That(ships.IntroducedServiceId, Is.EqualTo("pool"));
                Assert.That(PoolRequests(ships.CurrentOffer), Is.GreaterThan(0));
                Assert.That(game.Panel.gameObject.activeSelf, Is.True);
                Assert.That(game.Panel.ServicesText, Is.Not.EqualTo(shownBefore));
                Assert.That(game.Panel.ServicesText, Does.Contain("nová služba"));

                // SCRUM-174: about half the usual demand; rejecting does not use up the introduction.
                Assert.That(PoolRequests(ships.CurrentOffer), Is.EqualTo(ExpectedIntroRequests(ships.CurrentOffer)));
                int waveNumber = ships.WaveNumber;
                for (int reject = 0; reject < 3; reject++)
                {
                    Assert.That(ships.Reject(), Is.True);
                    Assert.That(ships.IntroducedServiceId, Is.EqualTo("pool"));
                    Assert.That(PoolRequests(ships.CurrentOffer), Is.EqualTo(ExpectedIntroRequests(ships.CurrentOffer)));
                    Assert.That(game.State.FirstPoolWavePending, Is.True);
                }
                Assert.That(ships.WaveNumber, Is.EqualTo(waveNumber));

                // Accepting uses it up; the accepted guests carry exactly the requests that were shown.
                var accepted = ships.CurrentOffer;
                Assert.That(ships.Accept(), Is.True);
                Assert.That(game.State.FirstPoolWavePending, Is.False);
                game.Boat.Complete();
                yield return null;
                yield return null;
                AssertServed(game.Guests, accepted);
                game.FinishWave();
                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered));
                Assert.That(ships.IntroducedServiceId, Is.Null, "Only the first accepted ship is an introduction.");

                // After a restart the introduction stays used up, and an owned pool is still offered.
                foreach (var step in game.Restart()) yield return step;
                Assert.That(game.State.FirstPoolWavePending, Is.False);
                Assert.That(game.Ships.IntroducedServiceId, Is.Null);
                bool poolOffered = false;
                for (int offer = 0; offer < 40 && !poolOffered; offer++)
                {
                    poolOffered = PoolRequests(game.Ships.CurrentOffer) > 0;
                    if (!poolOffered) Assert.That(game.Ships.Reject(), Is.True);
                }
                Assert.That(poolOffered, Is.True, "An owned pool must be part of ordinary offers after loading.");
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator PurchasesBetweenShipsKeepEachIntroductionThroughRestart()
        {
            yield return new EnterPlayMode();
            var game = new Game();
            try
            {
                foreach (var step in game.Load(reputationForPool: true)) yield return step;
                Assert.That(game.State.TryPurchasePool(), Is.True);
                Assert.That(game.State.TryPurchaseBuilding("bungalow", 600, 0), Is.True);
                int balance = game.State.Coins;
                foreach (var step in game.Restart()) yield return step;
                Assert.That(game.State.Coins, Is.EqualTo(balance));
                Assert.That(game.Ships.IntroducedServiceId, Is.EqualTo("pool"));
                Assert.That(game.Ships.Accept(), Is.True);
                Assert.That(game.State.FirstPoolWavePending, Is.False);
                Assert.That(game.State.FirstBungalowWavePending, Is.True);
                game.Boat.Complete();
                yield return null;
                yield return null;
                game.FinishWave();

                Assert.That(game.Ships.IntroducedServiceId, Is.EqualTo("bungalow"));
                Assert.That(game.Ships.Reject(), Is.True);
                foreach (var step in game.Restart()) yield return step;
                Assert.That(game.Ships.IntroducedServiceId, Is.EqualTo("bungalow"));
                var accepted = game.Ships.CurrentOffer;
                Assert.That(accepted.RequestsPerService.Any(r => r.Key == "bungalow"), Is.True);
                Assert.That(game.Ships.Accept(), Is.True);
                foreach (var step in game.Restart()) yield return step;
                AssertSameShip(game.Ships.CurrentOffer, accepted);
                Assert.That(game.State.FirstBungalowWavePending, Is.False);
                Assert.That(game.State.CompletedWaves, Is.EqualTo(2));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AcceptedIntroShipIsRestoredExactlyDuringArrivalAndService()
        {
            yield return new EnterPlayMode();
            var game = new Game();
            try
            {
                foreach (var step in game.Load(reputationForPool: true)) yield return step;
                game.BuyPool();
                var accepted = game.Ships.CurrentOffer;
                Assert.That(game.Ships.IntroducedServiceId, Is.EqualTo("pool"));
                Assert.That(game.Ships.Accept(), Is.True);

                // SCRUM-175: closed while the ship is still sailing in.
                game.Ships.SendMessage("OnApplicationPause", true);
                foreach (var step in game.Restart()) yield return step;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Arriving));
                AssertSameShip(game.Ships.CurrentOffer, accepted);
                Assert.That(game.Ships.IntroducedServiceId, Is.Null);
                Assert.That(game.State.FirstPoolWavePending, Is.False, "A restored ship must not introduce twice.");

                game.Boat.Complete();
                yield return null;
                yield return null;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
                AssertServed(game.Guests, accepted);

                // Closed again while guests are being served.
                game.Guests.SendMessage("Advance", 1f);
                game.Ships.SendMessage("OnApplicationPause", true);
                foreach (var step in game.Restart()) yield return step;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
                AssertSameShip(game.Ships.CurrentOffer, accepted);
                AssertServed(game.Guests, accepted);

                game.FinishWave();
                Assert.That(game.State.HasCompletedWave(accepted.WaveId), Is.True);
                Assert.That(game.Ships.IntroducedServiceId, Is.Null);
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        static void AssertSameShip(ShipOffer restored, ShipOffer accepted)
        {
            Assert.That(restored.WaveId, Is.EqualTo(accepted.WaveId), "Ship identity changed.");
            Assert.That(restored.GuestIds, Is.EqualTo(accepted.GuestIds), "Passengers changed.");
            for (int guest = 0; guest < accepted.GuestCount; guest++)
                Assert.That(restored.GetRequests(guest), Is.EqualTo(accepted.GetRequests(guest)), "Requests changed.");
        }

        static void AssertServed(GuestServiceController guests, ShipOffer offer)
        {
            Assert.That(guests.IsRunning, Is.True);
            Assert.That(guests.WaveId, Is.EqualTo(offer.WaveId));
            var served = guests.CaptureRequests();
            Assert.That(served.Select(request => request.GuestId).Distinct().Count(), Is.EqualTo(offer.GuestCount));
            for (int guest = 0; guest < offer.GuestCount; guest++)
                Assert.That(served.Where(request => request.GuestId == offer.GuestIds[guest]).OrderBy(request => request.RequestIndex)
                    .Select(request => request.ServiceId), Is.EqualTo(offer.GetRequests(guest)));
        }

        /// <summary>Main loaded with its own temporary save; Restart reloads it like launching the game again.</summary>
        sealed class Game : IDisposable
        {
            readonly string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Ships-" + Guid.NewGuid().ToString("N"));
            readonly LoadSceneParameters load = new(LoadSceneMode.Additive);
            readonly float timeScale = Time.timeScale;
            Scene scene;
            bool giveReputation;

            public ResortGameState State { get; private set; }
            public ShipWaveController Ships { get; private set; }
            public ShipVisual Boat { get; private set; }
            public GuestServiceController Guests { get; private set; }
            public ShipOfferPanel Panel { get; private set; }
            ResortHud hud;
            BuildingUpgradePanel purchase;

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != Main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                State = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings());
                if (giveReputation)
                {
                    giveReputation = false;
                    Assert.That(State.TryBeginWave("reputation"), Is.True);
                    Assert.That(State.TryCompleteWave("reputation", 0, State.PoolReputationThreshold), Is.True);
                }
                Find<BuildingUpgradeController>().BindState(State);
                Ships = Find<ShipWaveController>();
                Boat = Find<ShipVisual>();
                Guests = Find<GuestServiceController>();
                Panel = Find<ShipOfferPanel>();
                hud = Find<ResortHud>();
                purchase = Find<BuildingUpgradePanel>();
                var settings = new SerializedObject(Ships);
                settings.FindProperty("seed").intValue = 23;
                settings.FindProperty("minGuests").intValue = 4;
                settings.FindProperty("maxGuests").intValue = 4;
                settings.FindProperty("maxRequestsPerGuest").intValue = 2;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            public IEnumerable Load(bool reputationForPool)
            {
                giveReputation = reputationForPool;
                SceneManager.sceneLoaded += BindBeforeStart;
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(Main, load);
                yield return null;
            }

            public IEnumerable Restart()
            {
                Time.timeScale = 0;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(Main, load);
                Time.timeScale = 1;
                yield return null;
            }

            /// <summary>Buys the pool through the HUD build button and the purchase panel, as the player does.</summary>
            public void BuyPool()
            {
                var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
                hud.BuildButton.OnPointerClick(pointer);
                var buy = purchase.GetComponentsInChildren<Button>(true).Single(button => button.name == "Buy");
                int coins = State.Coins;
                buy.OnPointerClick(pointer);
                buy.OnPointerClick(pointer);
                Assert.That(State.Coins, Is.EqualTo(coins - State.PoolPurchaseCost), "The pool was not bought.");
                purchase.GetComponentsInChildren<Button>(true).Single(button => button.name == "Close").OnPointerClick(pointer);
            }

            /// <summary>Serves every guest, closes the results and lets the ship sail away.</summary>
            public void FinishWave()
            {
                for (int step = 0; step < 12000 && Guests.IsRunning; step++) Guests.SendMessage("Advance", .25f);
                Assert.That(Guests.IsRunning, Is.False);
                var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
                var results = UnityEngine.Object.FindObjectsByType<WaveResultsPanel>().SingleOrDefault(panel => panel.IsVisible);
                results?.GetComponentsInChildren<Button>().Single(button => button.name == "ReturnToIsland").OnPointerClick(pointer);
                Boat.Complete();
            }

            public void Dispose()
            {
                SceneManager.sceneLoaded -= BindBeforeStart;
                if (scene.IsValid() && scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
                Time.timeScale = timeScale;
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }
    }
}
