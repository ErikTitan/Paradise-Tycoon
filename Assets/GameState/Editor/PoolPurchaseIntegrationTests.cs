using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.Ship;
using ParadiseTycoon.WaveResults;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.GameState.Editor
{
    public sealed class PoolPurchaseIntegrationTests
    {
        [UnityTest]
        public IEnumerator MainSceneUnlocksBuildsAndResumesPoolService()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-Pool-" + Guid.NewGuid().ToString("N"));
            Scene scene = default;
            ResortGameState state = null;
            ResortBuilding[] buildings = null;
            BuildingUpgradeController upgrades = null;
            ResortBuilding pool = null;
            ResortHud hud = null;
            BuildingUpgradePanel purchase = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            GuestServiceController guests = null;
            float previousTimeScale = Time.timeScale;
            var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
            Assert.That(progression, Is.Not.Null);

            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = scene.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                pool = buildings.Single(building => building.BuildingId == "pool");
                state = new ResortGameState(directory, buildings, progression.startingCoins, new ResortEconomySettings(), progression);
                upgrades = Find<BuildingUpgradeController>();
                upgrades.BindState(state);
                hud = Find<ResortHud>();
                purchase = Find<BuildingUpgradePanel>();
                ships = Find<ShipWaveController>();
                boat = Find<ShipVisual>();
                guests = Find<GuestServiceController>();
                var offerSettings = new SerializedObject(ships);
                offerSettings.FindProperty("seed").intValue = 17;
                offerSettings.ApplyModifiedPropertiesWithoutUndo();
            }

            SceneManager.sceneLoaded += BindBeforeStart;
            try
            {
                var load = new LoadSceneParameters(LoadSceneMode.Additive);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;

                var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
                var buttons = purchase.GetComponentsInChildren<Button>(true);
                var buy = buttons.Single(button => button.name == "Buy");
                var close = buttons.Single(button => button.name == "Close");
                var labels = purchase.GetComponentsInChildren<TMP_Text>(true);
                var terms = labels.Single(label => label.name == "Next");
                var price = labels.Single(label => label.name == "Price");
                var feedback = labels.Single(label => label.name == "Feedback");
                var visual = pool.transform.Find("Visual").GetComponent<SpriteRenderer>();
                Assert.That(visual.gameObject.activeSelf, Is.False);
                Assert.That(ships.CurrentOffer.RequestsPerService.Any(entry => entry.Key == "pool"), Is.False);

                hud.BuildButton.OnPointerClick(pointer);
                Assert.That(terms.text, Does.Contain($"Chýbajúca reputácia: {progression.poolReputationRequired}"));
                Assert.That(price.text, Is.Empty);
                Assert.That(buy.gameObject.activeSelf, Is.False);
                close.OnPointerClick(pointer);

                while (state.PoolReputationMissing > 0 || state.Coins < state.PoolPurchaseCost)
                {
                    Assert.That(state.CompletedWaves, Is.LessThan(30), "Pool still unavailable after 30 waves.");
                    Assert.That(ships.CurrentOffer.RequestsPerService.Any(entry => entry.Key == "pool"), Is.False);
                    Assert.That(ships.Accept(), Is.True);
                    boat.Complete();
                    yield return null;
                    yield return null;
                    FinishGuestService(guests);
                    boat.Complete();
                    var results = UnityEngine.Object.FindObjectsByType<WaveResultsPanel>().Single(panel => panel.IsVisible);
                    results.GetComponentsInChildren<Button>().Single(button => button.name == "ReturnToIsland").OnPointerClick(pointer);
                }
                int wavesBeforePurchase = state.CompletedWaves;
                int reputationBeforePurchase = state.Reputation;

                hud.BuildButton.OnPointerClick(pointer);
                var limitedFunds = new ResortGameState(Path.Combine(directory, "limited-funds"), buildings,
                    state.PoolPurchaseCost - 1, new ResortEconomySettings(), progression);
                Assert.That(limitedFunds.TryBeginWave("unlock"), Is.True);
                Assert.That(limitedFunds.TryCompleteWave("unlock", 0, limitedFunds.PoolReputationThreshold), Is.True);
                upgrades.BindState(limitedFunds);
                Assert.That(feedback.text, Does.Contain("Chýba 1 mincí."));
                Assert.That(buy.interactable, Is.False);
                upgrades.BindState(state);
                Assert.That(price.text, Does.Contain(state.PoolPurchaseCost.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("sk-SK"))));
                Assert.That(buy.interactable, Is.True);
                int coinsBefore = state.Coins;
                buy.OnPointerClick(pointer);
                Assert.That(feedback.text, Does.Contain("Potvrď nákup bazéna"));
                Assert.That(state.Coins, Is.EqualTo(coinsBefore));
                buy.OnPointerClick(pointer);
                buy.OnPointerClick(pointer);
                Assert.That(state.Coins, Is.EqualTo(coinsBefore - state.PoolPurchaseCost));
                Assert.That(state.Reputation, Is.EqualTo(reputationBeforePurchase));
                Assert.That(visual.gameObject.activeSelf, Is.True);
                Assert.That(visual.sprite, Is.EqualTo(pool.GetLevel(1).Sprite));

                Assert.That(ships.CurrentOffer.RequestsPerService.Any(entry => entry.Key == "pool"), Is.True);
                Assert.That(ships.Reject(), Is.True);
                Assert.That(ships.CurrentOffer.RequestsPerService.Any(entry => entry.Key == "pool"), Is.True);
                string poolWaveId = ships.CurrentOffer.WaveId;
                int coinsAfterPurchase = state.Coins;
                int reputationAfterPurchase = state.Reputation;
                Assert.That(ships.Accept(), Is.True);
                Assert.That(state.FirstPoolWavePending, Is.False);
                boat.Complete();
                yield return null;
                yield return null;

                bool ServingAtPool() => guests.CaptureRequests().Any(request => request.ServiceId == "pool" &&
                    request.State == GuestRequestState.InService);
                for (int step = 0; step < 300 && !ServingAtPool(); step++) guests.SendMessage("Advance", .25f);
                Assert.That(ServingAtPool(), Is.True);
                ships.SendMessage("OnApplicationPause", true);
                var savePath = Path.Combine(directory, ResortGameState.SaveFileName);
                string checkpoint = File.ReadAllText(savePath);
                Time.timeScale = 0;
                yield return SceneManager.UnloadSceneAsync(scene);
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, load);
                yield return null;

                Assert.That(ships.CurrentOffer.WaveId, Is.EqualTo(poolWaveId));
                Assert.That(ships.State, Is.EqualTo(ShipWaveState.Running));
                Assert.That(ServingAtPool(), Is.True);
                Assert.That(pool.Level, Is.EqualTo(1));
                Assert.That(state.Coins, Is.EqualTo(coinsAfterPurchase));
                Assert.That(state.Reputation, Is.EqualTo(reputationAfterPurchase));
                ships.SendMessage("OnApplicationQuit");
                Assert.That(File.ReadAllText(savePath), Is.EqualTo(checkpoint));

                Time.timeScale = 1;
                FinishGuestService(guests);
                Assert.That(guests.CaptureRequests().Any(request => request.ServiceId == "pool" &&
                    request.State == GuestRequestState.Completed), Is.True);
                Assert.That(state.CompletedWaves, Is.EqualTo(wavesBeforePurchase + 1));
                var result = guests.GetComponent<WaveResultsController>().Current;
                Assert.That(state.Coins, Is.EqualTo(coinsAfterPurchase + result.Coins));
                Assert.That(state.Reputation, Is.EqualTo(reputationAfterPurchase + result.Reputation));
                Assert.That(state.TryCompleteWave(poolWaveId, result.Coins, result.Reputation), Is.False);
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

        static void FinishGuestService(GuestServiceController guests)
        {
            Assert.That(guests.IsRunning, Is.True);
            for (int step = 0; step < 12000 && guests.IsRunning; step++) guests.SendMessage("Advance", .25f);
            Assert.That(guests.IsRunning, Is.False);
        }
    }
}
