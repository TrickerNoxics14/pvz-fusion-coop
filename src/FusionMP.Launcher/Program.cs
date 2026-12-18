using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FusionMP.Core.IO;
using FusionMP.Core.Launch;
using FusionMP.Core.Update;
using Mod = FusionMP.Core.Update.Updater;

namespace FusionMP.Launcher
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            ApplicationConfiguration();
            // Opened straight from the zip, Windows runs a lone copy from a temp folder: it cannot find the game, and
            // updating it would only change that copy.
            if (RunFromZip(AppContext.BaseDirectory))
            {
                MessageBox.Show("Unpack (extract) the whole zip into a folder first, then open the launcher from that folder.", "PvZ Fusion 4.2 Co-op", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // One launcher at a time: two would install and update the same files together. The one started by a
            // launcher update waits a moment for the old one to close.
            using var one = new Mutex(false, @"Local\FusionMP-Launcher-4.2");
            bool mine;
            try { mine = one.WaitOne(args.Contains("--updated") ? TimeSpan.FromSeconds(15) : TimeSpan.Zero); }
            catch (AbandonedMutexException) { mine = true; }   // the other one ended without letting go
            if (!mine)
            {
                MessageBox.Show("The launcher is already open.", "PvZ Fusion 4.2 Co-op", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Application.Run(new LauncherForm(args)); }
            finally { one.ReleaseMutex(); }
        }

        /// <summary>Windows' zip view runs a program from %TEMP%\Temp1_name.zip\ (or a 7-Zip/WinRAR temp folder).</summary>
        static bool RunFromZip(string folder)
        {
            try
            {
                string temp = Path.GetFullPath(Path.GetTempPath());
                string here = Path.GetFullPath(folder);
                if (!here.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return false;
                string rest = here.Substring(temp.Length);
                return rest.StartsWith("Temp", StringComparison.OrdinalIgnoreCase) && rest.Contains(".zip", StringComparison.OrdinalIgnoreCase)
                    || rest.StartsWith("7zO", StringComparison.Ordinal) || rest.StartsWith("7zE", StringComparison.Ordinal) || rest.StartsWith("Rar$", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        static void ApplicationConfiguration()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
        }
    }

    sealed class LauncherForm : Form
    {
        const string Releases = "https://github.com/TrickerNoxics14/pvz-fusion-coop/releases/download/fusion-4.2/";
        static string HashStore => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FusionMP-Launcher-42", "file-hashes.txt");
        static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FusionMP-Launcher-42", "folder.txt");

        readonly Label _folder = new Label { AutoSize = false, Height = 40, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter };
        readonly Label _status = new Label { AutoSize = false, Height = 60, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter };
        readonly Button _play = Big("Play"), _update = Big("Check for updates"), _install = Big("Install game from a zip"), _download = Big("Download the game"), _mods = Big("Get Fusion+ (from its authors)"), _choose = Big("I already have it...");
        string? _game;
        readonly string[] _args;

        /// <summary>This launcher serves 4.2 only: its zip carries this file. An older game must not get 4.2's mod.</summary>
        static string? Find42(string? folder)
        {
            var root = GameInstall.Find(folder);
            return root != null && File.Exists(Path.Combine(root, "Game Files", "FusionMP-4.2.txt")) ? root : null;
        }
        bool _busy;
        GameCheck? _check;
        Task<byte[]>? _listFetch;   // the game-file list, started when the window shows   // the last look at the game files; null: not looked, or the list could not be read

        /// <summary>The launcher keeps itself current: a newer one signed by the owner is downloaded, swapped in for this file and
        /// started, so nobody has to fetch or delete anything. True when this window is being replaced.</summary>
        string _launcherNote = "";

        async Task<bool> UpdateLauncher(bool manual = false)
        {
            _launcherNote = "";
            string? exe = Environment.ProcessPath;
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            LauncherUpdate.CleanUp(exe);   // the copy an earlier update moved aside
            if (!manual && (_args.Contains("--updated") || Environment.GetEnvironmentVariable("FUSIONMP_NO_LAUNCHER_UPDATE") != null)) return false;
            string temp = exe + ".download";
            try
            {
                byte[] json;
                try { json = await Task.Run(() => Fetch(LauncherUpdate.Manifest)); }
                catch (Exception ex) { _launcherNote = "Could not check for a newer launcher: " + Downloader.Explain(ex) + "."; return false; }
                var m = LauncherUpdate.Newer(json, FusionMP.Updater.PublicKey.Pem, LauncherUpdate.Build);
                if (m == null) { _launcherNote = "The launcher is up to date (build " + LauncherUpdate.Build + ")."; return false; }
                // Something else started while the list was fetched (a download, an install): not now, it would be cut off.
                if (_busy && !manual) { _launcherNote = "A newer launcher is ready: press Check for updates when this is done."; return false; }
                Busy(true);
                _status.Text = "Updating the launcher...";
                string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
                await DownloadFile(from + LauncherUpdate.Exe, temp, s => _status.Text = "Updating the launcher... " + s);
                string? error = LauncherUpdate.Swap(exe, temp, m);
                if (error != null) { Busy(false); Show(error); return false; }
                Process.Start(new ProcessStartInfo(exe, string.Join(" ", _args.Where(a => !a.StartsWith("--")).Select(a => "\"" + a + "\"").Prepend("--updated"))) { UseShellExecute = true });
                Busy(false);
                Application.Exit();
                return true;
            }
            catch (Exception ex)   // no connection or the like: carry on with this launcher, and say so
            {
                Busy(false);
                _launcherNote = "Could not update the launcher: " + Downloader.Explain(ex) + ".";
                return false;
            }
            finally { DeletePartial(temp); }
        }

        /// <summary>Compares the game folder with the owner's signed list of the original files. Says what it found.</summary>
        async Task<string> VerifyGame()
        {
            if (_game == null) return "";
            string root = Path.Combine(_game, "Game Files");
            _check = null;
            GameManifest? list;
            var fetch = _listFetch ?? Task.Run(() => Fetch(GameManifest.FileName));
            _listFetch = null;   // used once: a later check (Update, Download) fetches a fresh list
            try { list = GameManifest.Read(await fetch, FusionMP.Updater.PublicKey.Pem); }
            catch (Exception ex) { return "Could not check the game files: " + Downloader.Explain(ex) + "."; }
            if (list == null) return "Could not check the game files (the list could not be trusted).";
            var progress = new Progress<(int, int)>(p => _status.Text = $"Checking the game files... {p.Item1 * 100 / Math.Max(1, p.Item2)}%");
            // Remembered hashes: an unchanged game is not read again (cold, with Windows Defender scanning each file, the
            // 848 MB took 9-18 s on every launcher start; performance work 2026-12-08).
            var found = await Task.Run(() =>
            {
                var cache = new FileHashCache(HashStore);
                var r = list.Check(root, (done, all) => ((IProgress<(int, int)>)progress).Report((done, all)), cache);
                cache.Save();
                return r;
            });
            _check = found;
            if (!found.Safe)
            {
                string bad = string.Join("\n", found.Changed.Select(f => "changed: " + f).Concat(found.Missing.Select(f => "missing: " + f)).Take(12));
                MessageBox.Show(this, "Some game files are not the originals. If you got the game from a link you do not fully trust, do not play it: get it again from a source you trust.\n\n" + bad
                    + (found.Changed.Count + found.Missing.Count > 12 ? "\n..." : ""), "Game files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return "WARNING: " + (found.Changed.Count + found.Missing.Count) + " game file(s) are not the originals.";
            }
            if (found.Unknown.Count > 0)
                return $"The game files are the originals. {found.Unknown.Count} extra program file(s) from somewhere else are in the folder: " + string.Join(", ", found.Unknown.Take(3)) + (found.Unknown.Count > 3 ? "..." : "");
            return "The game files are the originals.";
        }

        /// <summary>Whatever goes wrong inside a button's work ends here: the window is never left locked, never crashes.</summary>
        async Task Safely(Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) { Busy(false); Show("Something went wrong: " + ex.Message); }
        }

        static Button Big(string text) => new Button { Text = text, Height = 44, Dock = DockStyle.Top };

        public LauncherForm(string[] args)
        {
            _args = args;
            Text = "PvZ Fusion 4.2 Co-op (launcher " + LauncherUpdate.Build + ")";
            ClientSize = new Size(420, 400);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Padding = new Padding(24, 8, 24, 8);
            Font = new Font("Segoe UI", 10f);
            // Docked from the top: added last, shown first.
            Controls.AddRange(new Control[] { _status, _choose, _install, _download, _mods, _update, _play, _folder });
            _play.Click += (_, _) => Play();
            _update.Click += async (_, _) => await Safely(CheckForUpdates);
            _install.Click += async (_, _) => await Safely(Install);
            _download.Click += async (_, _) => await Safely(Download);
            _mods.Click += async (_, _) => await Safely(GetMods);
            _choose.Click += (_, _) => Choose();
            // Closing in the middle of an install would leave gigabytes half unpacked.
            FormClosing += (_, e) => { if (_busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; _status.Text = "Please wait until this finishes."; } };
            // The launcher next to (or inside) a game folder needs no setting up, and that game wins over a remembered one
            // (an old folder.txt used to point a fresh install's launcher at another game).
            _game = Find42(args.FirstOrDefault(a => !a.StartsWith("--"))) ?? Find42(AppContext.BaseDirectory) ?? Find42(Saved());
            SweepOldTemp();
            Show("");
            // A look at the game files when the launcher opens (quietly: nothing blocks).
            Shown += async (_, _) =>
            {
                // The game-file list downloads while the launcher's own update is checked (perf 2026-12-10: the two fetches
                // ran one after the other; offline each waited its 8 s timeout). Same list, same checks, same order of results.
                if (_game != null) _listFetch = Task.Run(() => Fetch(GameManifest.FileName));
                if (await UpdateLauncher()) return;   // a newer launcher took over
                if (_game == null || _busy) return;
                Busy(true);
                string said;
                try { said = await VerifyGame(); } catch (Exception ex) { said = "Could not check the game files: " + ex.Message; }
                Busy(false);
                Show(said);
            };
        }

        /// <summary>The first mod build that survives a hidden console (ConsoleGuard).</summary>
        const int HideConsoleFromBuild = 488932;

        static string? Saved()
        {
            try { return File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : null; }
            catch (Exception) { return null; }
        }

        void Use(string root)
        {
            _game = root;
            _check = null;
            try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!); File.WriteAllText(SettingsFile, root); }
            catch (Exception) { }
        }

        void Show(string status)
        {
            string version = "";
            if (_game != null)
            {
                string dll = Path.Combine(GameInstall.ModsDir(_game), Mod.Dll);
                int build = File.Exists(dll) ? Mod.BuildOf(dll) : 0;
                version = !File.Exists(dll) ? "The mod is not installed" : build == 0 ? "Mod: older than the updates" : "Mod version " + build;
            }
            _folder.Text = _game == null ? "No game yet. Download it here, or install it from a zip." : version;
            _status.Text = status;
            _play.Enabled = _mods.Enabled = _game != null;
            _update.Enabled = true;   // with no game it still looks for a newer launcher
        }

        void Busy(bool busy)
        {
            _busy = busy;
            UseWaitCursor = busy;
            foreach (Control c in Controls) if (c is Button) c.Enabled = !busy;
            if (!busy) { _play.Enabled = _mods.Enabled = _game != null; _update.Enabled = true; }
        }

        static bool GameRunning() => Process.GetProcessesByName("PlantsVsZombiesRH").Length > 0;

        void Choose()
        {
            using var d = new FolderBrowserDialog { Description = "The folder that holds \"Game Files\"", UseDescriptionForTitle = true };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            var root = Find42(d.SelectedPath);
            if (root != null) Use(root);
            Show(root == null ? "There is no 4.2 game in that folder." : "");
        }

        async Task Install()
        {
            using var zip = new OpenFileDialog { Title = "Choose the game zip", Filter = "Zip files|*.zip" };
            if (zip.ShowDialog(this) != DialogResult.OK) return;
            using var folder = new FolderBrowserDialog { Description = "Choose a new or empty folder for the game", UseDescriptionForTitle = true };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            string target = folder.SelectedPath, file = zip.FileName;
            Busy(true);
            var progress = new Progress<int>(p => _status.Text = $"Installing... {p}%");
            string? error = await Task.Run(() => GameInstall.Install(file, target, p => ((IProgress<int>)progress).Report(p), "FusionMP-4.2.txt"));
            Busy(false);
            if (error != null) { Show(error); return; }
            if (Find42(target) == null) { Show("That zip is not the 4.2 game."); return; }
            Use(Path.GetFullPath(target));
            await CheckForUpdates();
        }

        // Fusion+ and its helper library are other people's work: they are downloaded from their authors' own release pages
        // (never from here), and only the exact files the owner's signed list names are accepted.
        const string FusionPlusZip = "https://github.com/Hubtech280/PlantsPlus/releases/download/v1.5.1/PvZFusionPlus-1.5.1.zip";
        const string CustomizeLibZip = "https://github.com/Hubtech280/CustomizeLib.Melonloader/releases/download/v4.2.0-ml.1/CustomizeLib.MelonLoader-4.2.0-ml.1.zip";

        /// <summary>A download with its progress on the status line. Several pieces at once, a cut connection carries on where it
        /// stopped, and an unfinished file (with its .progress file) is continued by the next try (launcher work 2026-12-18:
        /// one connection, no retry and a restart from 0 made big downloads slow and fragile).</summary>
        static async Task DownloadFile(string url, string path, Action<string> say)
        {
            var ui = SynchronizationContext.Current;
            var clock = Stopwatch.StartNew();
            long shown = -1, startedAt = -1;
            await new Downloader().ToFile(url, path, (got, total) =>
            {
                long mb = got >> 20;
                if (Interlocked.Exchange(ref shown, mb) == mb) return;
                Interlocked.CompareExchange(ref startedAt, got, -1);   // bytes already there from an earlier try
                double seconds = clock.Elapsed.TotalSeconds;
                double speed = seconds > 1 ? (got - Interlocked.Read(ref startedAt)) / seconds / (1 << 20) : 0;
                string text = (total > 0 ? $"{got * 100 / total}% ({mb} of {total >> 20} MB)" : $"{mb} MB") + (speed > 0 ? $", {speed:0.0} MB/s" : "");
                if (ui != null) ui.Post(_ => say(text), null); else say(text);
            });
        }

        /// <summary>Where a download waits until it is complete: in the folder it is meant for (one drive, so the space check
        /// covers it), named after its address, so the next try of the same file continues it.</summary>
        static string PartialFile(string folder, string url)
            => Path.Combine(folder, ".fusionmp-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))).Substring(0, 12) + ".download");

        static void DeletePartial(string file)
        {
            foreach (var f in new[] { file, Downloader.ProgressFile(file), Downloader.ProgressFile(file) + ".tmp" }) { try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { } }
        }

        /// <summary>Earlier launchers left their downloads in the temp folder when they were stopped: those are removed.</summary>
        static void SweepOldTemp()
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "fusionmp-*"))
                    try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-6)) File.Delete(f); } catch (Exception) { }
            }
            catch (Exception) { }
        }

        /// <summary>Puts one file of an author's zip into Mods, if it is exactly the file the signed list expects.</summary>
        async Task<string?> TakeFromAuthor(string name, string url, string entry, GameManifest list, string root)
        {
            string key = "Mods/" + name;
            string dest = Path.Combine(root, "Game Files", "Mods", name);
            if (!list.Files.TryGetValue(key, out var want)) return "The signed list does not name " + name + ".";
            // Beside the game (same drive as the space it needs), continued by the next try if it is cut off.
            string temp = PartialFile(root, url), unpacked = dest + ".new";
            bool keep = false;
            try
            {
                if (File.Exists(dest) && await Task.Run(() => Sha256OfFile(dest)) == want) return null;
                try { await DownloadFile(url, temp, s => _status.Text = "Downloading " + name + " from its authors... " + s); }
                catch (Exception ex) { keep = true; return "Could not get " + name + ": " + Downloader.Explain(ex) + ". Try again to continue the download."; }
                _status.Text = "Checking " + name + "...";
                string? bad = await Task.Run(() =>
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(temp);
                    var e = zip.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(entry, StringComparison.OrdinalIgnoreCase));
                    if (e == null) return name + " was not in the authors' download.";
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(e, unpacked, true);
                    return null;
                });
                if (bad != null) return bad;
                if (await Task.Run(() => Sha256OfFile(unpacked)) != want)
                    return name + " from the authors is not the version this game was made for, so it was not installed.";
                File.Move(unpacked, dest, true);
                return null;
            }
            catch (Exception ex) { return "Could not get " + name + ": " + Downloader.Explain(ex); }
            finally
            {
                if (!keep) DeletePartial(temp);
                try { if (File.Exists(unpacked)) File.Delete(unpacked); } catch (Exception) { }
            }
        }

        /// <summary>Installs Fusion+ and CustomizeLib from their authors (skipped when already right). Says what happened.</summary>
        async Task<string> InstallAuthorMods()
        {
            if (_game == null) return "";
            GameManifest? list;
            try { list = GameManifest.Read(await Task.Run(() => Fetch(GameManifest.FileName)), FusionMP.Updater.PublicKey.Pem); }
            catch (Exception ex) { return "Could not get Fusion+: " + Downloader.Explain(ex) + "."; }
            if (list == null) return "Could not get Fusion+: the signed list could not be trusted.";
            string? first = await TakeFromAuthor("CustomizeLib.MelonLoader.dll", CustomizeLibZip, "CustomizeLib.MelonLoader.dll", list, _game);
            string? second = await TakeFromAuthor("PvZFusionPlus.dll", FusionPlusZip, "Mods/PvZFusionPlus.dll", list, _game);
            string? error = first ?? second;
            return error ?? "Fusion+ is installed (downloaded from its authors).";
        }

        async Task GetMods()
        {
            if (_game == null) return;
            if (GameRunning()) { Show("Close the game first."); return; }
            Busy(true);
            string said = await InstallAuthorMods();
            // The Floating Pot waits for Fusion+, so it follows here (not when a mod update is waiting: that keeps versions matched).
            string mods = GameInstall.ModsDir(_game), dll = Path.Combine(mods, Mod.Dll);
            if (File.Exists(dll) && !GameRunning() && await Task.Run(() => ModIsCurrent(dll))) said += await AddPot(_game);
            string checkedFiles = "";
            try { checkedFiles = await VerifyGame(); } catch (Exception) { }
            Busy(false);
            Show(said + (checkedFiles.Length > 0 ? "\n" + checkedFiles : ""));
        }

        // The game and its loader come straight from their authors too, each pinned by its SHA-256 (so a changed or replaced
        // file is refused). Nothing of the game is hosted by this project.
        const string GameUrl = "https://github.com/Tproplay/Pvz-Fusion-Translation-Lite/releases/download/v4.2/PvZ-Fusion-4.2-English-PC.zip";
        const string GameSha = "2191F7E652B25F932C4B3491A1A111679FB2C7C4DDB2740ACED0D276D98780DF";   // the author's re-upload of 2026-12-14 (the first one is gone)
        const string LoaderUrl = "https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip";
        const string LoaderSha = "5B2B2F3D1CD42B59EC886C5BDC2663EDAE87A0097A4F4A8F58C0965A99DDA416";

        static string Sha256OfFile(string path)
        {
            using var s = File.OpenRead(path);
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(s));
        }

        /// <summary>One pinned download, unpacked into the game folder. Null when done, else what to tell the player.</summary>
        /// <summary>One pinned download, unpacked into the game folder. The download waits in <paramref name="stage"/> (the
        /// player's chosen folder): a cut-off download stays there and the next try continues it. Null when done.</summary>
        async Task<string?> TakePinned(string what, string url, string sha, string into, string stage)
        {
            string temp = PartialFile(stage, url);
            bool keep = false;
            try
            {
                try { await DownloadFile(url, temp, s => _status.Text = "Downloading " + what + "... " + s); }
                catch (Exception ex) { keep = true; return "Could not download " + what + ": " + Downloader.Explain(ex) + ". Press \"Download the game\" again and choose the same folder to continue."; }
                _status.Text = "Checking " + what + "...";
                if (!string.Equals(await Task.Run(() => Sha256OfFile(temp)), sha, StringComparison.OrdinalIgnoreCase))
                    return "The download of " + what + " is not the file this launcher expects, so nothing was installed.";
                var progress = new Progress<int>(p => _status.Text = $"Unpacking {what}... {p}%");
                return await Task.Run(() => GameInstall.ExtractSafe(temp, into, p => ((IProgress<int>)progress).Report(p)));
            }
            catch (Exception ex) { return "Could not download " + what + ": " + Downloader.Explain(ex); }
            finally { if (!keep) DeletePartial(temp); }
        }

        /// <summary>A folder that holds nothing but this launcher's own unfinished downloads (a try to continue).</summary>
        /// A launcher closed in the middle also leaves the "Game Files" it had begun to fill; with one of its downloads beside
        /// it, that folder is this launcher's own and is emptied before the next try.
        static bool OnlyPartials(string folder)
        {
            var entries = Directory.EnumerateFileSystemEntries(folder).ToList();
            bool ours(string e) => Path.GetFileName(e).StartsWith(".fusionmp-", StringComparison.Ordinal) && File.Exists(e);
            return entries.All(e => ours(e) || (Directory.Exists(e) && Path.GetFileName(e) == "Game Files" && entries.Any(ours)));
        }

        async Task Download()
        {
            using var folder = new FolderBrowserDialog { Description = "Choose a new or empty folder for the game (about " + InstallSizeText + ")", UseDescriptionForTitle = true };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.SelectedPath));
            if (Path.GetDirectoryName(target) == null) { Show("Choose a folder, not a whole drive."); return; }
            // An earlier cut-off download in that folder is continued, not refused.
            if (Directory.Exists(target) && !OnlyPartials(target)) { Show("That folder already has files in it. Choose a new or empty folder."); return; }
            try
            {
                // The downloads wait in the same folder, so this one drive holds everything (the game's zip, then the game).
                if (new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < 3L * 1024 * 1024 * 1024) { Show("Not enough free disk space on that drive (about 3 GB are needed)."); return; }
            }
            catch (Exception) { }
            // Before anything is downloaded: can this folder be written to at all?
            string? notWritable = GameInstall.CheckWritable(target);
            if (notWritable != null) { Show(notWritable); return; }
            string gameDir = Path.Combine(target, "Game Files");
            Busy(true);
            string? error = null;
            try
            {
                // Left over by this launcher when it was closed in the middle (OnlyPartials allowed it): start it clean.
                if (Directory.Exists(gameDir)) Directory.Delete(gameDir, true);
                Directory.CreateDirectory(gameDir);
                error = await TakePinned("the game (English 4.2 by Tproplay)", GameUrl, GameSha, gameDir, target)
                    ?? await TakePinned("MelonLoader", LoaderUrl, LoaderSha, gameDir, target);
                if (error == null && !File.Exists(Path.Combine(gameDir, "PlantsVsZombiesRH.exe"))) error = "The download is not the game this launcher expects.";
                if (error == null) File.WriteAllText(Path.Combine(gameDir, "FusionMP-4.2.txt"), "The 4.2 co-op game (the 4.2 launcher looks for this file).");
            }
            catch (UnauthorizedAccessException) { error = GameInstall.NotWritable; }
            catch (Exception ex) { error = "Could not install the game: " + ex.Message; }
            // A failed install leaves the player's folder as it was: only what this launcher put there is removed.
            if (error != null) { try { if (Directory.Exists(gameDir)) Directory.Delete(gameDir, true); } catch (Exception) { } }
            Busy(false);
            if (error != null) { Show(error); return; }
            if (Find42(target) == null) { Show("The download is not the 4.2 game."); return; }
            Use(target);
            Busy(true);
            string mods = await InstallAuthorMods();
            Busy(false);
            await CheckForUpdates();   // also puts our mod in
            Show(mods + "\n" + _status.Text + "\nThe first start takes a few minutes: the game builds some files itself.");
        }

        /// <summary>The Floating Pot comes with the game (owner 2026-12-09): the owner's signed file goes in with downloads,
        /// updates and "Get Fusion+", because co-op needs everyone on the same mods. Returns what to add to the status.</summary>
        async Task<string> AddPot(string root)
        {
            if (!File.Exists(Path.Combine(GameInstall.ModsDir(root), Mod.Dll))) return "";
            _status.Text = "Checking the Floating Pot...";
            var pot = await Task.Run(() => AddOn.Install(GameInstall.ModsDir(root), FusionMP.Updater.PublicKey.Pem, Fetch));
            return pot switch
            {
                AddOnResult.Installed => " Floating Pot added.",
                AddOnResult.Refused => " The Floating Pot could not be trusted, so it was not changed.",
                AddOnResult.Unavailable => " Could not get the Floating Pot.",
                _ => "",   // already there, or waiting for Fusion+
            };
        }

        async Task CheckForUpdates()
        {
            // The launcher itself first (also when there is no game yet), by hand, so a failed check at start can be tried again.
            Busy(true);
            bool replaced = await UpdateLauncher(manual: true);
            Busy(false);
            if (replaced) return;
            if (_game == null) { Show(_launcherNote + "\nThere is no game yet: download it or install it from a zip."); return; }
            if (GameRunning()) { Show("Close the game first."); return; }
            Busy(true);
            _status.Text = "Checking for updates...";
            string root = _game, log = "";
            string result;
            UpdateResult? mod = null;
            try
            {
                using (var s = typeof(LauncherForm).Assembly.GetManifestResourceStream("FusionMP.Updater.dll")!)
                {
                    var plugin = new MemoryStream();
                    s.CopyTo(plugin);
                    GameInstall.AddUpdater(root, plugin.ToArray());
                }
                var r = await Task.Run(() => Mod.Run(GameInstall.ModsDir(root), FusionMP.Updater.PublicKey.Pem, Fetch,
                    _ => (bool)Invoke(new Func<bool>(() => MessageBox.Show(this, "A new version is ready. Update now?\nEveryone playing together needs the same version.",
                        "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes && !GameRunning())), line => log = line));   // started meanwhile: not now
                mod = r;
                result = r switch
                {
                    UpdateResult.UpToDate => "You have the newest version.",
                    UpdateResult.Updated => "Updated.",
                    UpdateResult.Declined => "Not updated.",
                    UpdateResult.Refused => "The update could not be trusted, so nothing changed.",
                    _ => "Could not check for updates. " + log,
                };
            }
            catch (Exception ex) { result = "Could not update: " + ex.Message; }
            if (mod is { } m && AddOn.MayAdd(m, GameRunning())) result += await AddPot(root);
            _status.Text = result;
            string checkedFiles = await VerifyGame();
            Busy(false);
            Show(checkedFiles.Length == 0 ? result : result + "\n" + checkedFiles);
        }

        static bool ModIsCurrent(string dll)
        {
            try { var m = UpdateManifest.Read(Fetch(Mod.Manifest), FusionMP.Updater.PublicKey.Pem); return m != null && m.Build <= Mod.BuildOf(dll); }
            catch (Exception) { return false; }
        }

        /// <summary>A file of the update release (called on worker threads). The small signed lists get 20 s in all; the mod
        /// and the Floating Pot get 10 minutes while they keep arriving (whole-download caps of 90 s and 8 s failed on slow
        /// connections, 2026-12-18), with cut connections tried again.</summary>
        static byte[] Fetch(string name)
        {
            // As the updater plugin: a test may point elsewhere, and whatever answers must carry the owner's signature.
            string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
            bool small = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            return Task.Run(() => new Downloader().ToBytes(from + name, small ? GameManifest.MaxBytes : 32 * 1024 * 1024, TimeSpan.FromSeconds(small ? 20 : 600))).GetAwaiter().GetResult();
        }

        /// <summary>What a download takes on the disk once installed (the game, its loader, Fusion+ and the files the game makes on its first start).</summary>
        const string InstallSizeText = "1.5 GB";

        /// <summary>The game itself, with the loader's console (4.2: hiding it breaks Fusion+'s card button). (The start script's ModUpdateUtil did not start it on
        /// the owner's PC, 2026-12-05; the game's exe did.)</summary>
        async void Play()
        {
            if (_game == null) return;
            try   // async void: anything thrown here would close the launcher
            {
                if (GameRunning()) { Show("The game is already running."); return; }
                if (_check is { Safe: false } && MessageBox.Show(this, "Some game files are not the originals (see the last warning). Play anyway?", "Game files",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                string exe = Path.Combine(_game, "Game Files", "PlantsVsZombiesRH.exe");
                // The loader's console is hidden from the mod version that can cope with that: a stray click that selects text in
                // the visible console freezes the whole game (found 2026-12-05). An older mod would lose Fusion+'s card button.
                string dll = Path.Combine(GameInstall.ModsDir(_game), Mod.Dll);
                bool hide = File.Exists(dll) && Mod.BuildOf(dll) >= HideConsoleFromBuild;
                Process.Start(new ProcessStartInfo(exe, hide ? "--melonloader.hideconsole" : "") { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
                Show("Starting the game...");
                // The game takes a while to appear: no second start and no update on top of it.
                _play.Enabled = _update.Enabled = _install.Enabled = _download.Enabled = _mods.Enabled = _choose.Enabled = false;
                await Task.Delay(TimeSpan.FromSeconds(25));
                _install.Enabled = _download.Enabled = _mods.Enabled = _choose.Enabled = true;
                Show("");
            }
            catch (Exception ex) { Show("Could not start the game: " + ex.Message); }
        }
    }
}
