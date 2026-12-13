using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ScumMiniMap
{
    internal enum GameSessionKind
    {
        Unknown = 0,
        Menu = 1,
        Server = 2,
        SinglePlayer = 3
    }

    internal sealed class GameSession
    {
        internal GameSessionKind Kind;
        internal string Address;
        internal int? Profile;
        internal string Level;
        internal bool InGame;

        internal string GroupKey
        {
            get { return GameSessionLog.GroupKeyFor(this); }
        }

        internal GameSession Clone()
        {
            return (GameSession)MemberwiseClone();
        }

        internal bool SameGroup(GameSession other)
        {
            return string.Equals(GroupKey, GameSessionLog.GroupKeyFor(other), StringComparison.Ordinal);
        }
    }

    internal static class GameSessionLog
    {
        private static readonly string[] LeavingMarkers =
        {
            "LogNet: UNetConnection::Close:",
            "LogBattlEye: Display: Client Disconnected!",
            "LogExit: GameNetDriver",
            "LogExit: Exiting.",
            "LogWindows: FPlatformMisc::RequestExit"
        };

        internal static string DefaultPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SCUM", "Saved", "Logs", "SCUM.log");
            }
        }

        internal static GameSession Parse(IEnumerable<string> lines)
        {
            var state = new GameSession { Kind = GameSessionKind.Unknown };
            if (lines != null)
            {
                foreach (string line in lines)
                    Apply(state, line);
            }
            return state;
        }

        internal static bool Apply(GameSession state, string line)
        {
            if (state == null)
                throw new ArgumentNullException("state");
            if (string.IsNullOrEmpty(line))
                return false;

            int start = 0;
            while (start < line.Length && (line[start] == '\uFEFF' || char.IsWhiteSpace(line[start])))
                start++;
            while (start < line.Length && line[start] == '[')
            {
                int end = line.IndexOf(']', start + 1);
                if (end < 0)
                    return false;
                start = end + 1;
            }
            while (start < line.Length && line[start] == ' ')
                start++;

            string url = AfterMarker(line, start, "LogNet: Browse: ");
            if (url != null)
            {
                string path = PathPart(url);
                string address = ReadAddress(ref path);
                if (address != null)
                    return Set(state, GameSessionKind.Server, address, null, IsMenu(path) ? null : path, true);
                if (IsMenu(path))
                    return Set(state, GameSessionKind.Menu, null, null, null, false);
                if (path.StartsWith("/Game/", StringComparison.Ordinal))
                    return Set(state, GameSessionKind.SinglePlayer, null, ReadProfile(url), path, true);
                return false;
            }

            string welcome = AfterMarker(line, start, "LogNet: Welcomed by server (Level: ");
            if (welcome != null)
            {
                int comma = welcome.IndexOf(',');
                if (state.Kind == GameSessionKind.Server && comma > 0)
                {
                    string level = welcome.Substring(0, comma).Trim();
                    if (level.Length != 0)
                        return Set(state, state.Kind, state.Address, state.Profile, level, true);
                }
                return false;
            }

            url = AfterMarker(line, start, "LogLoad: LoadMap: ");
            if (url != null)
            {
                string path = PathPart(url);
                string address = ReadAddress(ref path);
                if (address != null && state.Kind == GameSessionKind.Server &&
                    string.Equals(address, state.Address, StringComparison.Ordinal))
                    return Set(state, state.Kind, state.Address, state.Profile, path, state.InGame);

                if (address == null && state.Kind == GameSessionKind.SinglePlayer &&
                    path.Length != 0 && path.IndexOf(':') < 0 && !IsMenu(path))
                    return Set(state, state.Kind, state.Address, state.Profile, path, state.InGame);

                return false;
            }

            if (state.InGame)
            {
                foreach (string marker in LeavingMarkers)
                {
                    if (AfterMarker(line, start, marker) != null)
                    {
                        state.InGame = false;
                        return true;
                    }
                }
            }
            return false;
        }

        internal static string GroupKeyFor(GameSession session)
        {
            if (session == null)
                return null;
            if (session.Kind == GameSessionKind.Server && !string.IsNullOrEmpty(session.Address))
                return "srv-" + session.Address.Replace(':', '_');
            if (session.Kind == GameSessionKind.SinglePlayer)
                return "sp-" + (session.Profile ?? 0).ToString(CultureInfo.InvariantCulture);
            return null;
        }

        internal static bool IsValidGroupKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;

            if (key.StartsWith("sp-", StringComparison.Ordinal))
            {
                if (key.Length < 4 || key.Length > 12)
                    return false;
                for (int i = 3; i < key.Length; i++)
                {
                    if (!char.IsDigit(key[i]))
                        return false;
                }
                return true;
            }

            if (!key.StartsWith("srv-", StringComparison.Ordinal) ||
                key.Length < 5 || key.Length > 84 || key[key.Length - 1] == '.' ||
                key.IndexOf("..", StringComparison.Ordinal) >= 0)
                return false;

            for (int i = 4; i < key.Length; i++)
            {
                char c = key[i];
                if (!IsHostCharacter(c) && c != '_' && c != '[' && c != ']')
                    return false;
            }
            return true;
        }

        private static bool Set(GameSession state, GameSessionKind kind, string address,
            int? profile, string level, bool inGame)
        {
            if (state.Kind == kind && state.Address == address && state.Profile == profile &&
                state.Level == level && state.InGame == inGame)
                return false;

            state.Kind = kind;
            state.Address = address;
            state.Profile = profile;
            state.Level = level;
            state.InGame = inGame;
            return true;
        }

        private static string AfterMarker(string line, int start, string marker)
        {
            if (line.Length - start < marker.Length ||
                string.CompareOrdinal(line, start, marker, 0, marker.Length) != 0)
                return null;
            return line.Substring(start + marker.Length).Trim();
        }

        private static string PathPart(string url)
        {
            int index = url.IndexOf('?');
            return index < 0 ? url : url.Substring(0, index);
        }

        private static bool IsMenu(string path)
        {
            return path.IndexOf("/Maps/Menus/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsHostCharacter(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') ||
                (c >= 'a' && c <= 'z') || c == '.' || c == '-';
        }

        private static string ReadAddress(ref string path)
        {
            int slash = path.IndexOf('/');
            if (slash <= 0)
                return null;

            int colon = path.LastIndexOf(':', slash - 1);
            int port;
            if (colon <= 0 ||
                !TryNumber(path.Substring(colon + 1, slash - colon - 1), 65535, out port) ||
                port == 0)
                return null;

            string host = path.Substring(0, colon);
            if (host[0] == '[' && host[host.Length - 1] == ']')
            {
                if (host.IndexOf('%') >= 0 || Uri.CheckHostName(host) != UriHostNameType.IPv6)
                    return null;
            }
            else
            {
                foreach (char c in host)
                {
                    if (!IsHostCharacter(c))
                        return null;
                }
                UriHostNameType hostType = Uri.CheckHostName(host);
                if (hostType != UriHostNameType.Dns && hostType != UriHostNameType.IPv4)
                    return null;
            }

            path = path.Substring(slash);
            return host.ToLowerInvariant() + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        private static int? ReadProfile(string url)
        {
            int start = url.IndexOf('?');
            while (start >= 0)
            {
                int end = url.IndexOf('?', start + 1);
                int length = (end < 0 ? url.Length : end) - start - 1;
                const string prefix = "profile=";
                if (length >= prefix.Length &&
                    string.Compare(url, start + 1, prefix, 0, prefix.Length,
                        StringComparison.OrdinalIgnoreCase) == 0)
                {
                    int profile;
                    if (TryNumber(url.Substring(start + 1 + prefix.Length, length - prefix.Length),
                        999999999, out profile))
                        return profile;
                }
                start = end;
            }
            return null;
        }

        private static bool TryNumber(string value, int maximum, out int number)
        {
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number >= 0 && number <= maximum && value.IndexOf('\0') < 0;
        }
    }

    internal sealed class GameSessionWatcher : IDisposable
    {
        private const int MaxReadBytes = 8 * 1024 * 1024;
        private const int MaxPartialBytes = 1024 * 1024;
        private static readonly byte[] EmptyBytes = new byte[0];

        private readonly object gate = new object();
        private readonly string path;
        private readonly Action<GameSession> changed;
        private readonly int intervalMs;
        private Timer timer;
        private volatile bool disposed;
        private int polling;

        private GameSession current = new GameSession();
        private bool logFound;
        private DateTime lastChangeUtc;

        private GameSession parsed = new GameSession();
        private bool hasReadLog;
        private long offset;
        private DateTime creationUtc;
        private byte[] head = EmptyBytes;
        private byte[] partial = EmptyBytes;
        private bool discardLine;
        private bool holdingPrevious;
        private DateTime lastErrorUtc;

        internal GameSessionWatcher(string path, Action<GameSession> changed, int intervalMs = 2000)
        {
            if (path == null)
                throw new ArgumentNullException("path");
            if (intervalMs <= 0)
                throw new ArgumentOutOfRangeException("intervalMs");

            this.path = path;
            this.changed = changed;
            this.intervalMs = intervalMs;
        }

        internal GameSession Current
        {
            get { lock (gate) { return current.Clone(); } }
        }

        internal bool LogFound
        {
            get { lock (gate) { return logFound; } }
        }

        internal DateTime LastChangeUtc
        {
            get { lock (gate) { return lastChangeUtc; } }
        }

        internal void Start()
        {
            lock (gate)
            {
                if (!disposed && timer == null)
                    timer = new Timer(delegate { PollOnce(); }, null, 0, intervalMs);
            }
        }

        internal void PollOnce()
        {
            if (disposed || Interlocked.CompareExchange(ref polling, 1, 0) != 0)
                return;
            try
            {
                if (disposed)
                    return;

                GameSession notification = ReadLog();
                if (notification != null && changed != null && !disposed)
                    changed(notification);
            }
            catch (Exception error)
            {
                DateTime utc = DateTime.UtcNow;
                if (utc - lastErrorUtc >= TimeSpan.FromMinutes(1))
                {
                    lastErrorUtc = utc;
                    try { Program.LogException("GameSessionWatcher", error); }
                    catch (Exception) { }
                }
            }
            finally
            {
                Interlocked.Exchange(ref polling, 0);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                if (timer != null)
                {
                    timer.Dispose();
                    timer = null;
                }
            }
        }

        private FileStream OpenLog()
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private GameSession ReadLog()
        {
            GameSession next;
            long nextOffset;
            DateTime nextCreation;
            byte[] nextHead, nextPartial;
            bool nextDiscard;
            bool reset;

            using (FileStream stream = OpenLog())
            {
                if (stream == null)
                {
                    lock (gate)
                    {
                        if (disposed || !logFound)
                            return null;
                        logFound = false;
                        current = current.Clone();
                        current.InGame = false;
                        lastChangeUtc = DateTime.UtcNow;
                        return current.Clone();
                    }
                }

                long length = stream.Length;
                nextCreation = File.GetCreationTimeUtc(path);
                nextHead = new byte[(int)Math.Min(length, 256)];
                stream.Position = 0;
                int filled = 0;
                while (filled < nextHead.Length)
                {
                    int read = stream.Read(nextHead, filled, nextHead.Length - filled);
                    if (read == 0)
                        return null;
                    filled += read;
                }

                reset = !LogFound || length < offset || nextCreation != creationUtc ||
                    nextHead.Length < head.Length;
                for (int i = 0; !reset && i < head.Length; i++)
                    reset = nextHead[i] != head[i];

                // Commit the offset and parser state only after the read succeeds.
                next = reset ? new GameSession() : parsed.Clone();
                nextOffset = reset ? 0 : offset;
                nextPartial = reset ? EmptyBytes : partial;
                nextDiscard = !reset && discardLine;

                // Read to the end in one poll: a large log read in chunks would replay older sessions as live changes.
                while (nextOffset < length)
                {
                    long before = nextOffset;
                    ReadLines(stream, length, next, ref nextOffset, ref nextPartial, ref nextDiscard);
                    if (nextOffset == before)
                        return null;
                }
            }

            lock (gate)
            {
                if (disposed)
                    return null;

                GameSession visible = next;
                bool hold = hasReadLog && GameSessionLog.GroupKeyFor(next) == null &&
                    (next.Kind == GameSessionKind.Unknown ||
                     ((reset || holdingPrevious) && GameSessionLog.GroupKeyFor(current) != null));
                if (hold)
                {
                    // Keep the last group visible while a recreated log is still booting or in its menus.
                    visible = current.Clone();
                    visible.InGame = false;
                }

                bool notify = !logFound || !visible.SameGroup(current) ||
                    visible.Kind != current.Kind || visible.InGame != current.InGame ||
                    visible.Level != current.Level;
                GameSession notification = notify ? visible.Clone() : null;

                creationUtc = nextCreation;
                head = nextHead;
                offset = nextOffset;
                partial = nextPartial;
                discardLine = nextDiscard;
                holdingPrevious = hold;
                parsed = next;
                current = visible;
                logFound = true;
                hasReadLog = true;
                if (notify)
                    lastChangeUtc = DateTime.UtcNow;
                return notification;
            }
        }

        private static void ReadLines(FileStream stream, long length, GameSession state,
            ref long position, ref byte[] pending, ref bool discard)
        {
            int count = (int)Math.Min(MaxReadBytes, length - position);
            if (count == 0)
                return;

            byte[] bytes = new byte[pending.Length + count];
            Buffer.BlockCopy(pending, 0, bytes, 0, pending.Length);
            stream.Position = position;
            int end = pending.Length;
            while (end < bytes.Length)
            {
                int read = stream.Read(bytes, end, bytes.Length - end);
                if (read == 0)
                    break;
                end += read;
                position += read;
            }

            int start = 0;
            while (start < end)
            {
                int newline = Array.IndexOf(bytes, (byte)'\n', start, end - start);
                if (newline < 0)
                    break;
                if (!discard)
                {
                    int lineEnd = newline;
                    while (lineEnd > start && bytes[lineEnd - 1] == '\r')
                        lineEnd--;
                    if (lineEnd > start)
                        GameSessionLog.Apply(state, Encoding.UTF8.GetString(bytes, start, lineEnd - start));
                }
                discard = false;
                start = newline + 1;
            }

            int remaining = end - start;
            if (remaining > MaxPartialBytes)
                discard = true;
            pending = discard || remaining == 0 ? EmptyBytes : new byte[remaining];
            Buffer.BlockCopy(bytes, start, pending, 0, pending.Length);
        }
    }

    internal sealed class ServerProfile
    {
        internal string Key;
        internal string Name;
        internal string Address;
        internal int? Profile;
        internal DateTime LastEnteredUtc;
        internal string SquadId;
        internal bool SquadConnected;

        internal bool IsServer
        {
            get { return Key != null && Key.StartsWith("srv-", StringComparison.Ordinal); }
        }

        internal ServerProfile Clone()
        {
            return (ServerProfile)MemberwiseClone();
        }
    }

    internal sealed class ServerProfileStore
    {
        internal sealed class LegacyMigration
        {
            internal string Source;
            internal string Target;
            internal List<MapZone> Merged;
        }

        private const int MaxProfiles = 500;
        private const string WaypointsFile = "customwaypoints.tsv";
        private const string Header =
            "# key\tname\taddress\tprofile\tlastEnteredUtc(o)\tsquadId\tsquadConnected(0/1)";

        private static readonly object WaypointsGate = new object();
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly object gate = new object();
        private volatile Dictionary<string, ServerProfile> profiles =
            new Dictionary<string, ServerProfile>(StringComparer.Ordinal);
        private volatile bool loadFailed = true;
        private DateTime nextReadRetryUtc;
        private volatile string migratedKey;
        internal string MigratingKey { get; private set; }
        internal bool LoadFailed { get { return loadFailed; } }

        internal readonly string DataFolder;

        internal ServerProfileStore(string dataFolder)
        {
            if (dataFolder == null)
                throw new ArgumentNullException("dataFolder");
            DataFolder = dataFolder;
            migratedKey = InitialMigrationKey;
            try { EnsureLoaded(); }
            catch (IOException error) { Program.LogException("ServerProfileStore", error); }
        }

        internal bool RetryFailedReads()
        {
            if (!loadFailed && MigratingKey != "")
                return false;

            bool recovered = false;
            lock (gate)
            {
                DateTime now = DateTime.UtcNow;
                if (now < nextReadRetryUtc)
                    return false;
                nextReadRetryUtc = now.AddSeconds(5);
                if (loadFailed)
                {
                    try { EnsureLoaded(); recovered = true; }
                    catch (IOException e) { Program.LogException("ServerProfileStore", e); }
                    catch (UnauthorizedAccessException e) { Program.LogException("ServerProfileStore", e); }
                }
            }

            if (MigratingKey == "")
            {
                lock (WaypointsGate)
                {
                    if (MigratingKey != "")
                        return recovered;
                    try
                    {
                        string completed = ReadOptionalKey(MigrationMarkerPath);
                        string journal = completed == null ? ReadOptionalKey(MigrationJournalPath) : null;
                        migratedKey = completed;
                        MigratingKey = journal;
                        recovered |= journal != "";
                    }
                    catch (IOException e) { Program.LogException("ServerProfileStore", e); }
                    catch (UnauthorizedAccessException e) { Program.LogException("ServerProfileStore", e); }
                }
            }
            return recovered;
        }

        private void EnsureLoaded()
        {
            if (!loadFailed)
                return;
            string[] lines;
            try { lines = File.ReadAllLines(FilePath, Encoding.UTF8); }
            catch (FileNotFoundException) { lines = new string[0]; }
            catch (DirectoryNotFoundException) { lines = new string[0]; }
            catch (UnauthorizedAccessException error) { throw new IOException(error.Message, error); }

            var loaded = new Dictionary<string, ServerProfile>(StringComparer.Ordinal);
            foreach (string line in lines)
            {
                ServerProfile profile = ReadProfile(line);
                if (profile != null)
                    loaded[profile.Key] = profile;
            }
            profiles = MostRecentProfiles(loaded.Values);
            loadFailed = false;
        }

        internal string FilePath
        {
            get { return Path.Combine(DataFolder, "server-profiles.tsv"); }
        }

        internal string MigrationMarkerPath
        {
            get { return Path.Combine(DataFolder, "server-markers-migrated.txt"); }
        }

        private string NoticePath
        {
            get { return Path.Combine(DataFolder, "server-markers-notice.txt"); }
        }

        private string NoticeSummaryPath
        {
            get { return Path.Combine(DataFolder, "server-markers-notice-pending.txt"); }
        }

        internal void SaveNoticeSummary(int count, string key, string squad)
        {
            WriteAtomic(NoticeSummaryPath, writer =>
            {
                writer.WriteLine(count);
                writer.WriteLine(key);
                writer.WriteLine(squad ?? "");
            });
        }

        internal bool TryLoadNoticeSummary(out int count, out string key, out string squad)
        {
            count = 0;
            key = squad = null;
            try
            {
                if (!PathExists(NoticeSummaryPath, false)) return false;
                string[] lines = File.ReadAllLines(NoticeSummaryPath);
                int parsed;
                if (lines.Length != 3 || !int.TryParse(lines[0], out parsed) ||
                    parsed < 0 || !GameSessionLog.IsValidGroupKey(lines[1])) return false;
                count = parsed;
                key = lines[1];
                squad = lines[2].Length == 0 ? null : lines[2];
                return true;
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        internal bool NoticeShown
        {
            get
            {
                try { return PathExists(NoticePath, false); }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
                catch (System.Security.SecurityException) { return true; }
            }
        }

        internal void MarkNoticeShown()
        {
            WriteAtomic(NoticePath, writer => writer.WriteLine("1"));
        }

        internal ServerProfile[] Profiles
        {
            get
            {
                return OrderedProfiles(profiles.Values).Select(profile => profile.Clone()).ToArray();
            }
        }

        internal ServerProfile Find(string key)
        {
            ServerProfile profile;
            return key != null && profiles.TryGetValue(key, out profile) ? profile.Clone() : null;
        }

        internal ServerProfile Touch(GameSession session, DateTime utc)
        {
            string key = GameSessionLog.GroupKeyFor(session);
            if (key == null)
                return null;
            ValidateKey(key);

            lock (gate)
            {
                EnsureLoaded();
                ServerProfile profile = Find(key) ?? new ServerProfile { Key = key, Name = "" };
                profile.Address = profile.IsServer ? session.Address : null;
                profile.Profile = profile.IsServer ? null : session.Profile;
                if (session.InGame)
                    profile.LastEnteredUtc = utc;
                SaveProfile(profile);
                return profile.Clone();
            }
        }

        internal void Rename(string key, string name)
        {
            ValidateKey(key);
            lock (gate)
            {
                EnsureLoaded();
                ServerProfile profile = Find(key);
                if (profile == null)
                    return;

                var cleaned = new StringBuilder(name ?? "");
                for (int i = 0; i < cleaned.Length; i++)
                {
                    if (char.IsControl(cleaned[i]) || cleaned[i] == '\u2028' || cleaned[i] == '\u2029')
                        cleaned[i] = ' ';
                }

                string value = cleaned.ToString().Trim();
                if (value.Length > 48)
                {
                    int length = char.IsHighSurrogate(value[47]) ? 47 : 48;
                    value = value.Substring(0, length).TrimEnd();
                }
                profile.Name = value;
                SaveProfile(profile);
            }
        }

        internal void BindSquad(string key, string squadId, bool connected)
        {
            ValidateKey(key);
            if (squadId != null && !IsSquadId(squadId))
                throw new ArgumentException("Invalid squad ID.", "squadId");

            lock (gate)
            {
                EnsureLoaded();
                ServerProfile profile = Find(key) ?? new ServerProfile { Key = key, Name = "" };
                profile.SquadId = squadId;
                profile.SquadConnected = squadId != null && connected;
                SaveProfile(profile);
            }
        }

        internal bool IsSquadBound(string squadId)
        {
            return squadId != null && profiles.Values.Any(profile =>
                string.Equals(profile.SquadId, squadId, StringComparison.OrdinalIgnoreCase));
        }

        internal DateTime? SquadLastUsed(string squadId)
        {
            if (squadId == null)
                return null;
            if (loadFailed)
                return DateTime.MaxValue;
            if (string.Equals(squadId, LegacySquadId, StringComparison.OrdinalIgnoreCase))
                return DateTime.MinValue;
            return profiles.Values
                .Where(profile => string.Equals(profile.SquadId, squadId, StringComparison.OrdinalIgnoreCase))
                .Select(profile => (DateTime?)profile.LastEnteredUtc)
                .Max();
        }

        internal void Save()
        {
            SaveIndex(null);
        }

        private void SaveIndex(IEnumerable<ServerProfile> next)
        {
            lock (gate)
            {
                EnsureLoaded();
                ServerProfile[] ordered = OrderedProfiles(next ?? profiles.Values).Take(MaxProfiles).ToArray();
                var kept = ordered.ToDictionary(profile => profile.Key, StringComparer.Ordinal);
                WriteAtomic(FilePath, writer =>
                {
                    writer.WriteLine(Header);
                    foreach (ServerProfile profile in ordered)
                    {
                        writer.WriteLine(string.Join("\t", new[]
                        {
                            profile.Key,
                            Uri.EscapeDataString(profile.Name ?? ""),
                            Uri.EscapeDataString(profile.Address ?? ""),
                            profile.Profile.HasValue ? profile.Profile.Value.ToString(Invariant) : "",
                            profile.LastEnteredUtc == DateTime.MinValue
                                ? "" : profile.LastEnteredUtc.ToString("o", Invariant),
                            profile.SquadId ?? "",
                            profile.SquadConnected ? "1" : "0"
                        }));
                    }
                });
                profiles = kept;
            }
        }

        internal static string DisplayName(ServerProfile profile, string singlePlayerFormat)
        {
            if (!string.IsNullOrEmpty(profile.Name))
                return profile.Name;
            if (profile.IsServer)
            {
                return !string.IsNullOrEmpty(profile.Address)
                    ? profile.Address : profile.Key.Substring(4).Replace('_', ':');
            }
            return string.Format(singlePlayerFormat, profile.Profile ?? 0);
        }

        internal static string LegacyWaypointsPath(string mapFolder)
        {
            return Path.Combine(mapFolder, WaypointsFile);
        }

        internal static string WaypointsPath(string mapFolder, string key)
        {
            if (string.IsNullOrEmpty(key))
                return LegacyWaypointsPath(mapFolder);
            ValidateKey(key);
            return Path.Combine(mapFolder, "profiles", key, WaypointsFile);
        }

        internal static int CountMarkers(string path)
        {
            int markers, deaths;
            CountMarkers(path, out markers, out deaths);
            return markers;
        }

        internal static void CountMarkers(string path, out int markers, out int deaths)
        {
            markers = deaths = 0;
            try
            {
                var zones = LoadWaypoints(path);
                deaths = zones.Count(zone => zone.IsDeathMarker);
                markers = zones.Count - deaths;
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal int CountLegacyMarkers()
        {
            int count = 0;
            Exception firstError = null;
            foreach (string folder in MapFolders())
            {
                try { count += LoadWaypoints(LegacyWaypointsPath(folder)).Count; }
                catch (Exception error) { if (firstError == null) firstError = error; }
            }
            if (firstError != null) Program.LogException("ServerProfileCount", firstError);
            return count;
        }

        internal int CountAllMarkers(string key)
        {
            return CountAllMarkers(key, false);
        }

        internal int CountAllMarkers(string key, bool includeDeathMarkers)
        {
            if (!GameSessionLog.IsValidGroupKey(key))
                return -1;
            try
            {
                int count = 0;
                foreach (string folder in MapFolders())
                    count += LoadWaypoints(WaypointsPath(folder, key)).Count(zone => includeDeathMarkers || !zone.IsDeathMarker);
                return count;
            }
            catch (Exception error)
            {
                Program.LogException("ServerProfileCount", error);
                return -1;
            }
        }

        internal string LegacySquadPath
        {
            get { return Path.Combine(DataFolder, "server-legacy-squad.txt"); }
        }

        // The squad that was running before the first detection, when that detection was single-player:
        // it waits (disconnected) for the first server, like the legacy markers.
        internal string LegacySquadId
        {
            get
            {
                try
                {
                    string id = File.Exists(LegacySquadPath) ? File.ReadAllText(LegacySquadPath, Encoding.UTF8).Trim() : "";
                    return IsSquadId(id) ? id : null;
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
            set
            {
                if (value == null) { if (File.Exists(LegacySquadPath)) File.Delete(LegacySquadPath); return; }
                if (!IsSquadId(value)) throw new ArgumentException("Invalid squad ID.", "value");
                WriteAtomic(LegacySquadPath, writer => writer.WriteLine(value));
            }
        }

        internal bool Migrated
        {
            get { return migratedKey != null; }
        }

        internal string MigratedKey
        {
            get { return string.IsNullOrEmpty(migratedKey) ? null : migratedKey; }
        }

        private string MigrationJournalPath
        {
            get { return Path.Combine(DataFolder, "server-markers-migrating.txt"); }
        }

        private static string ReadOptionalKey(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8).Trim(); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private string InitialMigrationKey
        {
            get
            {
                try
                {
                    string key = ReadOptionalKey(MigrationMarkerPath);
                    if (key == null)
                        MigratingKey = ReadOptionalKey(MigrationJournalPath);
                    return key;
                }
                catch (IOException error)
                {
                    MigratingKey = "";
                    Program.LogException("ServerProfileStore", error);
                    return File.Exists(MigrationMarkerPath) ? "" : null;
                }
                catch (UnauthorizedAccessException error)
                {
                    MigratingKey = "";
                    Program.LogException("ServerProfileStore", error);
                    return File.Exists(MigrationMarkerPath) ? "" : null;
                }
            }
        }

        internal int MigrateLegacy(string key)
        {
            lock (WaypointsGate)
            {
                if (!Migrated)
                {
                    string completed = ReadOptionalKey(MigrationMarkerPath);
                    if (completed != null)
                    {
                        migratedKey = completed;
                        MigratingKey = null;
                    }
                }
                string journal = Migrated ? null : ReadOptionalKey(MigrationJournalPath);
                if (journal != null)
                    key = journal;
                ValidateKey(key);
                if (!key.StartsWith("srv-", StringComparison.Ordinal))
                    throw new ArgumentException("Legacy markers require a server profile.", "key");

                if (Migrated)
                    return 0;

                MigratingKey = journal;
                var migrations = new List<LegacyMigration>();
                int moved = 0;
                foreach (string mapFolder in MapFolders())
                {
                    string legacy = LegacyWaypointsPath(mapFolder);
                    if (!PathExists(legacy, false))
                        continue;

                    List<MapZone> source = LoadWaypoints(legacy);
                    string target = WaypointsPath(mapFolder, key);
                    List<MapZone> merged = LoadWaypoints(target);
                    var identities = merged.GroupBy(MarkerIdentity)
                        .ToDictionary(group => group.Key, group => group.Count());
                    foreach (MapZone zone in source)
                    {
                        object identity = MarkerIdentity(zone);
                        int count;
                        if (identities.TryGetValue(identity, out count) && count > 0)
                        {
                            identities[identity] = count - 1;
                            continue;
                        }
                        merged.Add(zone);
                        moved++;
                    }
                    CheckWaypointCount(target, merged);
                    migrations.Add(new LegacyMigration { Source = legacy, Target = target, Merged = merged });
                }

                // Pin the destination before the first target write.
                if (journal == null)
                    WriteAtomic(MigrationJournalPath, writer => writer.WriteLine(key));
                MigratingKey = key;
                string stamp = FileStamp();
                foreach (LegacyMigration migration in migrations)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(migration.Target));
                    ZoneStore.Save(migration.Target, migration.Merged);

                    string archive = UnusedPath(Path.GetDirectoryName(migration.Source),
                        "customwaypoints.legacy-" + stamp, ".tsv");
                    File.Move(migration.Source, archive);
                }

                WriteAtomic(MigrationMarkerPath, writer => writer.WriteLine(key));
                migratedKey = key;
                MigratingKey = null;
                try { File.Delete(MigrationJournalPath); }
                catch (IOException error) { Program.LogException("ServerProfileJournal", error); }
                catch (UnauthorizedAccessException error) { Program.LogException("ServerProfileJournal", error); }
                return moved;
            }
        }

        internal bool Delete(string key)
        {
            lock (gate)
            {
                EnsureLoaded();
                if (key == null || !profiles.ContainsKey(key))
                    return false;

                lock (WaypointsGate)
                {
                    if (MigratingKey == key)
                        return false;
                    var rollback = new Stack<Action>();
                    try
                    {
                        string stamp = FileStamp();
                        foreach (string mapFolder in MapFolders())
                        {
                            string root = Path.Combine(mapFolder, "profiles");
                            string folder = Path.Combine(root, key);
                            if (!PathExists(folder, true))
                                continue;

                            string deleted = Path.Combine(root, ".deleted");
                            Directory.CreateDirectory(deleted);
                            string archive = UnusedPath(deleted, key + "-" + stamp, "");
                            Directory.Move(folder, archive);
                            rollback.Push(() => Directory.Move(archive, folder));
                        }
                        SaveIndex(profiles.Values.Where(profile => profile.Key != key));
                        return true;
                    }
                    catch
                    {
                        foreach (Action undo in rollback)
                        {
                            try { undo(); }
                            catch (Exception error) { Program.LogException("ServerProfileDeleteRollback", error); }
                        }
                        throw;
                    }
                }
            }
        }

        internal static int MoveMarkers(string sourcePath, string targetPath, IList<MapZone> markers)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            targetPath = Path.GetFullPath(targetPath);
            if (markers == null || markers.Count == 0 ||
                string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
                return 0;

            lock (WaypointsGate)
            {
                List<MapZone> source = LoadWaypoints(sourcePath);
                List<MapZone> originalTarget = LoadWaypoints(targetPath);
                var target = new List<MapZone>(originalTarget);
                var requested = new Dictionary<object, int>();
                foreach (MapZone marker in markers)
                {
                    object identity = MarkerIdentity(marker);
                    if (identity == null)
                        continue;
                    int count;
                    requested.TryGetValue(identity, out count);
                    requested[identity] = count + 1;
                }

                var remaining = new List<MapZone>(source.Count);
                int moved = 0;
                foreach (MapZone zone in source)
                {
                    object identity = MarkerIdentity(zone);
                    int count;
                    if (identity == null || !requested.TryGetValue(identity, out count))
                    {
                        remaining.Add(zone);
                        continue;
                    }

                    if (count == 1)
                        requested.Remove(identity);
                    else
                        requested[identity] = count - 1;

                    target.Add(zone);
                    moved++;
                }

                if (moved == 0)
                    return 0;
                CheckWaypointCount(targetPath, target);
                CheckWaypointCount(sourcePath, remaining);

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                ZoneStore.Save(targetPath, target);
                try { ZoneStore.Save(sourcePath, remaining); }
                catch
                {
                    try { ZoneStore.Save(targetPath, originalTarget); }
                    catch (Exception error) { Program.LogException("ServerProfileMoveRollback", error); }
                    throw;
                }
                return moved;
            }
        }

        private static IOrderedEnumerable<ServerProfile> OrderedProfiles(IEnumerable<ServerProfile> source)
        {
            return source.OrderByDescending(profile => profile.LastEnteredUtc)
                .ThenBy(profile => profile.Key, StringComparer.Ordinal);
        }

        private static Dictionary<string, ServerProfile> MostRecentProfiles(IEnumerable<ServerProfile> source)
        {
            return OrderedProfiles(source).Take(MaxProfiles)
                .ToDictionary(profile => profile.Key, StringComparer.Ordinal);
        }

        private void SaveProfile(ServerProfile profile)
        {
            SaveIndex(profiles.Values.Where(existing => existing.Key != profile.Key)
                .Concat(new[] { profile }));
        }

        private static ServerProfile ReadProfile(string line)
        {
            if (line.Length == 0 || line[0] == '#' || line.IndexOf('\0') >= 0)
                return null;

            string[] fields = line.Split('\t');
            if (fields.Length != 7 || !GameSessionLog.IsValidGroupKey(fields[0]) ||
                (fields[5].Length != 0 && !IsSquadId(fields[5])) ||
                (fields[6] != "0" && fields[6] != "1"))
                return null;

            int? profileNumber = null;
            if (fields[3].Length != 0)
            {
                int number;
                if (!int.TryParse(fields[3], NumberStyles.None, Invariant, out number) ||
                    number < 0 || number > 999999999)
                    return null;
                profileNumber = number;
            }

            DateTime entered = DateTime.MinValue;
            if (fields[4].Length != 0)
            {
                if (!DateTime.TryParseExact(fields[4], "o", Invariant, DateTimeStyles.RoundtripKind, out entered))
                    return null;
                entered = entered.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(entered, DateTimeKind.Utc) : entered.ToUniversalTime();
            }

            if (!HasValidEscapes(fields[1]) || !HasValidEscapes(fields[2]))
                return null;

            try
            {
                return new ServerProfile
                {
                    Key = fields[0],
                    Name = Uri.UnescapeDataString(fields[1]),
                    Address = fields[2].Length == 0 ? null : Uri.UnescapeDataString(fields[2]),
                    Profile = profileNumber,
                    LastEnteredUtc = entered,
                    SquadId = fields[5].Length == 0 ? null : fields[5],
                    SquadConnected = fields[5].Length != 0 && fields[6] == "1"
                };
            }
            catch (UriFormatException) { return null; }
        }

        private static bool HasValidEscapes(string value)
        {
            for (int i = value.IndexOf('%'); i >= 0; i = value.IndexOf('%', i + 3))
            {
                if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2]))
                    return false;
            }
            return true;
        }

        private static bool IsSquadId(string value)
        {
            Guid id;
            return value.Length == 32 && Guid.TryParseExact(value, "N", out id);
        }

        private static void ValidateKey(string key)
        {
            if (!GameSessionLog.IsValidGroupKey(key))
                throw new ArgumentException("Invalid server profile key.", "key");
        }

        private string[] MapFolders()
        {
            try { return Directory.GetDirectories(Path.Combine(DataFolder, "maps")); }
            catch (DirectoryNotFoundException) { return new string[0]; }
        }

        private static bool PathExists(string path, bool directory)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            if (((attributes & FileAttributes.Directory) != 0) != directory)
                throw new IOException("Unexpected file or directory: " + path);
            return true;
        }

        internal static List<MapZone> LoadWaypoints(string path)
        {
            var loaded = PathExists(path, false) ? ZoneStore.Load(path) : new List<MapZone>();
            if (loaded.Any(zone => !MapSidecarStore.IsWaypoint(zone)))
                throw new InvalidDataException("Custom waypoint file contains a non-waypoint entry.");
            return loaded;
        }

        private static void CheckWaypointCount(string path, List<MapZone> zones)
        {
            DirectoryInfo folder = new FileInfo(path).Directory;
            if (folder.Parent != null && folder.Parent.Parent != null &&
                string.Equals(folder.Parent.Name, "profiles", StringComparison.OrdinalIgnoreCase))
                folder = folder.Parent.Parent;
            string polygons = Path.Combine(folder.FullName, "zones.tsv");
            int count = PathExists(polygons, false) ? ZoneStore.Load(polygons).Count : 0;
            if (zones.Count > ZoneStore.MaxZones - count)
                throw new InvalidDataException("The destination exceeds the waypoint limit.");
        }

        private static object MarkerIdentity(MapZone zone)
        {
            if (!MapSidecarStore.IsWaypoint(zone))
                return null;
            return new
            {
                zone.Name,
                Points = string.Join(";", zone.Points.Select(point =>
                    Math.Round(point.X, 6).ToString("R", Invariant) + "," +
                    Math.Round(point.Y, 6).ToString("R", Invariant))),
                zone.Layer,
                Icon = WaypointIcons.Normalize(zone.Icon),
                zone.Argb,
                zone.FillArgb,
                zone.Category,
                zone.DeathCreatedUtc
            };
        }

        private static string FileStamp()
        {
            return DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", Invariant);
        }

        private static string UnusedPath(string folder, string name, string extension)
        {
            string path = Path.Combine(folder, name + extension);
            for (int suffix = 2; File.Exists(path) || Directory.Exists(path); suffix++)
                path = Path.Combine(folder, name + "-" + suffix.ToString(Invariant) + extension);
            return path;
        }

        private static void WriteAtomic(string path, Action<StreamWriter> write)
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var writer = new StreamWriter(temp, false, Utf8NoBom))
                {
                    writer.NewLine = "\r\n";
                    write(writer);
                }
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal interface ISquadSwitchTarget
    {
        string CurrentSquadId { get; }
        bool CurrentPending { get; }
        bool SquadExists(string squadId);
        void Disconnect(string squadId);
        void Connect(string squadId);
    }

    // ISquadSwitchTarget built from delegates (tests drive it by reflection).
    internal sealed class DelegateSquadTarget : ISquadSwitchTarget
    {
        internal readonly Func<string> CurrentId;
        internal readonly Func<string, bool> Exists;
        internal readonly Action<string> DisconnectAction, ConnectAction;
        private readonly Func<bool> pending;
        internal DelegateSquadTarget(Func<string> currentId, Func<string, bool> exists,
            Action<string> disconnect, Action<string> connect)
            : this(currentId, exists, disconnect, connect, null) { }
        internal DelegateSquadTarget(Func<string> currentId, Func<string, bool> exists,
            Action<string> disconnect, Action<string> connect, Func<bool> pending)
        {
            CurrentId = currentId; Exists = exists; DisconnectAction = disconnect; ConnectAction = connect;
            this.pending = pending;
        }
        public bool CurrentPending { get { return pending != null && pending(); } }
        public string CurrentSquadId { get { return CurrentId == null ? null : CurrentId(); } }
        public bool SquadExists(string squadId) { return Exists != null && Exists(squadId); }
        public void Disconnect(string squadId) { if (DisconnectAction != null) DisconnectAction(squadId); }
        public void Connect(string squadId) { if (ConnectAction != null) ConnectAction(squadId); }
    }

    internal static class ServerSquadSwitcher
    {
        internal static string Switch(ServerProfileStore store, ISquadSwitchTarget target,
            string fromKey, string toKey)
        {
            string want;
            TrySwitch(store, target, fromKey, toKey, out want);
            return want;
        }

        internal static bool TrySwitch(ServerProfileStore store, ISquadSwitchTarget target,
            string fromKey, string toKey, out string want)
        {
            return ApplySwitch(store, target, fromKey, toKey, true, out want);
        }

        internal static bool ApplySwitch(ServerProfileStore store, ISquadSwitchTarget target,
            string fromKey, string toKey, bool captureSource, out string want)
        {
            want = null;
            try
            {
                if (store.LoadFailed || target.CurrentPending) return false;
                string current = target.CurrentSquadId;
                // A retry can start disconnected after the previous Connect failed.
                if (captureSource && fromKey != null && fromKey != toKey && current != null && store.Find(fromKey) != null)
                    store.BindSquad(fromKey, current, true);

                ServerProfile destination = store.Find(toKey);
                string binding = destination == null ? null : destination.SquadId;
                bool toServer = toKey != null && toKey.StartsWith("srv-", StringComparison.Ordinal);
                bool adopt = toServer && binding == null;
                if (adopt && captureSource && fromKey == null && current != null)
                    want = current;
                else if (adopt)
                {
                    string legacy = store.LegacySquadId;
                    if (legacy != null && target.SquadExists(legacy)) want = legacy;
                }
                else if (binding != null && destination.SquadConnected && target.SquadExists(binding))
                    want = binding;

                if (captureSource && fromKey == null && current != null && binding == null && !toServer && !store.Migrated)
                    store.LegacySquadId = current;

                if (!string.Equals(current, want, StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null)
                    {
                        target.Disconnect(current);
                        if (target.CurrentPending || target.CurrentSquadId != null) return false;
                    }
                    if (want != null) target.Connect(want);
                }

                if (target.CurrentPending || !string.Equals(target.CurrentSquadId, want, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (adopt && want != null)
                {
                    store.BindSquad(toKey, want, true);
                    try { store.LegacySquadId = null; }
                    catch (Exception error) { Log(error); }
                }
                return true;
            }
            catch (Exception error) { Log(error); return false; }
        }

        internal static void Reconcile(ServerProfileStore store, ISquadSwitchTarget target, string key)
        {
            if (string.IsNullOrEmpty(key))
                return;

            try
            {
                if (store.LoadFailed || target.CurrentPending) return;
                string current = target.CurrentSquadId;
                ServerProfile profile = store.Find(key);
                string binding = profile == null ? null : profile.SquadId;

                if (current != null &&
                    (!string.Equals(current, binding, StringComparison.OrdinalIgnoreCase) ||
                    !profile.SquadConnected))
                {
                    store.BindSquad(key, current, true);
                    return;
                }

                if (binding != null)
                {
                    if (!target.SquadExists(binding))
                        store.BindSquad(key, null, false);
                    else if (current == null && profile.SquadConnected)
                        store.BindSquad(key, binding, false);
                }
            }
            catch (Exception error) { Log(error); }
        }



        private static void Log(Exception error)
        {
            try { Program.LogException("ServerSquadSwitch", error); }
            catch (Exception) { }
        }
    }
}
