using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Ship;
using ParadiseTycoon.WaveResults;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace ParadiseTycoon.GameState.Editor
{
    public sealed class ActiveWavePersistenceTests
    {
        [UnityTest]
        public IEnumerator AcceptedShipAndInProgressServiceResumeAfterBackgroundAndQuit()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-" + Guid.NewGuid().ToString("N"));
            string savePath = Path.Combine(directory, ResortGameState.SaveFileName);
            var load = new LoadSceneParameters(LoadSceneMode.Additive);
            Scene scene = default;
            ResortGameState state = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            GuestServiceController guests = null;
            float previousTimeScale = Time.timeScale;

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings());
                Find<BuildingUpgradeController>().BindState(state);
                ships = Find<ShipWaveController>();
                boat = Find<ShipVisual>();
                guests = Find<GuestServiceController>();

                // Send an oversized group to one station so some guests have to wait.
                var offerSettings = new SerializedObject(ships);
                offerSettings.FindProperty("seed").intValue = 17;
                var services = offerSettings.FindProperty("buildings");
                services.arraySize = 1;
                services.GetArrayElementAtIndex(0).objectReferenceValue = buildings.Single(b => b.BuildingId == "hotel");
                offerSettings.FindProperty("minGuests").intValue = 14;
                offerSettings.FindProperty("maxGuests").intValue = 14;
                offerSettings.ApplyModifiedPropertiesWithoutUndo();
            }

            SceneManager.sceneLoaded += BindBeforeStart;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;
                Assert.That(ships.Accept(), Is.True);
                string waveId = ships.CurrentOffer.WaveId;
                var passengers = ships.CurrentOffer.CreatePassengers();
                yield return null;

                Time.timeScale = 0;
                ships.SendMessage("OnApplicationQuit");
                var position = boat.transform.position;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;

                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Arriving));
                Assert.That(ships.CurrentOffer.WaveId, Is.EqualTo(waveId));
                Assert.That(ships.CurrentOffer.CreatePassengers().Select(g => g.guestId),
                    Is.EqualTo(passengers.Select(g => g.guestId)));
                for (int i = 0; i < passengers.Count; i++)
                    Assert.That(ships.CurrentOffer.GetRequests(i), Is.EqualTo(passengers[i].serviceIds));
                Assert.That(Vector3.Distance(boat.transform.position, position), Is.LessThan(.0001f));
                Assert.That(state.TryPurchaseUpgrade("hotel", 1, 450), Is.False);

                Time.timeScale = 1;
                boat.Complete();
                yield return null;
                yield return null;
                Assert.That(guests.IsRunning, Is.True);
                bool HasWaitingGuest() => guests.CaptureRequests()
                    .Any(r => r.State == GuestRequestState.Waiting && r.WaitSeconds > 0);
                for (int step = 0; step < 300 && !HasWaitingGuest(); step++)
                    guests.SendMessage("Advance", .25f);
                Assert.That(HasWaitingGuest(), Is.True);
                Assert.That(guests.CaptureRequests().Any(r => r.State == GuestRequestState.InService), Is.True);

                ships.SendMessage("OnApplicationPause", true);
                string pausedSave = File.ReadAllText(savePath);
                guests.SendMessage("Advance", 60f);
                ships.SendMessage("OnApplicationQuit");
                Assert.That(File.ReadAllText(savePath), Is.EqualTo(pausedSave));

                Time.timeScale = 0;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return new WaitForSecondsRealtime(.1f);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;

                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Running));
                Assert.That(boat.IsDocked, Is.True);
                Assert.That(state.ActiveWaveId, Is.EqualTo(waveId));
                Assert.That(guests.CaptureRequests().Count, Is.EqualTo(14));
                Assert.That(HasWaitingGuest(), Is.True);
                ships.SendMessage("OnApplicationQuit");
                // Identical progress includes each position, the queue order, wait times and unfinished service.
                Assert.That(File.ReadAllText(savePath), Is.EqualTo(pausedSave));

                Time.timeScale = 1;
                for (int step = 0; step < 300 && guests.IsRunning; step++)
                    guests.SendMessage("Advance", 1f);
                Assert.That(guests.IsRunning, Is.False);
                Assert.That(state.CompletedWaves, Is.EqualTo(1));
                int earnedReputation = guests.GetComponent<WaveResultsController>().Current.Reputation;
                Assert.That(state.Reputation, Is.EqualTo(earnedReputation));
                Assert.That(state.Coins, Is.GreaterThan(10000));

                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;
                Assert.That(ships.CurrentOffer.WaveId, Is.EqualTo("wave-002"));
                Assert.That(state.Reputation, Is.EqualTo(earnedReputation));
                Assert.That(state.TryCompleteWave(waveId, 100, earnedReputation), Is.False);
            }
            finally
            {
                SceneManager.sceneLoaded -= BindBeforeStart;
                if (scene.IsValid() && scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
                Time.timeScale = previousTimeScale;
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return new ExitPlayMode();
        }
    }
}
