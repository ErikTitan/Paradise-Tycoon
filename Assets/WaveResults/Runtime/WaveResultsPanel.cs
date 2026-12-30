using System;
using System.Globalization;
using System.Linq;
using System.Text;
using ParadiseTycoon.Buildings;
using ParadiseTycoon.Hud;
using ParadiseTycoon.GameState;
using ParadiseTycoon.Scrum104;
using UnityEngine;
using UnityEngine.UI;

namespace ParadiseTycoon.WaveResults
{
    public sealed class WaveResultsPanel : MonoBehaviour, IWaveResultsView
    {
        static readonly Color Ink = new Color(.06f, .17f, .22f);
        static readonly Color Sea = new Color(.04f, .47f, .49f);
        static readonly CultureInfo Format = CultureInfo.GetCultureInfo("sk-SK");
        readonly HudIcon[] stars = new HudIcon[5];
        RectTransform safeArea, card;
        GameObject overlay;
        Text satisfaction, completed, reward, reputation, progression, explanation, energy;
        Text suggestion, vipBonusCoins, vipBonusReputation;
        RectTransform vipBonusRow, vipCoinGroup, vipReputationGroup;
        Button detail, continueButton;
        RectTransform unlockCard;
        Text unlockTitle, unlockInfo;
        ResortBuilding unlocked;
        ResortBuilding recommended;
        internal BuildingUpgradeController Upgrades { get; set; }
        public Func<string> ProgressionText { get; set; }
        bool hasVip;
        Rect lastSafeArea;
        Vector2Int lastScreen;
        public event Action ReturnRequested;
        public bool IsVisible => overlay != null && overlay.activeSelf;

        public static WaveResultsPanel Create()
        {
            var root = new GameObject("WaveResults", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 200;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = .5f;
            var panel = root.AddComponent<WaveResultsPanel>();
            panel.Build();
            return panel;
        }

        void Build()
        {
            overlay = Rect("ResultsOverlay", transform).gameObject;
            Stretch((RectTransform)overlay.transform);
            overlay.AddComponent<Image>().color = new Color(0, 0, 0, .65f);
            safeArea = Rect("SafeArea", overlay.transform);
            card = Rect("Card", safeArea);
            card.anchorMin = card.anchorMax = new Vector2(.5f, .5f);
            card.gameObject.AddComponent<Image>().color = new Color(.94f, .96f, .91f);
            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(28, 28, 20, 20);
            layout.spacing = 9;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            var title = Label("Title", card, "Výsledok vlny", 32, 42, TextAnchor.MiddleCenter);
            title.fontStyle = FontStyle.Bold;

            var starsRow = Rect("Stars", card);
            Height(starsRow, 50);
            var row = starsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.childAlignment = TextAnchor.MiddleCenter;
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = row.childForceExpandHeight = false;
            row.spacing = 12;
            for (int i = 0; i < stars.Length; i++)
            {
                var icon = Rect("Star" + (i + 1), starsRow);
                var size = icon.gameObject.AddComponent<LayoutElement>();
                size.preferredWidth = size.preferredHeight = 46;
                stars[i] = icon.gameObject.AddComponent<HudIcon>();
                stars[i].SetShape(HudIcon.Shape.Resort);
                stars[i].raycastTarget = false;
            }
            var summaryRow = CenteredRow("Summary", card, 48);
            summaryRow.gameObject.AddComponent<Image>().color = new Color(.85f, .92f, .90f);
            var summaryLayout = summaryRow.GetComponent<HorizontalLayoutGroup>();
            summaryLayout.padding = new RectOffset(12, 12, 0, 0);
            summaryLayout.spacing = 20;
            summaryLayout.childForceExpandWidth = true;
            satisfaction = SummaryLabel("Satisfaction", summaryRow, 300);
            completed = SummaryLabel("CompletedRequests", summaryRow, 450);

            var rewardRow = CenteredRow("RewardRow", card, 48);
            rewardRow.GetComponent<HorizontalLayoutGroup>().spacing = 8;
            var rewardTitle = Label("RewardTitle", rewardRow, "Odmena:", 22, 48, TextAnchor.MiddleCenter);
            rewardTitle.fontStyle = FontStyle.Bold;
            reward = Label("RewardCoins", rewardRow, "", 22, 48, TextAnchor.MiddleCenter);
            reward.fontStyle = FontStyle.Bold;
            var coinRect = Rect("RewardCoin", rewardRow);
            Width(coinRect, 30);
            var coin = coinRect.gameObject.AddComponent<HudIcon>();
            coin.SetShape(HudIcon.Shape.Coin);
            coin.color = new Color(1f, .75f, .29f);
            coin.raycastTarget = false;
            vipBonusRow = CenteredRow("VipBonus", rewardRow, 48);
            vipBonusRow.GetComponent<HorizontalLayoutGroup>().spacing = 6;
            var bonusGap = Rect("RewardSeparation", vipBonusRow);
            Width(bonusGap, 24);
            var bonusTitle = Label("VipBonusTitle", vipBonusRow, "VIP bonus:", 22, 48, TextAnchor.MiddleCenter);
            bonusTitle.color = new Color(.40f, .24f, .60f);
            bonusTitle.fontStyle = FontStyle.Bold;
            vipCoinGroup = CenteredRow("VipCoins", vipBonusRow, 48);
            vipCoinGroup.GetComponent<HorizontalLayoutGroup>().spacing = 6;
            vipBonusCoins = Label("Amount", vipCoinGroup, "", 22, 48, TextAnchor.MiddleCenter);
            vipBonusCoins.fontStyle = FontStyle.Bold;
            var vipCoin = Rect("Icon", vipCoinGroup);
            Width(vipCoin, 30);
            var vipCoinIcon = vipCoin.gameObject.AddComponent<HudIcon>();
            vipCoinIcon.SetShape(HudIcon.Shape.Coin);
            vipCoinIcon.color = coin.color;
            vipCoinIcon.raycastTarget = false;
            vipReputationGroup = CenteredRow("VipReputation", vipBonusRow, 48);
            vipReputationGroup.GetComponent<HorizontalLayoutGroup>().spacing = 6;
            vipBonusReputation = Label("Amount", vipReputationGroup, "", 22, 48, TextAnchor.MiddleCenter);
            vipBonusReputation.fontStyle = FontStyle.Bold;
            vipBonusReputation.color = bonusTitle.color;
            var vipReputation = Rect("Icon", vipReputationGroup);
            Width(vipReputation, 30);
            var vipReputationIcon = vipReputation.gameObject.AddComponent<HudIcon>();
            vipReputationIcon.SetShape(HudIcon.Shape.Resort);
            vipReputationIcon.color = new Color(.70f, .43f, .92f);
            vipReputationIcon.raycastTarget = false;
            vipBonusRow.gameObject.SetActive(false);
            var gap = Rect("RewardGap", rewardRow);
            Width(gap, 20);
            reputation = Label("RewardReputation", rewardRow, "", 22, 48, TextAnchor.MiddleCenter);
            reputation.fontStyle = FontStyle.Bold;
            reputation.color = new Color(.40f, .24f, .60f);
            var reputationIconRect = Rect("RewardReputationIcon", rewardRow);
            Width(reputationIconRect, 30);
            var reputationIcon = reputationIconRect.gameObject.AddComponent<HudIcon>();
            reputationIcon.SetShape(HudIcon.Shape.Resort);
            reputationIcon.color = new Color(.70f, .43f, .92f);
            reputationIcon.raycastTarget = false;
            var energyGap = Rect("EnergyRewardGap", rewardRow);
            Width(energyGap, 20);
            energy = Label("RewardEnergy", rewardRow, "", 22, 48, TextAnchor.MiddleCenter);
            energy.fontStyle = FontStyle.Bold;
            energy.color = new Color(.05f, .4f, .5f);
            var energyIconRect = Rect("RewardEnergyIcon", rewardRow);
            Width(energyIconRect, 30);
            var energyIcon = energyIconRect.gameObject.AddComponent<HudIcon>();
            energyIcon.SetShape(HudIcon.Shape.Energy);
            energyIcon.color = new Color(.15f, .65f, .85f);
            energyIcon.raycastTarget = false;
            progression = Label("ReputationProgress", card, "", 21, 30, TextAnchor.MiddleCenter);
            progression.resizeTextForBestFit = true;
            progression.resizeTextMinSize = 15;
            progression.resizeTextMaxSize = 21;
            reward.color = new Color(.45f, .29f, .04f);
            var divider = Rect("Divider", card);
            Height(divider, 1);
            divider.gameObject.AddComponent<Image>().color = new Color(.06f, .17f, .22f, .15f);
            var explanationTitle = Label("ExplanationTitle", card, "Čo ovplyvnilo hodnotenie", 25, 34, TextAnchor.MiddleLeft);
            explanationTitle.fontStyle = FontStyle.Bold;

            var scroll = Rect("Explanation", card);
            var scrollSize = scroll.gameObject.AddComponent<LayoutElement>();
            scrollSize.minHeight = 85;
            scrollSize.flexibleHeight = 1;
            var scrollRect = scroll.gameObject.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            var viewport = Rect("Viewport", scroll);
            Stretch(viewport);
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = new Vector2(-18, -4);
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();
            explanation = Label("Services", viewport, "", 21, 0, TextAnchor.UpperLeft);
            explanation.supportRichText = true;
            var content = explanation.rectTransform;
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = Vector2.zero;
            var fit = content.gameObject.AddComponent<ContentSizeFitter>();
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scrollRect.viewport = viewport;
            scrollRect.content = content;
            var track = Rect("Scrollbar", scroll);
            track.anchorMin = new Vector2(1, 0);
            track.anchorMax = Vector2.one;
            track.pivot = Vector2.one;
            track.sizeDelta = new Vector2(10, -4);
            track.anchoredPosition = Vector2.zero;
            track.gameObject.AddComponent<Image>().color = new Color(.06f, .17f, .22f, .08f);
            var handle = Rect("Handle", track);
            Stretch(handle);
            var handleImage = handle.gameObject.AddComponent<Image>();
            handleImage.color = Sea;
            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            suggestion = Label("UpgradeSuggestion", card, "", 21, 60, TextAnchor.MiddleCenter);
            suggestion.color = Sea;
            suggestion.resizeTextForBestFit = true;
            suggestion.resizeTextMinSize = 16;
            suggestion.resizeTextMaxSize = 21;
            var buttonRow = CenteredRow("ButtonRow", card, 50);
            buttonRow.GetComponent<HorizontalLayoutGroup>().spacing = 16;
            continueButton = ActionButton("ReturnToIsland", buttonRow, "Späť na ostrov", 480, Sea);
            continueButton.onClick.AddListener(() => {
                if (PauseMenuController.Instance != null) PauseMenuController.Instance.PlayClick();
                if (unlocked == null) ReturnRequested?.Invoke();
                else
                {
                    card.gameObject.SetActive(false);
                    unlockCard.gameObject.SetActive(true);
                }
            });
            detail = ActionButton("UpgradeDetails", buttonRow, "Detail budovy", 300, Ink);
            detail.onClick.AddListener(() => {
                if (!IsVisible || recommended == null || Upgrades == null) return;
                var building = recommended;
                if (PauseMenuController.Instance != null) PauseMenuController.Instance.PlayClick();
                ReturnRequested?.Invoke();
                if (!IsVisible) Upgrades.Open(building);
            });
            BuildUnlockCard();
            overlay.SetActive(false);
        }

        void BuildUnlockCard()
        {
            unlockCard = Rect("UnlockCard", safeArea);
            unlockCard.gameObject.AddComponent<Image>().color = new Color(.94f, .96f, .91f);
            var layout = unlockCard.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(30, 30, 26, 26);
            layout.spacing = 12;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleCenter;
            var caption = Label("NewArea", unlockCard, "NOVÁ OBLASŤ", 21, 32, TextAnchor.MiddleCenter);
            caption.color = Sea;
            caption.fontStyle = FontStyle.Bold;
            unlockTitle = Label("Area", unlockCard, "", 36, 48, TextAnchor.MiddleCenter);
            unlockTitle.fontStyle = FontStyle.Bold;
            unlockInfo = Label("Terms", unlockCard, "", 24, 78, TextAnchor.MiddleCenter);
            var row = CenteredRow("Actions", unlockCard, 56);
            row.GetComponent<HorizontalLayoutGroup>().spacing = 16;
            ActionButton("Defer", row, "Späť na ostrov", 270, Ink).onClick.AddListener(() => ReturnRequested?.Invoke());
            ActionButton("ViewPurchase", row, "Zobraziť nákup", 270, Sea).onClick.AddListener(() => {
                if (!IsVisible || unlocked == null) return;
                var building = unlocked;
                ReturnRequested?.Invoke();
                if (!IsVisible) Upgrades.Open(building);
            });
        }

        void PrepareUnlock()
        {
            card.gameObject.SetActive(true);
            unlockCard.gameObject.SetActive(false);
            unlocked = null;
            var resort = Upgrades != null ? Upgrades.GameState : null;
            if (resort != null && resort.PrototypeUnlocks)
            {
                bool pool = resort.CompletedWaves == ResortGameState.PoolWave;
                if (pool || resort.CompletedWaves == ResortGameState.BungalowWave)
                {
                    var site = Upgrades.FindBuilding(pool ? ResortBuilding.PoolId : ResortBuilding.BungalowId);
                    if (site != null && site.Level == 0)
                    {
                        unlocked = site;
                        unlockTitle.text = pool ? "Bazén" : "Bungalovy";
                        int cost = pool ? resort.PoolPurchaseCost : resort.BungalowPurchaseCost;
                        unlockInfo.text = (pool ? "Relax" : "Výhľad na oceán") +
                            (resort.WorkerAllocationEnabled ? "    +1 pracovník" : "") + $"\nVýstavba za {cost.ToString("N0", Format)} mincí";
                    }
                }
            }
            continueButton.GetComponentInChildren<Text>().text = unlocked != null ? "Nová oblasť" : "Späť na ostrov";
        }

        static Button ActionButton(string name, Transform parent, string title, float width, Color color)
        {
            var buttonRect = Rect(name, parent);
            Width(buttonRect, width);
            var background = buttonRect.gameObject.AddComponent<Image>();
            background.color = color;
            var button = buttonRect.gameObject.AddComponent<Button>();
            button.targetGraphic = background;
            var buttonLabel = Label("Label", buttonRect, title, 24, 50, TextAnchor.MiddleCenter);
            Stretch(buttonLabel.rectTransform);
            buttonLabel.color = Color.white;
            return button;
        }

        void ShowSuggestion(WaveResult result)
        {
            recommended = null;
            var service = result.LongestQueue;
            var building = service != null && Upgrades != null ? Upgrades.FindBuilding(service.ServiceId) : null;
            if (building != null && building.CurrentService != null && building.Level < building.MaxLevel)
            {
                recommended = building;
                var next = building.GetLevel(building.Level + 1);
                int missing = next.Cost - Upgrades.GameState.Coins;
                string duration = service.QueueSeconds < .1 ? "< 0,1" : service.QueueSeconds.ToString("0.#", Format);
                suggestion.text = $"{building.DisplayName} – rad trval {duration} s\n" +
                    $"Vylepšenie zvýši kapacitu z {building.CurrentService.Capacity} na {next.Capacity} za {next.Cost.ToString("N0", Format)} mincí." +
                    (missing > 0 ? $" Chýba ti {missing.ToString("N0", Format)}." : "");
            }
            suggestion.gameObject.SetActive(recommended != null);
            detail.gameObject.SetActive(recommended != null);
        }

        public void Show(WaveResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            for (int i = 0; i < stars.Length; i++)
                stars[i].color = i < result.Stars ? new Color(.94f, .67f, .16f) : new Color(.68f, .72f, .70f);
            satisfaction.text = "Spokojnosť: " + SatisfactionTextFor(result.Satisfaction);
            completed.text = "Vybavené požiadavky: " + result.CompletedCount + " / " + result.RequestedCount;
            int bonusCoins = result.Vip?.BonusCoins ?? 0, bonusReputation = result.Vip?.BonusReputation ?? 0;
            reward.text = "+" + (result.Coins - bonusCoins).ToString("N0", Format);
            reputation.text = "+" + (result.Reputation - bonusReputation).ToString("N0", Format);
            energy.text = "+" + result.Energy.ToString("N0", Format);
            vipBonusCoins.text = "+" + bonusCoins.ToString("N0", Format);
            vipBonusReputation.text = "+" + bonusReputation.ToString("N0", Format);
            vipCoinGroup.gameObject.SetActive(bonusCoins > 0 || bonusReputation == 0);
            vipReputationGroup.gameObject.SetActive(bonusReputation > 0);
            vipBonusRow.gameObject.SetActive(result.Vip != null);
            progression.text = ProgressionText?.Invoke() ?? "";
            progression.gameObject.SetActive(!string.IsNullOrEmpty(progression.text));
            hasVip = result.Vip != null;
            explanation.text = ExplanationFor(result);
            PrepareUnlock();
            ShowSuggestion(result);
            overlay.SetActive(true);
            UpdateLayout();
            explanation.rectTransform.anchoredPosition = Vector2.zero;
        }

        public static string SatisfactionTextFor(double satisfaction)
        {
            double percent = Math.Max(0, Math.Min(1, satisfaction)) * 100;
            if (percent < 100 && Math.Round(percent, 2) >= 100) return "< 100 %";
            return percent.ToString("0.##", Format) + " %";
        }

        public static string VipTextFor(WaveResult result)
        {
            var vip = result.Vip;
            if (vip == null) return "";
            var text = new StringBuilder("<b><color=#A86DE8>VIP hosť</color></b>");
            text.AppendLine().Append("<b>Spokojnosť:</b> ").Append(SatisfactionTextFor(vip.Satisfaction))
                .Append("    <b>Požiadavky:</b> ").Append(vip.CompletedCount).Append(" / ").Append(vip.RequestedCount);
            if (vip.UnfulfilledCount > 0)
                text.AppendLine().Append("Nesplnené: ").Append(vip.UnfulfilledCount);
            if (result.Satisfaction != vip.SatisfactionWithoutModifier)
                text.AppendLine().Append("<b>Vplyv na vlnu:</b> ")
                    .Append(SatisfactionTextFor(vip.SatisfactionWithoutModifier)).Append(" na ")
                    .Append(SatisfactionTextFor(result.Satisfaction));
            if (result.Stars != vip.StarsWithoutModifier)
                text.AppendLine().Append("<b>Hviezdičky:</b> ").Append(vip.StarsWithoutModifier)
                    .Append(" / 5 na ").Append(result.Stars).Append(" / 5");
            if (!vip.IsSuccessful)
            {
                text.AppendLine().Append("Bez bonusu: ");
                if (vip.UnfulfilledCount > 0) text.Append("nesplnené požiadavky");
                if (vip.Satisfaction < vip.BonusMinimumSatisfaction)
                {
                    if (vip.UnfulfilledCount > 0) text.Append(" a ");
                    text.Append("spokojnosť pod ").Append(SatisfactionTextFor(vip.BonusMinimumSatisfaction));
                }
                text.Append('.');
            }
            return text.ToString();
        }

        public static string ExplanationFor(WaveResult result)
        {
            var text = new StringBuilder(VipTextFor(result));
            var services = result.ServicesByImpact.Where(service => service.LostSatisfactionPoints > .000001 ||
                service.Stats.QueueSeconds > 0).ToArray();
            if (services.Length == 0) return text.Length == 0 ? "Bez zdržania." : text.ToString();
            if (text.Length > 0) text.AppendLine().AppendLine();
            bool affected = services.Any(service => service.LostSatisfactionPoints > .000001);
            text.Append(affected ? "<b>Čakanie na služby</b>" : "<b>Rady bez poklesu spokojnosti</b>");
            foreach (var service in services)
            {
                var stats = service.Stats;
                string name = stats.DisplayName.Replace("<", "‹").Replace(">", "›");
                text.AppendLine().Append("<b>").Append(name).Append(":</b> ");
                if (stats.QueueSeconds > 0)
                    text.Append("rad ").Append(stats.QueueSeconds.ToString("0.#", Format)).Append(" s, ");
                text.Append("najdlhšie ").Append(stats.RequestWaitSeconds.DefaultIfEmpty(0).Max().ToString("0.#", Format))
                    .Append(" s");
                int unfulfilled = stats.RequestedCount - stats.CompletedCount;
                if (unfulfilled > 0) text.Append("; nesplnené ").Append(unfulfilled);
            }
            return text.ToString();
        }

        public void Hide() => overlay.SetActive(false);

        void LateUpdate()
        {
            if (IsVisible && (lastSafeArea != Screen.safeArea || lastScreen != new Vector2Int(Screen.width, Screen.height)))
                UpdateLayout();
        }

        void UpdateLayout()
        {
            lastSafeArea = Screen.safeArea;
            lastScreen = new Vector2Int(Screen.width, Screen.height);
            float width = Mathf.Max(1, Screen.width), height = Mathf.Max(1, Screen.height);
            safeArea.anchorMin = new Vector2(lastSafeArea.xMin / width, lastSafeArea.yMin / height);
            safeArea.anchorMax = new Vector2(lastSafeArea.xMax / width, lastSafeArea.yMax / height);
            safeArea.offsetMin = safeArea.offsetMax = Vector2.zero;
            Canvas.ForceUpdateCanvases();
            unlockCard.sizeDelta = new Vector2(Mathf.Min(680, safeArea.rect.width - 32), 320);
            card.sizeDelta = new Vector2(Mathf.Min(850, Mathf.Max(320, safeArea.rect.width - 32)),
                Mathf.Min((recommended != null ? 620 : 550) + (hasVip ? 90 : 0), Mathf.Max(400, safeArea.rect.height - 32)));
            Canvas.ForceUpdateCanvases();
        }

        static Text SummaryLabel(string name, Transform parent, float width)
        {
            var label = Label(name, parent, "", 23, 48, TextAnchor.MiddleCenter);
            label.fontStyle = FontStyle.Bold;
            label.color = new Color(.04f, .29f, .31f);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 17;
            label.resizeTextMaxSize = 23;
            var size = label.GetComponent<LayoutElement>();
            size.minWidth = 0;
            size.preferredWidth = width;
            size.flexibleWidth = width;
            return label;
        }

        static RectTransform Rect(string name, Transform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        static RectTransform CenteredRow(string name, Transform parent, float height)
        {
            var rect = Rect(name, parent);
            Height(rect, height);
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;
            return rect;
        }

        static void Width(RectTransform rect, float width)
        {
            var size = rect.gameObject.AddComponent<LayoutElement>();
            size.minWidth = 0;
            size.preferredWidth = width;
        }

        static void Height(RectTransform rect, float height)
        {
            var size = rect.gameObject.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = height;
        }

        static Text Label(string name, Transform parent, string value, int fontSize, float height, TextAnchor alignment)
        {
            var rect = Rect(name, parent);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.text = value;
            label.fontSize = fontSize;
            label.color = Ink;
            label.alignment = alignment;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            if (height > 0) Height(rect, height);
            return label;
        }
    }
}
