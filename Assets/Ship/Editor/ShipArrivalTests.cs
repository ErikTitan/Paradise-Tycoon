using System;
using System.Collections;
using System.IO;
using System.Linq;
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
    /// <summary>SCRUM-186/236: in the prototype guests leave the docked ship gradually, and a restore keeps that order.</summary>
    public sealed class ShipArrivalTests
    {
        const string Main = "Assets/Scenes/Main.unity";

        // ---------- SCRUM-236: guests leave the ship over tens of seconds ----------

        [UnityTest]
        public IEnumerator GuestsLeaveTheShipEvenlyAndARestoreLetsNobodyOffTwice()
        {
            yield return new EnterPlayMode();
            var game = new Game { Guests = 6 };
            try
            {
                yield return game.Load();
                yield return game.AcceptAndDock();
                var guests = game.GuestService;

                // 6 guests over 30 s: one leaves every 6 s, the first at once.
                Assert.That(guests.GuestsOffShip, Is.EqualTo(1));
                game.Advance(3);
                Assert.That(guests.GuestsOffShip, Is.EqualTo(1));
                game.Advance(6);
                Assert.That(guests.GuestsOffShip, Is.EqualTo(2));
                game.Advance(4);
                Assert.That(guests.GuestsOffShip, Is.EqualTo(3));
                Assert.That(guests.AllGuestsOffShip, Is.False);

                // Closed while half of them are still on board.
                var accepted = game.Ships.CurrentOffer;
                game.Ships.SendMessage("OnApplicationPause", true);
                yield return game.Restart();
                guests = game.GuestService;
                Assert.That(game.Ships.State, Is.EqualTo(ShipWaveState.Running));
                Assert.That(game.Ships.CurrentOffer.WaveId, Is.EqualTo(accepted.WaveId));
                Assert.That(guests.GuestsOffShip, Is.EqualTo(3), "Restored guests left the ship again.");
                Assert.That(guests.CaptureRequests().Select(request => request.GuestId).Distinct().Count(), Is.EqualTo(6));

                game.Advance(12);
                Assert.That(guests.GuestsOffShip, Is.EqualTo(5));
                game.Advance(6);
                Assert.That(guests.AllGuestsOffShip, Is.True);
                yield return null;
                Assert.That(game.Hud.StatusText, Is.EqualTo("Všetci hostia sú na ostrove."));
                Assert.That(guests.CaptureRequests().Count, Is.EqualTo(accepted.RequestCount), "Requests changed.");
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator ASingleGuestLeavesAtOnce()
        {
            yield return new EnterPlayMode();
            var game = new Game { Guests = 1 };
            try
            {
                yield return game.Load();
                yield return game.AcceptAndDock();
                Assert.That(game.GuestService.GuestsOffShip, Is.EqualTo(1));
                Assert.That(game.GuestService.AllGuestsOffShip, Is.True);
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator AQueueCanFormWhileGuestsAreStillLeaving()
        {
            yield return new EnterPlayMode();
            // Restaurant Lv1 serves ~1 guest/s (5 places, 5 s); 24 guests over 12 s arrive at ~2/s.
            var game = new Game { Guests = 24, Services = new[] { "restaurant" }, DisembarkSeconds = 12 };
            try
            {
                yield return game.Load();
                yield return game.AcceptAndDock();
                bool queueWhileLeaving = false;
                for (int step = 0; step < 60 && !game.GuestService.AllGuestsOffShip; step++)
                {
                    game.Advance(.5f);
                    queueWhileLeaving |= game.GuestService.CaptureRequests().Any(r => r.State == GuestRequestState.Waiting);
                }
                Assert.That(queueWhileLeaving, Is.True, "No queue formed in the middle of the wave.");
                Assert.That(game.GuestService.AllGuestsOffShip, Is.True);
            }
            finally { game.Dispose(); }
            yield return new ExitPlayMode();
        }

        /// <summary>Main with its own temporary save; Restart reloads it like launching the game again.</summary>
        sealed class Game : IDisposable
        {
            readonly string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Arrival-" + Guid.NewGuid().ToString("N"));
            readonly LoadSceneParameters load = new(LoadSceneMode.Additive);
            readonly float timeScale = Time.timeScale;
            Scene scene;

            public int Guests = 4;
            public string[] Services;
            public float DisembarkSeconds = -1;
            public ResortGameState State { get; private set; }
            public ShipWaveController Ships { get; private set; }
            public ShipVisual Boat { get; private set; }
            public GuestServiceController GuestService { get; private set; }
            public ParadiseTycoon.Hud.ResortHud Hud { get; private set; }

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
                Boat = Find<ShipVisual>();
                GuestService = Find<GuestServiceController>();
                Hud = Find<ParadiseTycoon.Hud.ResortHud>();
                var settings = new SerializedObject(Ships);
                settings.FindProperty("seed").intValue = 31;
                settings.FindProperty("minGuests").intValue = Guests;
                settings.FindProperty("maxGuests").intValue = Guests;
                if (Services != null)
                {
                    settings.FindProperty("maxRequestsPerGuest").intValue = 1;
                    var list = settings.FindProperty("buildings");
                    list.arraySize = Services.Length;
                    for (int i = 0; i < Services.Length; i++)
                        list.GetArrayElementAtIndex(i).objectReferenceValue = buildings.Single(b => b.BuildingId == Services[i]);
                }
                settings.ApplyModifiedPropertiesWithoutUndo();
                if (DisembarkSeconds >= 0)
                {
                    var guests = new SerializedObject(GuestService);
                    guests.FindProperty("prototypeDisembarkSeconds").floatValue = DisembarkSeconds;
                    guests.ApplyModifiedPropertiesWithoutUndo();
                }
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
                // The prototype opens with a fixed 16-guest ship; rejecting it returns to the seeded generator.
                if (Ships.WaveNumber == 1) Assert.That(Ships.Reject(), Is.True);
                Assert.That(Ships.CurrentOffer.GuestCount, Is.EqualTo(Guests));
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
