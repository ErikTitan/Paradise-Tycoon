using System;
using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.Scrum104;
using UnityEngine;

namespace ParadiseTycoon.Ship
{
    public enum ShipWaveState { WaitingForServices, Offered, Arriving, Docked, Running, Departing }

    /// <summary>
    /// Owns the lifecycle of one wave: offer → accept/reject → ship arrives → guest service → ship leaves → next offer.
    /// Rejecting only replaces the offer; it never touches coins or building progress.
    /// </summary>
    public sealed class ShipWaveController : MonoBehaviour
    {
        [SerializeField] GuestServiceController guestService;
        [SerializeField] ResortBuilding[] buildings;
        [SerializeField] ShipOfferPanel panel;
        [SerializeField] ShipVisual ship;
        [SerializeField] ResortHud hud;
        [SerializeField] BuildingUpgradeController upgrades;
        [SerializeField] AudioClip arrivalClip, rejectClip, completedClip;
        [Tooltip("0 = different offers every session.")]
        [SerializeField] int seed;
        [SerializeField, Min(1)] int minGuests = 3;
        [SerializeField, Min(1)] int maxGuests = 6;
        [SerializeField, Min(1)] int maxRequestsPerGuest = 2;
        [Tooltip("Prototype (SCRUM-195): ships follow the wave table below instead of random sizes. After the last row the finale repeats.")]
        [SerializeField] bool scriptedWaves = true;
        [SerializeField] ScriptedWave[] waves = ScriptedWave.PrototypeTable();
        [Header("Sudden rush (SCRUM-227, build document §4.6)")]
        [Tooltip("Scripted wave with the rush; 0 turns it off. Never a wave that debuts a new service.")]
        [SerializeField, Min(0)] int rushWave = 2;
        [SerializeField, Min(1)] int rushGuests = 6;
        [Tooltip("The rush guests leave the ship over this many seconds.")]
        [SerializeField, Min(0)] float rushSeconds = 10;
        [Tooltip("Target when workers are off. With workers on, the rush always hits the building without a worker.")]
        [SerializeField] string rushFallbackService = "beach_bar";
        [Header("Queue forecast (SCRUM-239)")]
        [Tooltip("Seconds added to the arrival for walking between services before the forecast compares demand.")]
        [SerializeField, Min(0)] float forecastWalkSeconds = 10;
        [Tooltip("Share of a building's capacity at which the offer warns about a queue. 1 = just enough.")]
        [SerializeField, Min(.01f)] float forecastWarningLoad = 1;
        [Header("VIP guest (SCRUM-206)")]
        [Tooltip("Chance that an offered ship carries one VIP passenger; 0 turns VIPs off, 1 makes every ship a VIP ship.")]
        [SerializeField, Range(0, 1)] float vipChance = .4f;
        [Tooltip("The first wave that can carry a VIP. Wave 1 stays an ordinary introduction.")]
        [SerializeField, Min(1)] int vipFirstWave = 2;
        [SerializeField] VipProfile[] vipProfiles = VipProfile.DefaultTable();
        SuddenRushPanel rushPanel;
        float nextRushAttempt;
        readonly HashSet<string> warnedServices = new(StringComparer.Ordinal);
        string warningWaveId, promptServiceId;
        bool showingOverload;

        ShipOfferGenerator generator;
        PauseMenuController pauseMenu;
        bool arrivalAnnounced;

        ShipWaveState state;
        public ShipWaveState State
        {
            get => state;
            private set
            {
                if (state == value) return;
                state = value;
                StateChanged?.Invoke(value);
            }
        }
        /// <summary>True from accepting a ship until its guests are served (upgrades and UI can rely on this).</summary>
        public bool IsWaveActive => State is ShipWaveState.Arriving or ShipWaveState.Docked or ShipWaveState.Running;
        public event Action<ShipWaveState> StateChanged;
        public ShipOffer CurrentOffer { get; private set; }
        /// <summary>Service hit by the sudden rush in this session, or null before the rush.</summary>
        public string RushServiceId { get; private set; }
        /// <summary>
        /// The newly bought service this offer introduces at a lower demand (SCRUM-174), or null for an ordinary offer.
        /// Rejecting keeps the introduction for the next offer; only accepting a ship uses it up.
        /// </summary>
        public string IntroducedServiceId { get; private set; }
        /// <summary>
        /// Number of the wave on offer. It continues from the saved progress and increases only when a wave
        /// actually starts, so rejected offers and restarts never reuse a completed wave ID.
        /// </summary>
        public int WaveNumber { get; private set; } = 1;
        /// <summary>Raised with the accepted offer and the per-request results (e.g. for rewards).</summary>
        public event Action<ShipOffer, IReadOnlyList<GuestRequestResult>> WaveFinished;
        public event Action<ShipOffer> OfferChanged;
        public Func<string, IReadOnlyList<GuestRequestResult>, AudioClip> CompletionSound { get; set; }
        public bool AwaitingResultAcknowledgement { get; private set; }
        bool deferredOffer;
        bool applicationSuspended;

        public void SetResultPending(bool pending)
        {
            AwaitingResultAcknowledgement = pending;
            if (!pending && deferredOffer)
            {
                deferredOffer = false;
                NextOffer();
            }
        }

        internal ShipOfferPanel Panel => panel;
        internal ShipVisual Ship => ship;
        internal GuestServiceController GuestService => guestService;
        internal ResortHud Hud => hud;
        internal BuildingUpgradeController Upgrades => upgrades;
        internal IReadOnlyList<ResortBuilding> Buildings => buildings;
        internal IReadOnlyCollection<string> AvailableServiceIds => AvailableServices();
        /// <summary>Number of scripted waves in the prototype, or 0 when ships are random (MVP or table switched off).</summary>
        public int ScriptedWaveCount => scriptedWaves && waves is { Length: > 0 } && SavedProgress?.PrototypeUnlocks == true
            ? waves.Length : 0;

        void Awake()
        {
            if (waves == null || waves.Length == 0) waves = ScriptedWave.PrototypeTable();
        }

        void Start()
        {
            generator = new ShipOfferGenerator(seed != 0 ? seed : Environment.TickCount, minGuests, maxGuests, maxRequestsPerGuest);
            guestService.WaveCompleted += OnWaveCompleted;
            pauseMenu = PauseMenuController.Instance;
            if (pauseMenu != null) pauseMenu.Paused += SaveActiveWave;
            if (upgrades != null)
            {
                upgrades.OfferPanel = (RectTransform)panel.transform;
                upgrades.ServicePurchased += RefreshOfferAfterPurchase;
                upgrades.ServiceCapacityChanged += RefreshForecast;
            }
            panel.Bind(() => Accept(), () => Reject());
            rushPanel = SuddenRushPanel.Create();
            rushPanel.BoostRequested += BoostRush;
            rushPanel.MoveWorkerRequested += MoveWorkerToRush;
            rushPanel.IgnoreRequested += rushPanel.Hide;
            // Build the first offer from restored ownership even if this Start runs before upgrades.Start.
            var progress = SavedProgress;
            if (progress != null) upgrades.ApplyBuildingLevels();
            if (progress?.SavedWave is ActiveWaveSave saved)
            {
                RestoreWave(saved);
            }
            else NextOffer();
        }

        void OnApplicationPause(bool paused)
        {
            if (applicationSuspended == paused) return;
            applicationSuspended = paused;
            guestService.ApplicationSuspended = paused;
            ship.ApplicationSuspended = paused;
            if (paused) SaveActiveWave();
        }

        void OnApplicationQuit() => SaveActiveWave();

        void OnDestroy()
        {
            if (guestService != null) guestService.WaveCompleted -= OnWaveCompleted;
            if (pauseMenu != null) pauseMenu.Paused -= SaveActiveWave;
            if (upgrades != null)
            {
                upgrades.ServicePurchased -= RefreshOfferAfterPurchase;
                upgrades.ServiceCapacityChanged -= RefreshForecast;
            }
            if (rushPanel != null) Destroy(rushPanel.gameObject);
        }

        void Update()
        {
            if (IsPaused()) return;
            // A building may be finished later; offer a ship as soon as something can serve guests.
            if (State == ShipWaveState.WaitingForServices && AvailableServices().Count > 0) NextOffer();
            if (State == ShipWaveState.Docked) StartService();
            // Guests leave the ship gradually; tell the player once the last one is on the island.
            if (State == ShipWaveState.Running && !arrivalAnnounced && guestService.AllGuestsOffShip)
            {
                arrivalAnnounced = true;
                Status("Všetci hostia sú na ostrove.");
            }
            if (State == ShipWaveState.Running)
            {
                if (warningWaveId != guestService.WaveId)
                {
                    warningWaveId = guestService.WaveId;
                    warnedServices.Clear();
                }
                TryStartRush();
                ShowQueueWarning();
            }
        }

        // SCRUM-227: once, in the scripted rush wave, when half of the guests are off the ship. The trigger depends only on
        // saved guest positions, so a wave restored after a restart starts the rush at the same point, and only once.
        void TryStartRush()
        {
            var progress = SavedProgress;
            if (rushWave <= 0 || ScriptedWaveCount == 0 || Time.unscaledTime < nextRushAttempt ||
                progress?.SavedWave is not ActiveWaveSave saved || saved.rushDone || saved.waveNumber != rushWave ||
                !guestService.IsRunning || guestService.GuestCount == 0 ||
                guestService.GuestsOffShip * 2 < guestService.GuestCount) return;
            string target = RushTarget(progress);
            if (target == null) return;
            var extra = Enumerable.Range(1, rushGuests).Select(n => new AcceptedGuest
            {
                guestId = $"{saved.waveId}-rush-{n}", serviceIds = new[] { target }
            }).ToArray();
            if (!guestService.TryAddRushGuests(extra, rushSeconds))
            {
                nextRushAttempt = Time.unscaledTime + 2;
                return;
            }
            RushServiceId = target;
            promptServiceId = target;
            showingOverload = false;
            warnedServices.Add(target);
            string name = RushBuilding?.DisplayName ?? DisplayName(target);
            bool workerHint = progress.WorkerAllocationEnabled && !progress.HasWorker(target);
            rushPanel.Show(name, workerHint, progress.EnergySettings.cost, CanBoostRush());
            Status($"Nával hostí: {name}!");
        }

        void ShowQueueWarning()
        {
            if (rushPanel.IsVisible)
            {
                if (showingOverload && !guestService.IsServiceOverloaded(promptServiceId))
                    rushPanel.Hide();
                else
                {
                    rushPanel.SetBoostAvailable(CanBoostRush());
                    return;
                }
            }
            var building = buildings.FirstOrDefault(b => b != null &&
                !warnedServices.Contains(b.BuildingId) && guestService.IsServiceOverloaded(b.BuildingId));
            var progress = SavedProgress;
            if (building == null || progress == null) return;
            promptServiceId = building.BuildingId;
            showingOverload = true;
            warnedServices.Add(promptServiceId);
            bool workerHint = progress.WorkerAllocationEnabled && !progress.HasWorker(promptServiceId);
            rushPanel.ShowOverload(building.DisplayName, workerHint, progress.EnergySettings.cost, CanBoostRush());
        }

        // The building without a worker, so moving a worker there is always possible. Workers off: the fallback service.
        string RushTarget(ResortGameState progress)
        {
            var owned = AvailableServices();
            if (progress.WorkerAllocationEnabled)
            {
                string empty = owned.FirstOrDefault(id => !progress.HasWorker(id));
                if (empty != null) return empty;
            }
            return owned.Contains(rushFallbackService) ? rushFallbackService : owned.FirstOrDefault();
        }

        ResortBuilding RushBuilding => buildings.FirstOrDefault(b => b != null && b.BuildingId == (promptServiceId ?? RushServiceId));

        bool CanBoostRush()
        {
            var progress = SavedProgress;
            var building = RushBuilding;
            return progress != null && building != null && guestService.CanBoost(building) &&
                progress.Energy >= progress.EnergySettings.cost && !progress.GetBoost(building.BuildingId).HasValue;
        }

        void BoostRush()
        {
            PauseMenuController.Instance?.PlayClick();
            var building = RushBuilding;
            if (building != null && CanBoostRush() && guestService.TryBoost(building))
            {
                rushPanel.Hide();
                Status($"{building.DisplayName} je zrýchlený.");
                return;
            }
            rushPanel.SetBoostAvailable(false);
            Status("Zrýchlenie teraz nejde. Nával sa obslúži aj bez energie.");
        }

        void MoveWorkerToRush()
        {
            PauseMenuController.Instance?.PlayClick();
            rushPanel.Hide();
            var building = RushBuilding;
            if (building != null) Status($"Ťukni na pracovníka na inej budove a potom na {building.DisplayName}.");
        }

        public bool Accept()
        {
            if (AwaitingResultAcknowledgement || State != ShipWaveState.Offered || CurrentOffer == null || IsPaused() || guestService.IsRunning) return false;
            var progress = SavedProgress;
            if (progress != null && !progress.TrySaveActiveWave(new ActiveWaveSave
            {
                waveId = CurrentOffer.WaveId,
                waveNumber = WaveNumber,
                passengers = CurrentOffer.CreatePassengers().ToArray()
            }))
            {
                Status("Prijatú loď sa nepodarilo uložiť.");
                return false;
            }
            State = ShipWaveState.Arriving;
            panel.Hide();
            Play(arrivalClip);
            Status("Loď sa blíži k prístavu.");
            ship.Arrive(() => State = ShipWaveState.Docked);
            return true;
        }

        void SaveActiveWave()
        {
            if (!IsWaveActive || SavedProgress is not ResortGameState progress ||
                progress.SavedWave is not ActiveWaveSave saved) return;

            saved.arrivalProgress = ship.ArrivalProgress;
            if (State == ShipWaveState.Running) saved.guests = guestService.CaptureProgress(out saved.queueTimes);
            if (!progress.TrySaveActiveWave(saved)) Status("Rozbehnutú vlnu sa nepodarilo uložiť.");
        }

        void RestoreWave(ActiveWaveSave saved)
        {
            if (ShipOfferGenerator.WaveId(saved.waveNumber) != saved.waveId)
            {
                ReportRestoreFailure();
                return;
            }

            // The exact accepted ship comes back: same wave ID, the same guests and each guest's original requests.
            CurrentOffer = ShipOffer.FromPassengers(saved.waveId, saved.passengers);
            IntroducedServiceId = null;
            WaveNumber = saved.waveNumber;
            panel.Hide();

            if (saved.guests is { Length: > 0 })
            {
                if (!guestService.TryRestoreWave(saved))
                {
                    ReportRestoreFailure();
                    return;
                }
                ship.ResumeArrival(1, null);
                arrivalAnnounced = guestService.AllGuestsOffShip;
                State = ShipWaveState.Running;
                WaveNumber++;
                Status("Rozbehnutá vlna obnovená.");
                return;
            }

            State = ShipWaveState.Arriving;
            ship.ResumeArrival(saved.arrivalProgress, () => State = ShipWaveState.Docked);
            Status("Loď sa blíži k prístavu.");
        }

        void ReportRestoreFailure()
        {
            panel.Hide();
            enabled = false;
            Debug.LogWarning("The saved ship wave could not be restored.", this);
            Status("Uloženú vlnu sa nepodarilo obnoviť.");
        }

        public bool Reject()
        {
            if (AwaitingResultAcknowledgement || State != ShipWaveState.Offered || IsPaused()) return false;
            Play(rejectClip);
            NextOffer();
            Status("Loď odmietnutá.");
            return true;
        }

        void StartService()
        {
            if (guestService.TryStartWave(CurrentOffer.WaveId, CurrentOffer.CreatePassengers()))
            {
                arrivalAnnounced = false;
                State = ShipWaveState.Running;
                WaveNumber++;
                Status("Hostia vystupujú na ostrov.");
                return;
            }
            if (SavedProgress?.SavedWave != null) ReportRestoreFailure();
            else Leave();
        }

        void OnWaveCompleted(string waveId, IReadOnlyList<GuestRequestResult> results)
        {
            if (State != ShipWaveState.Running || CurrentOffer == null || waveId != CurrentOffer.WaveId) return;
            var finished = CurrentOffer;
            Play(CompletionSound?.Invoke(waveId, results) ?? completedClip);
            int finishedWave = WaveNumber - 1;
            Status(finishedWave == ScriptedWaveCount ? "Finálna vlna prototypu dokončená!" : "Vlna dokončená!");
            Leave();
            WaveFinished?.Invoke(finished, results);
        }

        void Leave()
        {
            if (rushPanel != null) rushPanel.Hide();
            State = ShipWaveState.Departing;
            ship.Depart(NextOffer);
        }

        // An offer already on screen is replaced, so the player sees the new service before accepting (SCRUM-173).
        // The panel marks it as new; the HUD keeps the purchase message. During results or while the ship leaves,
        // the next offer is created afterwards and includes it anyway.
        /// <summary>
        /// SCRUM-239: true when the offered requests for a service are more than its building can take while the guests
        /// arrive, at its current level and staffing.
        /// </summary>
        public bool QueueLikely(string serviceId) => ForecastLoad(serviceId) >= forecastWarningLoad;

        /// <summary>
        /// Offered requests for a service divided by what its building can take while the guests arrive:
        /// 1 means just enough. 0 without an offer or requests for that service.
        /// </summary>
        public double ForecastLoad(string serviceId)
        {
            var offer = CurrentOffer;
            if (offer == null) return 0;
            int requests = offer.RequestsPerService.Where(entry => entry.Key == serviceId).Sum(entry => entry.Value);
            var level = buildings.FirstOrDefault(b => b != null && b.BuildingId == serviceId)?.CurrentService;
            if (requests == 0 || level == null) return 0;
            float arrival = guestService.PrototypeDisembarkSeconds + forecastWalkSeconds;
            double servable = ShipQueueForecast.Servable(level.Capacity, level.SecondsPerRequest,
                guestService.ServiceSpeed(serviceId), arrival);
            return ShipQueueForecast.Load(requests, servable);
        }

        // SCRUM-239: an upgrade or a worker move changes the forecast, never the ship: same passengers, same requests.
        void RefreshForecast()
        {
            if (State == ShipWaveState.Offered && CurrentOffer != null && !AwaitingResultAcknowledgement)
                panel.Show(CurrentOffer, DisplayName, IntroducedServiceId, QueueLikely, VipName);
        }

        void RefreshOfferAfterPurchase()
        {
            if (State is ShipWaveState.Offered or ShipWaveState.WaitingForServices) NextOffer();
        }

        void NextOffer()
        {
            if (AwaitingResultAcknowledgement)
            {
                deferredOffer = true;
                panel.Hide();
                return;
            }
            WaveNumber = FirstUnusedWaveNumber(WaveNumber);
            // If both purchases are awaiting their first ship, introduce them one at a time.
            var services = AvailableServices();
            var progress = SavedProgress;
            IntroducedServiceId = null;
            if (progress?.FirstPoolWavePending == true && services.Contains(ResortBuilding.PoolId))
            {
                IntroducedServiceId = ResortBuilding.PoolId;
                if (progress.FirstBungalowWavePending) services.Remove(ResortBuilding.BungalowId);
            }
            else if (progress?.FirstBungalowWavePending == true && services.Contains(ResortBuilding.BungalowId))
                IntroducedServiceId = ResortBuilding.BungalowId;
            int scripted = ScriptedWaveCount;
            // The prototype follows the wave table; a rejected ship brings the same wave with other guests.
            CurrentOffer = scripted > 0
                ? generator.FromScript(waves[Math.Min(WaveNumber, scripted) - 1], services, WaveNumber, IntroducedServiceId)
                : null;
            CurrentOffer ??= IntroducedServiceId != null
                ? generator.NextIntroduction(services, IntroducedServiceId, WaveNumber)
                : generator.Next(services, WaveNumber);
            // SCRUM-215: a rejected ship is replaced by a new draw, which may or may not carry a VIP.
            if (WaveNumber >= vipFirstWave)
                CurrentOffer = generator.WithVip(CurrentOffer, vipProfiles, vipChance, IntroducedServiceId);
            if (CurrentOffer == null)
            {
                State = ShipWaveState.WaitingForServices;
                panel.ShowUnavailable("Postav aspoň jednu budovu, aby mohli prísť hostia.");
            }
            else
            {
                State = ShipWaveState.Offered;
                panel.Show(CurrentOffer, DisplayName, IntroducedServiceId, QueueLikely, VipName);
            }
            OfferChanged?.Invoke(CurrentOffer);
        }

        /// <summary>SCRUM-206: the Slovak name of a VIP type, or the id itself when the type is unknown.</summary>
        public string VipName(string typeId) =>
            vipProfiles?.FirstOrDefault(p => p != null && p.id == typeId)?.displayName ?? typeId;

        ResortGameState SavedProgress => upgrades != null ? upgrades.GameState : null;

        // After a restart the controller starts at 1, but the shared state remembers completed waves
        // and refuses to begin one of them again, so skip every saved wave ID.
        int FirstUnusedWaveNumber(int from)
        {
            var saved = SavedProgress;
            if (saved == null) return Math.Max(1, from);
            int number = Math.Max(from, saved.CompletedWaves + 1);
            while (saved.HasCompletedWave(ShipOfferGenerator.WaveId(number))) number++;
            return number;
        }

        // Guests only ask for services the player owns (SCRUM-172). Ownership comes from the saved progress, not from
        // the scene, so it is right even before the buildings show their saved levels. A service that is unlocked by
        // reputation but not bought yet has level 0, so nobody requests it.
        List<string> AvailableServices()
        {
            var progress = SavedProgress;
            return buildings.Where(b => b != null && (progress != null
                    ? b.GetLevel(progress.GetBuildingLevel(b.BuildingId, b.InitialLevel)) != null
                    : b.CurrentService != null))
                .Select(b => b.BuildingId).ToList();
        }

        string DisplayName(string buildingId) =>
            buildings.FirstOrDefault(b => b != null && b.BuildingId == buildingId)?.ServiceName ?? buildingId;

        void Status(string message)
        {
            if (hud != null) hud.SetStatus(message);
        }

        static void Play(AudioClip clip)
        {
            var menu = PauseMenuController.Instance;
            if (clip != null && menu != null && menu.UiSource != null) menu.UiSource.PlayOneShot(clip);
        }

        bool IsPaused() => applicationSuspended ||
            Time.timeScale <= 0 || (PauseMenuController.Instance != null && PauseMenuController.Instance.IsPaused);
    }
}
