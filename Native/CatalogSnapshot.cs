using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace SmartGpu
{
    // Disposable metadata for a fast first frame. The store owns removals and GPU choices.
    internal static class CatalogSnapshot
    {
        internal static List<TitleEntry> Load(string path, IEnumerable<string> hidden)
        {
            var excluded = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 24000000 };
                using (var reader = XmlReader.Create(path, settings))
                {
                    return XDocument.Load(reader).Root.Elements("title").Select(t => new TitleEntry {
                        Name = (string)t.Attribute("name"), Root = (string)t.Attribute("root"),
                        ArtPath = (string)t.Attribute("art"), HeroPath = (string)t.Attribute("hero"), IconPath = (string)t.Attribute("icon"),
                        IsGame = (bool?)t.Attribute("game") == true,
                        StoreId = (uint?)t.Attribute("storeId") ?? 0, SteamInstall = (bool?)t.Attribute("steamInstall") == true,
                        LaunchHint = (string)t.Attribute("launchHint"),
                        Files = t.Elements("exe").Select(e => e.Value).Where(p => Path.IsPathRooted(p) &&
                            p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !excluded.Contains(p)).ToList()
                    }).Where(t => t.Files.Count > 0 && !String.IsNullOrWhiteSpace(t.Name) && !String.IsNullOrWhiteSpace(t.Root)).ToList();
                }
            }
            catch (Exception e)
            {
                if (e is IOException || e is UnauthorizedAccessException || e is XmlException || e is ArgumentException || e is FormatException)
                    return new List<TitleEntry>();
                throw;
            }
        }

        internal static void Save(string path, List<TitleEntry> titles)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            try
            {
                var root = new XElement("catalog", titles.Select(t => new XElement("title",
                    new XAttribute("name", t.Name), new XAttribute("root", t.Root), new XAttribute("game", t.IsGame),
                    new XAttribute("art", t.ArtPath ?? ""), new XAttribute("hero",t.HeroPath ?? ""), new XAttribute("icon", t.IconPath ?? ""),
                    new XAttribute("storeId",t.StoreId), new XAttribute("steamInstall",t.SteamInstall), new XAttribute("launchHint",t.LaunchHint ?? ""),
                    t.Files.Select(p => new XElement("exe", p)))));
                root.Save(temp, SaveOptions.DisableFormatting);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
