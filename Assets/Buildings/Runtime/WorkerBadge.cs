using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParadiseTycoon.Buildings
{
    // One screen-space tap target per open service. The building sprite still opens its detail.
    public sealed class WorkerBadge : MaskableGraphic
    {
        internal ResortBuilding Building { get; private set; }
        TextMeshProUGUI label;
        bool occupied;

        internal static WorkerBadge Create(Transform parent, ResortBuilding building, Action onTap)
        {
            var root = new GameObject("Worker-" + building.BuildingId, typeof(RectTransform),
                typeof(CanvasRenderer), typeof(WorkerBadge), typeof(UnityEngine.UI.Button));
            root.transform.SetParent(parent, false);
            root.transform.SetAsFirstSibling();
            var badge = root.GetComponent<WorkerBadge>();
            badge.Building = building;
            badge.rectTransform.sizeDelta = new Vector2(102, 48);
            var button = root.GetComponent<UnityEngine.UI.Button>();
            button.targetGraphic = badge;
            button.onClick.AddListener(() => onTap());
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            var text = new GameObject("Output", typeof(RectTransform), typeof(TextMeshProUGUI));
            text.transform.SetParent(root.transform, false);
            var label = badge.label = text.GetComponent<TextMeshProUGUI>();
            label.raycastTarget = false;
            label.rectTransform.sizeDelta = new Vector2(72, 38);
            label.rectTransform.anchoredPosition = new Vector2(10, 0);
            label.fontSize = 17;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            return badge;
        }

        internal void Show(bool staffed, ResortBuilding source)
        {
            gameObject.SetActive(Building.Level > 0);
            if (Building.Level == 0) return;
            occupied = staffed;
            bool selected = source == Building;
            bool target = source != null && !staffed;
            color = selected ? new Color32(255, 211, 100, 255) : target ? new Color32(107, 248, 212, 255)
                : staffed ? new Color32(10, 87, 94, 255) : new Color32(143, 59, 23, 255);
            label.color = selected || target ? new Color32(14, 46, 60, 255) : Color.white;
            label.text = selected ? "ZRUŠ" : target ? "SEM" : staffed ? "100 %" : "33 %";
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (label == null) return;
            // Rounded background with a solid or crossed-out worker silhouette.
            void Fan(Vector2 center, float radius, float start, float sweep, Color tint)
            {
                int first = mesh.currentVertCount;
                mesh.AddVert(center, tint, Vector2.zero);
                for (int i = 0; i <= 20; i++)
                {
                    float angle = (start + sweep * i / 20) * Mathf.Deg2Rad;
                    mesh.AddVert(center + radius * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)), tint, Vector2.zero);
                    if (i > 0) mesh.AddTriangle(first, first + i, first + i + 1);
                }
            }
            void Bar(Vector2 a, Vector2 b, Vector2 width, Color tint)
            {
                int first = mesh.currentVertCount;
                mesh.AddVert(a - width, tint, Vector2.zero);
                mesh.AddVert(b - width, tint, Vector2.zero);
                mesh.AddVert(b + width, tint, Vector2.zero);
                mesh.AddVert(a + width, tint, Vector2.zero);
                mesh.AddTriangle(first, first + 1, first + 2);
                mesh.AddTriangle(first, first + 2, first + 3);
            }
            Bar(new Vector2(-30, 0), new Vector2(30, 0), new Vector2(0, 18), color);
            Fan(new Vector2(-30, 0), 18, 90, 180, color);
            Fan(new Vector2(30, 0), 18, -90, 180, color);
            var ink = label.color;
            Fan(new Vector2(-29, 5), 5, 0, 360, ink);
            Fan(new Vector2(-29, -9), 8, 0, 180, ink);
            if (!occupied)
            {
                Bar(new Vector2(-38, -9), new Vector2(-20, 9), new Vector2(-2, 2), color);
                Bar(new Vector2(-38, -9), new Vector2(-20, 9), new Vector2(-.8f, .8f), ink);
            }
        }
    }
}
