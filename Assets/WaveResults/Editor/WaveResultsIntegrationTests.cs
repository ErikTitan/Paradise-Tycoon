using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.Ship;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ParadiseTycoon.WaveResults.Editor
{
    public sealed class WaveResultsIntegrationTests
    {
        static WaveResult VipExample(double vipWait, bool designateVip = true, double weight = 2,
            double regularWait = 0, int vipRequested = 1, int vipCompleted = 1,
            int bonusCoins = 100, int bonusReputation = 0, double bonusMinimum = .9)
        {
            var vip = new ServiceWaveStats("restaurant", "Reštaurácia", vipRequested, vipCompleted,
                vipWait * vipCompleted, requestWaitSeconds: Enumerable.Repeat(vipWait, vipCompleted));
            var summary = new WaveSummary("vip-example", new[] {
                new ServiceWaveStats("hotel", "Hotel", 5, 5, regularWait * 5), vip
            }, designateVip ? "vip-guest" : null, designateVip ? new[] { vip } : null);
            return WaveRatingCalculator.Evaluate(summary, new WaveRatingRules { VipWeight = weight, VipBonusCoins = bonusCoins,
                VipBonusReputation = bonusReputation, VipBonusMinimumSatisfaction = bonusMinimum });
        }

        [Test]
        public void AcceptedAndRestoredShipVipReceivesTheBonusWithoutChangingDemand()
        {
            var offer = new ShipOffer("vip-ship", new[] { "ordinary", "vip" },
                new[] { new[] { "hotel" }, new[] { "hotel", "restaurant" } }, 1, "investor");
            var resolve = typeof(WaveResultsIntegration).GetMethod("VipGuestIdFromOffer",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            string VipId(ShipOffer value, string waveId) => (string)resolve.Invoke(null, new object[] { waveId, value });
            var constructor = typeof(GuestRequestResult).GetConstructor(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                new[] { typeof(string), typeof(string), typeof(int), typeof(GuestRequestState), typeof(float) }, null);
            var requests = offer.CreatePassengers().SelectMany(guest => guest.serviceIds.Select((id, index) =>
                (GuestRequestResult)constructor.Invoke(new object[] {
                    guest.guestId, id, index, GuestRequestState.Completed, 0f }))).ToArray();
            var restored = ShipOffer.FromPassengers(offer.WaveId, offer.CreatePassengers());
            foreach (var accepted in new[] { offer, restored })
            {
                var result = WaveRatingCalculator.Evaluate(GuestWaveSummaryAdapter.Create(accepted.WaveId,
                    requests, vipGuestId: VipId(accepted, accepted.WaveId)), new WaveRatingRules());
                Assert.That(result.Vip.GuestId, Is.EqualTo("vip"));
                Assert.That(result.Vip.CompletedCount, Is.EqualTo(2));
                Assert.That(result.Vip.BonusCoins, Is.EqualTo(100));
                Assert.That(result.CompletedCount, Is.EqualTo(3));
            }
            Assert.That(VipId(offer, "another-wave"), Is.Null);
            Assert.That(VipId(null, offer.WaveId), Is.Null);
            var ordinary = ShipOffer.FromPassengers("ordinary-ship", new[] {
                new AcceptedGuest { guestId = "ordinary", serviceIds = new[] { "hotel" } } });
            Assert.That(VipId(ordinary, ordinary.WaveId), Is.Null);
        }

        [Test]
        public void VipBonusIsConfigurableAndIncludedInTheWaveTotals()
        {
            var basic = VipExample(0, bonusCoins: 0);
            var rewarded = VipExample(0, bonusCoins: 150, bonusReputation: 3);
            Assert.That(rewarded.Vip.IsSuccessful, Is.True);
            Assert.That(rewarded.Vip.BonusCoins, Is.EqualTo(150));
            Assert.That(rewarded.Vip.BonusReputation, Is.EqualTo(3));
            Assert.That(rewarded.Coins, Is.EqualTo(basic.Coins + 150));
            Assert.That(rewarded.Reputation, Is.EqualTo(basic.Reputation + 3));
            Assert.That(rewarded.Satisfaction, Is.EqualTo(basic.Satisfaction));
            Assert.That(VipExample(0, bonusCoins: 0, bonusReputation: 2).Reputation,
                Is.EqualTo(basic.Reputation + 2), "A reputation-only bonus is supported.");
        }

        [Test]
        public void VipBonusRequiresAllRequestsAndEnoughSatisfaction()
        {
            var unhappy = VipExample(30);
            var partial = VipExample(0, vipRequested: 2, vipCompleted: 1, bonusMinimum: .5);
            Assert.That(unhappy.Vip.BonusCoins, Is.Zero);
            Assert.That(partial.Vip.BonusCoins, Is.Zero);
            Assert.That(partial.Vip.IsSuccessful, Is.False);
            Assert.That(VipExample(20, bonusMinimum: .625).Vip.BonusCoins, Is.EqualTo(100));
            Assert.That(VipExample(20, bonusMinimum: .62500001).Vip.BonusCoins, Is.Zero);
            var ordinary = VipExample(0, false);
            Assert.That(ordinary.Coins, Is.EqualTo(VipExample(0, false, bonusCoins: 0).Coins));
            Assert.That(WaveResultsPanel.VipTextFor(unhappy), Does.Contain("Bez bonusu:").And.Contain("90 %"));
        }

        [Test]
        public void VipBonusRejectsNegativeSettingsAndOverflowBeforeSettlement()
        {
            Assert.Throws<ArgumentException>(() => new WaveRatingRules { VipBonusCoins = -1 }.Validate());
            Assert.Throws<ArgumentException>(() => new WaveRatingRules { VipBonusReputation = -1 }.Validate());
            foreach (double threshold in new[] { -.1, 1.1, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentException>(() => new WaveRatingRules { VipBonusMinimumSatisfaction = threshold }.Validate());
            Assert.Throws<OverflowException>(() => VipExample(0, bonusCoins: int.MaxValue));
            Assert.Throws<OverflowException>(() => VipExample(0, bonusReputation: int.MaxValue));
        }

        [Test]
        public void VipBonusIsNotRepeatedWhenResultReopensOrSettlementIsRetried()
        {
            var vip = new ServiceWaveStats("hotel", "Hotel", 1, 1, 0);
            var summary = new WaveSummary("vip-once", new[] { vip }, "vip", new[] { vip });
            var rules = new WaveRatingRules { VipBonusCoins = 80, VipBonusReputation = 2 };
            var expected = WaveRatingCalculator.Evaluate(summary, rules);
            var rewards = new VipTestRewards { FailAfterWrite = true };
            var flow = new WaveResultsFlow(rules, rewards, new VipTestView(), () => { });
            Assert.Throws<InvalidOperationException>(() => flow.CompleteWave(summary));
            var result = flow.CompleteWave(summary);
            flow.CompleteWave(summary);
            flow.ReturnToIsland();
            flow.CompleteWave(summary);
            var reopened = new WaveResultsFlow(rules, rewards, new VipTestView(), () => { });
            Assert.That(reopened.CompleteWave(summary), Is.SameAs(result));
            Assert.That(rewards.Writes, Is.EqualTo(1));
            Assert.That(rewards.Coins, Is.EqualTo(expected.Coins));
            Assert.That(rewards.Reputation, Is.EqualTo(expected.Reputation));
            Assert.That(result.Vip.BonusCoins, Is.EqualTo(80));
        }

        sealed class VipTestRewards : IWaveRewardStore
        {
            readonly System.Collections.Generic.Dictionary<string, WaveResult> saved = new();
            public int Coins, Reputation, Writes;
            public bool FailAfterWrite;
            public WaveResult ApplyRewardOnce(WaveResult result)
            {
                if (saved.TryGetValue(result.WaveId, out var previous)) return previous;
                Coins = checked(Coins + result.Coins);
                Reputation = checked(Reputation + result.Reputation);
                Writes++;
                saved.Add(result.WaveId, result);
                if (FailAfterWrite) { FailAfterWrite = false; throw new InvalidOperationException("Interrupted after payout."); }
                return result;
            }
        }

        sealed class VipTestView : IWaveResultsView
        {
            public void Show(WaveResult result) { }
            public void Hide() { }
        }

        [Test]
        public void VipWeightChangesOnlyTheDesignatedGuestsContribution()
        {
            var ordinary = VipExample(30, false);
            var unhappy = VipExample(30);
            var stronger = VipExample(30, weight: 4);
            Assert.That(ordinary.Satisfaction, Is.EqualTo(5.25 / 6).Within(1e-12));
            Assert.That(unhappy.Satisfaction, Is.EqualTo(5.5 / 7).Within(1e-12));
            Assert.That(ordinary.Stars, Is.EqualTo(4));
            Assert.That(unhappy.Stars, Is.EqualTo(3));
            Assert.That(stronger.Satisfaction, Is.LessThan(unhappy.Satisfaction));
            Assert.That(unhappy.Vip.Satisfaction, Is.EqualTo(.25));
            Assert.That(unhappy.Vip.SatisfactionWithoutModifier, Is.EqualTo(ordinary.Satisfaction));
            Assert.That(unhappy.RequestedCount, Is.EqualTo(ordinary.RequestedCount));
            Assert.That(unhappy.CompletedCount, Is.EqualTo(ordinary.CompletedCount));
            Assert.That(ordinary.Vip, Is.Null);
            Assert.That(unhappy.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("restaurant"));
        }

        [Test]
        public void SatisfiedVipCanImproveRatingWhileAnAbsentVipChangesNothing()
        {
            var ordinary = VipExample(0, false, regularWait: 20);
            var happy = VipExample(0, regularWait: 20);
            Assert.That(happy.Vip.Satisfaction, Is.EqualTo(1));
            Assert.That(happy.Satisfaction, Is.EqualTo(5.125 / 7).Within(1e-12));
            Assert.That(happy.Satisfaction, Is.GreaterThan(ordinary.Satisfaction));
            Assert.That(happy.Stars, Is.EqualTo(3));
            Assert.That(happy.Vip.StarsWithoutModifier, Is.EqualTo(2));
            var noVipWithOtherWeight = VipExample(0, false, weight: 9, regularWait: 20);
            Assert.That(noVipWithOtherWeight.Satisfaction, Is.EqualTo(ordinary.Satisfaction));
            Assert.That(noVipWithOtherWeight.Coins, Is.EqualTo(ordinary.Coins));
        }

        [Test]
        public void UnfulfilledVipRequestsReduceSatisfactionAndAreExplained()
        {
            var result = VipExample(0, vipRequested: 2, vipCompleted: 1);
            Assert.That(result.Vip.Satisfaction, Is.EqualTo(.625));
            Assert.That(result.Vip.RequestedCount, Is.EqualTo(2));
            Assert.That(result.Vip.CompletedCount, Is.EqualTo(1));
            Assert.That(result.Vip.UnfulfilledCount, Is.EqualTo(1));
            Assert.That(result.Satisfaction, Is.EqualTo(7.5 / 9).Within(1e-12));
            Assert.That(result.IsPerfect, Is.False);
            string text = WaveResultsPanel.VipTextFor(result);
            Assert.That(text, Does.Contain("62,5 %").And.Contain("1 / 2").And.Contain("Nesplnené: 1"));
        }

        [Test]
        public void VipIdentityIsPreservedByTheRequestAdapterWithoutDuplicatingDemand()
        {
            GuestRequestResult Request(string guest, string service, int index, float wait)
            {
                var constructor = typeof(GuestRequestResult).GetConstructor(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                    new[] { typeof(string), typeof(string), typeof(int), typeof(GuestRequestState), typeof(float) }, null);
                return (GuestRequestResult)constructor.Invoke(new object[] {
                    guest, service, index, GuestRequestState.Completed, wait });
            }
            var requests = new[] {
                Request("ordinary", "hotel", 0, 0), Request("vip", "hotel", 0, 30),
                Request("vip", "restaurant", 1, 0)
            };
            var summary = GuestWaveSummaryAdapter.Create("vip-adapter", requests, vipGuestId: "vip");
            var result = WaveRatingCalculator.Evaluate(summary, new WaveRatingRules());
            Assert.That(result.RequestedCount, Is.EqualTo(3));
            Assert.That(result.CompletedCount, Is.EqualTo(3));
            Assert.That(result.Vip.GuestId, Is.EqualTo("vip"));
            Assert.That(result.Vip.RequestedCount, Is.EqualTo(2));
            Assert.That(result.Vip.Satisfaction, Is.EqualTo(.625));
            Assert.Throws<ArgumentException>(() => GuestWaveSummaryAdapter.Create("bad-vip", requests, vipGuestId: "missing"));
            Array.Reverse(requests);
            var reordered = WaveRatingCalculator.Evaluate(
                GuestWaveSummaryAdapter.Create("vip-adapter", requests, vipGuestId: "vip"), new WaveRatingRules());
            Assert.That(reordered.Satisfaction, Is.EqualTo(result.Satisfaction));
        }

        [Test]
        public void VipSettingsAndStatisticsRejectInvalidOrInflatedInputs()
        {
            foreach (double weight in new[] { double.NaN, double.PositiveInfinity, 0, 1, -2 })
                Assert.Throws<ArgumentException>(() => new WaveRatingRules { VipWeight = weight }.Validate());
            var all = new[] { new ServiceWaveStats("hotel", "Hotel", 2, 1, 0) };
            Assert.Throws<ArgumentException>(() => new WaveSummary("bad-vip", all, "vip"));
            Assert.Throws<ArgumentException>(() => new WaveSummary("bad-vip", all, "vip", new[] {
                new ServiceWaveStats("hotel", "Hotel", 3, 1, 0) }));
            Assert.Throws<ArgumentException>(() => new WaveSummary("bad-vip", all, "vip", new[] {
                new ServiceWaveStats("hotel", "Hotel", 1, 1, 30) }));
            Assert.Throws<ArgumentException>(() => new WaveSummary("bad-vip", all, "vip", new[] {
                new ServiceWaveStats("pool", "Bazén", 1, 1, 0) }));
        }

        [Test]
        public void VipResultExplainsTheModifierAndDisappearsForAnOrdinaryShip()
        {
            var result = VipExample(30);
            string text = WaveResultsPanel.ExplanationFor(result);
            Assert.That(text, Does.Contain("VIP hosť").And.Contain("Spokojnosť:</b> 25 %"));
            Assert.That(text, Does.Contain("Vplyv na vlnu:</b> 87,5 % na 78,57 %"));
            Assert.That(text, Does.Contain("Hviezdičky:</b> 4 / 5 na 3 / 5"));
            Assert.That(WaveResultsPanel.VipTextFor(VipExample(30, false)), Is.Empty);
            Assert.That(WaveResultsPanel.ExplanationFor(VipExample(30, false)), Does.Not.Contain("VIP"));
            var settled = (WaveResult)typeof(WaveResult).GetMethod("WithEnergy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(result, new object[] { 5 });
            Assert.That(settled.Vip, Is.SameAs(result.Vip));
            Assert.That(settled.Energy, Is.EqualTo(5));
        }

        [Test]
        public void ResultListsEveryQueuedServiceEvenWhenWaitingDidNotReduceSatisfaction()
        {
            var stats = new[] {
                new ServiceWaveStats("hotel", "Hotel", 20, 20, 40, 14),
                new ServiceWaveStats("restaurant", "Reštaurácia", 20, 20, 40, 18),
                new ServiceWaveStats("pool", "Bazén", 20, 20, 40, 12),
                new ServiceWaveStats("beach_bar", "Plážový bar", 20, 20, 40, 35.5)
            };
            var result = WaveRatingCalculator.Evaluate(new WaveSummary("short-queues", stats), new WaveRatingRules());
            Assert.That(result.Satisfaction, Is.EqualTo(1));
            Assert.That(result.Stars, Is.EqualTo(5));
            string explanation = WaveResultsPanel.ExplanationFor(result);
            foreach (var service in stats) Assert.That(explanation, Does.Contain(service.DisplayName));
            Assert.That(explanation, Does.Contain("35,5 s"));
            Assert.That(explanation, Does.Contain("bez poklesu spokojnosti"));
            Assert.That(explanation, Does.Not.Contain("bez radov"));
        }

        [Test]
        public void SmallSatisfactionLossNeverDisplaysAsOneHundredPercent()
        {
            Assert.That(WaveResultsPanel.SatisfactionTextFor(1), Is.EqualTo("100 %"));
            Assert.That(WaveResultsPanel.SatisfactionTextFor(.999), Is.EqualTo("99,9 %"));
            Assert.That(WaveResultsPanel.SatisfactionTextFor(.99999), Is.EqualTo("< 100 %"));
            var waits = Enumerable.Repeat(0d, 19).Concat(new[] { 10.1 }).ToArray();
            var summary = new WaveSummary("small-loss", new[] {
                new ServiceWaveStats("hotel", "Hotel", 20, 20, 10.1, 49.8, waits)
            });
            var result = WaveRatingCalculator.Evaluate(summary, new WaveRatingRules());
            Assert.That(result.Satisfaction, Is.LessThan(1));
            Assert.That(result.Stars, Is.EqualTo(5));
            Assert.That(WaveResultsPanel.SatisfactionTextFor(result.Satisfaction), Is.Not.EqualTo("100 %"));
            Assert.That(WaveResultsPanel.ExplanationFor(result), Does.Contain("najdlhšie 10,1 s"));
        }

        [Test]
        public void QueueDurationCountsTimeOnceAndRecoversAfterWorkerMove()
        {
            var queue = new ServiceQueueTracker();
            queue.Advance(3, 0);
            queue.Advance(2, 3);
            queue.Advance(4, 1);
            Assert.That(queue.DurationSeconds, Is.EqualTo(6));
            queue.Observe(3, 2);
            Assert.That(queue.State, Is.EqualTo(ServiceQueueState.Overloaded));
            queue.WorkerArrived();
            queue.Observe(3, 2);
            Assert.That(queue.State, Is.EqualTo(ServiceQueueState.Recovering));
            var restored = new ServiceQueueTracker();
            restored.Restore(queue.DurationSeconds, queue.State, 3);
            restored.Observe(3, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Recovering));
            restored.Observe(4, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Overloaded));
            restored.Observe(0, 2);
            Assert.That(restored.State, Is.EqualTo(ServiceQueueState.Normal));
        }

        [Test]
        public void LongestQueueIsIndependentOfSatisfactionLossAndTiesAreStable()
        {
            var summary = new WaveSummary("queue-test", new[] {
                new ServiceWaveStats("a", "A", 1, 1, 0, 12),
                new ServiceWaveStats("b", "B", 1, 1, 60, 2),
                new ServiceWaveStats("c", "C", 1, 1, 0, 12)
            });
            var result = WaveRatingCalculator.Evaluate(summary, new WaveRatingRules());
            Assert.That(result.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("b"));
            Assert.That(result.LongestQueue.ServiceId, Is.EqualTo("a"));
            Assert.That(result.LongestQueue.QueueSeconds, Is.EqualTo(12));
            var empty = WaveRatingCalculator.Evaluate(new WaveSummary("no-queue", new[] {
                new ServiceWaveStats("a", "A", 1, 1, 0)
            }), new WaveRatingRules());
            Assert.That(empty.LongestQueue, Is.Null);
        }

        [Test]
        public void CalculationAndDuplicateDeliveryChecks() => Assert.That(WaveResultsChecks.Run(), Is.GreaterThan(400));

        [UnityTest]
        public IEnumerator TwoShipsOverloadDuplicateResultAndReload()
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            string directory = Path.Combine(Path.GetTempPath(), "ParadiseTycoon-WaveResults-" + Guid.NewGuid().ToString("N"));
            Scene scene = default;
            ResortGameState state = null;
            ResortBuilding[] buildings = null;
            GuestServiceController guests = null;
            ShipWaveController ships = null;
            ShipVisual boat = null;
            ResortHud hud = null;
            void BindBeforeStart(Scene loaded, LoadSceneMode mode)
            {
                if (loaded.path != main) return;
                scene = loaded;
                var roots = loaded.GetRootGameObjects();
                T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
                state = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings(), progression,
                    prototypeUnlocks: progression.prototypeUnlocks, workerAllocationEnabled: progression.workerAllocationEnabled);
                Find<BuildingUpgradeController>().BindState(state);
                guests = Find<GuestServiceController>();
                ships = Find<ShipWaveController>();
                var shipSettings = new UnityEditor.SerializedObject(ships);
                shipSettings.FindProperty("seed").intValue = 162;
                shipSettings.ApplyModifiedPropertiesWithoutUndo();
                boat = Find<ShipVisual>();
                hud = Find<ResortHud>();
            }
            SceneManager.sceneLoaded += BindBeforeStart;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, new LoadSceneParameters(LoadSceneMode.Additive));
                yield return null;
                var results = guests.GetComponent<WaveResultsController>();
                Assert.That(results, Is.Not.Null);
                Assert.That(state.WorkerAllocationEnabled, Is.False);
                Assert.That(state.ManagerSpeedMultiplier, Is.EqualTo(1.2f).Within(.0001));
                Assert.That(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<WorkerBadge>(true)), Is.Empty);
                var speedMethod = typeof(GuestServiceController).GetMethod("ServiceSpeed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                foreach (string service in new[] { "hotel", "restaurant", "beach_bar" })
                    Assert.That((float)speedMethod.Invoke(guests, new object[] { service }),
                        Is.EqualTo(state.ManagerSpeedMultiplier).Within(.0001));
                var settings = Resources.Load<WaveResultsSettings>("WaveResultsSettings");
                Assert.That(settings, Is.Not.Null);
                Assert.That(settings.successfulWave, Is.Not.Null);
                for (int wave = 1; wave <= 2; wave++)
                {
                    int before = state.Coins;
                    int reputationBefore = state.Reputation;
                    int energyBefore = state.Energy;
                    string id = ships.CurrentOffer.WaveId;
                    Assert.That(ships.Accept(), Is.True);
                    boat.Complete();
                    yield return null;
                    yield return null;
                    Assert.That(guests.IsRunning, Is.True);
                    FinishService(guests);
                    Assert.That(results.Current, Is.Not.Null);
                    Assert.That(results.Current.WaveId, Is.EqualTo(id));
                    var expected = WaveRatingCalculator.Evaluate(GuestWaveSummaryAdapter.Create(id, guests.CaptureRequests()), settings.rating);
                    Assert.That(results.Current.Stars, Is.EqualTo(expected.Stars));
                    Assert.That(state.Coins, Is.EqualTo(before + expected.Coins));
                    Assert.That(state.Reputation, Is.EqualTo(reputationBefore + expected.Reputation));
                    Assert.That(results.Current.Reputation, Is.EqualTo(expected.Reputation));
                    Assert.That(results.Current.Energy, Is.EqualTo(Math.Min(state.EnergySettings.RewardFor(expected.Stars, expected.IsPerfect), state.MaxEnergy - energyBefore)));
                    Assert.That(state.Energy, Is.EqualTo(energyBefore + results.Current.Energy));
                    Assert.That(state.CompletedWaves, Is.EqualTo(wave));
                    Assert.That(hud.CoinsText, Is.EqualTo(state.Coins.ToString("N0", CultureInfo.GetCultureInfo("sk-SK"))));
                    results.RetryPendingResult();
                    results.enabled = false;
                    results.enabled = true;
                    Assert.That(state.Coins, Is.EqualTo(before + expected.Coins));
                    Assert.That(state.Reputation, Is.EqualTo(reputationBefore + expected.Reputation));
                    Assert.That(results.Current.Reputation, Is.EqualTo(expected.Reputation));
                    Assert.That(results.Current.Energy, Is.EqualTo(Math.Min(state.EnergySettings.RewardFor(expected.Stars, expected.IsPerfect), state.MaxEnergy - energyBefore)));
                    Assert.That(state.Energy, Is.EqualTo(energyBefore + results.Current.Energy));
                    var loaded = new ResortGameState(directory, buildings, 10000, new ResortEconomySettings());
                    Assert.That(loaded.Coins, Is.EqualTo(state.Coins));
                    Assert.That(loaded.Reputation, Is.EqualTo(state.Reputation));
                    Assert.That(loaded.HasCompletedWave(id), Is.True);
                    Assert.That(loaded.TryBeginWave(id), Is.False);
                    boat.Complete();
                    Assert.That(ships.AwaitingResultAcknowledgement, Is.True);
                    Assert.That(ships.Accept(), Is.False);
                    results.ReturnToIsland();
                    Assert.That(results.Current, Is.Null);
                    Assert.That(ships.State, Is.EqualTo(ShipWaveState.Offered));
                    Assert.That(guests.IsRunning, Is.False);
                    Assert.That(ships.CurrentOffer.WaveId, Is.Not.EqualTo(id));
                }
                var passengers = Enumerable.Range(1, 80).Select(index => new AcceptedGuest {
                    guestId = "overload-" + index, serviceIds = new[] { "hotel" }
                }).ToArray();
                var overloadArrival = new UnityEditor.SerializedObject(guests);
                overloadArrival.FindProperty("prototypeDisembarkSeconds").floatValue = 0;
                overloadArrival.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(guests.TryStartWave("overload-test", passengers), Is.True);
                FinishService(guests);
                Assert.That(results.Current.Satisfaction, Is.LessThan(1));
                Assert.That(results.Current.ServicesByImpact[0].Stats.ServiceId, Is.EqualTo("hotel"));
                Assert.That(results.Current.ServicesByImpact[0].Stats.RequestWaitSeconds.Max(), Is.GreaterThan(settings.rating.PatienceGraceSeconds));
                var panel = UnityEngine.Object.FindObjectsByType<WaveResultsPanel>().Single(p => p.IsVisible);
                var suggestion = panel.GetComponentsInChildren<Text>().Single(t => t.name == "UpgradeSuggestion");
                var detail = panel.GetComponentsInChildren<Button>().Single(b => b.name == "UpgradeDetails");
                var hotel = buildings.Single(b => b.BuildingId == "hotel");
                var next = hotel.GetLevel(hotel.Level + 1);
                Assert.That(suggestion.text, Does.Contain(hotel.DisplayName).And.Contain(next.Cost.ToString()));
                Assert.That(suggestion.text, Does.Contain($"z {hotel.CurrentService.Capacity} na {next.Capacity}"));
                var perfect = new WaveSummary("perfect", new[] { new ServiceWaveStats("hotel", "Hotel", 1, 1, 0) });
                panel.Show(WaveRatingCalculator.Evaluate(perfect, settings.rating));
                Assert.That(detail.gameObject.activeSelf, Is.False);
                Assert.That(suggestion.gameObject.activeSelf, Is.False);
                panel.Show(results.Current);
                int balance = state.Coins;
                detail.onClick.Invoke();
                Assert.That(results.Current, Is.Null);
                var purchase = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<BuildingUpgradePanel>()).Single();
                Assert.That(purchase.GetComponentsInChildren<TMPro.TMP_Text>().Single(t => t.name == "Title").text,
                    Is.EqualTo(hotel.DisplayName));
                detail.onClick.Invoke();
                results.ReturnToIsland();
                Assert.That(state.Coins, Is.EqualTo(balance));
                Assert.That(state.CompletedWaves, Is.EqualTo(3));
            }
            finally
            {
                SceneManager.sceneLoaded -= BindBeforeStart;
                if (scene.IsValid()) SceneManager.UnloadSceneAsync(scene);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            yield return null;
            yield return new ExitPlayMode();
        }

        [Test]
        public void ReputationTracksRatingWithoutPenaltiesOrEmptyRewards()
        {
            var rules = new WaveRatingRules();
            int previous = int.MaxValue;
            for (int wait = 0; wait <= 80; wait++)
            {
                var summary = new WaveSummary("rating", new[] { new ServiceWaveStats("hotel", "Hotel", 10, 10, wait * 10) });
                var result = WaveRatingCalculator.Evaluate(summary, rules);
                Assert.That(result.Reputation, Is.InRange(0, previous));
                previous = result.Reputation;
            }
            var empty = new WaveSummary("empty", new[] { new ServiceWaveStats("hotel", "Hotel", 10, 0, 0) });
            Assert.That(WaveRatingCalculator.Evaluate(empty, rules).Reputation, Is.Zero);
            rules.ReputationPerStar = new[] { 0, 1, 3, 2, 5 };
            Assert.Throws<ArgumentException>(() => WaveRatingCalculator.Evaluate(empty, rules));
        }

        [UnityTest]
        public IEnumerator EightWavesWithNormalPurchasesWithoutEnergy()
        {
            var run = PlayEightWaves(false);
            while (run.MoveNext()) yield return run.Current;
        }

        [UnityTest]
        public IEnumerator EightWavesWithDelayedPurchasesWithoutEnergy()
        {
            var run = PlayEightWaves(true);
            while (run.MoveNext()) yield return run.Current;
        }

        static IEnumerator PlayEightWaves(bool delayed)
        {
            yield return new EnterPlayMode();
            const string main = "Assets/Scenes/Main.unity";
            var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
            var failures = new System.Collections.Generic.List<string>();
            float originalTimeScale = Time.timeScale;
            Time.timeScale = 1;
            foreach (int seed in new[] { 17, 162, 731 })
            {
                string directory = Path.Combine(Path.GetTempPath(), "PT-EightWaves-" + Guid.NewGuid().ToString("N"));
                Scene scene = default;
                ResortGameState state = null;
                ResortBuilding[] buildings = null;
                BuildingUpgradeController upgrades = null;
                BuildingUpgradePanel purchase = null;
                GuestServiceController guests = null;
                ShipWaveController ships = null;
                ShipVisual boat = null;
                void Bind(Scene loaded, LoadSceneMode mode)
                {
                    if (loaded.path != main) return;
                    scene = loaded;
                    var roots = loaded.GetRootGameObjects();
                    T Find<T>() where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
                    buildings = roots.SelectMany(root => root.GetComponentsInChildren<ResortBuilding>(true)).ToArray();
                    state = new ResortGameState(directory, buildings, progression.startingCoins,
                        new ResortEconomySettings { startingEnergy = 0 }, progression,
                        prototypeUnlocks: progression.prototypeUnlocks, workerAllocationEnabled: progression.workerAllocationEnabled);
                    state.EnergySettings.waveReward = 0;
                    state.EnergySettings.rewardByRating = new int[6];
                    upgrades = Find<BuildingUpgradeController>();
                    upgrades.BindState(state);
                    purchase = Find<BuildingUpgradePanel>();
                    guests = Find<GuestServiceController>();
                    ships = Find<ShipWaveController>();
                    boat = Find<ShipVisual>();
                    var settings = new UnityEditor.SerializedObject(ships);
                    settings.FindProperty("seed").intValue = seed;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                bool Buy(string id)
                {
                    var building = buildings.Single(x => x.BuildingId == id);
                    int before = state.GetBuildingLevel(id, 0);
                    upgrades.SendMessage("Open", building);
                    var button = purchase.GetComponentsInChildren<Button>(true).Single(x => x.name == "Buy");
                    button.onClick.Invoke();
                    button.onClick.Invoke();
                    purchase.GetComponentsInChildren<Button>(true).Single(x => x.name == "Close").onClick.Invoke();
                    return state.GetBuildingLevel(id, 0) == before + 1;
                }
                SceneManager.sceneLoaded += Bind;
                try
                {
                    yield return EditorSceneManager.LoadSceneAsyncInPlayMode(main, new LoadSceneParameters(LoadSceneMode.Additive));
                    yield return null;
                    var results = guests.GetComponent<WaveResultsController>();
                    Assert.That(state.WorkerAllocationEnabled, Is.False);
                    Assert.That(ships.ScriptedWaveCount, Is.EqualTo(8));
                    var route = boat.Route();
                    float length = 0;
                    for (int i = 1; i < route.Count; i++) length += Vector3.Distance(route[i - 1], route[i]);
                    float voyage = length / new UnityEditor.SerializedObject(boat).FindProperty("speed").floatValue;
                    float firstTwoSeconds = 0;
                    int upgradesBought = 0;
                    bool fiveStarsWithoutEnergy = false;
                    for (int wave = 1; wave <= 8; wave++)
                    {
                        guests.enabled = true;
                        Assert.That(ships.WaveNumber, Is.EqualTo(wave));
                        var row = ScriptedWave.PrototypeTable()[wave - 1];
                        foreach (var demand in ships.CurrentOffer.RequestsPerService)
                            Assert.That(demand.Value, Is.LessThanOrEqualTo(row.Demand(demand.Key)));
                        int requestCount = ships.CurrentOffer.RequestCount;
                        int before = state.Coins;
                        Assert.That(ships.Accept(), Is.True);
                        boat.Complete();
                        yield return null;
                        yield return null;
                        Assert.That(guests.IsRunning, Is.True);
                        guests.enabled = false;
                        float seconds = 0;
                        for (int step = 0; step < 30000 && guests.IsRunning; step++)
                        {
                            guests.SendMessage("Advance", .1f);
                            ships.SendMessage("Update");
                            seconds += .1f;
                        }
                        Assert.That(guests.IsRunning, Is.False);
                        Assert.That(results.Current, Is.Not.Null);
                        int expectedRequests = requestCount + (wave == 2 ? 6 : 0);
                        Assert.That(results.Current.CompletedCount, Is.EqualTo(expectedRequests));
                        if (wave == 2) Assert.That(ships.RushServiceId, Is.Not.Null);
                        Assert.That(state.Energy, Is.Zero);
                        Assert.That(state.Coins, Is.EqualTo(before + results.Current.Coins));
                        if (wave <= 2) firstTwoSeconds += seconds + 2 * voyage;
                        int stars = results.Current.Stars;
                        fiveStarsWithoutEnergy |= upgradesBought > 0 && stars == 5;
                        TestContext.WriteLine($"BALANCE delayed={delayed} seed={seed} wave={wave} requests={requestCount} stars={stars} reward={results.Current.Coins} coins={state.Coins} serviceSeconds={seconds:0.0}");
                        boat.Complete();
                        results.ReturnToIsland();
                        int poolWave = delayed ? 4 : 3;
                        int bungalowWave = delayed ? 7 : 6;
                        if (wave == poolWave && !Buy("pool"))
                            failures.Add($"Seed {seed}: pool at wave {wave} needs {state.PoolPurchaseCost}, has {state.Coins}.");
                        if (wave == bungalowWave && !Buy("bungalow"))
                            failures.Add($"Seed {seed}: bungalow at wave {wave} needs {state.BungalowPurchaseCost}, has {state.Coins}.");
                        if (wave == 1 || wave == 7)
                        {
                            var bar = buildings.Single(x => x.BuildingId == "beach_bar");
                            var next = bar.GetLevel(bar.Level + 1);
                            if (next != null && state.Coins >= next.Cost && Buy("beach_bar")) upgradesBought++;
                        }
                        var restored = new ResortGameState(directory, buildings, progression.startingCoins,
                            new ResortEconomySettings(), progression, prototypeUnlocks: progression.prototypeUnlocks,
                            workerAllocationEnabled: progression.workerAllocationEnabled);
                        Assert.That(restored.Coins, Is.EqualTo(state.Coins));
                        Assert.That(restored.CompletedWaves, Is.EqualTo(wave));
                        foreach (var building in buildings)
                            Assert.That(restored.GetBuildingLevel(building.BuildingId, 0), Is.EqualTo(state.GetBuildingLevel(building.BuildingId, 0)));
                    }
                    TestContext.WriteLine($"PACE delayed={delayed} seed={seed} firstTwoSeconds={firstTwoSeconds:0.0} upgrades={upgradesBought}");
                    Assert.That(fiveStarsWithoutEnergy, Is.True, "An upgraded resort must reach five stars without energy.");
                    if (upgradesBought < 1) failures.Add($"Seed {seed}: no affordable upgrade.");
                    if (firstTwoSeconds < 180 || firstTwoSeconds > 420)
                        failures.Add($"Seed {seed}: first two waves took {firstTwoSeconds:0.0}s, expected 180–420s.");
                }
                finally
                {
                    SceneManager.sceneLoaded -= Bind;
                }
                if (scene.IsValid())
                {
                    var unload = SceneManager.UnloadSceneAsync(scene);
                    if (unload != null) yield return unload;
                }
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            Time.timeScale = originalTimeScale;
            yield return new ExitPlayMode();
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        static void FinishService(GuestServiceController guests)
        {
            for (int step = 0; step < 12000 && guests.IsRunning; step++) guests.SendMessage("Advance", .25f);
            Assert.That(guests.IsRunning, Is.False, "Guest service did not finish or the reward could not be saved.");
        }
    }
}
