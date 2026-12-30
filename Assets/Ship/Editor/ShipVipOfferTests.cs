using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace ParadiseTycoon.Ship.Editor
{
    /// <summary>
    /// SCRUM-206: a VIP guest in the ship offer. Use cases "Prezrieť ponuku lode s VIP" (+ VIP requests),
    /// "Prijať loď s VIP hosťom" and "Odmietnuť loď s VIP hosťom" (+ another offered ship).
    /// </summary>
    public sealed class ShipVipOfferTests
    {
        const string Main = "Assets/Scenes/Main.unity";
        static readonly string[] Start = { "hotel", "restaurant", "beach_bar" };

        static ShipOffer Scripted(int wave, string[] services, int seed = 3, string newService = null) =>
            new ShipOfferGenerator(seed, 3, 6, 2).FromScript(ScriptedWave.PrototypeTable()[wave - 1], services, wave, newService);

        static string Counts(ShipOffer offer) =>
            string.Join(",", offer.RequestsPerService.OrderBy(e => e.Key).Select(e => e.Key + "=" + e.Value));

        // ---------- SCRUM-215: generate a VIP among the passengers ----------

        [Test]
        public void TheVipIsAPassengerWithOwnedServicesAndTheShipKeepsItsSize()
        {
            var profiles = VipProfile.DefaultTable();
            for (int seed = 1; seed <= 30; seed++)
            {
                var ordinary = Scripted(3, Start, seed);
                var offer = new ShipOfferGenerator(seed, 3, 6, 2).WithVip(ordinary, profiles, 1);
                Assert.That(offer.Vip, Is.Not.Null, "Chance 1 always gives a VIP.");
                Assert.That(profiles.Select(p => p.id), Does.Contain(offer.Vip.TypeId));
                Assert.That(offer.Vip.GuestId, Is.EqualTo(offer.GuestIds[offer.Vip.Index]));
                Assert.That(offer.Vip.Requests, Is.EqualTo(offer.GetRequests(offer.Vip.Index)));
                Assert.That(offer.Vip.Requests.Count, Is.GreaterThanOrEqualTo(2), "A VIP has more than one request.");
                Assert.That(offer.Vip.Requests, Is.SubsetOf(Start), "A VIP only asks for owned services.");
                Assert.That(offer.GuestIds, Is.EqualTo(ordinary.GuestIds));
                Assert.That(Counts(offer), Is.EqualTo(Counts(ordinary)), "The VIP must not change the wave.");
            }
        }

        [Test]
        public void TheNewServiceKeepsItsMildDebutDemand()
        {
            var services = Start.Append("pool").ToArray();
            for (int seed = 1; seed <= 30; seed++)
            {
                var ordinary = Scripted(4, services, seed, "pool");
                var offer = new ShipOfferGenerator(seed, 3, 6, 2).WithVip(ordinary, VipProfile.DefaultTable(), 1, "pool");
                Assert.That(offer.Vip == null || !offer.Vip.Requests.Contains("pool"), Is.True,
                    "A guest who brings the new service is never the VIP.");
                Assert.That(Counts(offer), Is.EqualTo(Counts(ordinary)));
            }
        }

        [Test]
        public void TheChanceDecidesAndTheSameSeedRepeatsTheOffer()
        {
            var profiles = VipProfile.DefaultTable();
            var never = new ShipOfferGenerator(5, 3, 6, 2);
            var first = new ShipOfferGenerator(5, 3, 6, 2);
            var second = new ShipOfferGenerator(5, 3, 6, 2);
            int vips = 0;
            for (int i = 0; i < 40; i++)
            {
                var offer = Scripted(2, Start, i + 1);
                Assert.That(never.WithVip(offer, profiles, 0).Vip, Is.Null, "Chance 0 never gives a VIP.");
                var a = first.WithVip(offer, profiles, .4);
                var b = second.WithVip(offer, profiles, .4);
                Assert.That(a.Vip?.Index, Is.EqualTo(b.Vip?.Index), "The same seed must repeat the VIP.");
                Assert.That(a.Vip?.TypeId, Is.EqualTo(b.Vip?.TypeId));
                if (a.Vip != null) vips++;
            }
            Assert.That(vips, Is.InRange(6, 26), "Roughly 40 % of the ships carry a VIP.");
        }

        // ---------- SCRUM-217: the VIP travels with the accepted passengers ----------

        [Test]
        public void PassengersCarryTheVipAndRebuildTheSameShip()
        {
            var offer = new ShipOfferGenerator(9, 3, 6, 2).WithVip(Scripted(3, Start), VipProfile.DefaultTable(), 1);
            var passengers = offer.CreatePassengers();
            Assert.That(passengers.Count(p => !string.IsNullOrEmpty(p.vipType)), Is.EqualTo(1));
            Assert.That(passengers[offer.Vip.Index].vipType, Is.EqualTo(offer.Vip.TypeId));

            var restored = ShipOffer.FromPassengers(offer.WaveId, passengers);
            Assert.That(restored.Vip.Index, Is.EqualTo(offer.Vip.Index));
            Assert.That(restored.Vip.TypeId, Is.EqualTo(offer.Vip.TypeId));
            Assert.That(restored.Vip.Requests, Is.EqualTo(offer.Vip.Requests));

            // Passengers saved before VIPs existed have no type: an ordinary ship.
            foreach (var passenger in passengers) passenger.vipType = null;
            Assert.That(ShipOffer.FromPassengers(offer.WaveId, passengers).Vip, Is.Null);
        }

        // ---------- In the game: offer, reject, accept, restart ----------

        [UnityTest]
        public IEnumerator TheOfferShowsTheVipBeforeTheDecisionAndRejectingChangesNothing()
        {
            yield return new EnterPlayMode();
            var game = new Game { VipChance = 1, VipFirstWave = 1 };
            try
            {
                yield return game.Load();
                var ships = game.Ships;
                var offer = ships.CurrentOffer;
                Assert.That(offer.Vip, Is.Not.Null);
                var lines = game.Panel.ServicesText.Split('\n');
                Assert.That(lines[0], Does.Contain("VIP: " + ships.VipName(offer.Vip.TypeId)));
                // Each VIP request is marked on its service line, and only those lines are marked.
                var marked = lines.Skip(1).Where(line => line.Contains("VIP")).ToArray();
                Assert.That(marked.Length, Is.EqualTo(offer.Vip.Requests.Count));
                Assert.That(ships.VipName(offer.Vip.TypeId), Is.Not.EqualTo(offer.Vip.TypeId), "Shown by its Slovak name.");

                var state = game.State;
                var before = (state.Coins, state.Reputation, state.ResortValue, state.CompletedWaves, state.Energy);
                Assert.That(ships.Reject(), Is.True);
                Assert.That((state.Coins, state.Reputation, state.ResortValue, state.CompletedWaves, state.Energy),
                    Is.EqualTo(before), "Rejecting a VIP ship keeps coins, reputation, resort value and wave progress.");
                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered), "Another ship is offered.");
                Assert.That(ships.CurrentOffer.WaveId, Is.EqualTo(offer.WaveId));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator TheFirstWaveHasNoVipAndShipsWithoutVipsStayOrdinary()
        {
            yield return new EnterPlayMode();
            var game = new Game { VipChance = 1, VipFirstWave = 2 };
            try
            {
                yield return game.Load();
                Assert.That(game.Ships.CurrentOffer.Vip, Is.Null, "Wave 1 stays an ordinary introduction.");
                Assert.That(game.Panel.ServicesText, Does.Not.Contain("VIP"));
                Assert.That(game.Panel.SummaryText, Does.Not.Contain("VIP"));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AnAcceptedVipShipComesBackAfterARestartWithoutANewDraw()
        {
            yield return new EnterPlayMode();
            var game = new Game { VipChance = 1, VipFirstWave = 1 };
            try
            {
                yield return game.Load();
                var accepted = game.Ships.CurrentOffer;
                Assert.That(accepted.Vip, Is.Not.Null);
                Assert.That(game.Ships.Accept(), Is.True);
                game.Ships.SendMessage("OnApplicationPause", true);

                // With VIPs switched off a new draw could not have a VIP, so a VIP after the restart is the saved one.
                game.VipChance = 0;
                yield return game.Restart();
                var restored = game.Ships.CurrentOffer;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Arriving));
                Assert.That(restored.GuestIds, Is.EqualTo(accepted.GuestIds));
                Assert.That(restored.Vip, Is.Not.Null);
                Assert.That(restored.Vip.GuestId, Is.EqualTo(accepted.Vip.GuestId));
                Assert.That(restored.Vip.TypeId, Is.EqualTo(accepted.Vip.TypeId));
                Assert.That(restored.Vip.Requests, Is.EqualTo(accepted.Vip.Requests));

                // The guest service receives the passengers, the VIP included.
                game.Boat.Complete();
                yield return null;
                yield return null;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
                Assert.That(game.GuestService.CaptureRequests().Count(r => r.GuestId == accepted.Vip.GuestId),
                    Is.EqualTo(accepted.Vip.Requests.Count));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AnOlderSaveLoadsAsAnOrdinaryShipAndASaveWithTwoVipsIsRefused()
        {
            yield return new EnterPlayMode();
            var game = new Game { VipChance = 1, VipFirstWave = 1 };
            try
            {
                yield return game.Load();
                var accepted = game.Ships.CurrentOffer;
                Assert.That(game.Ships.Accept(), Is.True);
                game.Ships.SendMessage("OnApplicationPause", true);
                string saved = File.ReadAllText(game.SavePath);
                Assert.That(saved, Does.Contain("\"vipType\":\"" + accepted.Vip.TypeId + "\""));

                // A save written before VIPs has no vipType at all.
                File.WriteAllText(game.SavePath, Regex.Replace(saved, ",\"vipType\":\"[^\"]*\"", ""));
                yield return game.Restart();
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Arriving));
                Assert.That(game.Ships.CurrentOffer.GuestIds, Is.EqualTo(accepted.GuestIds));
                Assert.That(game.Ships.CurrentOffer.Vip, Is.Null);

                // Every passenger a VIP: the active wave is invalid, so the accepted ship is not restored.
                File.WriteAllText(game.SavePath, Regex.Replace(saved, "\"vipType\":\"[^\"]*\"", "\"vipType\":\"investor\""));
                yield return game.Restart();
                Assert.That(game.Ships.State, Is.Not.EqualTo(ShipWaveState.Arriving));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        /// <summary>Main with its own temporary save; Restart reloads it like launching the game again.</summary>
        sealed class Game : IDisposable
        {
            readonly string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Vip-" + Guid.NewGuid().ToString("N"));
            readonly LoadSceneParameters load = new(LoadSceneMode.Additive);
            readonly float timeScale = Time.timeScale;
            Scene scene;

            public float VipChance;
            public int VipFirstWave = 1;
            public string SavePath => Path.Combine(directory, ResortGameState.SaveFileName);
            public ResortGameState State { get; private set; }
            public ShipWaveController Ships { get; private set; }
            public ShipOfferPanel Panel { get; private set; }
            public ShipVisual Boat { get; private set; }
            public GuestServiceController GuestService { get; private set; }

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != Main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                State = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings(), prototypeUnlocks: true);
                Find<BuildingUpgradeController>().BindState(State);
                Ships = Find<ShipWaveController>();
                Panel = Find<ShipOfferPanel>();
                Boat = Find<ShipVisual>();
                GuestService = Find<GuestServiceController>();
                var settings = new SerializedObject(Ships);
                settings.FindProperty("seed").intValue = 23;
                settings.FindProperty("vipChance").floatValue = VipChance;
                settings.FindProperty("vipFirstWave").intValue = VipFirstWave;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            public IEnumerator Load()
            {
                SceneManager.sceneLoaded += BindBeforeStart;
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(Main, load);
                yield return null;
            }

            public IEnumerator Restart()
            {
                Time.timeScale = 0;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(Main, load);
                Time.timeScale = 1;
                yield return null;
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
