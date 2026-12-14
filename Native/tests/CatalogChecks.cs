using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SmartGpu;

internal static class CatalogChecks
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
    static string Put(string root, string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }
    static void CheckNetworkIcons(string temp)
    {
        string cache = Path.Combine(temp, "icons");
        string offline = @"\\offline.invalid\games\Demo\game.exe";
        string file = GameArtwork.CacheFile(cache, offline, ".png");
        Directory.CreateDirectory(cache);
        using (var bitmap = new System.Drawing.Bitmap(32, 32))
            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        var roots = new string[0];
        var cached = Catalog.NetworkIcon(offline.ToUpperInvariant(), roots, cache);
        Check(cached != null && cached.IsFrozen && cached.PixelWidth == 32, "Offline network icon survives case changes");
        Check(Catalog.NetworkIcon(offline.Replace("Demo", "Other"), roots, cache) == null, "Same file name in another folder has a separate cache");
        File.WriteAllText(file, "invalid");
        Check(Catalog.NetworkIcon(offline, roots, cache) == null, "Corrupt cached icon falls back safely");
        var embedded = Catalog.EmbeddedIcon(typeof(CatalogChecks).Assembly.Location);
        Check(embedded != null && embedded.IsFrozen, "Read a Windows executable icon as a resource");

        string sample = Environment.GetEnvironmentVariable("SMARTGPU_NETWORK_ICON_EXE");
        if (String.IsNullOrWhiteSpace(sample)) return;
        sample = sample.Split(Path.PathSeparator)[0];
        var live = Catalog.NetworkIcon(sample, roots, cache);
        Check(live != null && live.IsFrozen && File.Exists(GameArtwork.CacheFile(cache, sample, ".png")),
            "Connected network executable supplies an icon and seeds the offline cache");
        Console.WriteLine("Live network icon check passed.");
    }
    [STAThread]
    static void Main()
    {
        string temp = Path.Combine(Path.GetTempPath(), "SmartGpuCatalogChecks-" + Guid.NewGuid().ToString("N"));
        try
        {
            string steam = Path.Combine(temp, "Steam"), library = Path.Combine(temp, "SecondLibrary");
            string image = Put(steam, @"appcache\librarycache\19\hash\library_hero.jpg", "");
            string header = Path.Combine(Path.GetDirectoryName(image), "header.jpg");
            using (var banner = new System.Drawing.Bitmap(460,215)) {
                banner.Save(header,System.Drawing.Imaging.ImageFormat.Jpeg);
                banner.Save(image,System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            Put(steam, @"steamapps\libraryfolders.vdf", "\"libraryfolders\" { \"1\" { \"path\" \"" + library.Replace(@"\", @"\\") + "\" } }");
            Put(library, @"steamapps\appmanifest_19.acf", "\"AppState\" { \"appid\" \"19\" \"installdir\" \"Snow\" \"name\" \"Snow Demo\" }");
            string game = Path.Combine(library, @"steamapps\common\Snow");
            string engine = Put(game, @"bin\x64\Snow.exe", "");
            string launcher = Put(game, "Launcher.exe", "");
            string hidden = Put(game, "Hidden.exe", "");
            string nested = Path.Combine(game, "Tools", "Standalone");
            string nestedExe = Put(nested, "App.exe", "");
            string missing = Path.Combine(game, "Old.exe");
            var builder = new Catalog.Builder(new[] { missing, engine }, new[] { hidden.ToUpperInvariant() });
            builder.Steam(steam);
            builder.Manual(new[] { nested });
            var titles = builder.Finish();
            var snow = titles.Single(t => t.Name == "Snow Demo");
            Check(snow.IsGame && snow.Root == game && snow.ArtPath == header, "Prefer the Steam header to an ultrawide hero");
            Check(snow.Files.Count == 3 && snow.Files.Contains(engine) && snow.Files.Contains(launcher) && snow.Files.Contains(missing), "Nested EXEs, remembered missing paths and hidden exclusions");
            Check(titles.Single(t => t.Name == "Standalone").Files.Single() == nestedExe, "Nested ownership");
            string burnout = Put(temp, @"Games\Burnout Paradise Remastered\BurnoutPR.exe", "");
            string host = Put(temp, @"Games\Burnout Paradise Remastered\host64\dlss5-feed-host64.exe", "");
            string helper = Put(temp, @"Games\Burnout Paradise Remastered\support\renderer\helper.exe", "");
            string ignored = Put(temp, @"Games\Burnout Paradise Remastered\support\hidden.exe", "");
            string sibling = Put(temp, @"Games\Another game\host64\dlss5-feed-host64.exe", "");
            var portable = new Catalog.Builder(new[] {host, sibling, burnout}, new[]{ignored}).Finish();
            var owned = portable.Single(t => t.Name == "Burnout Paradise Remastered");
            Check(owned.IsGame && owned.Root == Path.GetDirectoryName(burnout) && owned.IconPath == burnout &&
                  owned.Files.Count == 3 && new[]{burnout, host, helper}.All(owned.Files.Contains),
                  "Known game owns its nested executables and discovers previously unseen helpers");
            Check(portable.Count == 2 && portable.Single(t => t.Name == "Another game").Files.Single() == sibling,
                  "Matching helper names stay scoped to their own installation");
            Check(Catalog.ImportRoots(Path.Combine(temp,"Games")).Length == 2, "Adding a games library indexes its installation folders");
            Check(SteamCategories.Category("game") == true && SteamCategories.Category("application") == false && SteamCategories.Category("unknown") == null,
                  "Verified store type can override the installation folder in either direction");
            var choices = TitleLaunch.Candidates(owned);
            Check(!choices.Contains(host) && TitleLaunch.Primary(owned,choices) == burnout, "Play chooses the game over its support executables");
            Check(TitleLaunch.StartInfo(snow,null).FileName == "steam://rungameid/19", "Steam-managed titles use their registered app ID");
            Check(!Catalog.IsSafeManualRoot(Path.GetPathRoot(temp)) && !Catalog.IsSafeManualRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) &&
                  !Catalog.IsSafeManualRoot(Path.Combine(library, "steamapps", "common")) && Catalog.IsSafeManualRoot(nested), "Safe manual roots");
            Check(Catalog.Icon(missing).IsFrozen && Catalog.Icon(typeof(CatalogChecks).Assembly.Location).IsFrozen, "Always-available frozen icons");
            CheckNetworkIcons(temp);
            Check(Catalog.Art(image, 32).IsFrozen && Catalog.Art(missing, 32) == null, "Artwork loading and fallback");
            string oldCover = Path.Combine(temp,"sample.cover.png");
            using (var portrait = new System.Drawing.Bitmap(60,90)) portrait.Save(oldCover,System.Drawing.Imaging.ImageFormat.Png);
            Check(Catalog.Art(oldCover,100) == null, "Do not crop a portrait into a banner");
            File.Copy(header,Path.Combine(temp,"sample.banner.jpg"));
            var upgraded = Catalog.Art(oldCover,460) as System.Windows.Media.Imaging.BitmapSource;
            Check(upgraded != null && upgraded.PixelWidth == 460 && upgraded.PixelHeight == 215, "Upgrade a cached portrait reference to its landscape banner");
            string[] adapters = Catalog.Adapters();
            Check(adapters.Length == 2 && adapters.All(s => !String.IsNullOrWhiteSpace(s)), "Adapter labels");
            Console.WriteLine("Catalog checks passed, including artwork, icons and native adapter enumeration.");
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }
}
