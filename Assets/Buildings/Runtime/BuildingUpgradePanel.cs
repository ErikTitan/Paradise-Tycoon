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
        TMP_Text currentHeading, nextHeading, boostLabel;
        UnityEngine.UI.Button boost;

        static readonly CultureInfo Slovak = CultureInfo.GetCultureInfo("sk-SK");

        internal void Bind(Action buyAction, Action boostAction, Action closeAction)
        {
            StyleComparison();
            boost = Instantiate(buy, buy.transform.parent, false);
            boost.name = "Boost";
            boostLabel = boost.GetComponentInChildren<TMP_Text>(true);
            boost.gameObject.SetActive(false);
            boost.onClick.AddListener(() => boostAction());
            buy.onClick.AddListener(() => buyAction());
            close.onClick.AddListener(() => closeAction());
            backdrop.onClick.AddListener(() => closeAction());
        }

        internal void Show(ResortBuilding building, IBuildingUpgradeState state, bool confirming, string message,
            float serviceSpeed, bool serviceRunning)
        {
            var currentService = building.CurrentService;
            var nextService = building.GetLevel(building.Level + 1);
            bool built = currentService != null;
            var resort = state as ResortGameState;
            bool poolSite = building.IsPoolSite && resort != null;
            bool bungalowSite = building.IsBungalowSite && resort != null;
            bool newService = poolSite || bungalowSite;
            bool unlocked = poolSite ? resort.PoolUnlocked : bungalowSite && resort.BungalowUnlocked;
            int reputationMissing = poolSite && !resort.PrototypeUnlocks ? resort.PoolReputationMissing : 0;
            bool showPurchase = nextService != null && (built || unlocked);
            int cost = poolSite ? resort.PoolPurchaseCost : bungalowSite ? resort.BungalowPurchaseCost : nextService?.Cost ?? 0;
            int missing = showPurchase ? Mathf.Max(0, cost - state.Coins) : 0;

            title.text = building.DisplayName;
            bool wave = state.IsWaveActive && built && resort != null;
            var effect = wave ? resort.GetBoost(building.BuildingId) : null;
            float speed = serviceSpeed * (effect?.secondsLeft > 0 ? ServiceBoost.Multiplier : 1);
            bool useWorkers = resort?.WorkerAllocationEnabled == true;
            bool staffed = !useWorkers || !built || resort.HasWorker(building.BuildingId);
            currentHeading.text = !built ? "STAVENISKO" : !useWorkers ? "AKTUÁLNY STAV"
                : staffed ? "S PRACOVNÍKOM    100 %" : "BEZ PRACOVNÍKA    33 %";
            float modifier = serviceSpeed / (staffed ? 1f : .33f);
            if (built && modifier > 1f)
                currentHeading.text += $"    Manažér +{((modifier - 1) * 100).ToString("0.#", Slovak)} %";
            string workerReward = useWorkers ? "    +1 pracovník" : "";
            current.text = built
                ? $"Úroveň {building.Level}    {Service(currentService, speed)}"
                : bungalowSite ? "Výhľad na oceán" + workerReward
                : poolSite ? "Relax" + workerReward : "Stavenisko";
            boost.gameObject.SetActive(wave);
            if (wave)
            {
                buy.interactable = false;
                buy.gameObject.SetActive(false);
                ShowBoost(currentService, serviceSpeed, effect, resort.Energy, serviceRunning, message);
                gameObject.SetActive(true);
                return;
            }
            nextHeading.text = newService ? unlocked ? "PO VÝSTAVBE" : "ODOMKNUTIE" : "PO VYLEPŠENÍ";
            next.text = reputationMissing > 0
                ? $"Chýbajúca reputácia: {reputationMissing.ToString("N0", Slovak)}"
                : newService && !unlocked ? $"Dokončené vlny {resort.CompletedWaves} / {(poolSite ? ResortGameState.PoolWave : ResortGameState.BungalowWave)}"
                : showPurchase
                ? $"Úroveň {building.Level + 1}    {Service(nextService, newService ? resort.ManagerSpeedMultiplier : serviceSpeed)}"
                : built ? "Maximálna úroveň" : "Vylepšenia budú dostupné po postavení budovy.";
            price.text = showPurchase
                ? $"Cena {cost.ToString("N0", Slovak)}"
                : "";
            UpdatePriceIcon(showPurchase);
            feedback.text = state.IsWaveActive && showPurchase
                ? newService ? "Stavať môžeš medzi vlnami." : "Vylepšenia sú dostupné medzi vlnami."
                : missing > 0 ? $"Chýba {missing.ToString("N0", Slovak)} mincí."
                : confirming ? poolSite ? "Potvrď nákup bazéna." : bungalowSite ? "Potvrď nákup bungalovov." : ""
                : message;
            buyLabel.text = confirming ? "Potvrdiť nákup" : poolSite ? "Kúpiť bazén" : bungalowSite ? "Kúpiť bungalovy" : "Vylepšiť";
            buy.gameObject.SetActive(showPurchase);
            buy.interactable = showPurchase && !state.IsWaveActive && missing == 0;
            gameObject.SetActive(true);
        }

        void ShowBoost(BuildingLevel level, float serviceSpeed, ServiceBoost? effect, int energy, bool running, string message)
        {
            int remaining = Mathf.CeilToInt(effect?.secondsLeft ?? 0);
            bool active = remaining > 0;
            int missing = ServiceBoost.Cost - energy;
            nextHeading.text = active ? "AKTÍVNE ZRÝCHLENIE" : "ZRÝCHLENIE";
            next.text = active ? $"{ServiceBoost.Multiplier}× rýchlosť    Zostáva {remaining} s"
                : effect.HasValue ? "Zrýchlenie skončilo"
                : $"{TimePerRequest(level, serviceSpeed * ServiceBoost.Multiplier)}    na {ServiceBoost.Duration} s";
            price.text = effect.HasValue ? $"Energia {energy}" : $"Cena {ServiceBoost.Cost}    Máš {energy}";
            UpdatePriceIcon(true, HudIcon.Shape.Energy);
            feedback.text = !effect.HasValue && missing > 0 ? $"Chýbajúca energia: {missing}. Vlna pokračuje."
                : !effect.HasValue && running && !string.IsNullOrEmpty(message) ? message
                : "Vylepšenia sú dostupné medzi vlnami.";
            boost.interactable = running && !effect.HasValue && missing <= 0;
            boostLabel.text = active ? "Zrýchlenie aktívne"
                : effect.HasValue ? "Použité v tejto vlne"
                : !running ? "Čaká sa na obsluhu"
                : missing > 0 ? "Nedostatok energie" : $"Zrýchliť {ServiceBoost.Multiplier}×";
        }

        void StyleComparison()
        {
            var muted = new Color(.72f, .80f, .86f);
            var improved = new Color(.55f, .94f, .74f);
            current.color = muted;
            current.enableAutoSizing = true;
            current.fontSizeMin = 18;
            current.fontSizeMax = 23;
            next.color = improved;
            next.fontStyle = FontStyles.Bold;
            next.enableAutoSizing = true;
            next.fontSizeMin = 20;
            next.fontSizeMax = 23;
            currentHeading = current.transform.parent.Find("CurrentHeading").GetComponent<TMP_Text>();
            nextHeading = next.transform.parent.Find("NextHeading").GetComponent<TMP_Text>();
            currentHeading.color = muted;
            currentHeading.fontStyle = FontStyles.Bold;
            nextHeading.color = improved;
            nextHeading.fontStyle = FontStyles.Bold;
        }

        void UpdatePriceIcon(bool visible, HudIcon.Shape shape = HudIcon.Shape.Coin)
        {
            if (priceIcon == null)
            {
                var icon = new GameObject("PriceCoin", typeof(RectTransform), typeof(CanvasRenderer));
                icon.transform.SetParent(price.transform, false);
                priceIcon = icon.AddComponent<HudIcon>();
                priceIcon.raycastTarget = false;
                priceIcon.rectTransform.anchorMin = priceIcon.rectTransform.anchorMax = new Vector2(0, .5f);
                priceIcon.rectTransform.sizeDelta = new Vector2(26, 26);
            }
            priceIcon.gameObject.SetActive(visible);
            if (visible)
            {
                priceIcon.SetShape(shape);
                priceIcon.color = shape == HudIcon.Shape.Energy ? new Color(.36f, .88f, 1f) : new Color(1f, .75f, .29f);
                priceIcon.rectTransform.anchoredPosition = new Vector2(price.GetPreferredValues(price.text).x + 21, 0);
            }
        }

        static string Service(BuildingLevel level, float speed) =>
            $"Kapacita {level.Capacity}    {TimePerRequest(level, speed)}";

        static string TimePerRequest(BuildingLevel level, float speed) =>
            $"{(level.SecondsPerRequest / speed).ToString("0.##", Slovak)} s / požiadavka";
    }
}
