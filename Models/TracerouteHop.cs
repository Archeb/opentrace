using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenTrace.Infrastructure;

namespace OpenTrace.Models
{
    class TracerouteHop
    {
        internal const int MtrHistoryLimit = 128;

        private readonly string hopNumber;
        private readonly int historyLimit;
        private long sentCount;
        private long receivedCount;
        private long latencySampleCount;
        private double latencyMean;
        private double latencyM2;
        private double bestLatency = double.MaxValue;
        private double worstLatency;
        private double lastLatency;
        private TracerouteResult latestResponderResult;

        public TracerouteHop(TracerouteResult hopData)
            : this(hopData.No)
        {
            AddResult(hopData);
        }

        public TracerouteHop(string hopNumber, int historyLimit = int.MaxValue)
        {
            this.hopNumber = hopNumber;
            this.historyLimit = Math.Max(1, historyLimit);
            HopData = new List<TracerouteResult>();
        }

        public void AddResult(TracerouteResult result)
        {
            if (result == null)
                return;

            sentCount++;
            if (IsResponder(result))
            {
                receivedCount++;
                latestResponderResult = result;

                double latency;
                if (TryParseFiniteDouble(result.Time, out latency) && latency >= 0)
                {
                    lastLatency = latency;
                    latencySampleCount++;
                    double delta = latency - latencyMean;
                    latencyMean += delta / latencySampleCount;
                    latencyM2 += delta * (latency - latencyMean);
                    bestLatency = Math.Min(bestLatency, latency);
                    worstLatency = Math.Max(worstLatency, latency);
                }
            }

            if (HasValidLocation(result))
            {
                LatestLocatedResult = result;
            }

            HopData.Add(result);
            if (HopData.Count > historyLimit)
                HopData.RemoveAt(0);
        }

        public TracerouteResult LatestLocatedResult { get; private set; }
        public string No
        {
            get
            {
                return hopNumber;
            }
        }
        public string IP
        {
            get
            {
                List<String> uniqueIPs = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop) && !uniqueIPs.Contains(hop.IP))
                        uniqueIPs.Add(hop.IP);
                }
                if (uniqueIPs.Count == 0 && latestResponderResult != null)
                    uniqueIPs.Add(latestResponderResult.IP);
                if (uniqueIPs.Count == 0) uniqueIPs.Add("*");
                return String.Join(Environment.NewLine, uniqueIPs);
            }
        }
        public string Time
        {
            get
            {
                if (UserSettings.timeRounding)
                {
                    var formattedTimes = HopData.Select(d =>
                    {
                        if (d.Time == "*") return "*";
                        double timeValue;
                        if (TryParseFiniteDouble(d.Time, out timeValue))
                        {
                            return Math.Round(timeValue).ToString(CultureInfo.InvariantCulture);
                        }
                        return d.Time; // Return original string if parsing fails
                    });
                    return String.Join(" / ", formattedTimes);
                }
                else
                {
                    return String.Join(" / ", HopData.Select(d => d.Time));
                }
            }
        }
        public string Geolocation
        {
            get
            {
                List<String> uniqueGeo = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop) && !uniqueGeo.Contains(hop.Geolocation))
                        uniqueGeo.Add(hop.Geolocation);
                }
                if (uniqueGeo.Count == 0 && latestResponderResult != null)
                    uniqueGeo.Add(latestResponderResult.Geolocation ?? "");
                return String.Join(Environment.NewLine, uniqueGeo);
            }
        }
        public string Organization
        {
            get
            {
                List<String> uniqueOrg = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop) && !uniqueOrg.Contains(hop.Organization))
                        uniqueOrg.Add(hop.Organization);
                }
                if (uniqueOrg.Count == 0 && latestResponderResult != null)
                    uniqueOrg.Add(latestResponderResult.Organization ?? "");
                return String.Join(Environment.NewLine, uniqueOrg);
            }
        }

        public string GeolocationAndOrganization
        {
            get
            {
                List<String> uniqueGeoAndOrg = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop))
                    {
                        string combined = hop.Geolocation + " " + hop.Organization;
                        if (!uniqueGeoAndOrg.Contains(combined))
                            uniqueGeoAndOrg.Add(combined);
                    }
                }
                if (uniqueGeoAndOrg.Count == 0 && latestResponderResult != null)
                    uniqueGeoAndOrg.Add(latestResponderResult.Geolocation + " " + latestResponderResult.Organization);
                return String.Join(Environment.NewLine, uniqueGeoAndOrg);
            }
        }
        public string Hostname
        {
            get
            {
                List<String> uniqueHostname = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop) && !string.IsNullOrEmpty(hop.Hostname) && !uniqueHostname.Contains(hop.Hostname))
                        uniqueHostname.Add(hop.Hostname);
                }
                if (uniqueHostname.Count == 0 && latestResponderResult != null && !string.IsNullOrEmpty(latestResponderResult.Hostname))
                    uniqueHostname.Add(latestResponderResult.Hostname);
                return String.Join(Environment.NewLine, uniqueHostname);
            }
        }
        public string AS
        {
            get
            {
                List<String> uniqueAS = new List<string>();
                foreach (TracerouteResult hop in HopData)
                {
                    if (IsResponder(hop) && !string.IsNullOrEmpty(hop.AS) && !uniqueAS.Contains(hop.AS))
                        uniqueAS.Add(hop.AS);
                }
                if (uniqueAS.Count == 0 && latestResponderResult != null && !string.IsNullOrEmpty(latestResponderResult.AS))
                    uniqueAS.Add(latestResponderResult.AS);
                return String.Join(Environment.NewLine, uniqueAS);
            }
        }
        public double StandardDeviation
        {
            get
            {
                return latencySampleCount < 2
                    ? 0
                    : Math.Sqrt(latencyM2 / latencySampleCount);
            }
        }
        public int Loss
        {
            get
            {
                if (sentCount == 0)
                    return 0;

                return (int)((sentCount - receivedCount) * 100 / sentCount);
            }
        }
        public long Recv
        {
            get
            {
                return receivedCount;
            }
        }
        public long Sent
        {
            get
            {
                return sentCount;
            }
        }

        public double Last
        {
            get
            {
                return lastLatency;
            }
        }

        public double Worst
        {
            get
            {
                return latencySampleCount == 0 ? 0 : worstLatency;
            }
        }

        public double Best
        {
            get
            {
                return latencySampleCount == 0 ? 0 : bestLatency;
            }
        }

        public double Average
        {
            get
            {
                return latencySampleCount == 0 ? 0 : latencyMean;
            }
        }
        public List<TracerouteResult> HopData { get; }

        private static bool IsResponder(TracerouteResult result)
        {
            return result != null && !string.IsNullOrEmpty(result.IP) && result.IP != "*";
        }

        private static bool TryParseFiniteDouble(string value, out double parsed)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.IsNaN(parsed) &&
                !double.IsInfinity(parsed);
        }

        internal static bool HasValidLocation(TracerouteResult result)
        {
            if (result == null)
                return false;

            double latitude;
            double longitude;
            return TryParseFiniteDouble(result.Latitude, out latitude) &&
                TryParseFiniteDouble(result.Longitude, out longitude) &&
                !(latitude == 0 && longitude == 0) &&
                latitude >= -90 && latitude <= 90 &&
                longitude >= -180 && longitude <= 180;
        }

    }
}
