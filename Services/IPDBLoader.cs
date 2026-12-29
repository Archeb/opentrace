using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using OpenTrace.Models;
using OpenTrace.Infrastructure;

namespace OpenTrace.Services
{

    class IPDBLoader
    {
        private static readonly object dbLock = new object();
        public static MaxMind.Db.Reader DB;


        public static bool Load()
        {
            MaxMind.Db.Reader previousReader;
            lock (dbLock)
            {
                previousReader = DB;
                DB = null;
            }

            if (previousReader != null)
            {
                previousReader.Dispose();
            }

            if (string.IsNullOrWhiteSpace(UserSettings.localDBPath))
            {
                return false;
            }

            try
            {
                MaxMind.Db.Reader reader = new MaxMind.Db.Reader(UserSettings.localDBPath);
                MaxMind.Db.Reader replacedReader;
                lock (dbLock)
                {
                    replacedReader = DB;
                    DB = reader;
                }

                if (replacedReader != null)
                {
                    replacedReader.Dispose();
                }

                return true;
            }
            catch (Exception e)
            {
                Eto.Forms.MessageBox.Show($"Cannot load MMDB, Message: {e.Message} \nSource: {e.Source} \nStackTrace: {e.StackTrace}", "Exception Occurred");
                return false;
            }
        }

        public static string Render(string tpl, string original, Dictionary<string, object> data)
        {
            if (!string.IsNullOrWhiteSpace(tpl))
            {
                return Templator.Render(tpl, data);
            }
            return original;
        }

        public static TracerouteResult Rewrite(TracerouteResult r)
        {
            if (r == null || string.IsNullOrEmpty(r.IP) || r.IP == "*")
            {
                return r;
            }

            IPAddress ip;
            if (!IPAddress.TryParse(r.IP, out ip))
            {
                return r;
            }

            Dictionary<string, object> row;
            lock (dbLock)
            {
                if (DB == null)
                {
                    return r;
                }

                try
                {
                    row = DB.Find<Dictionary<string, object>>(ip);
                }
                catch (Exception)
                {
                    return r;
                }
            }

            if (row != null)
            {
                string addrTemplate = UserSettings.localDBAddr;
                if (!string.IsNullOrWhiteSpace(addrTemplate))
                {
                    r.Geolocation = Render(addrTemplate, r.Geolocation, row);
                    ApplyStructuredGeoMetadata(r, addrTemplate, row);
                }

                r.Organization = Render(UserSettings.localDBOrg, r.Organization, row);
                r.Latitude = Render(UserSettings.localDBLat, r.Latitude, row);
                r.Longitude = Render(UserSettings.localDBLon, r.Longitude, row);
                r.AS = Render(UserSettings.localDBASN, r.AS, row);
                r.Hostname = Render(UserSettings.localDBHostname, r.Hostname, row);
            }
            return r;
        }

        private static void ApplyStructuredGeoMetadata(
            TracerouteResult result,
            string addrTemplate,
            Dictionary<string, object> row)
        {
            MatchCollection matches = Templator.PlaceholderPattern.Matches(addrTemplate);
            if (matches.Count == 0)
            {
                result.Country = "";
                result.IsCountryOnly = false;
                return;
            }

            var paths = new List<string>(matches.Count);
            var resolvedValues = new List<string>(matches.Count);
            foreach (Match match in matches)
            {
                string path = match.Groups[1].Value;
                paths.Add(path);
                resolvedValues.Add(Templator.ResolvePath(row, path).Trim());
            }

            int countryIndex = FindCountryPlaceholderIndex(paths);
            string countryValue = resolvedValues[countryIndex];
            string normalizedCountry = countryValue;
            bool hasOtherNonEmpty = false;

            for (int i = 0; i < resolvedValues.Count; i++)
            {
                if (i == countryIndex)
                    continue;

                string otherValue = resolvedValues[i];
                if (string.IsNullOrEmpty(otherValue))
                    continue;

                hasOtherNonEmpty = true;
                if (string.Equals(normalizedCountry, countryValue, StringComparison.Ordinal))
                {
                    string candidate = NextTraceWrapper.NormalizeCountryRegionKey(countryValue, otherValue);
                    if (!string.Equals(candidate, countryValue, StringComparison.Ordinal))
                    {
                        normalizedCountry = candidate;
                    }
                }
            }

            result.Country = normalizedCountry;
            result.IsCountryOnly = !string.IsNullOrEmpty(normalizedCountry) && !hasOtherNonEmpty;
        }

        private static int FindCountryPlaceholderIndex(List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                string[] segments = paths[i].Split('.');
                foreach (string segment in segments)
                {
                    if (string.Equals(segment, "country", StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }

            for (int i = 0; i < paths.Count; i++)
            {
                string[] segments = paths[i].Split('.');
                foreach (string segment in segments)
                {
                    if (segment.IndexOf("country", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return i;
                    }
                }
            }

            return 0;
        }
    }

    class Templator
    {
        internal static readonly Regex PlaceholderPattern = new Regex(
            @"\{\.([^}]+)\}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static string ResolvePath(Dictionary<string, object> data, string path)
        {
            if (data == null || string.IsNullOrEmpty(path))
            {
                return "";
            }

            object current = data;
            string[] segments = path.Split('.');

            foreach (string segment in segments)
            {
                if (current == null)
                {
                    return "";
                }

                Dictionary<string, object> dict = current as Dictionary<string, object>;
                if (dict != null)
                {
                    if (!dict.TryGetValue(segment, out current))
                    {
                        return "";
                    }
                    continue;
                }

                IList<object> list = current as IList<object>;
                if (list != null)
                {
                    int index;
                    if (!int.TryParse(segment, NumberStyles.Integer, CultureInfo.InvariantCulture, out index) ||
                        index < 0 ||
                        index >= list.Count)
                    {
                        return "";
                    }

                    current = list[index];
                    continue;
                }

                return "";
            }

            if (current == null || current is Dictionary<string, object> || current is IList<object>)
            {
                return "";
            }

            IFormattable formattable = current as IFormattable;
            if (formattable != null)
            {
                return formattable.ToString(null, CultureInfo.InvariantCulture) ?? "";
            }

            return current.ToString() ?? "";
        }

        public static string Render(string tpl, Dictionary<string, object> data)
        {
            if (string.IsNullOrEmpty(tpl))
            {
                return tpl ?? "";
            }

            return PlaceholderPattern.Replace(tpl, match => ResolvePath(data, match.Groups[1].Value));
        }
    }
}
