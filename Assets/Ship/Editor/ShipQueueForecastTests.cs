using System;
using System.Collections;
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
    /// <summary>SCRUM-239: the ship offer marks services that will probably get a queue.</summary>
    public sealed class ShipQueueForecastTests
    {
        const string Main = "Assets/Scenes/Main.unity";
        const string Warning = "hrozí rad";

        [Test]
        public void ServableCountsEmptySeatsAndFinishedGuests()
        {
            // Beach Bar level 1 today: 4 seats, 4 s per drink, 30 s arrival + 10 s walking.
            Assert.That(ShipQueueForecast.Servable(4, 4, 1, 40), Is.EqualTo(44).Within(1e-9));
            Assert.That(ShipQueueForecast.QueueLikely(16, 44, 1), Is.False);
            // The build document's Beach Bar: 3 seats, 12 s, 65 s arrival + 10 s walking.
            double document = ShipQueueForecast.Servable(3, 12, 1, 75);
            Assert.That(document, Is.EqualTo(21.75).Within(1e-9));
            Assert.That(ShipQueueForecast.QueueLikely(25, document, 1), Is.True);
            // A missing worker (0.33 speed) makes the same demand a queue.
            Assert.That(ShipQueueForecast.QueueLikely(16, ShipQueueForecast.Servable(3, 12, .33f, 75), 1), Is.True);
            Assert.That(ShipQueueForecast.QueueLikely(5, 0, 1), Is.True, "A closed building cannot serve anyone.");
            Assert.That(ShipQueueForecast.QueueLikely(0, 0, 1), Is.False, "No requests, no queue.");
        }

        [UnityTest]
        public IEnumerator TheOfferMarksLikelyQueuesAndRefreshesWithoutChangingTheShip()
        {
            yield return new EnterPlayMode();
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Forecast-" + Guid.NewGuid().ToString("N"));
            ShipWaveController ships = null;
            ShipOfferPanel panel = null;
            Scene scene = default;
            void Bind(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != Main) return;
                scene = loaded;
                var roots = loaded.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                var state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings(), prototypeUnlocks: true);
                // Wave 2 of the table: 12 hotel, 16 drinks and 10 restaurant requests.
                Assert.That(state.TryBeginWave("wave-001") && state.TryCompleteWave("wave-001", 0), Is.True);
                Find<BuildingUpgradeController>().BindState(state);
                ships = Find<ShipWaveController>();
                panel = Find<ShipOfferPanel>();
            }
            SceneManager.sceneLoaded += Bind;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(Main, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
                var offer = ships.CurrentOffer;
                Assert.That(offer.WaveId, Is.EqualTo("wave-002"));
                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered));
                // Today's buildings handle wave 2 easily: no warning.
                Assert.That(panel.ServicesText, Does.Not.Contain(Warning));

                // The Beach Bar is the busiest service in wave 2. A threshold between its load and the others' flags
                // only the Beach Bar, whatever the arrival time and building tuning are.
                double bar = ships.ForecastLoad("beach_bar");
                double others = Math.Max(ships.ForecastLoad("hotel"), ships.ForecastLoad("restaurant"));
                Assert.That(bar, Is.GreaterThan(others));
                Assert.That(bar, Is.LessThan(1), "Wave 2 should not overload the Beach Bar with today's buildings.");
                var settings = new SerializedObject(ships);
                settings.FindProperty("forecastWarningLoad").floatValue = (float)((bar + others) / 2);
                settings.ApplyModifiedPropertiesWithoutUndo();
                ships.SendMessage("RefreshForecast");
                Assert.That(ships.QueueLikely("beach_bar"), Is.True);
                Assert.That(ships.QueueLikely("hotel"), Is.False);
                Assert.That(ships.QueueLikely("restaurant"), Is.False);
                var flagged = panel.ServicesText.Split('\n').Where(line => line.Contains(Warning)).ToArray();
                Assert.That(flagged.Length, Is.EqualTo(1));
                Assert.That(ReferenceEquals(ships.CurrentOffer, offer), Is.True, "Refreshing the forecast changed the ship.");
                Assert.That(ships.CurrentOffer.RequestCount, Is.EqualTo(offer.RequestCount));
            }
            finally
            {
                SceneManager.sceneLoaded -= Bind;
                if (scene.IsValid() && scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return new ExitPlayMode();
        }
    }
}
