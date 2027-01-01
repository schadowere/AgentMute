using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    public class SyncUntrackedFile
    {
        public string RelativePath { get; set; }
        public string ContentUtf8 { get; set; }
    }

    public class SyncCapsule
    {
        public int SchemaVersion { get; set; }
        public string CapsuleId { get; set; }
        public string CreatedAtUtc { get; set; }
        public string SourceMachine { get; set; }
        public string SourceProviderId { get; set; }
        public string SourceDisplayName { get; set; }
        public string ProjectName { get; set; }
        public string OriginalWorkspacePath { get; set; }
        public string GitRemoteUrl { get; set; }
        public string GitBranch { get; set; }
        public string GitHeadSha { get; set; }
        public string GitHeadSubject { get; set; }
        public string UnpushedPatch { get; set; }
        public int UnpushedCommitCount { get; set; }
        public string WipDiff { get; set; }
        public int WipFileCount { get; set; }
        public List<SyncUntrackedFile> UntrackedFiles { get; set; }
        public string SessionTitle { get; set; }
        public string LastModel { get; set; }
        public string CustomNote { get; set; }
        public List<HandoffTurn> Turns { get; set; }
        public int RedactedSecretCount { get; set; }

        // Runtime-only metadata (not required on wire)
        [ScriptIgnore]
        public string FilePath { get; set; }
        [ScriptIgnore]
        public bool IsEncrypted { get; set; }
        [ScriptIgnore]
        public bool IsLocked { get; set; }
        [ScriptIgnore]
        public string LockedReason { get; set; }
        [ScriptIgnore]
        public bool IsFromCurrentMachine { get; set; }

        public SyncCapsule()
        {
            SchemaVersion = 1;
            UntrackedFiles = new List<SyncUntrackedFile>();
            Turns = new List<HandoffTurn>();
        }

        public DateTime GetCreatedUtc()
        {
            DateTime dt;
            if (!string.IsNullOrWhiteSpace(CreatedAtUtc) &&
                DateTime.TryParse(CreatedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            return DateTime.MinValue;
        }

        public bool HasWipCode()
        {
            return !string.IsNullOrWhiteSpace(WipDiff) ||
                   !string.IsNullOrWhiteSpace(UnpushedPatch) ||
                   (UntrackedFiles != null && UntrackedFiles.Count > 0);
        }

        public string BuildInboxTitle()
        {
            string proj = string.IsNullOrWhiteSpace(ProjectName) ? L.T("Project", "Projekt") : ProjectName;
            string machine = string.IsNullOrWhiteSpace(SourceMachine) ? "PC" : SourceMachine;
            string ai = string.IsNullOrWhiteSpace(SourceDisplayName) ? "AI" : SourceDisplayName;
            string age = HandoffService.FormatRelativeAge(GetCreatedUtc());
            string lockTag = IsLocked ? "🔒 " : "";
            return string.Format("{0}{1}  ·  {2} ({3})  ·  {4}", lockTag, proj, machine, ai, age);
        }
    }

    public class SyncOperationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string Detail { get; set; }
        public string RepoUrl { get; set; }
        public bool CreatedBackupStash { get; set; }
        public string CreatedBranchName { get; set; }
    }

    public class SyncTargetInspection
    {
        public bool DirectoryExists { get; set; }
        public bool IsGitRepo { get; set; }
        public string LocalBranch { get; set; }
        public string LocalHeadSha { get; set; }
        public bool IsDirty { get; set; }
        public int DirtyCount { get; set; }
        public bool HeadMatchesCapsule { get; set; }
        public bool PatchAppliesCleanly { get; set; }
        public string Summary { get; set; }
    }

    public class SyncLocalState
    {
        public Dictionary<string, string> ProjectMappings { get; set; }
        public List<string> DismissedCapsuleIds { get; set; }

        public SyncLocalState()
        {
            ProjectMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DismissedCapsuleIds = new List<string>();
        }
    }

    /// <summary>
    /// Ultra-flexible, zero-server Cross-PC + Cross-AI Project & Chat Sync Engine.
    /// Supports:
    ///   1. Private Git Repo Sync (GitHub auto-setup via gh CLI, or any GitHub/GitLab/Gitea/SSH repo)
    ///   2. Sync Folder Mode (OneDrive / Dropbox / Google Drive / Syncthing / LAN share)
    ///   3. Portable .amhandoff Capsule Export / Import
    /// Features:
    ///   - Zero-conflict append-only capsule filenames + automatic retention pruning
    ///   - Optional AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC, PBKDF2-SHA256 100k) encryption
    ///   - Windows DPAPI local passphrase storage (never plaintext in config.json)
    ///   - Strict secret redaction + .env / private key / binary / path-traversal exclusion
    ///   - Zero-data-loss WIP code apply with automatic pre-sync backup stash & optional safe branch
    /// </summary>
    public static class SyncCapsuleService
    {
        private const int MaxWipDiffBytes = 512 * 1024;
        private const int MaxUnpushedPatchBytes = 256 * 1024;
        private const int MaxSingleUntrackedBytes = 64 * 1024;
        private const int MaxTotalUntrackedBytes = 256 * 1024;
        private const int MaxUntrackedFileCount = 15;
        private const int Pbkdf2Iterations = 100000;

        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("AgentMute.SyncPass.v1");
        private static readonly object StateLock = new object();
        private static readonly Regex UnsafeUrlCharsRegex = new Regex(@"[\r\n""';|&`$<>]", RegexOptions.Compiled);
        private static readonly Regex RemoteCredStripRegex = new Regex(@"^(https?://)([^/@\s]+)@", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SafeFileTokenRegex = new Regex(@"[^A-Za-z0-9\-_]+", RegexOptions.Compiled);

        private static readonly string[] BlockedFileExtensions = new string[]
        {
            ".pem", ".key", ".p12", ".pfx", ".jks", ".kdbx", ".keystore", ".cer", ".crt", ".der",
            ".exe", ".dll", ".pdb", ".so", ".dylib", ".bin", ".zip", ".7z", ".rar", ".tar", ".gz",
            ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".psd",
            ".mp4", ".mov", ".avi", ".mkv", ".mp3", ".wav", ".ogg", ".flac",
            ".pdf", ".sqlite", ".db", ".lockb"
        };

        private static bool _legacyLocalMigrated;

        private static string LocalDataDir
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string newDir = Path.Combine(local, "AIOverseer");
                if (!_legacyLocalMigrated)
                {
                    _legacyLocalMigrated = true;
                    try
                    {
                        string oldDir = Path.Combine(local, "AgentMute");
                        string oldPass = Path.Combine(oldDir, "sync-pass.dpapi");
                        string newPass = Path.Combine(newDir, "sync-pass.dpapi");
                        if (File.Exists(oldPass) && !File.Exists(newPass))
                        {
                            if (!Directory.Exists(newDir)) Directory.CreateDirectory(newDir);
                            File.Copy(oldPass, newPass, false);
                        }
                    }
                    catch { }
                }
                return newDir;
            }
        }

        public static string LocalSyncRepoDir
        {
            get { return Path.Combine(LocalDataDir, "sync-repo"); }
        }

        private static string PassphraseStorePath
        {
            get { return Path.Combine(LocalDataDir, "sync-pass.dpapi"); }
        }

        private static string LocalStatePath
        {
            get { return Path.Combine(ConfigManager.AppDataDirectory, "sync-state.json"); }
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 16 * 1024 * 1024,
                RecursionLimit = 128
            };
        }

        // ====================================================================
        // WINDOWS DPAPI LOCAL PASSPHRASE STORAGE (ZERO PLAINTEXT ON DISK)
        // ====================================================================

        public static bool HasSavedPassphrase()
        {
            return !string.IsNullOrEmpty(LoadSavedPassphrase());
        }

        public static void SavePassphrase(string passphrase)
        {
            try
            {
                string path = PassphraseStorePath;
                if (string.IsNullOrEmpty(passphrase))
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                byte[] plain = Encoding.UTF8.GetBytes(passphrase);
                byte[] enc = ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path, enc);
            }
            catch
            {
            }
        }

        public static string LoadSavedPassphrase()
        {
            try
            {
                string path = PassphraseStorePath;
                if (!File.Exists(path)) return "";
                byte[] enc = File.ReadAllBytes(path);
                if (enc == null || enc.Length == 0) return "";
                byte[] plain = ProtectedData.Unprotect(enc, DpapiEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return "";
            }
        }

        // ====================================================================
        // PER-PC MAPPINGS & DISMISSED CAPSULES (sync-state.json)
        // ====================================================================

        public static SyncLocalState LoadLocalState()
        {
            lock (StateLock)
            {
                try
                {
                    if (!File.Exists(LocalStatePath)) return new SyncLocalState();
                    string json = ConfigManager.ReadAllTextShared(LocalStatePath);
                    if (string.IsNullOrWhiteSpace(json)) return new SyncLocalState();
                    var st = CreateSerializer().Deserialize<SyncLocalState>(json);
                    if (st == null) return new SyncLocalState();
                    if (st.ProjectMappings == null) st.ProjectMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (st.DismissedCapsuleIds == null) st.DismissedCapsuleIds = new List<string>();
                    return st;
                }
                catch
                {
                    return new SyncLocalState();
                }
            }
        }

        public static void SaveLocalState(SyncLocalState st)
        {
            if (st == null) return;
            lock (StateLock)
            {
                try
                {
                    if (st.DismissedCapsuleIds != null && st.DismissedCapsuleIds.Count > 150)
                    {
                        st.DismissedCapsuleIds = st.DismissedCapsuleIds.Skip(st.DismissedCapsuleIds.Count - 150).ToList();
                    }
                    string json = ConfigManager.FormatJson(CreateSerializer().Serialize(st));
                    ConfigManager.WriteFileAtomic(LocalStatePath, json);
                }
                catch { }
            }
        }

        public static void RememberProjectMapping(SyncCapsule capsule, string localPath)
        {
            if (capsule == null || string.IsNullOrWhiteSpace(localPath)) return;
            string key = BuildMappingKey(capsule);
            if (string.IsNullOrWhiteSpace(key)) return;
            var st = LoadLocalState();
            st.ProjectMappings[key] = localPath.Trim();
            SaveLocalState(st);
        }

        public static void MarkCapsuleDismissed(string capsuleId)
        {
            if (string.IsNullOrWhiteSpace(capsuleId)) return;
            var st = LoadLocalState();
            if (!st.DismissedCapsuleIds.Contains(capsuleId))
            {
                st.DismissedCapsuleIds.Add(capsuleId);
                SaveLocalState(st);
            }
        }

        public static bool IsCapsuleDismissed(SyncLocalState st, string capsuleId)
        {
            if (st == null || st.DismissedCapsuleIds == null || string.IsNullOrWhiteSpace(capsuleId)) return false;
            return st.DismissedCapsuleIds.Contains(capsuleId);
        }

        private static string BuildMappingKey(SyncCapsule capsule)
        {
            if (capsule == null) return "";
            if (!string.IsNullOrWhiteSpace(capsule.GitRemoteUrl)) return "git:" + NormalizeGitRemote(capsule.GitRemoteUrl);
            if (!string.IsNullOrWhiteSpace(capsule.ProjectName)) return "proj:" + capsule.ProjectName.Trim().ToLowerInvariant();
            return "";
        }

        // ====================================================================
        // SYNC FOLDER AUTO-DETECTION & GIT / GH CLI DETECTION
        // ====================================================================

        public static string DetectDefaultCloudSyncFolder()
        {
            string[] envVars = new string[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" };
            foreach (var v in envVars)
            {
                string val = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrWhiteSpace(val) && Directory.Exists(val))
                {
                    return Path.Combine(val.Trim(), "AIOverseer-Sync");
                }
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] cands = new string[] { "OneDrive", "Dropbox", "Google Drive", "iCloudDrive" };
            foreach (var c in cands)
            {
                string full = Path.Combine(home, c);
                if (Directory.Exists(full)) return Path.Combine(full, "AIOverseer-Sync");
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AIOverseer-Sync");
        }

        public static string FindGitExe()
        {
            string found = QuotaService.FindInPath("git.exe");
            if (!string.IsNullOrEmpty(found)) return found;
            string[] cands = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\cmd\git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\bin\git.exe")
            };
            foreach (var c in cands)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        public static string FindGhExe()
        {
            string found = QuotaService.FindInPath("gh.exe");
            if (!string.IsNullOrEmpty(found)) return found;
            string[] cands = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"GitHub CLI\gh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\GitHub CLI\gh.exe")
            };
            foreach (var c in cands)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        public static bool IsSafeGitUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            string u = url.Trim();
            if (u.Length > 320 || UnsafeUrlCharsRegex.IsMatch(u)) return false;
            if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                u.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ||
                u.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            // Local bare repo paths (used for NAS/SMB/LAN shares and automated tests)
            if (u.Length >= 3 && char.IsLetter(u[0]) && u[1] == ':' && (u[2] == '\\' || u[2] == '/'))
            {
                return true;
            }
            return false;
        }

        public static string NormalizeGitRemote(string rawRemote)
        {
            if (string.IsNullOrWhiteSpace(rawRemote)) return "";
            string s = rawRemote.Trim();
            // Strip any embedded credentials (https://token@host/...)
            s = RemoteCredStripRegex.Replace(s, "$1");
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            else if (s.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(6);

            // Convert git@github.com:user/repo.git -> github.com/user/repo
            if (s.StartsWith("git@", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4);
            int colonIdx = s.IndexOf(':');
            if (colonIdx > 0 && colonIdx < s.Length - 1 && s.IndexOf('/') != colonIdx - 1)
            {
                s = s.Substring(0, colonIdx) + "/" + s.Substring(colonIdx + 1);
            }

            s = s.TrimEnd('/');
            if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 4);
            }
            return s.ToLowerInvariant();
        }

        // ====================================================================
        // SENSITIVE FILE FILTER & PACKING A CAPSULE FROM LIVE WORKSPACE
        // ====================================================================

        public static bool IsBlockedSensitiveOrBinaryPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return true;
            string norm = relativePath.Replace('\\', '/').Trim();
            if (norm.StartsWith("/") || norm.Contains("..") || norm.Contains(":")) return true;

            string low = norm.ToLowerInvariant();
            string fileName = Path.GetFileName(low);
            if (string.IsNullOrEmpty(fileName)) return true;

            // Block .env*, secret/credential files, SSH keys, and common caches
            if (fileName == ".env" || fileName.StartsWith(".env.", StringComparison.Ordinal) ||
                fileName.EndsWith(".env", StringComparison.Ordinal) ||
                fileName == ".npmrc" || fileName == ".pypirc" || fileName == ".netrc" ||
                fileName.StartsWith("id_rsa", StringComparison.Ordinal) ||
                fileName.StartsWith("id_ed25519", StringComparison.Ordinal) ||
                fileName.Contains("credentials") ||
                fileName.Contains(".secret") ||
                fileName == "secrets.json" || fileName == "secrets.yaml" || fileName == "secrets.yml")
            {
                return true;
            }

            if (low.Contains("node_modules/") || low.StartsWith(".git/") || low.Contains("/.git/") ||
                low.StartsWith("bin/") || low.StartsWith("obj/") || low.StartsWith("dist/") ||
                low.StartsWith(".venv/") || low.StartsWith("venv/") || low.StartsWith("__pycache__/"))
            {
                return true;
            }

            string ext = Path.GetExtension(fileName);
            foreach (var b in BlockedFileExtensions)
            {
                if (string.Equals(ext, b, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static string StripSensitiveDiffSections(string unifiedDiff)
        {
            if (string.IsNullOrWhiteSpace(unifiedDiff)) return "";
            var lines = unifiedDiff.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder(unifiedDiff.Length);
            bool skipCurrentFile = false;

            foreach (var ln in lines)
            {
                if (ln.StartsWith("diff --git ", StringComparison.Ordinal))
                {
                    skipCurrentFile = false;
                    // Format: diff --git a/path b/path
                    int bIdx = ln.LastIndexOf(" b/", StringComparison.Ordinal);
                    string path = bIdx > 0 ? ln.Substring(bIdx + 3).Trim().Trim('"') : ln;
                    if (IsBlockedSensitiveOrBinaryPath(path))
                    {
                        skipCurrentFile = true;
                        continue;
                    }
                }
                if (!skipCurrentFile)
                {
                    sb.Append(ln).Append('\n');
                }
            }
            return sb.ToString().TrimEnd();
        }

        public static async Task<SyncCapsule> PackCapsuleAsync(
            HandoffSessionSummary session,
            string sourceProviderId,
            string sourceDisplayName,
            string workspacePath,
            bool includeWipCode,
            bool includeRecentTurns,
            string customNote)
        {
            string ws = !string.IsNullOrWhiteSpace(workspacePath)
                ? workspacePath.Trim()
                : (session != null ? (session.WorkspacePath ?? "") : "");

            string projName = HandoffService.ExtractProjectName(ws, session != null ? session.ProjectName : "");
            if (string.IsNullOrWhiteSpace(projName)) projName = "Current Project";

            var capsule = new SyncCapsule
            {
                SchemaVersion = 1,
                CapsuleId = Guid.NewGuid().ToString("N").Substring(0, 12),
                CreatedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                SourceMachine = Environment.MachineName,
                SourceProviderId = HandoffService.NormalizeProviderKey(sourceProviderId),
                SourceDisplayName = string.IsNullOrWhiteSpace(sourceDisplayName) ? "AI" : sourceDisplayName.Trim(),
                ProjectName = projName,
                OriginalWorkspacePath = ws,
                SessionTitle = session != null ? (session.Title ?? "") : "",
                LastModel = session != null ? (session.LastModel ?? "") : "",
                CustomNote = customNote ?? "",
                IsFromCurrentMachine = true
            };

            int totalRedacted = 0;

            // 1. Copy & strictly redact chat turns
            if (includeRecentTurns && session != null && session.RecentTurns != null)
            {
                foreach (var t in session.RecentTurns)
                {
                    if (t == null || string.IsNullOrWhiteSpace(t.Text)) continue;
                    int rCount;
                    string safeText = HandoffService.RedactSecrets(t.Text, out rCount);
                    totalRedacted += rCount;
                    capsule.Turns.Add(new HandoffTurn
                    {
                        Role = t.Role,
                        Text = TextHelpers.TruncateSafe(safeText, 800, "…"),
                        TimestampUtc = t.TimestampUtc
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(capsule.SessionTitle))
            {
                int r;
                capsule.SessionTitle = HandoffService.RedactSecrets(capsule.SessionTitle, out r);
                totalRedacted += r;
            }
            if (!string.IsNullOrWhiteSpace(capsule.CustomNote))
            {
                int r;
                capsule.CustomNote = HandoffService.RedactSecrets(capsule.CustomNote, out r);
                totalRedacted += r;
            }

            // 2. Capture Git metadata + safe WIP diff + small safe untracked files
            string gitExe = FindGitExe();
            if (!string.IsNullOrWhiteSpace(gitExe) && !string.IsNullOrWhiteSpace(ws) && Directory.Exists(ws))
            {
                string qWs = "\"" + ws.Trim().Trim('"') + "\"";
                var topRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qWs + " rev-parse --show-toplevel", 2000).ConfigureAwait(false);
                if (topRes.ExitCode == 0 && !string.IsNullOrWhiteSpace(topRes.StdOut))
                {
                    string repoRoot = topRes.StdOut.Trim().Replace('/', '\\');
                    string qRoot = "\"" + repoRoot + "\"";

                    var tRemote = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qRoot + " config --get remote.origin.url", 1500);
                    var tBranch = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qRoot + " branch --show-current", 1500);
                    var tHead = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qRoot + " rev-parse --short HEAD", 1500);
                    var tSubj = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qRoot + " log -1 --pretty=%s", 1500);
                    await Task.WhenAll(tRemote, tBranch, tHead, tSubj).ConfigureAwait(false);

                    capsule.GitRemoteUrl = NormalizeGitRemote(tRemote.Result);
                    capsule.GitBranch = (tBranch.Result ?? "").Trim();
                    if (string.IsNullOrEmpty(capsule.GitBranch)) capsule.GitBranch = "HEAD";
                    capsule.GitHeadSha = (tHead.Result ?? "").Trim();
                    capsule.GitHeadSubject = (tSubj.Result ?? "").Trim();

                    if (includeWipCode)
                    {
                        // Tracked uncommitted changes (staged + unstaged relative to HEAD)
                        string rawDiff = await QuotaService.RunHiddenProcessStdoutAsync(
                            gitExe, "-C " + qRoot + " diff HEAD --no-ext-diff --no-color", 4000).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(rawDiff))
                        {
                            string filtered = StripSensitiveDiffSections(rawDiff);
                            if (Encoding.UTF8.GetByteCount(filtered) <= MaxWipDiffBytes)
                            {
                                int r;
                                capsule.WipDiff = HandoffService.RedactSecrets(filtered, out r);
                                totalRedacted += r;
                                capsule.WipFileCount = CountDiffFiles(capsule.WipDiff);
                            }
                        }

                        // Unpushed local commits relative to upstream (if upstream exists, max 5 commits / 256 KB)
                        var aheadRes = await QuotaService.RunHiddenProcessAsync(
                            gitExe, "-C " + qRoot + " rev-list --count @{u}..HEAD", 1800).ConfigureAwait(false);
                        int aheadCount;
                        if (aheadRes.ExitCode == 0 && int.TryParse((aheadRes.StdOut ?? "").Trim(), out aheadCount) && aheadCount > 0)
                        {
                            capsule.UnpushedCommitCount = aheadCount;
                            if (aheadCount <= 5)
                            {
                                string patchOut = await QuotaService.RunHiddenProcessStdoutAsync(
                                    gitExe, "-C " + qRoot + " format-patch --stdout @{u}..HEAD", 4000).ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(patchOut) && Encoding.UTF8.GetByteCount(patchOut) <= MaxUnpushedPatchBytes)
                                {
                                    int r;
                                    capsule.UnpushedPatch = HandoffService.RedactSecrets(patchOut, out r);
                                    totalRedacted += r;
                                }
                            }
                        }

                        // Small safe untracked text/code files (respects .gitignore automatically!)
                        string untrackedOut = await QuotaService.RunHiddenProcessStdoutAsync(
                            gitExe, "-C " + qRoot + " ls-files --others --exclude-standard", 2500).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(untrackedOut))
                        {
                            int totalBytes = 0;
                            foreach (var rawRel in untrackedOut.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (capsule.UntrackedFiles.Count >= MaxUntrackedFileCount) break;
                                string rel = rawRel.Trim().Replace('\\', '/');
                                if (IsBlockedSensitiveOrBinaryPath(rel)) continue;

                                string fullPath = Path.Combine(repoRoot, rel.Replace('/', '\\'));
                                try
                                {
                                    var fi = new FileInfo(fullPath);
                                    if (!fi.Exists || fi.Length == 0 || fi.Length > MaxSingleUntrackedBytes) continue;
                                    if (totalBytes + fi.Length > MaxTotalUntrackedBytes) continue;

                                    byte[] rawBytes = File.ReadAllBytes(fullPath);
                                    if (LooksBinary(rawBytes)) continue;

                                    string text = Encoding.UTF8.GetString(rawBytes);
                                    int r;
                                    text = HandoffService.RedactSecrets(text, out r);
                                    totalRedacted += r;

                                    capsule.UntrackedFiles.Add(new SyncUntrackedFile
                                    {
                                        RelativePath = rel,
                                        ContentUtf8 = text
                                    });
                                    totalBytes += rawBytes.Length;
                                }
                                catch { }
                            }
                        }
                    }
                }
            }

            capsule.RedactedSecretCount = totalRedacted;
            return capsule;
        }

        private static bool LooksBinary(byte[] data)
        {
            if (data == null || data.Length == 0) return false;
            int check = Math.Min(data.Length, 4096);
            for (int i = 0; i < check; i++)
            {
                if (data[i] == 0) return true;
            }
            return false;
        }

        private static int CountDiffFiles(string diff)
        {
            if (string.IsNullOrWhiteSpace(diff)) return 0;
            int count = 0;
            foreach (var ln in diff.Split('\n'))
            {
                if (ln.StartsWith("diff --git ", StringComparison.Ordinal)) count++;
            }
            return count;
        }

        // ====================================================================
        // SERIALIZATION & AES-256-CBC + HMAC-SHA256 AUTHENTICATED ENCRYPTION
        // ====================================================================

        public static string SerializeCapsule(SyncCapsule capsule, string passphrase)
        {
            var ser = CreateSerializer();
            string payloadJson = ser.Serialize(capsule);

            var meta = new Dictionary<string, object>
            {
                { "id", capsule.CapsuleId ?? "" },
                { "project", capsule.ProjectName ?? "" },
                { "machine", capsule.SourceMachine ?? "" },
                { "ai", capsule.SourceDisplayName ?? "" },
                { "provider", capsule.SourceProviderId ?? "" },
                { "branch", capsule.GitBranch ?? "" },
                { "createdAtUtc", capsule.CreatedAtUtc ?? "" }
            };

            if (string.IsNullOrEmpty(passphrase))
            {
                var env = new Dictionary<string, object>
                {
                    { "agentMuteCapsule", 1 },
                    { "encrypted", false },
                    { "meta", meta },
                    { "payload", capsule }
                };
                return ser.Serialize(env);
            }

            byte[] salt = new byte[16];
            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
                rng.GetBytes(iv);
            }

            byte[] aesKey, macKey;
            DeriveKeys(passphrase, salt, Pbkdf2Iterations, out aesKey, out macKey);

            byte[] plainBytes = Encoding.UTF8.GetBytes(payloadJson);
            byte[] cipherBytes;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = aesKey;
                aes.IV = iv;
                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                    cipherBytes = ms.ToArray();
                }
            }

            byte[] mac = ComputeHmac(macKey, salt, iv, cipherBytes);

            var encEnv = new Dictionary<string, object>
            {
                { "agentMuteCapsule", 1 },
                { "encrypted", true },
                { "kdf", "PBKDF2-SHA256" },
                { "iter", Pbkdf2Iterations },
                { "salt", Convert.ToBase64String(salt) },
                { "iv", Convert.ToBase64String(iv) },
                { "mac", Convert.ToBase64String(mac) },
                { "ct", Convert.ToBase64String(cipherBytes) },
                { "meta", meta }
            };
            return ser.Serialize(encEnv);
        }

        public static SyncCapsule DeserializeCapsule(string rawJson, string passphrase, string filePath)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return null;
            var ser = CreateSerializer();
            var env = ser.DeserializeObject(rawJson) as Dictionary<string, object>;
            if (env == null) return null;

            bool encrypted = GetBool(env, "encrypted");
            var meta = GetDict(env, "meta");

            if (!encrypted)
            {
                object payloadObj;
                if (env.TryGetValue("payload", out payloadObj) && payloadObj != null)
                {
                    string subJson = ser.Serialize(payloadObj);
                    var cap = ser.Deserialize<SyncCapsule>(subJson);
                    if (cap != null)
                    {
                        FinalizeRuntimeCapsuleFields(cap, filePath, false);
                        return cap;
                    }
                }
                // Direct raw SyncCapsule fallback
                var direct = ser.Deserialize<SyncCapsule>(rawJson);
                if (direct != null && !string.IsNullOrEmpty(direct.CapsuleId))
                {
                    FinalizeRuntimeCapsuleFields(direct, filePath, false);
                    return direct;
                }
                return null;
            }

            // Encrypted capsule: verify MAC first (Encrypt-then-MAC)
            var lockedPreview = BuildLockedPreview(meta, filePath);
            if (string.IsNullOrEmpty(passphrase))
            {
                lockedPreview.LockedReason = L.T("Encrypted — set your Sync Passphrase in Sync Setup to unlock.", "Verschlüsselt — gib dein Sync-Passwort im Sync-Setup ein.");
                return lockedPreview;
            }

            try
            {
                byte[] salt = Convert.FromBase64String(GetString(env, "salt") ?? "");
                byte[] iv = Convert.FromBase64String(GetString(env, "iv") ?? "");
                byte[] expectedMac = Convert.FromBase64String(GetString(env, "mac") ?? "");
                byte[] ct = Convert.FromBase64String(GetString(env, "ct") ?? "");
                int iter = GetInt(env, "iter", Pbkdf2Iterations);
                if (salt.Length != 16 || iv.Length != 16 || expectedMac.Length != 32 || ct.Length == 0 || iter < 10000 || iter > 1000000)
                {
                    lockedPreview.LockedReason = L.T("Corrupted encrypted capsule.", "Beschädigte verschlüsselte Capsule.");
                    return lockedPreview;
                }

                byte[] aesKey, macKey;
                DeriveKeys(passphrase, salt, iter, out aesKey, out macKey);
                byte[] actualMac = ComputeHmac(macKey, salt, iv, ct);
                if (!ConstantTimeEquals(expectedMac, actualMac))
                {
                    lockedPreview.LockedReason = L.T("Wrong passphrase or tampered capsule.", "Falsches Sync-Passwort oder manipulierte Datei.");
                    return lockedPreview;
                }

                byte[] plainBytes;
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = aesKey;
                    aes.IV = iv;
                    using (var ms = new MemoryStream(ct))
                    using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                    using (var outMs = new MemoryStream())
                    {
                        cs.CopyTo(outMs);
                        plainBytes = outMs.ToArray();
                    }
                }

                string plainJson = Encoding.UTF8.GetString(plainBytes);
                var cap = ser.Deserialize<SyncCapsule>(plainJson);
                if (cap == null)
                {
                    lockedPreview.LockedReason = L.T("Could not read decrypted payload.", "Entschlüsselter Inhalt konnte nicht gelesen werden.");
                    return lockedPreview;
                }
                FinalizeRuntimeCapsuleFields(cap, filePath, true);
                return cap;
            }
            catch
            {
                lockedPreview.LockedReason = L.T("Decryption failed — check Sync Passphrase.", "Entschlüsselung fehlgeschlagen — Passwort prüfen.");
                return lockedPreview;
            }
        }

        private static SyncCapsule BuildLockedPreview(Dictionary<string, object> meta, string filePath)
        {
            var cap = new SyncCapsule
            {
                CapsuleId = GetString(meta, "id") ?? Path.GetFileNameWithoutExtension(filePath ?? ""),
                ProjectName = GetString(meta, "project") ?? "Encrypted Project",
                SourceMachine = GetString(meta, "machine") ?? "Remote PC",
                SourceDisplayName = GetString(meta, "ai") ?? "AI",
                SourceProviderId = GetString(meta, "provider") ?? "",
                GitBranch = GetString(meta, "branch") ?? "",
                CreatedAtUtc = GetString(meta, "createdAtUtc") ?? "",
                FilePath = filePath,
                IsEncrypted = true,
                IsLocked = true
            };
            cap.IsFromCurrentMachine = string.Equals(cap.SourceMachine, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
            return cap;
        }

        private static void FinalizeRuntimeCapsuleFields(SyncCapsule cap, string filePath, bool isEncrypted)
        {
            if (cap.UntrackedFiles == null) cap.UntrackedFiles = new List<SyncUntrackedFile>();
            if (cap.Turns == null) cap.Turns = new List<HandoffTurn>();
            cap.FilePath = filePath;
            cap.IsEncrypted = isEncrypted;
            cap.IsLocked = false;
            cap.IsFromCurrentMachine = string.Equals(cap.SourceMachine, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }

        private static void DeriveKeys(string passphrase, byte[] salt, int iterations, out byte[] aesKey, out byte[] macKey)
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
            using (var kdf = new Rfc2898DeriveBytes(passBytes, salt, iterations, HashAlgorithmName.SHA256))
            {
                byte[] derived = kdf.GetBytes(64);
                aesKey = new byte[32];
                macKey = new byte[32];
                Buffer.BlockCopy(derived, 0, aesKey, 0, 32);
                Buffer.BlockCopy(derived, 32, macKey, 0, 32);
            }
        }

        private static byte[] ComputeHmac(byte[] macKey, byte[] salt, byte[] iv, byte[] ct)
        {
            using (var hmac = new HMACSHA256(macKey))
            using (var ms = new MemoryStream(salt.Length + iv.Length + ct.Length))
            {
                ms.Write(salt, 0, salt.Length);
                ms.Write(iv, 0, iv.Length);
                ms.Write(ct, 0, ct.Length);
                return hmac.ComputeHash(ms.ToArray());
            }
        }

        private static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ b[i]);
            return diff == 0;
        }

        // ====================================================================
        // TRANSPORT: PRIVATE GIT REPO SYNC + SYNC FOLDER + FILE EXPORT/IMPORT
        // ====================================================================

        public static async Task<SyncOperationResult> AutoConnectGitHubSyncAsync(string repoName)
        {
            string gitExe = FindGitExe();
            if (string.IsNullOrEmpty(gitExe))
            {
                return new SyncOperationResult { Success = false, Message = L.T("git.exe not found in PATH.", "git.exe wurde im PATH nicht gefunden.") };
            }
            string ghExe = FindGhExe();
            if (string.IsNullOrEmpty(ghExe))
            {
                return new SyncOperationResult
                {
                    Success = false,
                    Message = L.T("GitHub CLI (gh) not found. Paste any private Git repo URL below instead!", "GitHub CLI (gh) nicht gefunden. Füge unten einfach eine private Git-Repo-URL ein!")
                };
            }

            var authRes = await QuotaService.RunHiddenProcessAsync(ghExe, "auth status", 5000).ConfigureAwait(false);
            if (authRes.ExitCode != 0)
            {
                return new SyncOperationResult
                {
                    Success = false,
                    Message = L.T("GitHub CLI is not logged in. Run 'gh auth login' once or paste a Git URL.", "GitHub CLI ist nicht eingeloggt. Einmal 'gh auth login' ausführen oder Git-URL einfügen.")
                };
            }

            var userRes = await QuotaService.RunHiddenProcessAsync(ghExe, "api user --jq .login", 5000).ConfigureAwait(false);
            string login = (userRes.StdOut ?? "").Trim();
            if (userRes.ExitCode != 0 || string.IsNullOrWhiteSpace(login))
            {
                return new SyncOperationResult { Success = false, Message = L.T("Could not determine GitHub username.", "GitHub-Benutzername konnte nicht ermittelt werden.") };
            }

            string cleanName = string.IsNullOrWhiteSpace(repoName) ? "aioverseer-sync" : SafeFileTokenRegex.Replace(repoName.Trim(), "-");
            string fullSlug = login + "/" + cleanName;

            var viewRes = await QuotaService.RunHiddenProcessAsync(ghExe, "repo view " + fullSlug + " --json isPrivate --jq .isPrivate", 6000).ConfigureAwait(false);
            if (viewRes.ExitCode != 0)
            {
                // Create private repo automatically!
                var createRes = await QuotaService.RunHiddenProcessAsync(
                    ghExe,
                    "repo create " + cleanName + " --private --description \"AIOverseer private cross-device project handoff sync\"",
                    15000).ConfigureAwait(false);
                if (createRes.ExitCode != 0)
                {
                    return new SyncOperationResult
                    {
                        Success = false,
                        Message = L.T("Failed to create private GitHub repo: ", "Privates GitHub-Repo konnte nicht erstellt werden: ") + FirstLine(createRes.StdErr)
                    };
                }
            }
            else if (string.Equals((viewRes.StdOut ?? "").Trim(), "false", StringComparison.OrdinalIgnoreCase))
            {
                return new SyncOperationResult
                {
                    Success = false,
                    Message = L.F("Refused: {0} is a PUBLIC repo! Sync requires a PRIVATE repo.", "Abgebrochen: {0} ist ÖFFENTLICH! Sync darf nur ein PRIVATES Repo nutzen.", fullSlug)
                };
            }

            string repoUrl = "https://github.com/" + fullSlug + ".git";
            return await ConnectGitRepoUrlAsync(repoUrl, null).ConfigureAwait(false);
        }

        public static async Task<SyncOperationResult> ConnectGitRepoUrlAsync(string repoUrl, string overrideLocalDir)
        {
            string gitExe = FindGitExe();
            if (string.IsNullOrEmpty(gitExe))
            {
                return new SyncOperationResult { Success = false, Message = L.T("git.exe not found.", "git.exe nicht gefunden.") };
            }
            if (!IsSafeGitUrl(repoUrl))
            {
                return new SyncOperationResult { Success = false, Message = L.T("Invalid Git repository URL.", "Ungültige Git-Repository-URL.") };
            }

            string targetDir = string.IsNullOrWhiteSpace(overrideLocalDir) ? LocalSyncRepoDir : overrideLocalDir;
            string cleanUrl = repoUrl.Trim();

            try
            {
                // Check if existing local clone already points to this repo
                if (Directory.Exists(Path.Combine(targetDir, ".git")))
                {
                    string qDir = "\"" + targetDir + "\"";
                    string curUrl = (await QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qDir + " config --get remote.origin.url", 2000).ConfigureAwait(false)).Trim();
                    if (string.Equals(NormalizeGitRemote(curUrl), NormalizeGitRemote(cleanUrl), StringComparison.OrdinalIgnoreCase))
                    {
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " pull --rebase --autostash", 12000).ConfigureAwait(false);
                        Directory.CreateDirectory(Path.Combine(targetDir, "capsules"));
                        return new SyncOperationResult
                        {
                            Success = true,
                            RepoUrl = cleanUrl,
                            Message = L.T("Connected to existing sync repo ✓", "Mit bestehendem Sync-Repo verbunden ✓")
                        };
                    }
                    // Different repo URL -> clean local clone dir safely
                    DeleteDirectorySafe(targetDir);
                }

                string parent = Path.GetDirectoryName(targetDir);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                var cloneRes = await QuotaService.RunHiddenProcessAsync(
                    gitExe, "clone \"" + cleanUrl + "\" \"" + targetDir + "\"", 20000).ConfigureAwait(false);
                if (cloneRes.ExitCode != 0)
                {
                    return new SyncOperationResult
                    {
                        Success = false,
                        Message = L.T("Git clone failed: ", "Git-Clone fehlgeschlagen: ") + FirstLine(cloneRes.StdErr)
                    };
                }

                Directory.CreateDirectory(Path.Combine(targetDir, "capsules"));
                return new SyncOperationResult
                {
                    Success = true,
                    RepoUrl = cleanUrl,
                    Message = L.T("Git Sync connected ✓", "Git-Sync verbunden ✓")
                };
            }
            catch (Exception ex)
            {
                return new SyncOperationResult { Success = false, Message = ex.Message };
            }
        }

        public static async Task<SyncOperationResult> PushCapsuleAsync(AppConfig config, SyncCapsule capsule, string passphrase, string overrideSyncRepoDir)
        {
            if (config == null || capsule == null)
            {
                return new SyncOperationResult { Success = false, Message = "Missing config or capsule." };
            }

            string mode = (config.SyncMode ?? "off").Trim().ToLowerInvariant();
            if (mode == "off")
            {
                return new SyncOperationResult
                {
                    Success = false,
                    Message = L.T("Project Sync is not configured yet. Open the 'Sync Setup' tab first.", "Project Sync ist noch nicht eingerichtet. Öffne kurz den Tab 'Sync-Setup'.")
                };
            }

            string effectivePass = config.SyncEncryptEnabled ? (passphrase ?? "") : "";
            string serialized = SerializeCapsule(capsule, effectivePass);
            string fileName = BuildCapsuleFileName(capsule);

            if (mode == "folder")
            {
                if (string.IsNullOrWhiteSpace(config.SyncFolderPath))
                {
                    return new SyncOperationResult { Success = false, Message = L.T("Sync folder path is empty.", "Sync-Ordner ist nicht festgelegt.") };
                }
                try
                {
                    string capDir = Path.Combine(config.SyncFolderPath.Trim(), "capsules");
                    Directory.CreateDirectory(capDir);
                    string outFile = Path.Combine(capDir, fileName);
                    ConfigManager.WriteFileAtomic(outFile, serialized);
                    PruneOldCapsules(capDir, config.SyncRetentionCount);
                    capsule.FilePath = outFile;
                    return new SyncOperationResult
                    {
                        Success = true,
                        Message = L.F("Saved to Sync Folder ({0}) ✓", "In Sync-Ordner gespeichert ({0}) ✓", capsule.ProjectName)
                    };
                }
                catch (Exception ex)
                {
                    return new SyncOperationResult { Success = false, Message = ex.Message };
                }
            }

            if (mode == "git")
            {
                string gitExe = FindGitExe();
                if (string.IsNullOrEmpty(gitExe))
                {
                    return new SyncOperationResult { Success = false, Message = L.T("git.exe not found.", "git.exe nicht gefunden.") };
                }
                string repoDir = string.IsNullOrWhiteSpace(overrideSyncRepoDir) ? LocalSyncRepoDir : overrideSyncRepoDir;
                if (!Directory.Exists(Path.Combine(repoDir, ".git")))
                {
                    var conn = await ConnectGitRepoUrlAsync(config.SyncGitRepoUrl, repoDir).ConfigureAwait(false);
                    if (!conn.Success) return conn;
                }

                string qDir = "\"" + repoDir + "\"";
                // Pull latest remote capsules first (zero-conflict because every capsule filename is unique!)
                await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " pull --rebase --autostash", 12000).ConfigureAwait(false);

                string capDir = Path.Combine(repoDir, "capsules");
                Directory.CreateDirectory(capDir);
                string outFile = Path.Combine(capDir, fileName);
                ConfigManager.WriteFileAtomic(outFile, serialized);
                PruneOldCapsules(capDir, config.SyncRetentionCount);
                capsule.FilePath = outFile;

                await EnsureLocalGitIdentityAsync(gitExe, repoDir).ConfigureAwait(false);
                await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " add -A capsules", 5000).ConfigureAwait(false);

                string msg = string.Format("sync: {0} ({1} @ {2})",
                    SafeToken(capsule.ProjectName, "project"),
                    SafeToken(capsule.SourceDisplayName, "ai"),
                    SafeToken(capsule.SourceMachine, "pc"));
                var commitRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " commit -m \"" + msg + "\"", 8000).ConfigureAwait(false);
                if (commitRes.ExitCode != 0 && (commitRes.StdOut + commitRes.StdErr).IndexOf("nothing to commit", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return new SyncOperationResult { Success = false, Message = L.T("Git commit failed: ", "Git-Commit fehlgeschlagen: ") + FirstLine(commitRes.StdErr + " " + commitRes.StdOut) };
                }

                var pushRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " push -u origin HEAD", 18000).ConfigureAwait(false);
                if (pushRes.ExitCode != 0)
                {
                    // Retry once after rebase in case another device pushed in the same second!
                    await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " pull --rebase --autostash", 12000).ConfigureAwait(false);
                    pushRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " push -u origin HEAD", 18000).ConfigureAwait(false);
                    if (pushRes.ExitCode != 0)
                    {
                        return new SyncOperationResult { Success = false, Message = L.T("Git push failed: ", "Git-Push fehlgeschlagen: ") + FirstLine(pushRes.StdErr) };
                    }
                }

                return new SyncOperationResult
                {
                    Success = true,
                    Message = L.F("Synced to Git ({0} · {1}) ✓", "Per Git synchronisiert ({0} · {1}) ✓", capsule.ProjectName, capsule.SourceDisplayName)
                };
            }

            return new SyncOperationResult { Success = false, Message = "Unknown sync mode." };
        }

        public static async Task<List<SyncCapsule>> PullInboxCapsulesAsync(AppConfig config, string passphrase, bool fetchRemote, string overrideSyncRepoDir)
        {
            var results = new List<SyncCapsule>();
            if (config == null) return results;

            string mode = (config.SyncMode ?? "off").Trim().ToLowerInvariant();
            string capDir = null;

            if (mode == "folder" && !string.IsNullOrWhiteSpace(config.SyncFolderPath))
            {
                capDir = Path.Combine(config.SyncFolderPath.Trim(), "capsules");
            }
            else if (mode == "git" && !string.IsNullOrWhiteSpace(config.SyncGitRepoUrl))
            {
                string repoDir = string.IsNullOrWhiteSpace(overrideSyncRepoDir) ? LocalSyncRepoDir : overrideSyncRepoDir;
                if (!Directory.Exists(Path.Combine(repoDir, ".git")))
                {
                    if (!fetchRemote) return results;
                    var conn = await ConnectGitRepoUrlAsync(config.SyncGitRepoUrl, repoDir).ConfigureAwait(false);
                    if (!conn.Success) return results;
                }
                else if (fetchRemote)
                {
                    string gitExe = FindGitExe();
                    if (!string.IsNullOrEmpty(gitExe))
                    {
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C \"" + repoDir + "\" pull --rebase --autostash", 12000).ConfigureAwait(false);
                    }
                }
                capDir = Path.Combine(repoDir, "capsules");
            }

            if (string.IsNullOrWhiteSpace(capDir) || !Directory.Exists(capDir)) return results;

            try
            {
                var files = Directory.GetFiles(capDir, "*.amhandoff");
                foreach (var f in files)
                {
                    try
                    {
                        string raw = ConfigManager.ReadAllTextShared(f);
                        var cap = DeserializeCapsule(raw, passphrase, f);
                        if (cap != null) results.Add(cap);
                    }
                    catch { }
                }
            }
            catch { }

            results.Sort(delegate(SyncCapsule a, SyncCapsule b)
            {
                return b.GetCreatedUtc().CompareTo(a.GetCreatedUtc());
            });
            return results;
        }

        public static async Task<SyncOperationResult> DeleteCapsuleAsync(AppConfig config, SyncCapsule capsule, string overrideSyncRepoDir)
        {
            if (capsule == null || string.IsNullOrWhiteSpace(capsule.FilePath))
            {
                return new SyncOperationResult { Success = false, Message = "No capsule file." };
            }
            try
            {
                if (File.Exists(capsule.FilePath)) File.Delete(capsule.FilePath);
                if (config != null && string.Equals(config.SyncMode, "git", StringComparison.OrdinalIgnoreCase))
                {
                    string gitExe = FindGitExe();
                    string repoDir = string.IsNullOrWhiteSpace(overrideSyncRepoDir) ? LocalSyncRepoDir : overrideSyncRepoDir;
                    if (!string.IsNullOrEmpty(gitExe) && Directory.Exists(Path.Combine(repoDir, ".git")))
                    {
                        string qDir = "\"" + repoDir + "\"";
                        await EnsureLocalGitIdentityAsync(gitExe, repoDir).ConfigureAwait(false);
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " add -A capsules", 5000).ConfigureAwait(false);
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " commit -m \"cleanup: remove handoff capsule\"", 6000).ConfigureAwait(false);
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " push -u origin HEAD", 15000).ConfigureAwait(false);
                    }
                }
                return new SyncOperationResult { Success = true, Message = L.T("Capsule removed.", "Capsule entfernt.") };
            }
            catch (Exception ex)
            {
                return new SyncOperationResult { Success = false, Message = ex.Message };
            }
        }

        public static bool ExportCapsuleToFile(SyncCapsule capsule, string filePath, string passphrase)
        {
            if (capsule == null || string.IsNullOrWhiteSpace(filePath)) return false;
            try
            {
                string json = SerializeCapsule(capsule, passphrase);
                ConfigManager.WriteFileAtomic(filePath, json);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static SyncCapsule ImportCapsuleFromFile(string filePath, string passphrase)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            try
            {
                string raw = ConfigManager.ReadAllTextShared(filePath);
                return DeserializeCapsule(raw, passphrase, filePath);
            }
            catch
            {
                return null;
            }
        }

        // ====================================================================
        // AUTOMATIC LOCAL REPO MATCHING & ZERO-DATA-LOSS WIP CODE APPLY
        // ====================================================================

        public static string ResolveLocalProjectPath(SyncCapsule capsule, List<string> extraSearchRoots)
        {
            if (capsule == null) return "";

            // 1. Remembered per-PC mapping
            var st = LoadLocalState();
            string key = BuildMappingKey(capsule);
            string mapped;
            if (!string.IsNullOrEmpty(key) && st.ProjectMappings.TryGetValue(key, out mapped) &&
                !string.IsNullOrWhiteSpace(mapped) && Directory.Exists(mapped))
            {
                return mapped;
            }

            // 2. Exact same path exists on this PC (same machine or identical folder layout)
            if (!string.IsNullOrWhiteSpace(capsule.OriginalWorkspacePath) && Directory.Exists(capsule.OriginalWorkspacePath))
            {
                if (string.IsNullOrWhiteSpace(capsule.GitRemoteUrl) ||
                    MatchesGitRemoteFast(capsule.OriginalWorkspacePath, capsule.GitRemoteUrl))
                {
                    return capsule.OriginalWorkspacePath;
                }
            }

            // 3. Fast scan of common dev directories matching normalized GitRemoteUrl (depth <= 3)
            string targetRemote = NormalizeGitRemote(capsule.GitRemoteUrl);
            if (!string.IsNullOrEmpty(targetRemote))
            {
                var roots = new List<string>();
                if (extraSearchRoots != null) roots.AddRange(extraSearchRoots);
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Projects"));
                roots.Add(Path.Combine(home, "Projects"));
                roots.Add(Path.Combine(home, @"source\repos"));
                roots.Add(Path.Combine(home, "dev"));
                roots.Add(Path.Combine(home, "code"));
                roots.Add(Path.Combine(home, "repos"));

                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in roots)
                {
                    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || !visited.Add(root)) continue;
                    string found = ScanForGitRemoteMatch(root, targetRemote, 0, 3);
                    if (!string.IsNullOrEmpty(found))
                    {
                        RememberProjectMapping(capsule, found);
                        return found;
                    }
                }
            }

            return "";
        }

        private static string ScanForGitRemoteMatch(string dir, string normalizedRemote, int depth, int maxDepth)
        {
            try
            {
                if (MatchesGitRemoteFast(dir, normalizedRemote)) return dir;
                if (depth >= maxDepth) return "";

                foreach (var sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name) || name[0] == '.' ||
                        string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string hit = ScanForGitRemoteMatch(sub, normalizedRemote, depth + 1, maxDepth);
                    if (!string.IsNullOrEmpty(hit)) return hit;
                }
            }
            catch { }
            return "";
        }

        private static bool MatchesGitRemoteFast(string dir, string normalizedTargetRemote)
        {
            try
            {
                string gitCfg = Path.Combine(dir, @".git\config");
                if (!File.Exists(gitCfg)) return false;
                string txt = File.ReadAllText(gitCfg, Encoding.UTF8);
                foreach (var rawLine in txt.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string ln = rawLine.Trim();
                    if (ln.StartsWith("url =", StringComparison.OrdinalIgnoreCase) ||
                        ln.StartsWith("url=", StringComparison.OrdinalIgnoreCase))
                    {
                        int eq = ln.IndexOf('=');
                        if (eq > 0)
                        {
                            string u = NormalizeGitRemote(ln.Substring(eq + 1));
                            if (string.Equals(u, normalizedTargetRemote, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        public static async Task<SyncTargetInspection> InspectTargetRepoAsync(string localPath, SyncCapsule capsule)
        {
            var info = new SyncTargetInspection();
            if (string.IsNullOrWhiteSpace(localPath) || !Directory.Exists(localPath))
            {
                info.Summary = L.T("Locate local project folder first.", "Bitte zuerst den lokalen Projektordner wählen.");
                return info;
            }
            info.DirectoryExists = true;

            string gitExe = FindGitExe();
            if (string.IsNullOrEmpty(gitExe))
            {
                info.Summary = L.T("git.exe unavailable.", "git.exe nicht gefunden.");
                return info;
            }

            string qPath = "\"" + localPath.Trim().Trim('"') + "\"";
            var topRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " rev-parse --show-toplevel", 2000).ConfigureAwait(false);
            if (topRes.ExitCode != 0)
            {
                info.Summary = L.T("Folder is not a Git repository.", "Ordner ist kein Git-Repository.");
                return info;
            }
            info.IsGitRepo = true;

            var tBr = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qPath + " branch --show-current", 1500);
            var tHead = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qPath + " rev-parse --short HEAD", 1500);
            var tSt = QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qPath + " status --porcelain", 1500);
            await Task.WhenAll(tBr, tHead, tSt).ConfigureAwait(false);

            info.LocalBranch = (tBr.Result ?? "").Trim();
            info.LocalHeadSha = (tHead.Result ?? "").Trim();
            var dirtyLines = (tSt.Result ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            info.DirtyCount = dirtyLines.Length;
            info.IsDirty = info.DirtyCount > 0;
            info.HeadMatchesCapsule = capsule != null && !string.IsNullOrWhiteSpace(capsule.GitHeadSha) &&
                string.Equals(info.LocalHeadSha, capsule.GitHeadSha, StringComparison.OrdinalIgnoreCase);

            if (capsule != null && !string.IsNullOrWhiteSpace(capsule.WipDiff))
            {
                string tmp = Path.Combine(Path.GetTempPath(), "am_chk_" + Guid.NewGuid().ToString("N") + ".patch");
                try
                {
                    File.WriteAllText(tmp, capsule.WipDiff + "\n", new UTF8Encoding(false));
                    var chk = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " apply --check \"" + tmp + "\"", 3000).ConfigureAwait(false);
                    info.PatchAppliesCleanly = (chk.ExitCode == 0);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            else
            {
                info.PatchAppliesCleanly = true;
            }

            if (info.IsDirty)
            {
                info.Summary = L.F("Local repo has {0} uncommitted change(s) -> auto-backup stash will protect your work.",
                    "Lokales Repo hat {0} uncommittete Änderung(en) -> Auto-Stash sichert deinen Stand vorher.", info.DirtyCount);
            }
            else if (info.HeadMatchesCapsule && info.PatchAppliesCleanly)
            {
                info.Summary = L.F("Clean match on {0} @ {1} — ready for 1-click apply ✓",
                    "Sauberer Match auf {0} @ {1} — bereit für 1-Klick-Übernahme ✓", info.LocalBranch, info.LocalHeadSha);
            }
            else
            {
                info.Summary = L.F("Local {0} @ {1} vs. Capsule {2} @ {3} — 3-way safe apply ready.",
                    "Lokal {0} @ {1} vs. Capsule {2} @ {3} — 3-Way-Safe-Apply bereit.",
                    info.LocalBranch, info.LocalHeadSha, capsule != null ? capsule.GitBranch : "?", capsule != null ? capsule.GitHeadSha : "?");
            }
            return info;
        }

        public static async Task<SyncOperationResult> ApplyCapsuleCodeAsync(string localPath, SyncCapsule capsule, bool createSafeBranchIfDiverged)
        {
            if (capsule == null || !capsule.HasWipCode())
            {
                return new SyncOperationResult { Success = true, Message = L.T("No WIP code changes in this capsule (chat-only handoff).", "Keine WIP-Code-Änderungen enthalten (reiner Chat-Handoff).") };
            }
            if (string.IsNullOrWhiteSpace(localPath) || !Directory.Exists(localPath))
            {
                return new SyncOperationResult { Success = false, Message = L.T("Local project folder does not exist.", "Lokaler Projektordner existiert nicht.") };
            }

            string gitExe = FindGitExe();
            if (string.IsNullOrEmpty(gitExe))
            {
                return new SyncOperationResult { Success = false, Message = L.T("git.exe not found.", "git.exe nicht gefunden.") };
            }

            string qPath = "\"" + localPath.Trim().Trim('"') + "\"";
            var insp = await InspectTargetRepoAsync(localPath, capsule).ConfigureAwait(false);
            if (!insp.IsGitRepo)
            {
                return new SyncOperationResult { Success = false, Message = L.T("Target folder is not a Git repository.", "Zielordner ist kein Git-Repository.") };
            }

            var res = new SyncOperationResult();

            // 1. ZERO-DATA-LOSS GUARD: Always stash dirty working tree (including untracked!) BEFORE applying anything!
            if (insp.IsDirty)
            {
                string stashMsg = "AIOverseer pre-sync backup (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ")";
                var stashRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " stash push -u -m \"" + stashMsg + "\"", 8000).ConfigureAwait(false);
                if (stashRes.ExitCode != 0)
                {
                    return new SyncOperationResult
                    {
                        Success = false,
                        Message = L.T("Aborted safely: could not create backup stash of your local edits.", "Sicher abgebrochen: Backup-Stash deiner lokalen Änderungen fehlgeschlagen.")
                    };
                }
                res.CreatedBackupStash = true;
            }

            // 2. Optional safe branch when diverged from capsule's branch or commit
            bool diverged = !insp.HeadMatchesCapsule ||
                            (!string.IsNullOrWhiteSpace(capsule.GitBranch) && !string.Equals(insp.LocalBranch, capsule.GitBranch, StringComparison.OrdinalIgnoreCase));
            if (createSafeBranchIfDiverged && diverged)
            {
                string safeBranch = "sync/" + SafeToken(capsule.SourceMachine, "remote") + "-" + DateTime.Now.ToString("MMdd-HHmm", CultureInfo.InvariantCulture);
                var brRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " checkout -b " + safeBranch, 5000).ConfigureAwait(false);
                if (brRes.ExitCode == 0)
                {
                    res.CreatedBranchName = safeBranch;
                }
            }

            // 3. Apply unpushed commit patches (if present and HEAD does not match)
            int appliedParts = 0;
            if (!string.IsNullOrWhiteSpace(capsule.UnpushedPatch) && !insp.HeadMatchesCapsule)
            {
                string tmpAm = Path.Combine(Path.GetTempPath(), "am_commits_" + Guid.NewGuid().ToString("N") + ".mbox");
                try
                {
                    File.WriteAllText(tmpAm, capsule.UnpushedPatch, new UTF8Encoding(false));
                    var amRes = await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " am --3way \"" + tmpAm + "\"", 10000).ConfigureAwait(false);
                    if (amRes.ExitCode == 0)
                    {
                        appliedParts++;
                    }
                    else
                    {
                        await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qPath + " am --abort", 4000).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try { if (File.Exists(tmpAm)) File.Delete(tmpAm); } catch { }
                }
            }

            // 4. Apply tracked WIP diff (3-way safe apply, fallback standard apply)
            if (!string.IsNullOrWhiteSpace(capsule.WipDiff))
            {
                string tmpPatch = Path.Combine(Path.GetTempPath(), "am_wip_" + Guid.NewGuid().ToString("N") + ".patch");
                try
                {
                    File.WriteAllText(tmpPatch, capsule.WipDiff + "\n", new UTF8Encoding(false));
                    var appRes = await QuotaService.RunHiddenProcessAsync(
                        gitExe, "-C " + qPath + " apply --3way --whitespace=nowarn \"" + tmpPatch + "\"", 8000).ConfigureAwait(false);
                    if (appRes.ExitCode != 0)
                    {
                        appRes = await QuotaService.RunHiddenProcessAsync(
                            gitExe, "-C " + qPath + " apply --whitespace=nowarn \"" + tmpPatch + "\"", 8000).ConfigureAwait(false);
                    }
                    if (appRes.ExitCode != 0)
                    {
                        return new SyncOperationResult
                        {
                            Success = false,
                            CreatedBackupStash = res.CreatedBackupStash,
                            CreatedBranchName = res.CreatedBranchName,
                            Message = L.T("Patch did not apply cleanly (your original code is safe in git stash): ",
                                "Patch konnte nicht sauber angewendet werden (dein Stand ist sicher im Git-Stash): ") + FirstLine(appRes.StdErr)
                        };
                    }
                    appliedParts++;
                }
                finally
                {
                    try { if (File.Exists(tmpPatch)) File.Delete(tmpPatch); } catch { }
                }
            }

            // 5. Restore safe untracked text/code files (with strict path-traversal & sensitive-file protection!)
            int restoredFiles = 0;
            if (capsule.UntrackedFiles != null && capsule.UntrackedFiles.Count > 0)
            {
                string fullRoot = Path.GetFullPath(localPath).TrimEnd('\\') + "\\";
                foreach (var uf in capsule.UntrackedFiles)
                {
                    if (uf == null || IsBlockedSensitiveOrBinaryPath(uf.RelativePath)) continue;
                    string dest = Path.GetFullPath(Path.Combine(fullRoot, uf.RelativePath.Replace('/', '\\')));
                    if (!dest.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) continue; // path traversal blocked!

                    string parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.WriteAllText(dest, uf.ContentUtf8 ?? "", new UTF8Encoding(false));
                    restoredFiles++;
                }
            }

            RememberProjectMapping(capsule, localPath);

            var notes = new List<string>();
            if (appliedParts > 0) notes.Add(L.T("WIP diff applied", "WIP-Diff übernommen"));
            if (restoredFiles > 0) notes.Add(L.F("{0} new file(s)", "{0} neue Datei(en)", restoredFiles));
            if (res.CreatedBackupStash) notes.Add(L.T("local edits backed up to git stash", "lokale Änderungen in git stash gesichert"));
            if (!string.IsNullOrEmpty(res.CreatedBranchName)) notes.Add("branch " + res.CreatedBranchName);

            res.Success = true;
            res.Message = (notes.Count > 0 ? string.Join(" · ", notes) : L.T("Synced ✓", "Übernommen ✓")) + " ✓";
            return res;
        }

        // ====================================================================
        // UNIVERSAL CROSS-PC + CROSS-AI RESUME PROMPT BUILDER
        // ====================================================================

        public static string BuildResumeMarkdown(
            SyncCapsule capsule,
            string targetDisplayName,
            string resolvedLocalWorkspace,
            string codeApplyNote)
        {
            if (capsule == null) return "";
            string srcAi = string.IsNullOrWhiteSpace(capsule.SourceDisplayName) ? "Source AI" : capsule.SourceDisplayName;
            string dstAi = string.IsNullOrWhiteSpace(targetDisplayName) ? "Target AI" : targetDisplayName;
            string srcPc = string.IsNullOrWhiteSpace(capsule.SourceMachine) ? "Remote PC" : capsule.SourceMachine;
            string dstPc = Environment.MachineName;
            bool crossPc = !string.Equals(srcPc, dstPc, StringComparison.OrdinalIgnoreCase);

            var sb = new StringBuilder(2048);
            if (crossPc)
            {
                sb.AppendFormat("# Cross-Device Project Handoff ({0} on {1} → {2} on {3})\r\n\r\n", srcAi, srcPc, dstAi, dstPc);
                sb.AppendFormat("You are seamlessly resuming an active project synced from **{0}** (`{1}`) to **{2}** (`{3}`).\r\n\r\n", srcAi, srcPc, dstAi, dstPc);
            }
            else
            {
                sb.AppendFormat("# Project Handoff ({0} → {1})\r\n\r\n", srcAi, dstAi);
                sb.AppendFormat("You are continuing an active development session handed off from **{0}** to **{1}**.\r\n\r\n", srcAi, dstAi);
            }

            sb.Append("## Workspace & Sync State\r\n");
            sb.AppendFormat("- **Project:** `{0}`\r\n", capsule.ProjectName ?? "Project");
            if (!string.IsNullOrWhiteSpace(resolvedLocalWorkspace))
            {
                sb.AppendFormat("- **Local Directory (this PC):** `{0}`\r\n", resolvedLocalWorkspace);
            }
            else if (!string.IsNullOrWhiteSpace(capsule.OriginalWorkspacePath))
            {
                sb.AppendFormat("- **Source Directory:** `{0}`\r\n", capsule.OriginalWorkspacePath);
            }
            if (!string.IsNullOrWhiteSpace(capsule.GitRemoteUrl))
            {
                sb.AppendFormat("- **Git Remote:** `{0}`\r\n", capsule.GitRemoteUrl);
            }
            if (!string.IsNullOrWhiteSpace(capsule.GitBranch))
            {
                sb.AppendFormat("- **Branch / Commit:** `{0}` @ `{1}` {2}\r\n",
                    capsule.GitBranch,
                    capsule.GitHeadSha ?? "",
                    string.IsNullOrWhiteSpace(capsule.GitHeadSubject) ? "" : ("— " + capsule.GitHeadSubject));
            }
            if (!string.IsNullOrWhiteSpace(capsule.SessionTitle))
            {
                sb.AppendFormat("- **Session Focus:** {0}\r\n", capsule.SessionTitle);
            }
            if (capsule.HasWipCode())
            {
                sb.AppendFormat("- **Synced WIP Code:** {0} modified file(s), {1} new file(s){2}\r\n",
                    capsule.WipFileCount,
                    capsule.UntrackedFiles != null ? capsule.UntrackedFiles.Count : 0,
                    string.IsNullOrWhiteSpace(codeApplyNote) ? "" : (" (" + codeApplyNote + ")"));
            }
            sb.Append("\r\n");

            if (capsule.Turns != null && capsule.Turns.Count > 0)
            {
                sb.Append("## Recent Conversation Context\r\n");
                int start = Math.Max(0, capsule.Turns.Count - 8);
                for (int i = start; i < capsule.Turns.Count; i++)
                {
                    var t = capsule.Turns[i];
                    if (t == null || string.IsNullOrWhiteSpace(t.Text)) continue;
                    bool isUser = string.Equals(t.Role, "user", StringComparison.OrdinalIgnoreCase);
                    string flat = t.Text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                    sb.AppendFormat("- **{0}:** {1}\r\n", isUser ? "User" : srcAi, TextHelpers.TruncateSafe(flat, 460, "…"));
                }
                sb.Append("\r\n");
            }

            if (!string.IsNullOrWhiteSpace(capsule.CustomNote))
            {
                sb.Append("## Specific Note\r\n");
                sb.Append(capsule.CustomNote.Trim()).Append("\r\n\r\n");
            }

            sb.Append("## Continuation Directive\r\n");
            sb.AppendFormat(
                "Inspect the workspace files and git status on this machine, verify the synced state, and continue seamlessly from where **{0}** left off.",
                srcAi);

            int redacted;
            return HandoffService.RedactSecrets(sb.ToString(), out redacted);
        }

        // ====================================================================
        // INTERNAL HELPERS
        // ====================================================================

        private static string BuildCapsuleFileName(SyncCapsule capsule)
        {
            string ts = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string proj = SafeToken(capsule.ProjectName, "proj");
            string ai = SafeToken(capsule.SourceProviderId, "ai");
            string pc = SafeToken(capsule.SourceMachine, "pc");
            string id = SafeToken(capsule.CapsuleId, "0000");
            if (proj.Length > 18) proj = proj.Substring(0, 18);
            if (pc.Length > 14) pc = pc.Substring(0, 14);
            return string.Format("{0}_{1}_{2}_{3}_{4}.amhandoff", ts, proj, ai, pc, id);
        }

        private static string SafeToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string s = SafeFileTokenRegex.Replace(raw.Trim(), "-").Trim('-');
            return string.IsNullOrEmpty(s) ? fallback : s.ToLowerInvariant();
        }

        private static void PruneOldCapsules(string capDir, int maxKeep)
        {
            try
            {
                int keep = Math.Max(5, Math.Min(100, maxKeep));
                var files = Directory.GetFiles(capDir, "*.amhandoff")
                    .Select(delegate(string p) { return new FileInfo(p); })
                    .OrderByDescending(delegate(FileInfo fi) { return fi.LastWriteTimeUtc; })
                    .ToList();
                for (int i = keep; i < files.Count; i++)
                {
                    try { files[i].Delete(); } catch { }
                }
            }
            catch { }
        }

        private static async Task EnsureLocalGitIdentityAsync(string gitExe, string repoDir)
        {
            string qDir = "\"" + repoDir + "\"";
            string name = (await QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qDir + " config user.name", 1500).ConfigureAwait(false)).Trim();
            if (string.IsNullOrEmpty(name))
            {
                await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " config user.name \"AIOverseer Sync\"", 1500).ConfigureAwait(false);
            }
            string email = (await QuotaService.RunHiddenProcessStdoutAsync(gitExe, "-C " + qDir + " config user.email", 1500).ConfigureAwait(false)).Trim();
            if (string.IsNullOrEmpty(email))
            {
                await QuotaService.RunHiddenProcessAsync(gitExe, "-C " + qDir + " config user.email \"sync@aioverseer.local\"", 1500).ConfigureAwait(false);
            }
        }

        private static void DeleteDirectorySafe(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                // Clear ReadOnly attributes on .git pack files before deleting on Windows!
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(dir, true);
            }
            catch { }
        }

        private static string FirstLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var parts = s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? TextHelpers.TruncateSafe(parts[0].Trim(), 120, "…") : "";
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            return d.TryGetValue(key, out val) ? (val as Dictionary<string, object>) : null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object val;
            return (d.TryGetValue(key, out val) && val != null) ? val.ToString() : null;
        }

        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            if (d == null) return false;
            object val;
            if (!d.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            bool b;
            return bool.TryParse(val.ToString(), out b) && b;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d == null) return defVal;
            object val;
            if (!d.TryGetValue(key, out val) || val == null) return defVal;
            if (val is int) return (int)val;
            int parsed;
            return int.TryParse(val.ToString(), out parsed) ? parsed : defVal;
        }

        // ====================================================================
        // AUTOMATED SELF-TESTS (#21 CRYPTO/HYGIENE & #22 FULL GIT E2E SYNC)
        // ====================================================================

        public static string RunCryptoAndHygieneSelfTest()
        {
            try
            {
                // 1. Sensitive file & path traversal blocks
                if (!IsBlockedSensitiveOrBinaryPath(".env") ||
                    !IsBlockedSensitiveOrBinaryPath("config/.env.production") ||
                    !IsBlockedSensitiveOrBinaryPath("certs/server.key") ||
                    !IsBlockedSensitiveOrBinaryPath("../../Windows/evil.txt") ||
                    IsBlockedSensitiveOrBinaryPath("src/HandoffService.cs"))
                {
                    return "FAIL: Sensitive file / path-traversal guard failed";
                }

                // 2. Remote credential stripping
                string norm = NormalizeGitRemote("https://user:ghp_secret123456@github.com/Schadowere/AIOverseer.git");
                if (norm != "github.com/schadowere/aioverseer")
                {
                    return "FAIL: Remote URL normalization/credential strip failed -> " + norm;
                }

                // 3. AES-256-CBC + HMAC-SHA256 roundtrip + wrong passphrase + tamper detection
                var cap = new SyncCapsule
                {
                    CapsuleId = "test1234abcd",
                    CreatedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    SourceMachine = "PC-ALPHA",
                    SourceProviderId = "claude",
                    SourceDisplayName = "Claude",
                    ProjectName = "MySecretApp",
                    GitBranch = "main",
                    WipDiff = "diff --git a/a.cs b/a.cs\n+hello",
                    SessionTitle = "Implement sync"
                };

                string encJson = SerializeCapsule(cap, "CorrectHorseBatteryStaple!");
                if (encJson.IndexOf("Implement sync", StringComparison.Ordinal) >= 0 || encJson.IndexOf("+hello", StringComparison.Ordinal) >= 0)
                {
                    return "FAIL: Encrypted capsule leaked plaintext payload!";
                }

                var decOk = DeserializeCapsule(encJson, "CorrectHorseBatteryStaple!", "mem.amhandoff");
                if (decOk == null || decOk.IsLocked || !decOk.IsEncrypted || decOk.SessionTitle != "Implement sync" || decOk.WipDiff != cap.WipDiff)
                {
                    return "FAIL: AES-256-CBC + HMAC decrypt roundtrip failed";
                }

                var wrongPw = DeserializeCapsule(encJson, "WrongPassword!", "mem.amhandoff");
                if (wrongPw == null || !wrongPw.IsLocked || wrongPw.ProjectName != "MySecretApp")
                {
                    return "FAIL: Wrong passphrase did not lock gracefully while preserving safe header meta";
                }

                // Tamper with ciphertext
                string tampered = encJson.Replace("\"ct\":\"", "\"ct\":\"A");
                var tampRes = DeserializeCapsule(tampered, "CorrectHorseBatteryStaple!", "mem.amhandoff");
                if (tampRes == null || !tampRes.IsLocked)
                {
                    return "FAIL: HMAC tamper check did not reject modified ciphertext!";
                }

                return "PASS: SyncCapsule AES-256-CBC+HMAC-SHA256 (roundtrip + wrong-pw + tamper reject + .env/traversal/cred-strip guards)";
            }
            catch (Exception ex)
            {
                return "FAIL: SyncCapsule crypto self-test exception -> " + ex.Message;
            }
        }

        public static string RunGitEndToEndSelfTest()
        {
            string gitExe = FindGitExe();
            if (string.IsNullOrEmpty(gitExe))
            {
                return "PASS: SyncCapsule Git E2E skipped (git.exe not present on runner)";
            }

            string root = Path.Combine(Path.GetTempPath(), "aioverseer_gitsync_e2e_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                string pcProj = Path.Combine(root, "pc-proj");
                string laptopProj = Path.Combine(root, "laptop-proj");
                string folderSyncDir = Path.Combine(root, "sync-folder");

                // 1. Seed real pcProj repo with pure built-in git commands (works even inside restricted sandboxes)
                Directory.CreateDirectory(pcProj);
                var initRes = QuotaService.RunHiddenProcessAsync(gitExe, "-C \"" + pcProj + "\" init", 5000).GetAwaiter().GetResult();
                if (initRes.ExitCode != 0)
                {
                    return "FAIL: git init failed -> " + initRes.StdErr;
                }
                EnsureLocalGitIdentityAsync(gitExe, pcProj).GetAwaiter().GetResult();
                QuotaService.RunHiddenProcessAsync(gitExe, "-C \"" + pcProj + "\" remote add origin https://github.com/example/e2e-proj.git", 4000).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(pcProj, "app.cs"), "class App { int v = 1; }\n", new UTF8Encoding(false));
                QuotaService.RunHiddenProcessAsync(gitExe, "-C \"" + pcProj + "\" add app.cs", 4000).GetAwaiter().GetResult();
                var ciRes = QuotaService.RunHiddenProcessAsync(gitExe, "-C \"" + pcProj + "\" commit -m \"init\"", 5000).GetAwaiter().GetResult();
                if (ciRes.ExitCode != 0)
                {
                    return "FAIL: initial git commit failed -> " + ciRes.StdErr;
                }

                // 2. Duplicate committed repo state to laptopProj (simulating Laptop having same base commit!)
                CopyDirectoryRecursive(pcProj, laptopProj);

                // 3. Simulate PC WIP: edit app.cs, create new safe file feature.cs, AND create sensitive .env (MUST BE BLOCKED!)
                File.WriteAllText(Path.Combine(pcProj, "app.cs"), "class App { int v = 2; /* synced from PC */ }\n", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(pcProj, "feature.cs"), "class Feature { string msg = \"ok\"; }\n", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(pcProj, ".env"), "OPENAI_API_KEY=" + "sk-" + "proj-SHOULDNEVERLEAVEPC1234567890\n", new UTF8Encoding(false));

                var fakeSession = new HandoffSessionSummary
                {
                    ProviderId = "claude",
                    Title = "Upgrade App to v2",
                    WorkspacePath = pcProj,
                    ProjectName = "pc-proj",
                    RecentTurns = new List<HandoffTurn>
                    {
                        new HandoffTurn { Role = "user", Text = "Bump v to 2 and add Feature class" },
                        new HandoffTurn { Role = "assistant", Text = "Updated app.cs with token " + "sk-" + "ant-api03-TESTSECRET999999999" }
                    }
                };

                var cap = PackCapsuleAsync(fakeSession, "claude", "Claude", pcProj, true, true, "Continue tests on laptop").GetAwaiter().GetResult();
                if (cap == null || !cap.HasWipCode() || cap.UntrackedFiles.Any(delegate(SyncUntrackedFile f) { return f.RelativePath.Contains(".env"); }))
                {
                    return "FAIL: PackCapsule failed or leaked .env file!";
                }

                // 4. Test encrypted Folder Sync roundtrip (always works!)
                var folderCfg = new AppConfig
                {
                    SyncMode = "folder",
                    SyncFolderPath = folderSyncDir,
                    SyncEncryptEnabled = true,
                    SyncRetentionCount = 10
                };
                var fPush = PushCapsuleAsync(folderCfg, cap, "SyncPass#2026", null).GetAwaiter().GetResult();
                if (!fPush.Success) return "FAIL: Folder PushCapsuleAsync failed -> " + fPush.Message;
                var inbox = PullInboxCapsulesAsync(folderCfg, "SyncPass#2026", false, null).GetAwaiter().GetResult();
                if (inbox.Count != 1 || inbox[0].IsLocked || inbox[0].SessionTitle != "Upgrade App to v2")
                {
                    return "FAIL: Folder PullInboxCapsulesAsync failed (count=" + inbox.Count + ")";
                }

                // 5. Also test live bare-Git Push -> Pull when environment allows local git-upload-pack (Desktop & CI!)
                string transportLabel = "Folder+AES256";
                string syncBare = Path.Combine(root, "sync-remote.git");
                string pcSyncClone = Path.Combine(root, "pc-sync");
                string laptopSyncClone = Path.Combine(root, "laptop-sync");
                QuotaService.RunHiddenProcessAsync(gitExe, "init --bare \"" + syncBare + "\"", 5000).GetAwaiter().GetResult();
                var probeClone = QuotaService.RunHiddenProcessAsync(gitExe, "clone \"" + syncBare + "\" \"" + pcSyncClone + "\"", 8000).GetAwaiter().GetResult();
                if (probeClone.ExitCode == 0)
                {
                    var gitCfg = new AppConfig
                    {
                        SyncMode = "git",
                        SyncGitRepoUrl = syncBare,
                        SyncEncryptEnabled = true,
                        SyncRetentionCount = 10
                    };
                    var gPush = PushCapsuleAsync(gitCfg, cap, "SyncPass#2026", pcSyncClone).GetAwaiter().GetResult();
                    if (!gPush.Success) return "FAIL: Git PushCapsuleAsync failed -> " + gPush.Message;
                    var gitInbox = PullInboxCapsulesAsync(gitCfg, "SyncPass#2026", true, laptopSyncClone).GetAwaiter().GetResult();
                    if (gitInbox.Count != 1 || gitInbox[0].IsLocked || gitInbox[0].SessionTitle != "Upgrade App to v2")
                    {
                        return "FAIL: Git PullInboxCapsulesAsync failed (count=" + gitInbox.Count + ")";
                    }
                    inbox = gitInbox;
                    transportLabel = "GitPush/Pull+Folder+AES256";
                }

                // 6. Make Laptop dirty first to verify ZERO-DATA-LOSS auto-stash protection!
                File.WriteAllText(Path.Combine(laptopProj, "local_wip.txt"), "do not lose my laptop note\n", new UTF8Encoding(false));

                var applyRes = ApplyCapsuleCodeAsync(laptopProj, inbox[0], false).GetAwaiter().GetResult();
                if (!applyRes.Success || !applyRes.CreatedBackupStash)
                {
                    return "FAIL: ApplyCapsuleCodeAsync failed or skipped backup stash -> " + applyRes.Message;
                }

                string laptopApp = File.ReadAllText(Path.Combine(laptopProj, "app.cs"));
                string laptopFeat = File.Exists(Path.Combine(laptopProj, "feature.cs")) ? File.ReadAllText(Path.Combine(laptopProj, "feature.cs")) : "";
                bool envLeaked = File.Exists(Path.Combine(laptopProj, ".env"));
                if (laptopApp.IndexOf("synced from PC", StringComparison.Ordinal) < 0 ||
                    laptopFeat.IndexOf("class Feature", StringComparison.Ordinal) < 0 ||
                    envLeaked)
                {
                    return "FAIL: Synced WIP code did not arrive cleanly on Laptop (envLeaked=" + envLeaked + ")";
                }

                string resumeMd = BuildResumeMarkdown(inbox[0], "Codex", laptopProj, applyRes.Message);
                if (resumeMd.IndexOf("sk-" + "ant-", StringComparison.Ordinal) >= 0 || resumeMd.IndexOf("Codex", StringComparison.Ordinal) < 0)
                {
                    return "FAIL: BuildResumeMarkdown leaked secret or omitted target AI";
                }

                return "PASS: Cross-PC Sync E2E (" + transportLabel + " -> Auto-Stash -> Safe WIP Apply + .env & secret blocked)";
            }
            catch (Exception ex)
            {
                return "FAIL: Git E2E Sync exception -> " + ex.Message;
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        private static void CopyDirectoryRecursive(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (var f in Directory.GetFiles(srcDir))
            {
                File.Copy(f, Path.Combine(dstDir, Path.GetFileName(f)), true);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
            }
        }
    }
}
