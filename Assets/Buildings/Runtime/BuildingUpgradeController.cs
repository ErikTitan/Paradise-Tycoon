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

        internal event Action PoolPurchased;
        internal GuestServiceController GuestService { get; set; }
        int displayedSeconds;
        bool serviceRunning;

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
                BindState(new ResortGameState(Application.persistentDataPath, buildings, coins, economy, progression));
            }
        }

        void Start()
        {
            panel.Bind(ConfirmOrPurchase, Boost, Close);
            panel.gameObject.SetActive(false);
            hud.BuildRequested += ShowPoolSite;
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
            if (hud != null)
            {
                hud.BuildRequested -= ShowPoolSite;
                hud.UpgradeRequested -= ShowFromHud;
            }
            if (state != null) state.Changed -= Refresh;
        }

        void Update()
        {
            bool paused = IsPaused();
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

            if (hit != null)
            {
                PauseMenuController.Instance?.PlayClick();
                Open(hit);
            }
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

        void ShowPoolSite()
        {
            var pool = System.Array.Find(buildings, building => building.IsPoolSite);
            if (pool != null) Open(pool);
            else hud.SetStatus("Nie je dostupné stavenisko na nákup.");
        }

        internal ResortBuilding FindBuilding(string id) => Array.Find(buildings, building => building.BuildingId == id);

        internal void Open(ResortBuilding building)
        {
            worldPress = null;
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
            float managerSpeed = GuestService != null ? GuestService.ManagerSpeed(selected.BuildingId)
                : GameState?.ManagerSpeedMultiplier ?? 1f;
            panel.Show(selected, state, confirming, feedback, managerSpeed, serviceRunning);
        }

        void Boost()
        {
            if (selected == null || IsPaused() || !CanBoostSelected()) return;
            PauseMenuController.Instance?.PlayClick();
            feedback = "";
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
            if (selected == null || !panel.gameObject.activeSelf) return;
            if (selected.Level != quotedLevel || state.IsWaveActive) confirming = false;
            if (state.IsWaveActive || serviceRunning) feedback = "";
            ShowSelection();
        }

        void ConfirmOrPurchase()
        {
            if (selected == null || IsPaused()) return;
            var resort = state as ResortGameState;
            bool buyingPool = selected.IsPoolSite && resort != null;
            var next = selected.GetLevel(selected.Level + 1);
            if (next == null || state.IsWaveActive ||
                (buyingPool ? resort.PoolReputationMissing > 0 || resort.Coins < resort.PoolPurchaseCost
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
            if (buyingPool)
            {
                if (resort.TryPurchasePool())
                {
                    panel.gameObject.SetActive(false);
                    hud.SetStatus("Bazén je postavený.");
                    PoolPurchased?.Invoke();
                    return;
                }
                feedback = "Bazén sa nepodarilo kúpiť. Skús znova.";
                Refresh();
                return;
            }

            feedback = selected.Level == quotedLevel && state.TryPurchaseUpgrade(selected.BuildingId, quotedLevel, next.Cost)
                ? "Vylepšenie dokončené."
                : "Vylepšenie sa nepodarilo. Skús znova.";
            Refresh();
        }
    }
}
