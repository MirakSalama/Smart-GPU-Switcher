using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Web.Script.Serialization;

namespace SmartGpu
{
    internal static class SteamCategories
    {
        internal static bool? Category(string type)
        {
            switch(type) {
                case "game": case "demo": case "dlc": case "mod": return true;
                case "application": case "tool": case "music": case "video": case "hardware": return false;
                default: return null;
            }
        }
        internal static void Apply(List<TitleEntry> titles)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SmartGPUSwitcher","steam-types");
            var elapsed = Stopwatch.StartNew();
            using (var http = new HttpClient {Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 256 * 1024})
            foreach (var group in titles.Where(t => t.StoreId != 0).GroupBy(t => t.StoreId))
            {
                string id = group.Key.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string file = Path.Combine(dir,id + ".txt");
                try {
                    string type = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
                    if (!Category(type).HasValue && elapsed.Elapsed.TotalSeconds < 5) {
                        var json = http.GetStringAsync("https://store.steampowered.com/api/appdetails?filters=basic&appids=" + id).GetAwaiter().GetResult();
                        var envelope = new JavaScriptSerializer().Deserialize<Dictionary<string,StoreResult>>(json);
                        StoreResult result;
                        if (envelope == null || !envelope.TryGetValue(id,out result) || result == null || !result.success ||
                            result.data == null || result.data.steam_appid != group.Key) continue;
                        type = result.data.type;
                        if (Category(type).HasValue) { Directory.CreateDirectory(dir); File.WriteAllText(file,type); }
                    }
                    bool? category = Category(type);
                    if (category.HasValue) foreach (var title in group) title.IsGame = category.Value;
                } catch (Exception e) {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is HttpRequestException ||
                        e is OperationCanceledException || e is InvalidOperationException || e is ArgumentException)) throw;
                }
            }
        }
        public sealed class StoreResult { public bool success {get;set;} public StoreData data {get;set;} }
        public sealed class StoreData { public uint steam_appid {get;set;} public string type {get;set;} }
    }
}
