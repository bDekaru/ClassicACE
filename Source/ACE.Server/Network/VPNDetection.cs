using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Net;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;
using ACE.Server.Managers;
using Microsoft.Extensions.Logging;
using ACE.Common.Logging;

namespace ACE.Server.Network
{
    public class ISPInfo
    {
        public string ASN { get; set; }
        public string Provider { get; set; }
        public string Continent { get; set; }
        public string Country { get; set; }
        public string IsoCode { get; set; }
        public string Region { get; set; }
        public string RegionCode { get; set; }
        public string City { get; set; }
        public float Latitude { get; set; }
        public float Longitude { get; set; }
        public string Proxy { get; set; }
        public string Type { get; set; }

        public override string ToString()
        {
            return $"ASN = {ASN}, Provider = {Provider}, Continent = {Continent}, Country = {Country}, IsoCode = {IsoCode}, Region = {Region}, RegionCode = {RegionCode}, City = {City}, Latitude = {Latitude}, Longitude = {Longitude}, Proxy = {Proxy}, Type = {Type}";
        }
    }

    public static class VPNDetection
    {
        private static readonly ILogger log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly System.Net.Http.HttpClient HttpClient = new System.Net.Http.HttpClient();

        public static string ApiKey { get; set; } = PropertyManager.GetString("proxycheck_api_key").Item;

        public static async Task<ISPInfo> CheckVPN(string ip)
        {
            //Console.WriteLine("In VPNDetection.CheckVPN");
            if(string.IsNullOrEmpty(ip) || ip.Equals("127.0.0.1"))
            {
                return null;
            }

            try
            {
                var url = $"https://proxycheck.io/v2/{ip}?vpn=1&asn=1";
                if (!string.IsNullOrWhiteSpace(ApiKey))
                    url += "&key=" + ApiKey;
                var task = HttpClient.GetStringAsync(url);
                if (await Task.WhenAny(task, Task.Delay(3000)) != task)
                {
                    log.LogWarning($"VPNDetection.CheckVPN task timed out for ip = {ip}");
                    return null;
                }
                var data = await task;
                var root = Newtonsoft.Json.Linq.JObject.Parse(data);
                if (root[ip] is not Newtonsoft.Json.Linq.JObject d)
                    return null;

                var ispinfo = new ISPInfo()
                {
                    ASN = (string)d["asn"],
                    Provider = (string)d["provider"],
                    City = (string)d["city"],
                    Continent = (string)d["continent"],
                    Country = (string)d["country"],
                    IsoCode = (string)d["isocode"],
                    Latitude = float.TryParse((string)d["latitude"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ? lat : 0f,
                    Longitude = float.TryParse((string)d["longitude"], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ? lon : 0f,
                    Proxy = (string)d["proxy"],
                    Region = (string)d["region"],
                    RegionCode = (string)d["regioncode"],
                    Type = (string)d["type"]
                };

                if (!string.IsNullOrEmpty(ispinfo.Proxy) && ispinfo.Proxy.Equals("yes", StringComparison.OrdinalIgnoreCase))
                    log.LogDebug($"VPN detected for ip = {ip} with ISPInfo = {ispinfo}");

                return ispinfo;
            }
            catch (Exception ex)
            {
                log.LogWarning($"VPNDetection.CheckVPN failed for ip = {ip}: {ex.Message}");
                return null;
            }
        }
    }
}
