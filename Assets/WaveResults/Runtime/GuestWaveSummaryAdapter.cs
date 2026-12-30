using System;
using System.Collections.Generic;
using System.Linq;
using ParadiseTycoon.Guests;

namespace ParadiseTycoon.WaveResults
{
    public static class GuestWaveSummaryAdapter
    {
        public static WaveSummary Create(string waveId, IReadOnlyList<GuestRequestResult> requests,
            Func<string, string> serviceName = null, Func<string, float> queueSeconds = null, string vipGuestId = null)
        {
            if (requests == null) throw new ArgumentNullException(nameof(requests));
            var groups = new SortedDictionary<string, List<GuestRequestResult>>(StringComparer.Ordinal);
            var identities = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            foreach (var request in requests)
            {
                if (string.IsNullOrWhiteSpace(request.GuestId) || string.IsNullOrWhiteSpace(request.ServiceId)
                    || request.RequestIndex < 0)
                    throw new ArgumentException("Every request must identify its guest, service and index.");
                if (request.State != GuestRequestState.Completed)
                    throw new ArgumentException("Cannot evaluate a wave with incomplete requests.");
                if (float.IsNaN(request.WaitSeconds) || float.IsInfinity(request.WaitSeconds) || request.WaitSeconds < 0)
                    throw new ArgumentException("Waiting time must be finite and nonnegative.");
                if (!identities.TryGetValue(request.GuestId, out var indices))
                    identities.Add(request.GuestId, indices = new HashSet<int>());
                if (!indices.Add(request.RequestIndex))
                    throw new ArgumentException("The same guest request was delivered more than once.");
                if (!groups.TryGetValue(request.ServiceId, out var group))
                    groups.Add(request.ServiceId, group = new List<GuestRequestResult>());
                group.Add(request);
            }
            if (vipGuestId != null && (string.IsNullOrWhiteSpace(vipGuestId) || !identities.ContainsKey(vipGuestId)))
                throw new ArgumentException("The designated VIP must be a guest in this wave.");
            var services = new List<ServiceWaveStats>();
            var vipServices = new List<ServiceWaveStats>();
            foreach (var entry in groups)
            {
                entry.Value.Sort((a, b) => {
                    int byGuest = StringComparer.Ordinal.Compare(a.GuestId, b.GuestId);
                    return byGuest != 0 ? byGuest : a.RequestIndex.CompareTo(b.RequestIndex);
                });
                double wait = 0;
                double queueDuration = 0;
                foreach (var request in entry.Value)
                {
                    if (!double.IsFinite(request.QueueDurationSeconds) || request.QueueDurationSeconds < 0)
                        throw new ArgumentException("Queue duration must be finite and nonnegative.");
                    queueDuration = Math.Max(queueDuration, request.QueueDurationSeconds);
                }
                foreach (var request in entry.Value) wait += request.WaitSeconds;
                if (queueSeconds != null)
                {
                    double measured = queueSeconds(entry.Key);
                    if (!double.IsFinite(measured) || measured < 0)
                        throw new ArgumentException("Queue duration must be finite and nonnegative.");
                    queueDuration = measured;
                }
                string name = serviceName?.Invoke(entry.Key);
                services.Add(new ServiceWaveStats(entry.Key,
                    string.IsNullOrWhiteSpace(name) ? entry.Key : name,
                    entry.Value.Count, entry.Value.Count, wait, queueDuration,
                    entry.Value.Select(request => (double)request.WaitSeconds)));
                if (vipGuestId == null) continue;
                var vipRequests = entry.Value.Where(request => request.GuestId == vipGuestId).ToArray();
                if (vipRequests.Length > 0)
                    vipServices.Add(new ServiceWaveStats(entry.Key,
                        string.IsNullOrWhiteSpace(name) ? entry.Key : name,
                        vipRequests.Length, vipRequests.Length, vipRequests.Sum(request => (double)request.WaitSeconds),
                        requestWaitSeconds: vipRequests.Select(request => (double)request.WaitSeconds)));
            }
            return new WaveSummary(waveId, services, vipGuestId, vipGuestId == null ? null : vipServices);
        }
    }
}
