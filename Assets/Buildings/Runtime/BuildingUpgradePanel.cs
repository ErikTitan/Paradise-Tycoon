using System;
using System.Globalization;
using ParadiseTycoon.GameState;
using TMPro;
using ParadiseTycoon.Hud;
using UnityEngine;

namespace ParadiseTycoon.Buildings
{
    public sealed class BuildingUpgradePanel : MonoBehaviour
    {
        [SerializeField] TMP_Text title;
        [SerializeField] TMP_Text current;
        [SerializeField] TMP_Text next;
        [SerializeField] TMP_Text price;
        [SerializeField] TMP_Text feedback;
        [SerializeField] TMP_Text buyLabel;
        [SerializeField] UnityEngine.UI.Button buy;
        [SerializeField] UnityEngine.UI.Button close;
        [SerializeField] UnityEngine.UI.Button backdrop;

        HudIcon priceIcon;

        static readonly CultureInfo Slovak = CultureInfo.GetCultureInfo("sk-SK");

        internal void Bind(Action buyAction, Action closeAction)
        {
            StyleComparison();
            buy.onClick.AddListener(() => buyAction());
            close.onClick.AddListener(() => closeAction());
            backdrop.onClick.AddListener(() => closeAction());
        }

        internal void Show(ResortBuilding building, IBuildingUpgradeState state, bool confirming, string message)
        {
            var currentService = building.CurrentService;
            var nextService = building.GetLevel(building.Level + 1);
            bool built = currentService != null;
            var resort = state as ResortGameState;
            bool poolSite = building.IsPoolSite && resort != null;
            int reputationMissing = poolSite ? resort.PoolReputationMissing : 0;
            bool showPurchase = nextService != null && (built || (poolSite && reputationMissing == 0));
            int cost = showPurchase ? (poolSite ? resort.PoolPurchaseCost : nextService.Cost) : 0;
            int missing = showPurchase ? Mathf.Max(0, cost - state.Coins) : 0;

            title.text = building.DisplayName;
            current.text = built
                ? $"Úroveň {building.Level}    {Service(currentService)}"
                : poolSite ? $"Stavenisko    Reputácia {resort.Reputation} / {resort.PoolReputationThreshold}" : "Stavenisko";
            next.text = reputationMissing > 0
                ? $"Chýbajúca reputácia: {reputationMissing.ToString("N0", Slovak)}"
                : showPurchase
                ? $"Úroveň {building.Level + 1}    {Service(nextService)}"
                : built ? "Maximálna úroveň" : "Vylepšenia budú dostupné po postavení budovy.";
            price.text = showPurchase
                ? $"Cena {cost.ToString("N0", Slovak)}"
                : "";
            UpdatePriceIcon(showPurchase);
            feedback.text = state.IsWaveActive && showPurchase
                ? poolSite ? "Bazén môžeš kúpiť medzi vlnami." : "Vylepšenia sú dostupné medzi vlnami."
                : missing > 0 ? $"Chýba {missing.ToString("N0", Slovak)} mincí."
                : confirming ? poolSite ? "Potvrď nákup bazéna." : ""
                : message;
            buyLabel.text = confirming ? "Potvrdiť nákup" : poolSite ? "Kúpiť bazén" : "Vylepšiť";
            buy.gameObject.SetActive(showPurchase);
            buy.interactable = showPurchase && !state.IsWaveActive && missing == 0;
            gameObject.SetActive(true);
        }

        void StyleComparison()
        {
            var muted = new Color(.72f, .80f, .86f);
            var improved = new Color(.55f, .94f, .74f);
            current.color = muted;
            next.color = improved;
            next.fontStyle = FontStyles.Bold;
            next.enableAutoSizing = true;
            next.fontSizeMin = 20;
            next.fontSizeMax = 23;
            var currentHeading = current.transform.parent.Find("CurrentHeading")?.GetComponent<TMP_Text>();
            var nextHeading = next.transform.parent.Find("NextHeading")?.GetComponent<TMP_Text>();
            if (currentHeading != null)
            {
                currentHeading.text = "AKTUÁLNY STAV";
                currentHeading.color = muted;
                currentHeading.fontStyle = FontStyles.Bold;
            }
            if (nextHeading != null)
            {
                nextHeading.text = "PO VYLEPŠENÍ";
                nextHeading.color = improved;
                nextHeading.fontStyle = FontStyles.Bold;
            }
        }

        void UpdatePriceIcon(bool visible)
        {
            if (priceIcon == null)
            {
                var icon = new GameObject("PriceCoin", typeof(RectTransform), typeof(CanvasRenderer));
                icon.transform.SetParent(price.transform, false);
                priceIcon = icon.AddComponent<HudIcon>();
                priceIcon.SetShape(HudIcon.Shape.Coin);
                priceIcon.color = new Color(1f, .75f, .29f);
                priceIcon.raycastTarget = false;
                priceIcon.rectTransform.anchorMin = priceIcon.rectTransform.anchorMax = new Vector2(0, .5f);
                priceIcon.rectTransform.sizeDelta = new Vector2(26, 26);
            }
            priceIcon.gameObject.SetActive(visible);
            if (visible)
                priceIcon.rectTransform.anchoredPosition = new Vector2(price.GetPreferredValues(price.text).x + 21, 0);
        }

        static string Service(BuildingLevel level)
        {
            return $"Kapacita {level.Capacity}    {level.SecondsPerRequest.ToString("0.##", Slovak)} s / požiadavka";
        }
    }
}
