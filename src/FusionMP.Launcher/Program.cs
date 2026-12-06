using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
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
            Application.Run(new LauncherForm(args));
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
        static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FusionMP-Launcher-42", "folder.txt");

        readonly Label _folder = new Label { AutoSize = false, Height = 40, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter };
        readonly Label _status = new Label { AutoSize = false, Height = 60, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter };
        readonly Button _play = Big("Play"), _update = Big("Check for updates"), _install = Big("Install game from a zip"), _download = Big("Download the game"), _mods = Big("Get Fusion+ (from its authors)"), _choose = Big("I already have it...");
        string? _game;

        /// <summary>This launcher serves 4.2 only: its zip carries this file. An older game must not get 4.2's mod.</summary>
        static string? Find42(string? folder)
        {
            var root = GameInstall.Find(folder);
            return root != null && File.Exists(Path.Combine(root, "Game Files", "FusionMP-4.2.txt")) ? root : null;
        }
        bool _busy;
        GameCheck? _check;   // the last look at the game files; null: not looked, or the list could not be read

        /// <summary>Compares the game folder with the owner's signed list of the original files. Says what it found.</summary>
        async Task<string> VerifyGame()
        {
            if (_game == null) return "";
            string root = Path.Combine(_game, "Game Files");
            _check = null;
            GameManifest? list;
            try { list = GameManifest.Read(await Task.Run(() => Fetch(GameManifest.FileName)), FusionMP.Updater.PublicKey.Pem); }
            catch (Exception) { return "Could not check the game files (no connection)."; }
            if (list == null) return "Could not check the game files (the list could not be trusted).";
            var progress = new Progress<(int, int)>(p => _status.Text = $"Checking the game files... {p.Item1 * 100 / Math.Max(1, p.Item2)}%");
            var found = await Task.Run(() => list.Check(root, (done, all) => ((IProgress<(int, int)>)progress).Report((done, all))));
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

        static Button Big(string text) => new Button { Text = text, Height = 44, Dock = DockStyle.Top };

        public LauncherForm(string[] args)
        {
            Text = "PvZ Fusion 4.2 Co-op";
            ClientSize = new Size(420, 400);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Padding = new Padding(24, 8, 24, 8);
            Font = new Font("Segoe UI", 10f);
            // Docked from the top: added last, shown first.
            Controls.AddRange(new Control[] { _status, _choose, _install, _download, _mods, _update, _play, _folder });
            _play.Click += (_, _) => Play();
            _update.Click += async (_, _) => await CheckForUpdates();
            _install.Click += async (_, _) => await Install();
            _download.Click += async (_, _) => await Download();
            _mods.Click += async (_, _) => await GetMods();
            _choose.Click += (_, _) => Choose();
            // Closing in the middle of an install would leave gigabytes half unpacked.
            FormClosing += (_, e) => { if (_busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; _status.Text = "Please wait until this finishes."; } };
            // The launcher next to (or inside) a game folder needs no setting up.
            _game = Find42(args.Length > 0 ? args[0] : null) ?? Find42(Saved()) ?? Find42(AppContext.BaseDirectory);
            Show("");
            // A look at the game files when the launcher opens (quietly: nothing blocks).
            Shown += async (_, _) =>
            {
                if (_game == null || _busy) return;
                Busy(true);
                string said;
                try { said = await VerifyGame(); } catch (Exception ex) { said = "Could not check the game files: " + ex.Message; }
                Busy(false);
                Show(said);
            };
        }

        static string? Saved()
        {
            try { return File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : null; }
            catch (Exception) { return null; }
        }

        void Use(string root)
        {
            _game = root;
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
            _play.Enabled = _update.Enabled = _mods.Enabled = _game != null;
        }

        void Busy(bool busy)
        {
            _busy = busy;
            UseWaitCursor = busy;
            foreach (Control c in Controls) if (c is Button) c.Enabled = !busy;
            if (!busy) _play.Enabled = _update.Enabled = _mods.Enabled = _game != null;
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
            string? error = await Task.Run(() => GameInstall.Install(file, target, p => ((IProgress<int>)progress).Report(p)));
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

        static async Task DownloadFile(string url, string path, Action<string> say)
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FusionMP-Launcher");
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0, got = 0, shown = -1;
            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
            var buffer = new byte[1 << 16]; int n;
            while ((n = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                await output.WriteAsync(buffer, 0, n);
                got += n;
                if (got >> 20 != shown) { shown = got >> 20; say(total > 0 ? $"{got * 100 / total}% ({shown} of {total >> 20} MB)" : $"{shown} MB"); }
            }
            if (total > 0 && got != total) throw new IOException("the download was cut short");
        }

        /// <summary>Puts one file of an author's zip into Mods, if it is exactly the file the signed list expects.</summary>
        async Task<string?> TakeFromAuthor(string name, string url, string entry, GameManifest list, string root)
        {
            string key = "Mods/" + name;
            string dest = Path.Combine(root, "Game Files", "Mods", name);
            if (!list.Files.TryGetValue(key, out var want)) return "The signed list does not name " + name + ".";
            if (File.Exists(dest) && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dest))) == want) return null;
            string temp = Path.Combine(Path.GetTempPath(), "fusionmp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                await DownloadFile(url, temp + ".zip", s => _status.Text = "Downloading " + name + " from its authors... " + s);
                using var zip = System.IO.Compression.ZipFile.OpenRead(temp + ".zip");
                var e = zip.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(entry, StringComparison.OrdinalIgnoreCase));
                if (e == null) return name + " was not in the authors' download.";
                System.IO.Compression.ZipFileExtensions.ExtractToFile(e, temp + ".file", true);
                zip.Dispose();
                if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(temp + ".file"))) != want)
                    return name + " from the authors is not the version this game was made for, so it was not installed.";
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(temp + ".file", dest, true);
                return null;
            }
            catch (Exception ex) { return "Could not get " + name + ": " + ex.Message; }
            finally { foreach (var f in new[] { temp + ".zip", temp + ".file" }) { try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { } } }
        }

        /// <summary>Installs Fusion+ and CustomizeLib from their authors (skipped when already right). Says what happened.</summary>
        async Task<string> InstallAuthorMods()
        {
            if (_game == null) return "";
            GameManifest? list;
            try { list = GameManifest.Read(await Task.Run(() => Fetch(GameManifest.FileName)), FusionMP.Updater.PublicKey.Pem); }
            catch (Exception) { return "Could not get Fusion+: no connection."; }
            if (list == null) return "Could not get Fusion+: the signed list could not be trusted.";
            string? error = await TakeFromAuthor("CustomizeLib.MelonLoader.dll", CustomizeLibZip, "CustomizeLib.MelonLoader.dll", list, _game)
                ?? await TakeFromAuthor("PvZFusionPlus.dll", FusionPlusZip, "Mods/PvZFusionPlus.dll", list, _game);
            return error ?? "Fusion+ is installed (downloaded from its authors).";
        }

        async Task GetMods()
        {
            if (_game == null) return;
            if (GameRunning()) { Show("Close the game first."); return; }
            Busy(true);
            string said = await InstallAuthorMods();
            string checkedFiles = "";
            try { checkedFiles = await VerifyGame(); } catch (Exception) { }
            Busy(false);
            Show(said + (checkedFiles.Length > 0 ? "\n" + checkedFiles : ""));
        }

        /// <summary>The game zip of this release: the same zip the owner hands out, downloaded over HTTPS, unpacked, and then
        /// checked against the signed list of the original files like any other copy.</summary>
        const string GameZip = "PvZ-Fusion-4.2-game.zip";

        async Task Download()
        {
            using var folder = new FolderBrowserDialog { Description = "Choose a new or empty folder for the game (about 1 GB, plus 1 GB while it unpacks)", UseDescriptionForTitle = true };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            string target = folder.SelectedPath, temp = Path.Combine(Path.GetTempPath(), "fusionmp-game-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
            try
            {
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!).AvailableFreeSpace < 3L * 1024 * 1024 * 1024
                    || new DriveInfo(Path.GetPathRoot(temp)!).AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
                { Show("Not enough free disk space (about 3 GB are needed)."); return; }
            }
            catch (Exception) { }
            Busy(true);
            string? error = null;
            try
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("FusionMP-Launcher");
                string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
                using var response = await http.GetAsync(from + GameZip, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0, got = 0;
                await using (var input = await response.Content.ReadAsStreamAsync())
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buffer = new byte[1 << 16]; int n; long shown = -1;
                    while ((n = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await output.WriteAsync(buffer, 0, n);
                        got += n;
                        long mb = got >> 20;
                        if (mb != shown) { shown = mb; _status.Text = total > 0 ? $"Downloading... {got * 100 / total}% ({mb} of {total >> 20} MB)" : $"Downloading... {mb} MB"; }
                    }
                }
                if (total > 0 && got != total) error = "The download was cut short. Please try again.";
                else
                {
                    var progress = new Progress<int>(p => _status.Text = $"Installing... {p}%");
                    error = await Task.Run(() => GameInstall.Install(temp, target, p => ((IProgress<int>)progress).Report(p)));
                }
            }
            catch (Exception ex) { error = "Could not download the game: " + ex.Message; }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }
            Busy(false);
            if (error != null) { Show(error); return; }
            if (Find42(target) == null) { Show("The download is not the 4.2 game."); return; }
            Use(Path.GetFullPath(target));
            Busy(true);
            string mods = await InstallAuthorMods();
            Busy(false);
            await CheckForUpdates();
            Show(mods + "\n" + _status.Text);
        }

        async Task CheckForUpdates()
        {
            if (_game == null) return;
            if (GameRunning()) { Show("Close the game first."); return; }
            Busy(true);
            _status.Text = "Checking for updates...";
            string root = _game, log = "";
            string result;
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
            _status.Text = result;
            string checkedFiles = await VerifyGame();
            Busy(false);
            Show(checkedFiles.Length == 0 ? result : result + "\n" + checkedFiles);
        }

        static byte[] Fetch(string name)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(name == Mod.Dll ? 90 : 8), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FusionMP-Launcher");
            // As the updater plugin: a test may point elsewhere, and whatever answers must carry the owner's signature.
            string from = Environment.GetEnvironmentVariable("FUSIONMP_UPDATE_URL") ?? Releases;
            return http.GetByteArrayAsync(from + name).GetAwaiter().GetResult();
        }

        /// <summary>The game itself, with the loader's console (4.2: hiding it breaks Fusion+'s card button). (The start script's ModUpdateUtil did not start it on
        /// the owner's PC, 2026-12-05; the game's exe did.)</summary>
        async void Play()
        {
            if (_game == null) return;
            if (GameRunning()) { Show("The game is already running."); return; }
            if (_check is { Safe: false } && MessageBox.Show(this, "Some game files are not the originals (see the last warning). Play anyway?", "Game files",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                string exe = Path.Combine(_game, "Game Files", "PlantsVsZombiesRH.exe");
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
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
