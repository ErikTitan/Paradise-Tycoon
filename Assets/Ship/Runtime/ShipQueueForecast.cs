using System;

namespace ParadiseTycoon.Ship
{
    /// <summary>
    /// SCRUM-239: estimates before a ship is accepted whether a service will get a queue. A building can seat
    /// <c>seats</c> guests at once and finishes one guest per seat every <c>secondsPerRequest / speed</c> seconds, so
    /// while the guests arrive it can take its empty seats plus everything those seats finish. Requests beyond that wait.
    /// The sudden rush is deliberately not part of the forecast.
    /// </summary>
    public static class ShipQueueForecast
    {
        /// <summary>Requests the building can take during the arrival without anyone waiting.</summary>
        public static double Servable(int seats, float secondsPerRequest, float speed, float arrivalSeconds)
        {
            if (seats <= 0 || !(secondsPerRequest > 0) || !(speed > 0) || float.IsInfinity(speed)) return 0;
            return seats + seats * speed * Math.Max(0f, arrivalSeconds) / secondsPerRequest;
        }

        /// <summary>
        /// Share of the building's capacity the requests use: 1 means it is just enough, above 1 a queue forms.
        /// </summary>
        public static double Load(int requests, double servable) =>
            requests <= 0 ? 0 : servable > 0 ? requests / servable : double.PositiveInfinity;

        /// <summary>A queue is likely once the load reaches the warning threshold.</summary>
        public static bool QueueLikely(int requests, double servable, double warningLoad) =>
            requests > 0 && Load(requests, servable) >= warningLoad;
    }
}
