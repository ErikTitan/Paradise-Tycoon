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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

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
            BuildingUpgradeController upgrades = null;
            BuildingUpgradePanel panel = null;
            ResortBuilding hotel = null;
            Button Boost() => panel.GetComponentsInChildren<Button>(true).Single(button => button.name == "Boost");
            string Label(string name) => panel.GetComponentsInChildren<TMP_Text>(true).Single(label => label.name == name).text;
            float previousTimeScale = Time.timeScale;

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                var buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings { startingEnergy = 6 });
                upgrades = Find<BuildingUpgradeController>();
                upgrades.BindState(state);
                panel = Find<BuildingUpgradePanel>();
                hotel = buildings.Single(b => b.BuildingId == "hotel");
                ships = Find<ShipWaveController>();
                boat = Find<ShipVisual>();
                guests = Find<GuestServiceController>();
                guests.ServiceSpeedMultiplier = _ => 1.25f;

                // Send an oversized group to one station so some guests have to wait.
                var offerSettings = new SerializedObject(ships);
                offerSettings.FindProperty("seed").intValue = 17;
                var services = offerSettings.FindProperty("buildings");
                services.arraySize = 1;
                services.GetArrayElementAtIndex(0).objectReferenceValue = hotel;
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

                // Reload while only part of the accepted group has left the ship.
                guests.SendMessage("Advance", .15f);
                ships.SendMessage("OnApplicationPause", true);
                string disembarking = File.ReadAllText(savePath);
                int VisibleGuests() => scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<SpriteRenderer>(true))
                    .Count(sprite => sprite.enabled && sprite.transform.parent != null &&
                        sprite.transform.parent.name.StartsWith("Guest " + waveId, StringComparison.Ordinal));
                int visible = VisibleGuests();
                Assert.That(visible, Is.InRange(1, passengers.Count - 1));
                Time.timeScale = 0;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;
                Assert.That(VisibleGuests(), Is.EqualTo(visible));
                ships.SendMessage("OnApplicationQuit");
                Assert.That(File.ReadAllText(savePath), Is.EqualTo(disembarking),
                    "Remaining departure delays, passengers and routes must survive a paused reload.");
                Time.timeScale = 1;
                bool HasWaitingGuest() => guests.CaptureRequests()
                    .Any(r => r.State == GuestRequestState.Waiting && r.WaitSeconds > 0);
                for (int step = 0; step < 300 && !HasWaitingGuest(); step++)
                    guests.SendMessage("Advance", .25f);
                Assert.That(HasWaitingGuest(), Is.True);
                Assert.That(guests.CaptureRequests().Any(r => r.State == GuestRequestState.InService), Is.True);
                float queued = guests.GetQueueSeconds("hotel");
                Assert.That(queued, Is.GreaterThan(0));
                guests.SendMessage("Advance", .25f);
                Assert.That(guests.GetQueueSeconds("hotel"), Is.EqualTo(queued + .25f).Within(.0001f));

                upgrades.SendMessage("Open", hotel);
                Assert.That(Label("CurrentHeading"), Does.Not.Contain("Manažér"));
                Assert.That(Label("Current"), Does.Contain("9,6 s"));
                Assert.That(Label("Price"), Does.Contain("Cena: 3"));
                Assert.That(Boost().interactable, Is.True);
                Boost().onClick.Invoke();
                Boost().onClick.Invoke();
                Assert.That(state.Energy, Is.EqualTo(3), "Two taps must only charge once.");
                Assert.That(Boost().interactable, Is.False);
                Assert.That(Label("Current"), Does.Contain("4,8 s"));
                Assert.That(Label("Next"), Does.Contain("15 s"));
                var others = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<ResortBuilding>())
                    .Where(b => b != hotel && b.CurrentService != null).ToArray();
                upgrades.SendMessage("Open", others[0]);
                Assert.That(Boost().interactable, Is.True, "Each service has its own effect.");
                Boost().onClick.Invoke();
                Assert.That(state.Energy, Is.Zero);
                upgrades.SendMessage("Open", others[1]);
                // SCRUM-241: without energy the button offers a simulated video instead of a boost.
                Assert.That(Boost().interactable, Is.True);
                Assert.That(Boost().GetComponentInChildren<TMPro.TMP_Text>().text, Does.Contain("video"));
                Assert.That(Label("Feedback"), Is.Empty);
                guests.SendMessage("Advance", .25f);

                ships.SendMessage("OnApplicationPause", true);
                string pausedSave = File.ReadAllText(savePath);
                float pausedQueue = guests.GetQueueSeconds("hotel");
                guests.SendMessage("Advance", 60f);
                Assert.That(guests.GetQueueSeconds("hotel"), Is.EqualTo(pausedQueue));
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
                Assert.That(guests.GetQueueSeconds("hotel"), Is.EqualTo(pausedQueue).Within(.0001f));
                Assert.That(guests.GetQueueSeconds("restaurant"), Is.Zero);
                ships.SendMessage("OnApplicationQuit");
                // Identical progress includes each position, the queue order, wait times and unfinished service.
                Assert.That(File.ReadAllText(savePath), Is.EqualTo(pausedSave));

                upgrades.SendMessage("Open", hotel);
                Assert.That(state.Energy, Is.Zero);
                Assert.That(Boost().interactable, Is.False);
                Assert.That(Label("Next"), Does.Contain("15 s"));
                Time.timeScale = 1;
                var serving = guests.CaptureRequests().Where(r => r.State == GuestRequestState.InService)
                    .Select(r => r.GuestId).ToArray();
                Assert.That(serving, Is.Not.Empty);
                guests.SendMessage("Advance", 4.75f);
                Assert.That(guests.CaptureRequests().Where(r => serving.Contains(r.GuestId))
                    .All(r => r.State == GuestRequestState.Completed), Is.True, "Hotel requests take 4.8 s at 2× speed.");
                // Keep guests on their return route so the wave outlasts the boost on this small map.
                var guestSettings = new SerializedObject(guests);
                var walkSpeed = guestSettings.FindProperty("walkSpeed");
                float normalSpeed = walkSpeed.floatValue;
                walkSpeed.floatValue = .1f;
                guestSettings.ApplyModifiedPropertiesWithoutUndo();
                guests.SendMessage("Advance", 9.75f);
                upgrades.SendMessage("Open", hotel);
                Assert.That(Label("Next"), Does.Contain("1 s"));
                guests.SendMessage("Advance", .25f);
                upgrades.SendMessage("Open", hotel);
                Assert.That(Label("Current"), Does.Contain("9,6 s"));
                Assert.That(Label("Next"), Does.Contain("skončilo"));
                Assert.That(Boost().interactable, Is.False);
                walkSpeed.floatValue = normalSpeed;
                guestSettings.ApplyModifiedPropertiesWithoutUndo();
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
