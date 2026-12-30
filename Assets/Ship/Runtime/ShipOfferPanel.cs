using System;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParadiseTycoon.Ship
{
    /// <summary>Shows the incoming ship: guest count, requested services and accept/reject buttons.</summary>
    public sealed class ShipOfferPanel : MonoBehaviour
    {
        [SerializeField] TMP_Text title;
        [SerializeField] TMP_Text summary;
        [SerializeField] TMP_Text services;
        [SerializeField] Button accept;
        [SerializeField] Button reject;

        public Button AcceptButton => accept;
        public Button RejectButton => reject;
        public string SummaryText => summary.text;
        public string ServicesText => services.text;

        internal void Bind(Action acceptAction, Action rejectAction)
        {
            accept.onClick.AddListener(() => acceptAction());
            reject.onClick.AddListener(() => rejectAction());
        }

        internal void Show(ShipOffer offer, Func<string, string> displayName, string newServiceId = null,
            Func<string, bool> queueLikely = null, Func<string, string> vipName = null)
        {
            title.text = "Prichádza loď";
            summary.text = $"Hostia: {offer.GuestCount}    Požiadavky: {offer.RequestCount}";
            var text = new StringBuilder();
            // SCRUM-216: the VIP and its requests are visible before the player accepts or rejects the whole ship.
            // One short line for the VIP; its requests are marked on their service lines, so nothing runs off the panel.
            if (offer.Vip != null)
                text.Append("<color=#FFD86B><b>VIP: ").Append(vipName?.Invoke(offer.Vip.TypeId) ?? offer.Vip.TypeId)
                    .Append("</b></color>\n");
            foreach (var service in offer.RequestsPerService)
            {
                text.Append(displayName(service.Key)).Append("  ×").Append(service.Value);
                if (service.Key == newServiceId) text.Append("  <color=#FFD86B>nová služba</color>");
                if (offer.Vip != null && offer.Vip.Requests.Contains(service.Key)) text.Append("  <color=#FFD86B><b>VIP</b></color>");
                // SCRUM-239: the requests are more than this building can take while the guests arrive.
                if (queueLikely?.Invoke(service.Key) == true) text.Append("  <color=#FF8A5C><b>hrozí rad</b></color>");
                text.Append('\n');
            }
            services.text = text.ToString().TrimEnd();
            SetButtons(true);
            gameObject.SetActive(true);
        }

        internal void ShowUnavailable(string message)
        {
            title.text = "Žiadna loď";
            summary.text = message;
            services.text = "";
            SetButtons(false);
            gameObject.SetActive(true);
        }

        internal void Hide() => gameObject.SetActive(false);

        void SetButtons(bool visible)
        {
            accept.gameObject.SetActive(visible);
            reject.gameObject.SetActive(visible);
            accept.interactable = reject.interactable = visible;
        }
    }
}
