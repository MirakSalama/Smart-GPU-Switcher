using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SmartGpu;

internal static class ArtworkChecks
{
    sealed class Steam : HttpMessageHandler
    {
        public byte[] Image;
        public bool HasHero=true;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            Calls++;
            if(request.RequestUri.AbsolutePath.Contains("storesearch"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"items\":[{\"id\":17,\"name\":\"Test: Game\"}]}")});
            if(request.RequestUri.AbsolutePath.EndsWith("library_hero.jpg") && !HasHero)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(Image)});
        }
    }
    static void Check(bool ok,string message){if(!ok) throw new Exception(message);}
    [STAThread] static void Main()
    {
        string dir=Path.Combine(Path.GetTempPath(),"SmartGpuArtwork-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string local=Path.Combine(dir,"selected.jpg");
            using(var bmp=new System.Drawing.Bitmap(1200,400)) bmp.Save(local,System.Drawing.Imaging.ImageFormat.Jpeg);
            var steam=new Steam{Image=File.ReadAllBytes(local)};
            var service=new GameArtwork(Path.Combine(dir,"cache"),new HttpClient(steam));
            var title=new TitleEntry{Name="Test Game",Root=dir,IsGame=true};
            Check(service.Fetch(title,false).GetAwaiter().GetResult()=="Steam hero ready." && File.Exists(title.HeroPath) && File.Exists(title.ArtPath),"Matched and fetched distinct hero and banner");
            int calls=steam.Calls;
            var restart=new TitleEntry{Name=title.Name,Root=dir};
            service.Restore(restart); service.Fetch(restart,false).GetAwaiter().GetResult();
            Check(steam.Calls==calls && restart.HeroPath==title.HeroPath,"Offline cache reuse");
            service.Choose(title,local); string pin=title.HeroPath; service.Fetch(title,false).GetAwaiter().GetResult();
            Check(title.HeroPath==pin && steam.Calls==calls,"Local choice survives auto refresh");
            Check(GameArtwork.Match("Test Game","{\"items\":[{\"id\":1,\"name\":\"Test Game\"},{\"id\":2,\"name\":\"Test Game\"}]}")==0,"Ambiguous titles are not matched");
            Check(GameArtwork.ParseSource("https://store.steampowered.com/app/17/test/")==17 && GameArtwork.ParseSource("https://example.com/app/17")==0,"Source input validation");
            steam.HasHero=false;
            Check(service.Fetch(title,true,21).GetAwaiter().GetResult().StartsWith("Steam header ready") && !File.Exists(pin) && title.StoreId==0 && !title.SteamInstall,"Explicit source fallback never changes launch association");
            Console.WriteLine("Artwork checks passed for matching, hero downloads, headers, offline reuse, local overrides and forced source selection.");
        } finally { Directory.Delete(dir,true); }
    }
}
