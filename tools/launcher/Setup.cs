// A release folder on any PC: the disc image found wherever it is (and remembered for every copy of the launcher on this
// PC, so a new version unpacked elsewhere finds it at once), the Korean patch installed from its ZIP or switched off,
// and new releases on GitHub (how to update: unpack the new ZIP over the folder; it carries no user files).
//   YKTK3 Launcher.exe --diagnose <report.txt>      what the launcher finds (version, disc, Korean patch, updates)
//   YKTK3 Launcher.exe --install-korean <zip>        unpacks a Korean patch ZIP next to the game
//   YKTK3 Launcher.exe --update <report.txt>         downloads the newest release and swaps it in (ReleaseUpdater)
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Yktk3Launcher
{
    // %LOCALAPPDATA%\YKTK3: shared by every copy of the launcher on this PC.
    public static class SharedRecord
    {
        static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YKTK3"); }
        }

        public static string Read(string name)
        {
            try
            {
                string path = Path.Combine(Dir, name);
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Write(string name, string value)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(Path.Combine(Dir, name), value, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    public static class DiscSearch
    {
        // The disc image another copy of the launcher found or was given.
        public static string Remembered()
        {
            string path = SharedRecord.Read("disc.txt");
            return !string.IsNullOrEmpty(path) && File.Exists(path) && Disc.HasGame(path) ? path : null;
        }

        public static void Remember(string path)
        {
            if (!string.IsNullOrEmpty(path) && path != SharedRecord.Read("disc.txt"))
                SharedRecord.Write("disc.txt", path);
        }

        static readonly string[] Skip = { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin",
                                          "System Volume Information", "AppData", "Recovery", "PerfLogs", "MSOCache",
                                          "node_modules", "$WinREAgent", "OneDriveTemp" };

        // Wider than Disc.Find (the "game" folders): the record above, then the desktop, downloads and documents, then
        // every fixed drive, each two folders deep. The first image with the game, or null. progress: the folder looked at.
        public static string Search(Action<string> progress)
        {
            string found = Remembered();
            if (found != null)
                return found;
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                        roots.Add(drive.RootDirectory.FullName);
                }
                catch (Exception)
                {
                }
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                string hit = Walk(root, 2, seen, progress);
                if (hit != null)
                    return hit;
            }
            return null;
        }

        static string Walk(string dir, int depth, HashSet<string> seen, Action<string> progress)
        {
            if (string.IsNullOrEmpty(dir) || !seen.Add(dir.TrimEnd('\\')))
                return null;
            if (progress != null)
                progress(dir);
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*.iso"))
                    if (string.Equals(Path.GetExtension(file), ".iso", StringComparison.OrdinalIgnoreCase) && Disc.HasGame(file))
                        return file;
                if (depth == 0)
                    return null;
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (name.StartsWith(".") || Skip.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if ((File.GetAttributes(sub) & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                        continue;
                    string hit = Walk(sub, depth - 1, seen, progress);
                    if (hit != null)
                        return hit;
                }
            }
            catch (Exception)
            {
            }
            return null;
        }
    }

    // The Korean patch: a "korean" folder next to yktk3.exe (the game reads it by itself); "korean.off" keeps it switched off.
    public static class KoreanPatch
    {
        public static string Folder(Launcher launcher) { return Path.Combine(launcher.Dir, "korean"); }
        public static string OffFolder(Launcher launcher) { return Path.Combine(launcher.Dir, "korean.off"); }

        static bool Has(string folder)
        {
            return File.Exists(Path.Combine(folder, "RAM_PATCH.TXT")) || Directory.Exists(Path.Combine(folder, "DATA.CVM"));
        }

        public static bool On(Launcher launcher) { return Has(Folder(launcher)); }
        public static bool Off(Launcher launcher) { return !On(launcher) && Has(OffFolder(launcher)); }

        // VERSION.txt of the installed patch (patches before 2026.11.16 have none).
        public static string Version(Launcher launcher)
        {
            string path = Path.Combine(On(launcher) ? Folder(launcher) : OffFolder(launcher), "VERSION.txt");
            try
            {
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // A downloaded YKTK3-Korean-<version>.zip next to the launcher, one folder above, in Downloads or on the desktop:
        // the newest.
        public static string FindZip(Launcher launcher)
        {
            var places = new[]
            {
                launcher.Dir, Path.GetDirectoryName(launcher.Dir),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            string best = null;
            foreach (string place in places)
            {
                try
                {
                    if (string.IsNullOrEmpty(place) || !Directory.Exists(place))
                        continue;
                    foreach (string file in Directory.GetFiles(place, "YKTK3-Korean-*.zip"))
                        if (best == null || string.CompareOrdinal(Path.GetFileName(file), Path.GetFileName(best)) > 0)
                            best = file;
                }
                catch (Exception)
                {
                }
            }
            return best;
        }

        public static string ZipVersion(string zip)
        {
            string name = Path.GetFileNameWithoutExtension(zip);
            return name.StartsWith("YKTK3-Korean-", StringComparison.OrdinalIgnoreCase) ? name.Substring(13) : null;
        }

        // Unpacks the ZIP's korean folder next to the game in place of the old one (switched on or off). Textures the
        // player collected (korean\textures\dumps) move to the new folder.
        public static void Install(Launcher launcher, string zip)
        {
            string staging = Path.Combine(launcher.Dir, "korean.new");
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            int count = 0;
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (!name.StartsWith("korean/", StringComparison.OrdinalIgnoreCase) || name.EndsWith("/"))
                        continue;
                    string relative = name.Substring("korean/".Length);
                    if (relative.Split('/').Any(part => part == ".." || part.Contains(":")))
                        continue;
                    string target = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, true);
                    count++;
                }
            }
            if (count == 0 || !Has(staging))
            {
                Directory.Delete(staging, true);
                throw new InvalidDataException("이 ZIP에는 한글 패치(korean 폴더)가 없습니다: " + Path.GetFileName(zip));
            }
            string version = ZipVersion(zip);
            if (version != null && !File.Exists(Path.Combine(staging, "VERSION.txt")))
                File.WriteAllText(Path.Combine(staging, "VERSION.txt"), version);
            foreach (string old in new[] { Folder(launcher), OffFolder(launcher) })
            {
                if (!Directory.Exists(old))
                    continue;
                string dumps = Path.Combine(old, "textures", "dumps");
                string keep = Path.Combine(staging, "textures", "dumps");
                if (Directory.Exists(dumps) && !Directory.Exists(keep))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(keep));
                    Directory.Move(dumps, keep);
                }
                Directory.Delete(old, true);
            }
            Directory.Move(staging, Folder(launcher));
        }

        // Korean on (korean) or off (korean.off: the game plays in Japanese).
        public static void Switch(Launcher launcher, bool on)
        {
            if (on && Off(launcher))
                Directory.Move(OffFolder(launcher), Folder(launcher));
            else if (!on && On(launcher))
            {
                if (Directory.Exists(OffFolder(launcher)))
                    Directory.Delete(OffFolder(launcher), true);
                Directory.Move(Folder(launcher), OffFolder(launcher));
            }
        }
    }

    // Optional token for GitHub API (public repo needs none by default; UseGhCli defaults to "0").
    // Sources in order: DPAPI-protected TokenProtected in launcher.ini, or gh auth token (when UseGhCli == "1").
    // A real token is sent ONLY to https://api.github.com. Loopback receives YKTK3_LAUNCHER_TEST_TOKEN when set.
    public static class UpdateAuth
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Yktk3Launcher.token.v1");
        static string ghToken;
        static bool ghAsked;

        public static bool HasSaved(Launcher launcher)
        {
            return launcher.State("TokenProtected", "").Length > 0;
        }

        public static void Save(Launcher launcher, string token)
        {
            string trimmed = (token ?? "").Trim();
            if (trimmed.Length == 0)
            {
                Clear(launcher);
                return;
            }
            byte[] sealedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(trimmed), Entropy, DataProtectionScope.CurrentUser);
            launcher.SetState("TokenProtected", Convert.ToBase64String(sealedBytes));
        }

        public static void Clear(Launcher launcher)
        {
            launcher.SetState("TokenProtected", "");
        }

        static string Saved(Launcher launcher)
        {
            try
            {
                string text = launcher.State("TokenProtected", "");
                if (text.Length == 0)
                    return null;
                string token = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Entropy, DataProtectionScope.CurrentUser));
                return token.Length > 0 ? token : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string GhPath()
        {
            try
            {
                foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    if (dir.Trim().Length == 0)
                        continue;
                    string path = Path.Combine(dir.Trim().Trim('"'), "gh.exe");
                    if (File.Exists(path))
                        return path;
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        static string FromGh()
        {
            if (ghAsked)
                return ghToken;
            ghAsked = true;
            try
            {
                string gh = GhPath();
                if (gh == null)
                    return null;
                var info = new ProcessStartInfo(gh, "auth token --hostname github.com")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(info))
                {
                    string text = p.StandardOutput.ReadToEnd().Trim();
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    if (p.ExitCode == 0 && text.Length > 0 && !text.Contains(" "))
                        ghToken = text;
                }
            }
            catch (Exception)
            {
            }
            return ghToken;
        }

        public static string For(Launcher launcher, string address)
        {
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.IsFile)
                return null;
            if (uri.IsLoopback)
            {
                string test = Environment.GetEnvironmentVariable("YKTK3_LAUNCHER_TEST_TOKEN");
                return string.IsNullOrEmpty(test) ? null : test;
            }
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
                return null;
            string saved = Saved(launcher);
            if (saved != null)
                return saved;
            return launcher.State("UseGhCli", "0") == "1" ? FromGh() : null;
        }

        public static string Describe(Launcher launcher)
        {
            if (Saved(launcher) != null)
                return "저장된 토큰 사용 (DPAPI)";
            if (launcher.State("UseGhCli", "0") == "1")
                return FromGh() != null ? "이 PC의 GitHub CLI 로그인 사용" : "GitHub CLI 로그인을 쓰도록 했지만 gh가 토큰을 주지 않음";
            return "토큰 없음 (공개 저장소 기본)";
        }
    }

    public class ReleaseUpdate
    {
        public string Local, Latest, Page, Error;
        public ReleaseAsset Program, Korean;
        public bool Skipped;
        public bool Newer { get { return Error == null && !Skipped && Latest != null && Local != null && string.CompareOrdinal(Latest, Local) > 0; } }
    }

    public class ReleaseAsset
    {
        public string Name, Url, AssetUrl, Sha256;
        public long Size;
    }

    // Releases are tagged yktk3-<yyyy.mm.dd>; a release folder has VERSION.txt with that date (a build folder has none).
    public static class Releases
    {
        public static string Version(string dir)
        {
            string path = Path.Combine(dir, "VERSION.txt");
            try
            {
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string Page { get { return "https://github.com/" + Updater.Repository + "/releases"; } }

        public static string Feed(Launcher launcher)
        {
            string custom = launcher.State("UpdateFeed", "");
            return custom.Length > 0 ? custom : "https://api.github.com/repos/" + Updater.Repository + "/releases?per_page=30";
        }

        static int StatusCode(WebException error)
        {
            var response = error.Response as HttpWebResponse;
            return response == null ? 0 : (int)response.StatusCode;
        }

        public static ReleaseUpdate Check(string dir)
        {
            return Check(new Launcher(dir));
        }

        public static ReleaseUpdate Check(Launcher launcher)
        {
            var info = new ReleaseUpdate { Local = Version(launcher.Dir) };
            try
            {
                string feed = Feed(launcher);
                string token = UpdateAuth.For(launcher, feed);
                string text;
                try
                {
                    text = Updater.Get(feed, token);
                }
                catch (WebException error)
                {
                    int status = StatusCode(error);
                    if (status == 401)
                        throw new InvalidOperationException("GitHub 토큰이 거부되었습니다 (만료되었거나 잘못된 토큰입니다).");
                    if (status == 403)
                        throw new InvalidOperationException("GitHub이 요청을 거절했습니다 (요청 횟수 한도이거나 권한 부족).");
                    if (status == 404)
                    {
                        string repoUrl = null;
                        if (feed.EndsWith("/releases?per_page=30", StringComparison.OrdinalIgnoreCase))
                            repoUrl = feed.Substring(0, feed.Length - "/releases?per_page=30".Length);
                        else if (feed.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
                            repoUrl = feed.Substring(0, feed.Length - "/releases/latest".Length);
                        else if (feed.EndsWith("/releases", StringComparison.OrdinalIgnoreCase))
                            repoUrl = feed.Substring(0, feed.Length - "/releases".Length);
                        bool visible = false;
                        if (repoUrl != null)
                        {
                            try
                            {
                                Updater.Get(repoUrl, token);
                                visible = true;
                            }
                            catch (WebException)
                            {
                            }
                        }
                        if (visible)
                            throw new InvalidOperationException("저장소는 보이지만 아직 릴리스가 없습니다.");
                        throw new InvalidOperationException(token == null
                            ? "저장소를 찾지 못했습니다 (404). 비공개 저장소라면 GitHub CLI 로그인 또는 도구 탭의 토큰 설정이 필요합니다."
                            : "이 토큰으로는 저장소를 볼 수 없습니다 (404, 저장소 읽기 권한 확인 필요).");
                    }
                    throw;
                }
                var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                object parsed = serializer.DeserializeObject(text);
                var list = new List<Dictionary<string, object>>();
                if (parsed is object[])
                    foreach (object item in (object[])parsed)
                        if (item is Dictionary<string, object>)
                            list.Add((Dictionary<string, object>)item);
                if (parsed is ArrayList)
                    foreach (object item in (ArrayList)parsed)
                        if (item is Dictionary<string, object>)
                            list.Add((Dictionary<string, object>)item);
                if (parsed is Dictionary<string, object>)
                    list.Add((Dictionary<string, object>)parsed);
                foreach (Dictionary<string, object> release in list)
                {
                    string tag = release.ContainsKey("tag_name") ? release["tag_name"] as string : null;
                    bool skip = (release.ContainsKey("draft") && release["draft"] is bool && (bool)release["draft"]) ||
                                (release.ContainsKey("prerelease") && release["prerelease"] is bool && (bool)release["prerelease"]);
                    if (tag == null || !tag.StartsWith("yktk3-") || skip)
                        continue;
                    string version = tag.Substring("yktk3-".Length);
                    if (info.Latest == null || string.CompareOrdinal(version, info.Latest) > 0)
                    {
                        info.Latest = version;
                        info.Page = release.ContainsKey("html_url") ? release["html_url"] as string : null;
                        info.Program = Asset(release, "YKTK3-PC-");
                        info.Korean = Asset(release, "YKTK3-Korean-");
                    }
                }
                if (info.Latest == null)
                    info.Error = "GitHub에 릴리스가 없습니다";
                else
                {
                    string skipVersion = launcher.State("SkipUpdate", "");
                    if (!string.IsNullOrEmpty(skipVersion) && skipVersion == info.Latest && info.Local != null && string.CompareOrdinal(info.Latest, info.Local) > 0)
                        info.Skipped = true;
                }
            }
            catch (Exception error)
            {
                info.Error = error.Message;
            }
            return info;
        }

        static ReleaseAsset Asset(Dictionary<string, object> release, string prefix)
        {
            var assets = release.ContainsKey("assets") ? release["assets"] as IEnumerable : null;
            if (assets == null)
                return null;
            foreach (object item in assets)
            {
                var asset = item as Dictionary<string, object>;
                string name = asset != null && asset.ContainsKey("name") ? asset["name"] as string : null;
                if (name == null || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;
                string digest = asset.ContainsKey("digest") ? asset["digest"] as string : null;
                return new ReleaseAsset
                {
                    Name = name,
                    Url = asset.ContainsKey("browser_download_url") ? asset["browser_download_url"] as string : null,
                    AssetUrl = asset.ContainsKey("url") ? asset["url"] as string : null,
                    Size = asset.ContainsKey("size") && asset["size"] != null ? Convert.ToInt64(asset["size"]) : 0,
                    Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7).ToLowerInvariant() : null
                };
            }
            return null;
        }

        public static string HowToUpdate(Launcher launcher, ReleaseUpdate info)
        {
            string version = info != null && info.Latest != null ? info.Latest : "<새 버전>";
            return "홈의 '지금 업데이트'를 누르면 런처가 아래 일을 대신합니다(한글 패치를 쓰고 있으면 그것도 바꿈). 직접 하려면:\n" +
                   "1. 다운로드 페이지에서 YKTK3-PC-" + version + ".zip 을 받습니다. 한국어로 하면 YKTK3-Korean-" + version + ".zip 도 받습니다.\n" +
                   "2. 게임과 런처를 끄고, 받은 ZIP 안의 YKTK3-PC-" + version + " 폴더 내용을 지금 폴더에 그대로 덮어씁니다:\n   " + launcher.Dir + "\n" +
                   "   세이브(memcards), 빠른 저장(states), 설정(config.ini, controls.ini), 세이브별 치트 설정은 ZIP에 없어서 그대로 남습니다.\n" +
                   "3. 런처를 다시 열고, 홈의 '한글 패치'에서 받아 둔 한글 패치 ZIP을 설치합니다(옛 한글 패치를 바꿔 줍니다).\n" +
                   "다른 폴더에 새로 풀어도 됩니다: 디스크 이미지는 이 PC의 기록으로 바로 찾고, 세이브는 memcards 폴더를 옮기면 됩니다.";
        }
    }

    public class UpdateResult
    {
        public string Version; // null: this folder already has the newest release
        public string Note = "";
    }

    // GT6-grade updater for release folders:
    // - update\download: active download/unpack staging (deleted on startup if broken)
    // - update\ready: verified new version waiting to be applied (ready.txt = "<version>\t<page>")
    // - update\backup: replaced files + added.txt + from.txt (for one-click/auto rollback)
    // - After swapping YKTK3 Launcher.exe, runs --selftest (30s timeout). On failure, auto-rolls back and records SkipUpdate.
    public static class ReleaseUpdater
    {
        const string Leftovers = "update.old.txt";
        const string OldLauncherName = "YKTK3 Launcher.old.exe";
        const string LauncherExeName = "YKTK3 Launcher.exe";

        static readonly string[] UserFiles = {
            "config.ini", "controls.ini", "launcher.ini",
            "player_cheats.ini", "scout_cheats.ini", "staff_cheats.ini",
            "match_script.ini", "ichinen_cheats.ini", "ability_limits.ini",
            "ichinen_skills.bin", "stadium_cheats.ini",
            "ready.txt", OldLauncherName, Leftovers
        };
        static readonly string[] UserFolders = {
            "memcards", "states", "cheat_saves", "cheat_values",
            "logs", "game", "game_data", "korean", "korean.off", "korean.new",
            "update", "update.new"
        };

        static string DownloadDir(string dir) { return Path.Combine(dir, "update", "download"); }
        static string ReadyDir(string dir) { return Path.Combine(dir, "update", "ready"); }
        static string BackupDir(string dir) { return Path.Combine(dir, "update", "backup"); }
        static string LegacyStaging(string dir) { return Path.Combine(dir, "update.new"); }

        public static bool GameRunning(Launcher launcher)
        {
            if (launcher.Runner.Running)
                return true;
            string exe = Path.Combine(launcher.Dir, "yktk3.exe");
            foreach (Process process in Process.GetProcessesByName("yktk3"))
            {
                try
                {
                    if (string.Equals(process.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        public static bool AutoEnabled(Launcher launcher)
        {
            return launcher.State("AutoUpdate", "1") != "0" &&
                   Releases.Version(launcher.Dir) != null &&
                   Updater.RepoRoot(launcher.Dir) == null;
        }

        public static string[] Ready(Launcher launcher)
        {
            try
            {
                string marker = Path.Combine(ReadyDir(launcher.Dir), "ready.txt");
                if (!File.Exists(marker))
                    return null;
                string[] parts = File.ReadAllText(marker, Encoding.UTF8).Trim().Split('\t');
                return parts.Length >= 1 && parts[0].Length > 0 ? parts : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string Previous(Launcher launcher)
        {
            try
            {
                string marker = Path.Combine(BackupDir(launcher.Dir), "from.txt");
                if (!File.Exists(marker))
                    return null;
                string text = File.ReadAllText(marker, Encoding.UTF8).Split('\t')[0].Trim();
                return text.Length > 0 ? text : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        static void Log(Launcher launcher, string line)
        {
            try
            {
                Directory.CreateDirectory(launcher.LogsDir);
                File.AppendAllText(Path.Combine(launcher.LogsDir, "update.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + "\r\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static void DownloadInBackground(Launcher launcher, ReleaseUpdate info, Action<string> done)
        {
            string[] ready = Ready(launcher);
            if (ready != null && ready[0] == info.Latest)
            {
                if (done != null)
                    done(null);
                return;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try
                {
                    Stage(launcher, info, null);
                }
                catch (Exception e)
                {
                    error = e.Message;
                    Log(launcher, "백그라운드 다운로드 실패: " + error);
                }
                if (done != null && System.Windows.Application.Current != null)
                    System.Windows.Application.Current.Dispatcher.BeginInvoke((Action)delegate { done(error); });
            });
        }

        public static void Stage(Launcher launcher, ReleaseUpdate info, Action<string> progress)
        {
            if (info.Program == null || (info.Program.Url == null && info.Program.AssetUrl == null))
                throw new IOException("새 버전 " + info.Latest + "에 YKTK3-PC ZIP이 없습니다. 다운로드 페이지에서 직접 받으세요.");
            string work = DownloadDir(launcher.Dir);
            TryDelete(work);
            Directory.CreateDirectory(work);
            try
            {
                string zip = Path.Combine(work, info.Program.Name);
                Download(launcher, info.Program, zip, progress, "새 버전 " + info.Latest + " 받는 중");
                Report(progress, "푸는 중...");
                string unpacked = Path.Combine(work, "files");
                Unpack(zip, unpacked);
                File.Delete(zip);
                string ready = ReadyDir(launcher.Dir);
                TryDelete(ready);
                Directory.CreateDirectory(Path.GetDirectoryName(ready));
                Directory.Move(unpacked, ready);
                File.WriteAllText(Path.Combine(ready, "ready.txt"), info.Latest + "\t" + (info.Page ?? ""), new UTF8Encoding(false));
                Report(progress, "받아 둠: " + info.Latest);
                Log(launcher, "준비 완료: " + info.Latest);
            }
            finally
            {
                TryDelete(work);
            }
        }

        public static bool ApplyAtStart(Launcher launcher, string[] args)
        {
            string[] ready = Ready(launcher);
            if (ready == null)
                return false;
            string local = Releases.Version(launcher.Dir);
            if (local == null || Updater.RepoRoot(launcher.Dir) != null || string.CompareOrdinal(ready[0], local) <= 0)
            {
                TryDelete(ReadyDir(launcher.Dir));
                return false;
            }
            string skip = launcher.State("SkipUpdate", "");
            if (!string.IsNullOrEmpty(skip) && skip == ready[0])
            {
                TryDelete(ReadyDir(launcher.Dir));
                return false;
            }
            if (!AutoEnabled(launcher) || GameRunning(launcher))
                return false;
            try
            {
                UpdateResult result = Apply(launcher, null);
                Log(launcher, "시작 시 자동 적용 완료: " + result.Version);
                string exe = Path.Combine(launcher.Dir, LauncherExeName);
                Process.Start(new ProcessStartInfo(exe, string.Join(" ", args.Select(a => "\"" + a + "\""))) { WorkingDirectory = launcher.Dir });
                return true;
            }
            catch (Exception error)
            {
                Log(launcher, "시작 시 자동 적용 실패: " + error.Message);
                return false;
            }
        }

        public static UpdateResult Run(Launcher launcher, Action<string> progress)
        {
            if (Releases.Version(launcher.Dir) == null || Updater.RepoRoot(launcher.Dir) != null)
                throw new InvalidOperationException("배포판 폴더(VERSION.txt 있음)가 아니라서 이 방법으로 업데이트하지 않습니다. 개발 폴더는 도구 탭의 git 업데이트를 씁니다.");
            if (GameRunning(launcher))
                throw new InvalidOperationException("게임이 켜져 있습니다. 게임을 끈 뒤 다시 누르세요.");
            Report(progress, "새 버전을 확인하는 중...");
            ReleaseUpdate info = Releases.Check(launcher);
            if (info.Error != null)
                throw new IOException("GitHub에서 새 버전을 확인하지 못했습니다: " + info.Error);
            if (info.Skipped)
                throw new InvalidOperationException("새 버전 " + info.Latest + "은(는) 이전 자가 점검에 실패해 건너뛰었습니다 (SkipUpdate).");
            if (!info.Newer)
                return new UpdateResult();
            string[] ready = Ready(launcher);
            if (ready == null || ready[0] != info.Latest)
                Stage(launcher, info, progress);
            UpdateResult result = Apply(launcher, progress);
            if ((KoreanPatch.On(launcher) || KoreanPatch.Off(launcher)) && info.Korean != null && (info.Korean.Url != null || info.Korean.AssetUrl != null))
            {
                string have = KoreanPatch.Version(launcher), offered = KoreanPatch.ZipVersion(info.Korean.Name);
                if (have == null || (offered != null && string.CompareOrdinal(offered, have) > 0))
                {
                    string work = DownloadDir(launcher.Dir);
                    try
                    {
                        Directory.CreateDirectory(work);
                        string koreanZip = Path.Combine(work, info.Korean.Name);
                        Download(launcher, info.Korean, koreanZip, progress, "새 한글 패치 받는 중");
                        bool off = KoreanPatch.Off(launcher);
                        KoreanPatch.Install(launcher, koreanZip);
                        if (off)
                            KoreanPatch.Switch(launcher, false);
                        result.Note = "한글 패치도 바꿨습니다: " + (KoreanPatch.Version(launcher) ?? KoreanPatch.ZipVersion(koreanZip));
                    }
                    catch (Exception error)
                    {
                        result.Note = "한글 패치는 바꾸지 못했습니다(" + error.Message + "). 홈의 '한글 패치'에서 다시 설치하세요.";
                    }
                    finally
                    {
                        TryDelete(work);
                    }
                }
            }
            return result;
        }

        static bool IsProtectedRelative(string relative)
        {
            string r = relative.Replace('/', '\\').TrimStart('\\');
            string[] parts = r.Split('\\');
            if (parts.Length == 0)
                return true;
            if (parts.Length == 1)
                return UserFiles.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
            return UserFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        }

        static List<string> ListRelatives(string root)
        {
            if (!Directory.Exists(root))
                return new List<string>();
            string prefix = root.TrimEnd('\\') + "\\";
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(prefix.Length))
                .Where(r => !IsProtectedRelative(r))
                .ToList();
        }

        static UpdateResult Apply(Launcher launcher, Action<string> progress)
        {
            string readyDir = ReadyDir(launcher.Dir);
            string[] ready = Ready(launcher);
            if (ready == null)
                throw new InvalidOperationException("받아 둔 새 버전이 없습니다.");
            if (GameRunning(launcher))
                throw new InvalidOperationException("게임이 켜져 있습니다. 게임을 끈 뒤 다시 누르세요.");
            List<string> files = ListRelatives(readyDir);
            if (!files.Any(f => f.Equals("yktk3.exe", StringComparison.OrdinalIgnoreCase)) ||
                !files.Any(f => f.Equals(LauncherExeName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("준비된 업데이트 폴더에 yktk3.exe와 런처가 없습니다.");
            string backup = BackupDir(launcher.Dir);
            string kept = Path.Combine(backup, "files");
            string versionFile = Path.Combine(launcher.Dir, "VERSION.txt");
            string oldVersion = Releases.Version(launcher.Dir) ?? "";
            Report(progress, "지금 버전을 백업하는 중...");
            TryDelete(backup);
            Directory.CreateDirectory(kept);
            var added = new List<string>();
            foreach (string relative in files)
            {
                string target = Path.Combine(launcher.Dir, relative);
                if (!File.Exists(target))
                {
                    added.Add(relative);
                    continue;
                }
                string keep = Path.Combine(kept, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(keep));
                File.Copy(target, keep, true);
            }
            File.WriteAllLines(Path.Combine(backup, "added.txt"), added.ToArray(), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(backup, "from.txt"), oldVersion + "\t" + (File.Exists(versionFile) ? "file" : "none"), new UTF8Encoding(false));
            Report(progress, "파일을 바꾸는 중...");
            try
            {
                Swap(launcher.Dir, readyDir, files);
            }
            catch (Exception)
            {
                try { PutBack(launcher); } catch (Exception) { }
                throw;
            }
            File.WriteAllText(versionFile, ready[0] + "\n", new UTF8Encoding(false));
            string selfTestError = SelfTest(launcher);
            if (selfTestError != null)
            {
                TryDeleteFile(Path.Combine(launcher.Dir, LauncherExeName));
                PutBack(launcher);
                launcher.SetState("SkipUpdate", ready[0]);
                TryDelete(readyDir);
                string message = "새 런처가 자가 점검에 실패해 설치를 되돌렸습니다: " + ready[0] + " (" + selfTestError + ")";
                Log(launcher, message);
                throw new InvalidOperationException(message);
            }
            TryDelete(readyDir);
            string installed = Releases.Version(launcher.Dir) ?? ready[0];
            Log(launcher, "업데이트 완료: " + oldVersion + " -> " + installed);
            return new UpdateResult { Version = installed };
        }

        static string SelfTest(Launcher launcher)
        {
            try
            {
                var info = new ProcessStartInfo(Path.Combine(launcher.Dir, LauncherExeName), "--selftest")
                {
                    WorkingDirectory = launcher.Dir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(info))
                {
                    if (!p.WaitForExit(30000))
                    {
                        try
                        {
                            p.Kill();
                            p.WaitForExit(5000);
                        }
                        catch (Exception)
                        {
                        }
                        return "no answer in 30 s";
                    }
                    return p.ExitCode == 0 ? null : "exit code 0x" + p.ExitCode.ToString("X8");
                }
            }
            catch (Exception error)
            {
                return error.Message;
            }
        }

        static void PutBack(Launcher launcher)
        {
            string backup = BackupDir(launcher.Dir);
            string kept = Path.Combine(backup, "files");
            string versionFile = Path.Combine(launcher.Dir, "VERSION.txt");
            string fromPath = Path.Combine(backup, "from.txt");
            string[] from = File.Exists(fromPath) ? File.ReadAllText(fromPath, Encoding.UTF8).Split('\t') : new string[0];
            if (Directory.Exists(kept))
            {
                List<string> restoreFiles = ListRelatives(kept);
                CopyReplace(launcher.Dir, kept, restoreFiles);
            }
            string addedPath = Path.Combine(backup, "added.txt");
            if (File.Exists(addedPath))
            {
                foreach (string added in File.ReadAllLines(addedPath, Encoding.UTF8))
                {
                    if (string.IsNullOrEmpty(added) || IsProtectedRelative(added))
                        continue;
                    TryDeleteFile(Path.Combine(launcher.Dir, added));
                }
            }
            if (from.Length > 1 && from[1] == "file")
                File.WriteAllText(versionFile, from[0] + "\n", new UTF8Encoding(false));
            else if (File.Exists(versionFile))
                TryDeleteFile(versionFile);
        }

        public static void Rollback(Launcher launcher, Action<string> progress)
        {
            string previous = Previous(launcher);
            if (previous == null)
                throw new InvalidOperationException("되돌릴 이전 버전이 없습니다.");
            if (GameRunning(launcher))
                throw new InvalidOperationException("게임이 켜져 있습니다. 게임을 끈 뒤 다시 누르세요.");
            Report(progress, "이전 버전 " + previous + "으로 되돌리는 중...");
            PutBack(launcher);
            launcher.SetState("AutoUpdate", "0");
            TryDelete(BackupDir(launcher.Dir));
            TryDelete(ReadyDir(launcher.Dir));
            Log(launcher, "이전 버전 " + previous + "으로 되돌림 (자동 업데이트 끔)");
            Report(progress, "되돌렸습니다: " + previous);
        }

        static bool IsLocalPath(string address, out string localPath)
        {
            localPath = null;
            if (string.IsNullOrEmpty(address))
                return false;
            Uri uri;
            if (Uri.TryCreate(address, UriKind.Absolute, out uri))
            {
                if (uri.IsFile)
                {
                    localPath = uri.LocalPath;
                    return true;
                }
                return false;
            }
            if (Path.IsPathRooted(address))
            {
                localPath = address;
                return true;
            }
            return false;
        }

        static void Download(Launcher launcher, ReleaseAsset asset, string path, Action<string> progress, string label)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            long done = 0;
            string hash;
            string localSource;
            if (IsLocalPath(asset.Url, out localSource))
            {
                File.Copy(localSource, path, true);
                using (FileStream fs = File.OpenRead(path))
                using (SHA256 sha = SHA256.Create())
                {
                    done = fs.Length;
                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                }
            }
            else
            {
                string token = asset.AssetUrl != null ? UpdateAuth.For(launcher, asset.AssetUrl) : null;
                bool viaApi = token != null;
                string url = viaApi ? asset.AssetUrl : asset.Url;
                HttpWebResponse response = null;
                try
                {
                    bool sendToken = viaApi;
                    for (int hop = 0; hop < 5; hop++)
                    {
                        var request = (HttpWebRequest)WebRequest.Create(url);
                        request.UserAgent = "YKTK3-Launcher";
                        request.Timeout = 30000;
                        request.ReadWriteTimeout = 60000;
                        request.AllowAutoRedirect = false;
                        if (sendToken)
                        {
                            request.Accept = "application/octet-stream";
                            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
                        }
                        response = (HttpWebResponse)request.GetResponse();
                        int code = (int)response.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            string location = response.Headers[HttpResponseHeader.Location];
                            response.Close();
                            response = null;
                            if (string.IsNullOrEmpty(location))
                                throw new InvalidDataException("다운로드 리다이렉트 주소가 없습니다.");
                            url = new Uri(new Uri(url), location).AbsoluteUri;
                            sendToken = false; // never send Authorization header to redirected storage URL
                            continue;
                        }
                        break;
                    }
                    if (response == null)
                        throw new IOException("다운로드 리다이렉트가 너무 많습니다.");
                    using (response)
                    using (Stream input = response.GetResponseStream())
                    using (FileStream output = File.Create(path))
                    using (SHA256 sha = SHA256.Create())
                    {
                        long total = asset.Size > 0 ? asset.Size : response.ContentLength;
                        var buffer = new byte[1 << 16];
                        int read, shown = -1;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            done += read;
                            int percent = total > 0 ? (int)(done * 100 / total) : 0;
                            if (percent != shown)
                            {
                                shown = percent;
                                Report(progress, label + " " + percent + "% (" + done / 1048576 + " / " + Math.Max(total, 0) / 1048576 + " MB)");
                            }
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    }
                }
                finally
                {
                    if (response != null)
                        response.Close();
                }
            }
            if (asset.Size > 0 && done != asset.Size)
                throw new IOException(asset.Name + "을 끝까지 받지 못했습니다(" + done + " / " + asset.Size + " 바이트). 다시 시도하세요.");
            if (asset.Sha256 != null && hash != asset.Sha256)
                throw new IOException(asset.Name + "의 SHA-256이 GitHub 값과 다릅니다. 다시 시도하세요.");
        }

        static void Unpack(string zip, string target)
        {
            string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.EndsWith("/"))
                        continue;
                    string[] parts = name.Split('/');
                    if (parts.Length > 1 && parts[0].StartsWith("YKTK3-PC-", StringComparison.OrdinalIgnoreCase))
                        parts = parts.Skip(1).ToArray();
                    if (parts.Length == 0 || parts.Any(part => part.Length == 0 || part == ".." || part.Contains(":")))
                        continue;
                    if (parts.Length == 1 ? UserFiles.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
                                          : UserFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
                        continue;
                    string path = Path.GetFullPath(Path.Combine(target, string.Join(Path.DirectorySeparatorChar.ToString(), parts)));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path, true);
                }
            }
            if (!File.Exists(Path.Combine(target, "yktk3.exe")) || !File.Exists(Path.Combine(target, LauncherExeName)))
                throw new InvalidDataException("받은 ZIP에 yktk3.exe와 런처가 없습니다. 다운로드 페이지에서 직접 받으세요.");
        }

        static string MoveAsideName(string dir, string target)
        {
            if (string.Equals(Path.GetFileName(target), LauncherExeName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(target), dir, StringComparison.OrdinalIgnoreCase))
            {
                string oldExe = Path.Combine(dir, OldLauncherName);
                if (TryDeleteFile(oldExe))
                    return oldExe;
            }
            string old = target + ".old";
            if (!TryDeleteFile(old))
                old = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".old";
            return old;
        }

        static void Swap(string dir, string source, List<string> files)
        {
            var renamed = new List<KeyValuePair<string, string>>();
            var placed = new List<string>();
            try
            {
                foreach (string relative in files)
                {
                    string src = Path.Combine(source, relative);
                    string target = Path.Combine(dir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (File.Exists(target))
                    {
                        string old = MoveAsideName(dir, target);
                        File.Move(target, old);
                        renamed.Add(new KeyValuePair<string, string>(target, old));
                    }
                    File.Move(src, target);
                    placed.Add(target);
                }
            }
            catch (Exception)
            {
                foreach (string target in placed)
                    TryDeleteFile(target);
                foreach (KeyValuePair<string, string> pair in renamed)
                {
                    try { File.Move(pair.Value, pair.Key); } catch (Exception) { }
                }
                throw;
            }
            List<string> busy = renamed.Select(pair => pair.Value).Where(old => !TryDeleteFile(old)).ToList();
            if (busy.Count > 0)
                File.AppendAllLines(Path.Combine(dir, Leftovers), busy.Select(old => old.Substring(dir.Length + 1)), new UTF8Encoding(false));
        }

        static void CopyReplace(string dir, string source, List<string> files)
        {
            var busy = new List<string>();
            foreach (string relative in files)
            {
                string src = Path.Combine(source, relative);
                string target = Path.Combine(dir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                try
                {
                    File.Copy(src, target, true);
                }
                catch (IOException)
                {
                    string old = MoveAsideName(dir, target);
                    File.Move(target, old);
                    File.Copy(src, target, true);
                    if (!TryDeleteFile(old))
                        busy.Add(old.Substring(dir.Length + 1));
                }
            }
            if (busy.Count > 0)
                File.AppendAllLines(Path.Combine(dir, Leftovers), busy, new UTF8Encoding(false));
        }

        public static void Cleanup(string dir)
        {
            string oldLauncher = Path.Combine(dir, OldLauncherName);
            string download = DownloadDir(dir);
            for (int i = 0; i < 5 && (File.Exists(oldLauncher) || Directory.Exists(download)); i++)
            {
                TryDeleteFile(oldLauncher);
                TryDelete(download);
                if (File.Exists(oldLauncher) || Directory.Exists(download))
                    System.Threading.Thread.Sleep(200);
            }
            string list = Path.Combine(dir, Leftovers);
            try
            {
                if (File.Exists(list))
                {
                    List<string> left = File.ReadAllLines(list).Select(line => line.Trim())
                        .Where(line => line.EndsWith(".old", StringComparison.OrdinalIgnoreCase) && !line.Contains("..") && !line.Contains(":"))
                        .Where(line => !TryDeleteFile(Path.Combine(dir, line))).ToList();
                    if (left.Count == 0)
                        File.Delete(list);
                    else
                        File.WriteAllLines(list, left, new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
            }
            TryDelete(LegacyStaging(dir));
        }

        static bool TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void TryDelete(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
            catch (Exception)
            {
            }
        }

        static void Report(Action<string> progress, string text)
        {
            if (progress != null)
                progress(text);
        }
    }

    // --diagnose, --install-korean, --update and --rollback (no window).
    public static class CommandLine
    {
        public static int Run(Launcher launcher, string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals("--diagnose", StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                var text = new StringBuilder();
                text.AppendLine("folder: " + launcher.Dir);
                text.AppendLine("version: " + (Releases.Version(launcher.Dir) ?? "(build folder)"));
                text.AppendLine("config Iso: " + launcher.Config("Game", "Iso", ""));
                text.AppendLine("game folder disc: " + (Disc.Find(launcher.Dir) ?? "-"));
                text.AppendLine("remembered disc: " + (DiscSearch.Remembered() ?? "-"));
                text.AppendLine("disc used: " + (launcher.DiscImage ?? "-"));
                if (args.Any(a => a.Equals("--search", StringComparison.OrdinalIgnoreCase)))
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    int folders = 0;
                    string found = DiscSearch.Search(delegate { folders++; });
                    text.AppendLine("search: " + (found ?? "-") + " (" + folders + " folders, " + watch.ElapsedMilliseconds + " ms)");
                }
                text.AppendLine("korean: " + (KoreanPatch.On(launcher) ? "on" : KoreanPatch.Off(launcher) ? "off" : "not installed") +
                                ", version " + (KoreanPatch.Version(launcher) ?? "-") + ", zip found " + (KoreanPatch.FindZip(launcher) ?? "-"));
                if (args.Any(a => a.Equals("--check-update", StringComparison.OrdinalIgnoreCase)))
                {
                    ReleaseUpdate update = Releases.Check(launcher);
                    string[] ready = ReleaseUpdater.Ready(launcher);
                    text.AppendLine("auth: " + UpdateAuth.Describe(launcher));
                    text.AppendLine("update: local " + (update.Local ?? "-") + ", latest " + (update.Latest ?? "-") + ", newer " + update.Newer +
                                    (update.Skipped ? ", skipped true" : "") +
                                    (ready != null ? ", ready " + ready[0] : "") +
                                    (ReleaseUpdater.Previous(launcher) != null ? ", previous " + ReleaseUpdater.Previous(launcher) : "") +
                                    (update.Error != null ? ", error " + update.Error : "") + ", page " + (update.Page ?? "-"));
                }
                string report = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : Path.Combine(launcher.Dir, "diagnose.txt");
                File.WriteAllText(report, text.ToString(), new UTF8Encoding(false));
                return 0;
            }
            i = Array.FindIndex(args, a => a.Equals("--install-korean", StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < args.Length)
            {
                try
                {
                    KoreanPatch.Install(launcher, args[i + 1]);
                    return 0;
                }
                catch (Exception)
                {
                    return 1;
                }
            }
            i = Array.FindIndex(args, a => a.Equals("--update", StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                string report = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : Path.Combine(launcher.Dir, "update.txt");
                string line;
                int code = 0;
                try
                {
                    UpdateResult result = ReleaseUpdater.Run(launcher, null);
                    line = result.Version == null ? "already the newest: " + Releases.Version(launcher.Dir)
                                                  : "updated to " + result.Version + (result.Note.Length > 0 ? " - " + result.Note : "");
                }
                catch (Exception error)
                {
                    line = "failed: " + error.Message;
                    code = 1;
                }
                File.WriteAllText(report, line + "\r\n", new UTF8Encoding(false));
                return code;
            }
            i = Array.FindIndex(args, a => a.Equals("--rollback", StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                string report = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : Path.Combine(launcher.Dir, "rollback.txt");
                string line;
                int code = 0;
                try
                {
                    string prev = ReleaseUpdater.Previous(launcher);
                    ReleaseUpdater.Rollback(launcher, null);
                    line = "rolled back to " + prev;
                }
                catch (Exception error)
                {
                    line = "failed: " + error.Message;
                    code = 1;
                }
                File.WriteAllText(report, line + "\r\n", new UTF8Encoding(false));
                return code;
            }
            return -1; // not a command: open the window
        }
    }
}
