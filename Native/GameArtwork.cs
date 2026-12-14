using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace SmartGpu
{
    internal sealed class GameArtwork
    {
        readonly string dir;
        readonly HttpClient http;
        readonly object writeLock = new object();
        internal GameArtwork(string dir, HttpClient http) { this.dir = dir; this.http = http; }
        internal static GameArtwork Create()
        {
            return new GameArtwork(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SmartGPUSwitcher","artwork"),
                new HttpClient { Timeout=TimeSpan.FromSeconds(5), MaxResponseContentBufferSize=5*1024*1024 });
        }
        string RootFile(TitleEntry t,string suffix)
        {
            return CacheFile(dir, t.Root, suffix);
        }
        internal static string CacheFile(string folder, string key, string suffix)
        {
            using(var sha = SHA256.Create())
                return Path.Combine(folder,BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToUpperInvariant()))).Replace("-","") + suffix);
        }
        string Picture(uint id,bool hero) { return Path.Combine(dir,id + (hero ? ".hero.jpg" : ".header.jpg")); }
        uint Source(TitleEntry t)
        {
            string file = RootFile(t,".appid");
            uint id;
            return File.Exists(file) && UInt32.TryParse(File.ReadAllText(file),out id) && id != 0 ? id : t.StoreId;
        }
        internal void Restore(TitleEntry t)
        {
            string custom = RootFile(t,".custom.jpg");
            if (File.Exists(custom)) { t.HeroPath=custom; return; }
            uint id = Source(t);
            if (id != 0) {
                if (File.Exists(Picture(id,true))) t.HeroPath=Picture(id,true);
                else if (File.Exists(Picture(id,false)) && (String.IsNullOrEmpty(t.HeroPath) || id!=t.StoreId)) t.HeroPath=Picture(id,false);
                if (File.Exists(Picture(id,false)) && (String.IsNullOrEmpty(t.ArtPath) || !File.Exists(t.ArtPath) || t.ArtPath.EndsWith(".cover.png",StringComparison.OrdinalIgnoreCase)))
                    t.ArtPath=Picture(id,false);
            }
        }
        internal static bool HasHero(TitleEntry title)
        {
            return !String.IsNullOrEmpty(title.HeroPath) && !title.HeroPath.EndsWith(".header.jpg",StringComparison.OrdinalIgnoreCase) && File.Exists(title.HeroPath);
        }
        static string Key(string name) { return Regex.Replace((name ?? "").ToLowerInvariant(),@"[^\p{L}\p{Nd}]",""); }
        internal static uint Match(string title,string json)
        {
            var result = new JavaScriptSerializer().Deserialize<SearchResults>(json);
            if (result == null || result.items == null) return 0;
            var ids = result.items.Where(i => i != null && i.id != 0 && Key(i.name)==Key(title)).Select(i=>i.id).Distinct().Take(2).ToArray();
            return ids.Length == 1 ? ids[0] : 0;
        }
        public sealed class SearchResults { public StoreItem[] items {get;set;} }
        public sealed class StoreItem { public uint id {get;set;} public string name {get;set;} }
        internal static uint ParseSource(string text)
        {
            uint id;
            if (UInt32.TryParse(text.Trim(), out id)) return id;
            Uri uri;
            if (!Uri.TryCreate(text.Trim(),UriKind.Absolute,out uri) || uri.Scheme!="https" || uri.Host!="store.steampowered.com") return 0;
            var m=Regex.Match(uri.AbsolutePath,@"^/app/(\d+)(?:/|$)");
            return m.Success && UInt32.TryParse(m.Groups[1].Value,out id) ? id : 0;
        }
        internal async Task<string> Fetch(TitleEntry t,bool force,uint suppliedId = 0)
        {
            Restore(t);
            if (!force && HasHero(t)) return null;
            uint id = suppliedId != 0 ? suppliedId : Source(t);
            if (id == 0) {
                string query=Regex.Replace(t.Name,@"[^\p{L}\p{Nd}]+"," ").Trim();
                string json = await http.GetStringAsync("https://store.steampowered.com/api/storesearch/?l=english&cc=us&term="+Uri.EscapeDataString(query)).ConfigureAwait(false);
                id=Match(t.Name,json);
                if (id==0) return "No unique Steam match. Choose a Steam app ID or a local image.";
            }
            string prefix="https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/"+id+"/";
            bool hero = await Download(id,true,prefix+"library_hero.jpg",force).ConfigureAwait(false);
            bool hasCard = !String.IsNullOrEmpty(t.ArtPath) && File.Exists(t.ArtPath) && !t.ArtPath.EndsWith(".cover.png",StringComparison.OrdinalIgnoreCase);
            bool header = false;
            if (!hero || !hasCard) {
                try { header = await Download(id,false,prefix+"header.jpg",force).ConfigureAwait(false); }
                catch(HttpRequestException) { if(!hero) throw; }
                catch(OperationCanceledException) { if(!hero) throw; }
            }
            if (!hero && !header) return "Steam has no downloadable landscape art for this match.";
            lock(writeLock) {
                Save(RootFile(t,".appid"),Encoding.ASCII.GetBytes(id.ToString()));
                if (force) {
                    string custom=RootFile(t,".custom.jpg");
                    if (File.Exists(custom)) File.Delete(custom);
                    if (custom == t.HeroPath || suppliedId != 0) t.HeroPath=null;
                    if (suppliedId != 0 && !hero && header) t.ArtPath=Picture(id,false);
                }
            }
            Restore(t);
            return hero ? "Steam hero ready." : "Steam header ready. A library hero was unavailable.";
        }
        async Task<bool> Download(uint id,bool hero,string uri,bool force)
        {
            string path=Picture(id,hero);
            if (!force && File.Exists(path)) return true;
            using(var response=await http.GetAsync(uri).ConfigureAwait(false)) {
                if (response.StatusCode==HttpStatusCode.NotFound || response.StatusCode==HttpStatusCode.Gone || response.StatusCode==HttpStatusCode.Forbidden) return false;
                response.EnsureSuccessStatusCode();
                using(var input=new MemoryStream(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)))
                    SaveImage(input,path);
            }
            return true;
        }
        internal void Choose(TitleEntry t,string path)
        {
            using(var input=File.OpenRead(path)) SaveImage(input,RootFile(t,".custom.jpg"));
            Restore(t);
        }
        void SaveImage(Stream input,string path)
        {
            if (input.Length > 16*1024*1024) throw new InvalidDataException("Choose a landscape image under 16 MB.");
            var frame=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth < frame.PixelHeight*1.5 || (long)frame.PixelWidth*frame.PixelHeight>32000000)
                throw new InvalidDataException("Choose a landscape image at least 1.5 times as wide as it is tall, up to 32 megapixels.");
            input.Position=0;
            var bitmap=new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth=Math.Min(920,frame.PixelWidth); bitmap.StreamSource=input; bitmap.EndInit();
            var encoder=new JpegBitmapEncoder {QualityLevel=85}; encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var output=new MemoryStream()) {
                encoder.Save(output);
                lock(writeLock) {
                    Directory.CreateDirectory(dir);
                    long used=new DirectoryInfo(dir).GetFiles("*.jpg").Where(f=>!String.Equals(f.FullName,path,StringComparison.OrdinalIgnoreCase)).Sum(f=>f.Length);
                    if (used+output.Length>32L*1024*1024) throw new IOException("The 32 MB artwork cache is full.");
                    Save(path,output.ToArray());
                }
            }
        }
        internal static void Save(string path,byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllBytes(temp,bytes);
                if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
    }
}
