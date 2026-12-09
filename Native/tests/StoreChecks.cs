using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using SmartGpu;

// Compile together with LibraryStore.cs. Uses a unique temporary registry key and directory.
class StoreChecks
{
    static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    static void Main()
    {
        string id = Guid.NewGuid().ToString("N");
        string keyName = @"Software\SmartGpuStoreChecks-" + id;
        string temp = Path.Combine(Path.GetTempPath(), "SmartGpuStoreChecks-" + id);
        Directory.CreateDirectory(temp);
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(keyName))
            {
                var store = new LibraryStore(temp, Registry.CurrentUser, keyName);
                string game = Path.Combine(temp, "demo.exe"), launcher = Path.Combine(temp, "launcher.exe");
                string deleted = Path.Combine(temp, "RemovedTitle", "bin", "gone.exe");
                string unavailable = @"Z:\missing\unknown.exe";
                if (Directory.Exists(@"Z:\")) unavailable = @"not-a-fully-qualified-path.exe";
                File.WriteAllText(game, "contents to preserve");
                key.SetValue(game, "AutoHDREnable=1;GpuPreference=0;Other=x;");
                key.SetValue(launcher, "GpuPreference=2;");
                key.SetValue("DirectXUserGlobalSettings", "Other=global;");
                key.SetValue(deleted, "GpuPreference=17;X=keep;");
                store.Remember(new[]{game, launcher, deleted});
                Check(store.KnownPaths().Length == 3 && store.ReadPreferences()[deleted] == "custom", "catalog paths and unknown preference");
                store.SetPreference(new[] {game, launcher}, "integrated");
                Check(store.GetPreference(game) == "integrated" && store.GetPreference(launcher) == "integrated", "group preference");
                key.SetValue(game, (string)key.GetValue(game) + "External=1;");
                store.Undo();
                Check(store.GetPreference(game) == "system" && store.GetPreference(launcher) == "discrete" &&
                    ((string)key.GetValue(game)).Contains("External=1;"), "undo preserved external unrelated flags");
                store.SetPreference(new[] {game, launcher}, "discrete");
                key.SetValue(game, "GpuPreference=0;External=1;");
                bool conflicted = false;
                try { store.Undo(); } catch (InvalidOperationException) { conflicted = true; }
                Check(conflicted && (string)key.GetValue(game) == "GpuPreference=0;External=1;", "undo detects external GPU changes");
                store.SetPreference(new[] {game}, "integrated");
                Check(LibraryStore.Probe(deleted) == PathStatus.Missing && LibraryStore.Probe(game) == PathStatus.Present &&
                    LibraryStore.Probe(unavailable) == PathStatus.Unavailable &&
                    LibraryStore.Probe(@"\\invalid.example\offline\game.exe") == PathStatus.Unavailable, "safe presence classification");
                Check(LibraryStore.Probe(launcher) == PathStatus.Missing, "missing before confirmation");
                File.WriteAllText(launcher, "restored after review");
                Check(store.RemoveBroken(new[] {deleted, game, launcher}) == 1, "revalidated removal");
                Check((string)key.GetValue(deleted) == "X=keep;" && store.GetPreference(launcher) == "discrete", "cleanup affects missing only");
                store.RemoveEntries(new[] {game});
                Check(File.ReadAllText(game) == "contents to preserve" && (string)key.GetValue(game) == "External=1;", "catalog deletion preserves file and unrelated settings");
                store.Remember(new[] {game, deleted});
                store.Theme = "light";
                store.View = "list";
                store.SaveSettings();
                var reopened = new LibraryStore(temp, Registry.CurrentUser, keyName);
                Check(reopened.Theme == "light" && reopened.View == "list" && reopened.HiddenPaths().Length == 2 &&
                    reopened.KnownPaths().SequenceEqual(new[]{launcher}), "persisted removal, theme and view");
                reopened.AddRoot(temp);
                Check(reopened.HiddenPaths().Length == 0 && reopened.ManualRoots().Length == 1 && reopened.KnownPaths().Length == 3, "explicit folder re-add");
                key.SetValue(game, "GpuPreference=2;");
                reopened.RemoveEntries(new[] {game});
                Check(key.GetValue(game) == null && (string)key.GetValue("DirectXUserGlobalSettings") == "Other=global;", "remove empty GPU rule only");
                key.SetValue(launcher, "GpuPreference=2;Other=keep;");
                // Make the catalog destination unwritable; registry edits must roll back.
                string catalog = Path.Combine(temp, "catalog.xml");
                using (var locked = new FileStream(catalog, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool failed = false;
                    try { reopened.RemoveEntries(new[] {launcher}); } catch (IOException) { failed = true; }
                    Check(failed && ((string)key.GetValue(launcher)) == "GpuPreference=2;Other=keep;" &&
                        !reopened.HiddenPaths().Contains(launcher), "failed persistence rolls back registry and memory");
                }
                key.SetValue(launcher, 9, RegistryValueKind.DWord);
                reopened.RemoveEntries(new[]{launcher});
                Check((int)key.GetValue(launcher) == 9 && reopened.HiddenPaths().Contains(launcher), "unsupported registry types preserved");
            }
            Console.WriteLine("Store checks passed for grouped preferences, undo, confirmed cleanup, exclusions, persistence and rollback.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, false);
            // This fixture has no real game subdirectories and creates only three local files.
            foreach (var file in new[]{"demo.exe","launcher.exe","catalog.xml"})
                File.Delete(Path.Combine(temp, file));
            Directory.Delete(temp);
        }
    }
}
