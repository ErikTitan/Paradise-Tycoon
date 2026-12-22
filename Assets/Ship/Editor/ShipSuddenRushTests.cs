using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.WaveResults;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.Ship.Editor
{
    /// <summary>SCRUM-227: a sudden rush of six extra guests hits one building once, in the second scripted wave.</summary>
    public sealed class ShipSuddenRushTests
    {
        const string Main = "Assets/Scenes/Main.unity";
        const int RushGuests = 6;

        static int Requests(ShipOffer offer, string service) =>
            offer.RequestsPerService.Where(entry => entry.Key == service).Sum(entry => entry.Value);

        static int Requests(GuestServiceController guests, string service) =>
            guests.CaptureRequests().Count(request => request.ServiceId == service);

        static SuddenRushPanel VisiblePrompt() =>
            UnityEngine.Object.FindObjectsByType<SuddenRushPanel>().SingleOrDefault(panel => panel.IsVisible);

        static Button PromptButton(SuddenRushPanel prompt, string name) =>
            prompt.GetComponentsInChildren<Button>(true).Single(button => button.name == name);

        [UnityTest]
        public IEnumerator RegularOverloadsWarnForDifferentServicesWithoutAddingGuests()
        {
            yield return new EnterPlayMode();
            var game = new Game { CompletedWaves = 2, StartingEnergy = 0 };
            try
            {
                var loading = game.Load();
                while (loading.MoveNext()) yield return loading.Current;
                var arrival = new SerializedObject(game.GuestService);
                arrival.FindProperty("prototypeDisembarkSeconds").floatValue = 0;
                arrival.ApplyModifiedPropertiesWithoutUndo();
                game.GuestService.ServiceSpeedMultiplier = _ => .01f;
                var docking = game.AcceptAndDock();
                while (docking.MoveNext()) yield return docking.Current;
                int requests = game.GuestService.CaptureRequests().Count;
                var waiting = game.RunUntil(() => VisiblePrompt() != null, 120);
                while (waiting.MoveNext()) yield return waiting.Current;
                var first = VisiblePrompt();
                Assert.That(first, Is.Not.Null);
                Assert.That(first.TitleText, Does.StartWith("Preťažená služba:"));
                string firstService = first.TitleText;
                PromptButton(first, "RushIgnore").onClick.Invoke();
                waiting = game.RunUntil(() => VisiblePrompt() != null, 120);
                while (waiting.MoveNext()) yield return waiting.Current;
                var second = VisiblePrompt();
                Assert.That(second, Is.Not.Null);
                Assert.That(second.TitleText, Is.Not.EqualTo(firstService));
                Assert.That(PromptButton(second, "RushBoost").interactable, Is.False);
                Assert.That(game.GuestService.CaptureRequests().Count, Is.EqualTo(requests));
                Assert.That(game.Ships.RushServiceId, Is.Null);
                Assert.That(game.State.Energy, Is.Zero);
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator TheSecondWaveGetsOneRushThatCountsLikeNormalDemandAndNeedsNoEnergy()
        {
            yield return new EnterPlayMode();
            var game = new Game { CompletedWaves = 1, StartingEnergy = 0 };
            try
            {
                yield return game.Load();
                var offer = game.Ships.CurrentOffer;
                Assert.That(offer.WaveId, Is.EqualTo("wave-002"));
                // The forecast shows the table's 16 drinks; the surprise is not in it.
                Assert.That(Requests(offer, "beach_bar"), Is.EqualTo(16));
                yield return game.AcceptAndDock();
                var guests = game.GuestService;
                Assert.That(game.Ships.RushServiceId, Is.Null);
                Assert.That(VisiblePrompt(), Is.Null);
                Assert.That(guests.GuestCount, Is.EqualTo(offer.GuestCount));

                yield return game.RunUntil(() => guests.GuestCount > offer.GuestCount, 60);
                Assert.That(guests.GuestCount, Is.EqualTo(offer.GuestCount + RushGuests), "The rush did not start.");
                Assert.That(guests.GuestsOffShip * 2, Is.GreaterThanOrEqualTo(offer.GuestCount),
                    "The rush starts once half of the guests have left the ship.");
                Assert.That(game.Ships.RushServiceId, Is.EqualTo("beach_bar"));
                Assert.That(game.State.RushDone, Is.True);
                Assert.That(Requests(guests, "beach_bar"), Is.EqualTo(16 + RushGuests), "The total does not grow by six.");
                Assert.That(guests.CaptureRequests().Count, Is.EqualTo(offer.RequestCount + RushGuests));
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running), "The rush must not pause the wave.");

                var prompt = VisiblePrompt();
                Assert.That(prompt, Is.Not.Null, "The rush prompt is not shown.");
                Assert.That(prompt.TitleText, Does.Contain("Nával"));
                Assert.That(PromptButton(prompt, "RushBoost").interactable, Is.False, "Boosting with no energy.");
                Assert.That(PromptButton(prompt, "RushMoveWorker").gameObject.activeSelf, Is.False,
                    "Moving a worker is offered while workers are off.");
                PromptButton(prompt, "RushIgnore").onClick.Invoke();
                Assert.That(VisiblePrompt(), Is.Null, "Ignore must close the prompt.");

                // Closed during the rush: the six guests come back, and there is no second rush.
                game.Ships.SendMessage("OnApplicationPause", true);
                yield return game.Restart();
                guests = game.GuestService;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
                Assert.That(guests.GuestCount, Is.EqualTo(offer.GuestCount + RushGuests));
                Assert.That(game.State.RushDone, Is.True);
                for (int frame = 0; frame < 20; frame++)
                {
                    game.Advance(.5f);
                    yield return null;
                }
                Assert.That(guests.GuestCount, Is.EqualTo(offer.GuestCount + RushGuests), "A second rush started.");
                Assert.That(VisiblePrompt(), Is.Null);

                // AC8: with no energy at all, the wave still finishes and the rush requests are paid and rated.
                int coins = game.State.Coins;
                yield return game.RunUntil(() => !guests.IsRunning, 900);
                Assert.That(guests.IsRunning, Is.False, "The wave did not finish without energy.");
                var result = guests.GetComponent<WaveResultsController>().Current;
                Assert.That(result, Is.Not.Null);
                Assert.That(result.RequestedCount, Is.EqualTo(offer.RequestCount + RushGuests));
                Assert.That(result.CompletedCount, Is.EqualTo(result.RequestedCount));
                Assert.That(game.State.Coins, Is.EqualTo(coins + result.Coins));
                Assert.That(game.State.Energy, Is.GreaterThanOrEqualTo(0));
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator TheRushPromptCanSpeedUpTheBuildingWithEnergy()
        {
            yield return new EnterPlayMode();
            var game = new Game { CompletedWaves = 1, StartingEnergy = 100 };
            try
            {
                yield return game.Load();
                var offer = game.Ships.CurrentOffer;
                yield return game.AcceptAndDock();
                yield return game.RunUntil(() => game.GuestService.GuestCount > offer.GuestCount, 60);
                var prompt = VisiblePrompt();
                Assert.That(prompt, Is.Not.Null);
                var boost = PromptButton(prompt, "RushBoost");
                Assert.That(boost.interactable, Is.True);
                int energy = game.State.Energy;
                boost.onClick.Invoke();
                Assert.That(game.State.Energy, Is.EqualTo(energy - game.State.EnergySettings.cost));
                Assert.That(VisiblePrompt(), Is.Null, "The prompt stays open after boosting.");
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator OnlyTheSecondWaveHasARush()
        {
            yield return new EnterPlayMode();
            // Waves 1 and 3, and wave 4, which debuts the pool (a rush never shares a wave with a new service).
            foreach (int completed in new[] { 0, 2, 3 })
            {
                var game = new Game { CompletedWaves = completed, StartingEnergy = 0 };
                try
                {
                    yield return game.Load();
                    var offer = game.Ships.CurrentOffer;
                    Assert.That(offer.WaveId, Is.EqualTo(ShipOfferGenerator.WaveId(completed + 1)));
                    yield return game.AcceptAndDock();
                    var guests = game.GuestService;
                    int most = 0;
                    yield return game.RunUntil(() =>
                    {
                        if (guests.IsRunning) most = Math.Max(most, guests.GuestCount);
                        return !guests.IsRunning;
                    }, 900);
                    Assert.That(guests.IsRunning, Is.False, $"Wave {completed + 1} did not finish.");
                    Assert.That(most, Is.EqualTo(offer.GuestCount), $"Wave {completed + 1} had a rush.");
                    Assert.That(game.Ships.RushServiceId, Is.Null);
                    Assert.That(VisiblePrompt(), Is.Null);
                }
                finally { game.Dispose(); }
                yield return null;
            }
            yield return new ExitPlayMode();
        }

        /// <summary>Main with its own temporary save; Restart reloads it like launching the game again.</summary>
        sealed class Game : IDisposable
        {
            readonly string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Rush-" + Guid.NewGuid().ToString("N"));
            readonly LoadSceneParameters load = new(LoadSceneMode.Additive);
            readonly float timeScale = Time.timeScale;
            Scene scene;

            public int CompletedWaves;
            public int StartingEnergy;
            public ResortGameState State { get; private set; }
            public ShipWaveController Ships { get; private set; }
            public ShipVisual Boat { get; private set; }
            public GuestServiceController GuestService { get; private set; }

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != Main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                State = new ResortGameState(directory, buildings, 10000,
                    new ResortEconomySettings { startingEnergy = StartingEnergy }, prototypeUnlocks: true);
                for (int wave = 1; wave <= CompletedWaves; wave++)
                {
                    string id = ShipOfferGenerator.WaveId(wave);
                    if (State.HasCompletedWave(id)) continue;
                    Assert.That(State.TryBeginWave(id) && State.TryCompleteWave(id, 0), Is.True);
                }
                Find<BuildingUpgradeController>().BindState(State);
                Ships = Find<ShipWaveController>();
                Boat = Find<ShipVisual>();
                GuestService = Find<GuestServiceController>();
                var settings = new SerializedObject(Ships);
                settings.FindProperty("seed").intValue = 23;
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

            public IEnumerator AcceptAndDock()
            {
                Assert.That(Ships.Accept(), Is.True);
                Boat.Complete();
                yield return null;
                yield return null;
                Assert.That(Ships.State, Is.EqualTo(ShipWaveState.Running));
            }

            public void Advance(float seconds)
            {
                for (float done = 0; done < seconds - .001f; done += .25f)
                    GuestService.SendMessage("Advance", Mathf.Min(.25f, seconds - done));
            }

            /// <summary>Advances the wave half a second per frame, so ShipWaveController.Update can react.</summary>
            public IEnumerator RunUntil(Func<bool> done, float maxSeconds)
            {
                for (float elapsed = 0; elapsed < maxSeconds && !done(); elapsed += .5f)
                {
                    Advance(.5f);
                    yield return null;
                }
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
