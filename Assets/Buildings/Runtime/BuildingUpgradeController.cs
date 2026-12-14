using System;
using System.Collections.Generic;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Guests;
using ParadiseTycoon.Hud;
using ParadiseTycoon.Scrum104;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;

namespace ParadiseTycoon.Buildings
{
    public sealed class BuildingUpgradeController : MonoBehaviour
    {
        [SerializeField] ResortBuilding[] buildings;
        [SerializeField] Camera worldCamera;
        [SerializeField] BuildingUpgradePanel panel;
        [SerializeField] ResortHud hud;
        [SerializeField, Min(0)] int startingCoins = 10000;
        [SerializeField] ResortEconomySettings economy = new();

        readonly List<RaycastResult> uiHits = new();
        IBuildingUpgradeState state;
        ResortBuilding selected;
        ButtonControl worldPress;
        int quotedLevel;
        bool confirming;
        bool started;
        string feedback = "";

        internal event Action ServicePurchased;
        /// <summary>A building got faster or slower without a new service: an upgrade or a worker move (SCRUM-239).</summary>
        internal event Action ServiceCapacityChanged;
        internal GuestServiceController GuestService { get; set; }
        int displayedSeconds;
        bool serviceRunning;
        ResortBuilding workerSource;
        WorkerBadge[] badges;
        internal RectTransform OfferPanel { get; set; }
        readonly Vector3[] offerCorners = new Vector3[4];

        // The same instance is used by purchases, the HUD, and the guest/ship systems.
        public ResortGameState GameState
        {
            get
            {
                EnsureState();
                return state as ResortGameState;
            }
        }

        void EnsureState()
        {
            if (state == null)
            {
                var progression = Resources.Load<ResortProgressionSettings>("ResortProgressionSettings");
                int coins = progression != null ? progression.startingCoins : startingCoins;
                BindState(new ResortGameState(Application.persistentDataPath, buildings, coins, economy, progression,
                    prototypeUnlocks: progression == null || progression.prototypeUnlocks,
                    workerAllocationEnabled: progression != null && progression.workerAllocationEnabled));
            }
        }

        void Start()
        {
            panel.Bind(ConfirmOrPurchase, Boost, Close);
            panel.gameObject.SetActive(false);
            hud.BuildRequested += ShowBuildSite;
            hud.UpgradeRequested += ShowFromHud;
            EnsureState();
            started = true;
            Refresh();
            if (state is ResortGameState resort && resort.SaveError != null)
                hud.SetStatus("Postup sa nepodarilo načítať alebo uložiť. Skontroluj úložisko.");
        }

        public void BindState(IBuildingUpgradeState sharedState)
        {
            if (sharedState == null) throw new System.ArgumentNullException(nameof(sharedState));
            if (state != null) state.Changed -= Refresh;
            state = sharedState;
            state.Changed += Refresh;
            hud.BindState(sharedState);
            confirming = false;
            Refresh();
        }

        public void SetWaveActive(bool active) => GameState?.SetExternalWaveActive(active);

        void OnDestroy()
        {
            if (badges != null)
                foreach (var badge in badges)
                    if (badge != null) Destroy(badge.gameObject);
            if (hud != null)
            {
                hud.BuildRequested -= ShowBuildSite;
                hud.UpgradeRequested -= ShowFromHud;
            }
            if (state != null) state.Changed -= Refresh;
        }

        void Update()
        {
            bool paused = IsPaused();
            if (paused && workerSource != null) ClearWorkerSelection();
            if (panel.gameObject.activeSelf || paused)
            {
                worldPress = null;
                if (!paused && selected != null && state.IsWaveActive &&
                    (serviceRunning != CanBoostSelected() || displayedSeconds != RemainingSeconds()))
                    ShowSelection();
                return;
            }

            var touch = Touchscreen.current?.primaryTouch;
            var mouse = Mouse.current;
            if (touch != null && (touch.press.isPressed || touch.press.wasReleasedThisFrame))
                SelectOnRelease(touch.press, touch.position.ReadValue());
            else if (mouse != null)
                SelectOnRelease(mouse.leftButton, mouse.position.ReadValue());
        }

        void SelectOnRelease(ButtonControl press, Vector2 screenPoint)
        {
            if (press.wasPressedThisFrame)
                worldPress = IsOverUi(screenPoint) ? null : press;

            if (!press.wasReleasedThisFrame || worldPress != press) return;
            worldPress = null;
            if (IsOverUi(screenPoint)) return;

            Ray ray = worldCamera.ScreenPointToRay(screenPoint);
            var islandPlane = new Plane(Vector3.forward, Vector3.zero);
            if (!islandPlane.Raycast(ray, out float distance)) return;

            Vector3 worldPoint = ray.GetPoint(distance);
            ResortBuilding hit = null;
            foreach (var building in buildings)
            {
                if (building.Contains(worldPoint) && (hit == null || DrawsInFront(building, hit)))
                    hit = building;
            }

            if (workerSource != null) SelectWorker(hit);
            else if (hit != null)
            {
                PauseMenuController.Instance?.PlayClick();
                Open(hit);
            }
        }

        void LateUpdate()
        {
            if (badges == null) return;
            bool offerVisible = OfferPanel != null && OfferPanel.gameObject.activeInHierarchy;
            if (offerVisible) OfferPanel.GetWorldCorners(offerCorners);
            // The HUD reserves 112 units at the top and scales with screen height.
            float top = Screen.safeArea.yMax - 120f * Screen.height / 720f;
            foreach (var badge in badges)
            {
                if (!badge.gameObject.activeSelf) continue;
                var point = worldCamera.WorldToScreenPoint(badge.Building.MarkerPosition);
                var half = badge.rectTransform.rect.size * (.5f * badge.canvas.scaleFactor);
                point.y = Mathf.Min(point.y, top - half.y);
                if (offerVisible && point.y + half.y > offerCorners[0].y && point.y - half.y < offerCorners[1].y)
                    point.x = Mathf.Min(point.x, offerCorners[0].x - half.x - 6);
                badge.transform.position = new Vector3(point.x, point.y, 0);
            }
        }

        void RefreshBadges()
        {
            if (state is not ResortGameState { WorkerAllocationEnabled: true } resort)
            {
                workerSource = null;
                if (badges != null)
                    foreach (var badge in badges) badge.gameObject.SetActive(false);
                return;
            }
            badges ??= Array.ConvertAll(buildings, building =>
                WorkerBadge.Create(panel.transform.parent, building, () => SelectWorker(building)));
            foreach (var badge in badges)
                badge.Show(resort.HasWorker(badge.Building.BuildingId), workerSource);
        }

        void ClearWorkerSelection()
        {
            workerSource = null;
            RefreshBadges();
        }

        void SelectWorker(ResortBuilding target)
        {
            if (IsPaused() || Time.timeScale <= 0 || panel.gameObject.activeSelf ||
                state is not ResortGameState { WorkerAllocationEnabled: true } resort) return;
            PauseMenuController.Instance?.PlayClick();
            if (target == null || target.Level == 0 || workerSource == target)
            {
                ClearWorkerSelection();
                hud.SetStatus("Presun zrušený.");
                return;
            }
            if (resort.HasWorker(target.BuildingId))
            {
                workerSource = target;
                RefreshBadges();
                hud.SetStatus("Ťukni na budovu označenú SEM.");
                return;
            }
            if (workerSource == null)
            {
                hud.SetStatus("Najprv vyber pracovníka na inej budove.");
                return;
            }
            string from = workerSource.BuildingId;
            ClearWorkerSelection();
            ServiceQueueTime[] times = null;
            var progress = GuestService != null && GuestService.IsRunning
                ? GuestService.CaptureProgress(out times, from, target.BuildingId) : null;
            if (!resort.TryMoveWorker(from, target.BuildingId, progress, times))
            {
                hud.SetStatus("Presun sa nepodaril. Skús znova.");
                return;
            }
            GuestService?.WorkerMoved(from, target.BuildingId);
            hud.SetStatus($"{target.DisplayName} má pracovníka.");
            ServiceCapacityChanged?.Invoke();
        }

        bool IsOverUi(Vector2 screenPoint)
        {
            if (EventSystem.current == null) return false;

            var pointer = new PointerEventData(EventSystem.current) { position = screenPoint };
            EventSystem.current.RaycastAll(pointer, uiHits);
            foreach (var hit in uiHits)
            {
                if (hit.module is GraphicRaycaster) return true;
            }
            return false;
        }

        static bool DrawsInFront(ResortBuilding candidate, ResortBuilding current)
        {
            var a = candidate.SortingGroup;
            var b = current.SortingGroup;
            int layer = SortingLayer.GetLayerValueFromID(a.sortingLayerID)
                .CompareTo(SortingLayer.GetLayerValueFromID(b.sortingLayerID));
            if (layer != 0) return layer > 0;
            if (a.sortingOrder != b.sortingOrder) return a.sortingOrder > b.sortingOrder;
            return candidate.transform.position.y < current.transform.position.y;
        }

        static bool IsPaused() => PauseMenuController.Instance != null && PauseMenuController.Instance.IsPaused;

        void ShowFromHud()
        {
            if (selected != null) Open(selected);
            else hud.SetStatus("Vyber budovu na ostrove.");
        }

        void ShowBuildSite()
        {
            var pool = Array.Find(buildings, building => building.IsPoolSite);
            var bungalow = Array.Find(buildings, building => building.IsBungalowSite);
            var site = pool ?? bungalow;
            if (site != null) Open(site);
            else hud.SetStatus("Nie je dostupné stavenisko na nákup.");
        }

        internal ResortBuilding FindBuilding(string id) => Array.Find(buildings, building => building.BuildingId == id);

        internal void Open(ResortBuilding building)
        {
            worldPress = null;
            ClearWorkerSelection();
            selected = building;
            confirming = false;
            feedback = "";
            ShowSelection();
        }

        bool CanBoostSelected() => GuestService != null && GuestService.CanBoost(selected);

        int RemainingSeconds() =>
            Mathf.CeilToInt(GameState?.GetBoost(selected.BuildingId)?.secondsLeft ?? 0);

        void ShowSelection()
        {
            serviceRunning = CanBoostSelected();
            displayedSeconds = RemainingSeconds();
            float speed = GuestService != null ? GuestService.ServiceSpeed(selected.BuildingId) :
                GameState?.StaffedServiceSpeed(selected.BuildingId) ?? 1f;
            panel.Show(selected, state, confirming, feedback, speed, serviceRunning);
        }

        void Boost()
        {
            if (selected == null || IsPaused() || !CanBoostSelected()) return;
            PauseMenuController.Instance?.PlayClick();
            feedback = "";
            var resort = GameState;
            if (resort != null && resort.Energy < resort.EnergySettings.cost)
            {
                feedback = resort.TryGrantVideoEnergy()
                    ? $"Video pozreté: +{resort.EnergySettings.videoReward} energie."
                    : "Video teraz nie je dostupné.";
                ShowSelection();
                return;
            }
            if (!GuestService.TryBoost(selected))
            {
                feedback = "Zrýchlenie sa nepodarilo. Skús znova.";
                ShowSelection();
            }
        }

        void Close()
        {
            confirming = false;
            feedback = "";
            panel.gameObject.SetActive(false);
            PauseMenuController.Instance?.PlayClick();
        }

        internal void ApplyBuildingLevels()
        {
            foreach (var building in buildings)
            {
                int level = state.GetBuildingLevel(building.BuildingId, building.InitialLevel);
                building.ApplyLevel(Mathf.Clamp(level, 0, building.MaxLevel));
            }
        }

        void Refresh()
        {
            if (!started) return;
            ApplyBuildingLevels();
            if (workerSource != null && GameState?.HasWorker(workerSource.BuildingId) != true) workerSource = null;
            RefreshBadges();
            if (selected == null || !panel.gameObject.activeSelf) return;
            if (selected.Level != quotedLevel || state.IsWaveActive) confirming = false;
            if (state.IsWaveActive || serviceRunning) feedback = "";
            ShowSelection();
        }

        void ConfirmOrPurchase()
        {
            if (selected == null || !panel.gameObject.activeSelf || IsPaused()) return;
            var resort = state as ResortGameState;
            bool buyingPool = selected.IsPoolSite && resort != null;
            bool buyingBungalow = selected.IsBungalowSite && resort != null;
            var next = selected.GetLevel(selected.Level + 1);
            if (next == null || state.IsWaveActive ||
                (buyingPool ? !resort.PoolUnlocked || resort.Coins < resort.PoolPurchaseCost
                    : buyingBungalow ? !resort.BungalowUnlocked || resort.Coins < resort.BungalowPurchaseCost
                    : selected.Level == 0 || state.Coins < next.Cost))
            {
                confirming = false;
                Refresh();
                return;
            }

            PauseMenuController.Instance?.PlayClick();
            if (!confirming)
            {
                quotedLevel = selected.Level;
                confirming = true;
                feedback = "";
                Refresh();
                return;
            }

            confirming = false;
            if (buyingPool || buyingBungalow)
            {
                if (buyingPool ? resort.TryPurchasePool() : resort.TryPurchaseBungalow())
                {
                    panel.gameObject.SetActive(false);
                    hud.SetStatus((buyingPool ? "Bazén je postavený." : "Bungalovy • Výhľad na oceán") +
                        (resort.WorkerAllocationEnabled ? " • +1 pracovník" : ""));
                    ServicePurchased?.Invoke();
                    return;
                }
                feedback = "Nákup sa nepodaril. Skús znova.";
                Refresh();
                return;
            }

            bool upgraded = selected.Level == quotedLevel && state.TryPurchaseUpgrade(selected.BuildingId, quotedLevel, next.Cost);
            feedback = upgraded ? "Vylepšenie dokončené." : "Vylepšenie sa nepodarilo. Skús znova.";
            Refresh();
            if (upgraded) ServiceCapacityChanged?.Invoke();
        }
    }
}
