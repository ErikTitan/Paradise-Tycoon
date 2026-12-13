using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace ParadiseTycoon.Ship.Editor
{
    /// <summary>SCRUM-195: the prototype plays eight scripted, growing waves from the build document table.</summary>
    public sealed class ShipScriptedWaveTests
    {
        const string Main = "Assets/Scenes/Main.unity";
        static readonly string[] Start = { "hotel", "restaurant", "beach_bar" };
        static readonly string[] All = { "hotel", "restaurant", "beach_bar", "pool", "bungalow" };

        static int Requests(ShipOffer offer, string service) =>
            offer.RequestsPerService.Where(entry => entry.Key == service).Sum(entry => entry.Value);

        static void AssertGuestsAreValid(ShipOffer offer)
        {
            for (int guest = 0; guest < offer.GuestCount; guest++)
            {
                var requests = offer.GetRequests(guest);
                Assert.That(requests.Count, Is.GreaterThan(0), "A guest without requests.");
                Assert.That(requests.Distinct().Count(), Is.EqualTo(requests.Count), "A guest asks for a service twice.");
            }
            int most = Enumerable.Range(0, offer.GuestCount).Max(g => offer.GetRequests(g).Count);
            int least = Enumerable.Range(0, offer.GuestCount).Min(g => offer.GetRequests(g).Count);
            Assert.That(most - least, Is.LessThanOrEqualTo(1), "Requests are not spread evenly over the guests.");
        }

        [Test]
        public void EveryTableWaveIsBuiltExactlyWhenAllServicesAreOwned()
        {
            var table = ScriptedWave.PrototypeTable();
            Assert.That(table.Length, Is.EqualTo(8));
            Assert.That(table.Select(w => w.Total), Is.Ordered, "Waves must not shrink.");
            var generator = new ShipOfferGenerator(7, 3, 6, 2);
            for (int wave = 1; wave <= table.Length; wave++)
            {
                var row = table[wave - 1];
                var offer = generator.FromScript(row, All, wave);
                Assert.That(offer.WaveId, Is.EqualTo(ShipOfferGenerator.WaveId(wave)));
                Assert.That(offer.GuestCount, Is.EqualTo(row.guests), $"Wave {wave} guests.");
                foreach (string service in All)
                    Assert.That(Requests(offer, service), Is.EqualTo(row.Demand(service)), $"Wave {wave} {service}.");
                AssertGuestsAreValid(offer);
            }
        }

        [Test]
        public void UnboughtServicesAreLeftOutAndTheWaveShrinksWithThem()
        {
            var row = ScriptedWave.PrototypeTable()[4];
            var offer = new ShipOfferGenerator(3, 3, 6, 2).FromScript(row, Start, 5);
            Assert.That(Requests(offer, "pool"), Is.Zero, "WR9: a locked or unbought service is never requested.");
            foreach (string service in Start) Assert.That(Requests(offer, service), Is.EqualTo(row.Demand(service)));
            // 60 of 76 requests -> 34 * 60 / 76 = 27 guests.
            Assert.That(offer.GuestCount, Is.EqualTo(27));
            AssertGuestsAreValid(offer);
        }

        [Test]
        public void ALateDebutIsStillGentleAndTheTableDebutsStayAsWritten()
        {
            var table = ScriptedWave.PrototypeTable();
            var services = Start.Append("pool").ToArray();
            var generator = new ShipOfferGenerator(5, 3, 6, 2);
            // Wave 4 already writes half the others' volume for the pool.
            Assert.That(Requests(generator.FromScript(table[3], services, 4, "pool"), "pool"), Is.EqualTo(8));
            // Bought only after wave 5: wave 6 would ask for 20, the debut asks for half of (25 + 28 + 22) / 3.
            var late = generator.FromScript(table[5], services, 6, "pool");
            Assert.That(Requests(late, "pool"), Is.EqualTo(13));
            Assert.That(Requests(late, "hotel"), Is.EqualTo(25), "The other services keep their volume.");
            // The bungalows debut in wave 7 with the table's 10.
            Assert.That(Requests(generator.FromScript(table[6], All, 7, "bungalow"), "bungalow"), Is.EqualTo(10));
        }

        [Test]
        public void TheSameSeedGivesTheSameShip()
        {
            var row = ScriptedWave.PrototypeTable()[2];
            var first = new ShipOfferGenerator(11, 3, 6, 2).FromScript(row, Start, 3);
            var second = new ShipOfferGenerator(11, 3, 6, 2).FromScript(row, Start, 3);
            AssertSameShip(second, first);
            Assert.That(new ShipOfferGenerator(11, 3, 6, 2).FromScript(row, new[] { "spa" }, 3), Is.Null,
                "A service outside the table gives no scripted ship.");
        }

        [UnityTest]
        public IEnumerator TheFirstShipIsWaveOneAndARejectedShipBringsTheSameWaveAgain()
        {
            yield return new EnterPlayMode();
            var game = new Game();
            try
            {
                yield return game.Load();
                var ships = game.Ships;
                var row = ScriptedWave.PrototypeTable()[0];
                Assert.That(ships.ScriptedWaveCount, Is.EqualTo(8));
                Assert.That(ships.WaveNumber, Is.EqualTo(1));
                var first = ships.CurrentOffer;
                foreach (string service in Start) Assert.That(Requests(first, service), Is.EqualTo(row.Demand(service)));
                Assert.That(first.GuestCount, Is.EqualTo(row.guests));

                Assert.That(ships.Reject(), Is.True);
                var again = ships.CurrentOffer;
                Assert.That(again.WaveId, Is.EqualTo(first.WaveId));
                foreach (string service in Start) Assert.That(Requests(again, service), Is.EqualTo(row.Demand(service)));
                Assert.That(Enumerable.Range(0, again.GuestCount).Select(g => string.Join(",", again.GetRequests(g))),
                    Is.Not.EqualTo(Enumerable.Range(0, first.GuestCount).Select(g => string.Join(",", first.GetRequests(g)))),
                    "Rejecting should reshuffle the guests.");

                // Closed while the accepted ship is sailing in: the same ship comes back.
                Assert.That(ships.Accept(), Is.True);
                ships.SendMessage("OnApplicationPause", true);
                yield return game.Restart();
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Arriving));
                AssertSameShip(game.Ships.CurrentOffer, again);
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AfterTheFinaleTheLastWaveRepeatsWithOwnedServicesOnly()
        {
            yield return new EnterPlayMode();
            var game = new Game { CompletedWaves = 8 };
            try
            {
                yield return game.Load();
                var row = ScriptedWave.PrototypeTable()[7];
                var offer = game.Ships.CurrentOffer;
                Assert.That(game.Ships.WaveNumber, Is.EqualTo(9));
                Assert.That(offer.WaveId, Is.EqualTo("wave-009"));
                foreach (string service in Start) Assert.That(Requests(offer, service), Is.EqualTo(row.Demand(service)));
                Assert.That(Requests(offer, "pool") + Requests(offer, "bungalow"), Is.Zero, "Unlocked but not bought.");
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator TheMvpKeepsRandomShips()
        {
            yield return new EnterPlayMode();
            var game = new Game { Prototype = false };
            try
            {
                yield return game.Load();
                Assert.That(game.Ships.ScriptedWaveCount, Is.Zero);
                Assert.That(game.Ships.CurrentOffer.GuestCount, Is.InRange(3, 6));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        static void AssertSameShip(ShipOffer restored, ShipOffer accepted)
        {
            Assert.That(restored.WaveId, Is.EqualTo(accepted.WaveId));
            Assert.That(restored.GuestIds, Is.EqualTo(accepted.GuestIds));
            for (int guest = 0; guest < accepted.GuestCount; guest++)
                Assert.That(restored.GetRequests(guest), Is.EqualTo(accepted.GetRequests(guest)));
        }

        /// <summary>Main with its own temporary save; Restart reloads it like launching the game again.</summary>
        sealed class Game : IDisposable
        {
            readonly string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Script-" + Guid.NewGuid().ToString("N"));
            readonly LoadSceneParameters load = new(LoadSceneMode.Additive);
            readonly float timeScale = Time.timeScale;
            Scene scene;

            public bool Prototype = true;
            public int CompletedWaves;
            public ShipWaveController Ships { get; private set; }

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != Main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                var state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings(), prototypeUnlocks: Prototype);
                for (int wave = 1; wave <= CompletedWaves; wave++)
                {
                    string id = ShipOfferGenerator.WaveId(wave);
                    if (state.HasCompletedWave(id)) continue;
                    Assert.That(state.TryBeginWave(id) && state.TryCompleteWave(id, 0), Is.True);
                }
                Find<BuildingUpgradeController>().BindState(state);
                Ships = Find<ShipWaveController>();
                var settings = new SerializedObject(Ships);
                settings.FindProperty("seed").intValue = 19;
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
