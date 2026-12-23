using System;
using UnityEngine;
using UnityEngine.UI;

namespace ParadiseTycoon.Ship
{
    /// <summary>
    /// SCRUM-227: the sudden rush prompt in the wave panel. It never pauses the wave: the player can speed the building
    /// up with energy, move a worker there when workers are on, or ignore it and let the queue be served normally.
    /// </summary>
    public sealed class SuddenRushPanel : MonoBehaviour
    {
        static readonly Color Ink = new Color(.06f, .17f, .22f);
        static readonly Color Sea = new Color(.04f, .47f, .49f);
        static readonly Color Paper = new Color(.94f, .96f, .91f);
        static readonly Color SoftSea = new Color(.85f, .92f, .90f);
        GameObject card;
        Text title, hint;
        Button boost, moveWorker, ignore;
        Text boostLabel;

        public event Action BoostRequested, MoveWorkerRequested, IgnoreRequested;
        public bool IsVisible => card != null && card.activeSelf;
        public string TitleText => title.text;

        public static SuddenRushPanel Create()
        {
            var root = new GameObject("SuddenRush", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 150;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = .5f;
            var panel = root.AddComponent<SuddenRushPanel>();
            panel.Build();
            return panel;
        }

        void Build()
        {
            var rect = Rect("RushCard", transform);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, 1);
            rect.pivot = new Vector2(.5f, 1);
            rect.anchoredPosition = new Vector2(0, -122);
            rect.sizeDelta = new Vector2(620, 220);
            card = rect.gameObject;
            card.AddComponent<Image>().color = Paper;
            var layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(28, 28, 20, 20);
            layout.spacing = 12;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            title = Label("Title", card.transform, 28, 38);
            title.fontStyle = FontStyle.Bold;
            title.color = Ink;
            hint = Label("Hint", card.transform, 19, 58);
            hint.text = "Hostia pribúdajú, vlna pokračuje.\nDlhšie čakanie môže znížiť hodnotenie.";

            var row = Rect("Actions", card.transform);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 48;
            var rowLayout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 16;
            rowLayout.childAlignment = TextAnchor.MiddleCenter;
            rowLayout.childControlWidth = rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = rowLayout.childForceExpandHeight = true;
            moveWorker = MakeButton("RushMoveWorker", row, "Presunúť pracovníka sem", Sea, () => MoveWorkerRequested?.Invoke());
            boost = MakeButton("RushBoost", row, "", Sea, () => BoostRequested?.Invoke());
            boostLabel = boost.GetComponentInChildren<Text>();
            ignore = MakeButton("RushIgnore", row, "Ignorovať", SoftSea, () => IgnoreRequested?.Invoke());
            ignore.GetComponentInChildren<Text>().color = Ink;
            card.SetActive(false);
        }

        public void Show(string serviceName, bool canMoveWorker, int boostCost, bool canBoost)
        {
            title.text = $"Nával hostí: {serviceName}!";
            hint.text = "Hostia pribúdajú, vlna pokračuje.\nDlhšie čakanie môže znížiť hodnotenie.";
            moveWorker.gameObject.SetActive(canMoveWorker);
            boostLabel.text = $"Zrýchliť za {boostCost} energie";
            boost.interactable = canBoost;
            card.SetActive(true);
        }

        public void ShowOverload(string serviceName, bool canMoveWorker, int boostCost, bool canBoost)
        {
            Show(serviceName, canMoveWorker, boostCost, canBoost);
            title.text = $"Preťažená služba: {serviceName}";
            hint.text = "Pri službe čakajú hostia.\nZrýchli obsluhu alebo nechaj rad postupne vybaviť.";
        }

        public void SetBoostAvailable(bool available) => boost.interactable = available;

        public void Hide()
        {
            if (card != null) card.SetActive(false);
        }

        static RectTransform Rect(string name, Transform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        static Text Label(string name, Transform parent, int size, float height)
        {
            var label = Rect(name, parent).gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.color = Ink;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.gameObject.AddComponent<LayoutElement>().preferredHeight = height;
            return label;
        }

        static Button MakeButton(string name, Transform parent, string text, Color color, Action onClick)
        {
            var rect = Rect(name, parent);
            var background = rect.gameObject.AddComponent<Image>();
            background.color = color;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = background;
            var colors = button.colors;
            colors.highlightedColor = new Color(.94f, .98f, .98f);
            colors.pressedColor = new Color(.78f, .88f, .88f);
            colors.disabledColor = new Color(.70f, .74f, .73f);
            button.colors = colors;
            button.onClick.AddListener(() => onClick());
            var label = Label("Label", rect, 21, 0);
            var labelRect = label.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            label.color = Color.white;
            label.text = text;
            label.fontStyle = FontStyle.Bold;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 15;
            label.resizeTextMaxSize = 21;
            return button;
        }
    }
}
