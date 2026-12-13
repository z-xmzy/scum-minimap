using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;

class ServerMarkerTests {
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const string Address = "202.189.13.59:7000";
    const string ServerKey = "srv-202.189.13.59_7000";
    const string OtherAddress = "10.0.0.5:7777";
    const string OtherKey = "srv-10.0.0.5_7777";
    const string SoloKey = "sp-7";
    const string Island = "/Game/ConZ_Files/Maps/The_Island/The_Island";
    const string Boot = "[2026.12.09-09.24.21:163][  0]LogNet: Browse: /Game/ConZ_Files/Maps/Menus/BootFlowMenu?Name=Player";
    const string Menu = "[2026.12.09-09.24.33:190][806]LogNet: Browse: /Game/ConZ_Files/Maps/Menus/NewMainMenuSnow";
    const string RemoteBrowse = "[2026.12.09-09.24.49:401][207]LogNet: Browse: 202.189.13.59:7000/Game/ConZ_Files/Maps/Menus/NewMainMenuSnow?user=REDACTED?authEnvelope=REDACTED?version=1.3.6.4.182282?deluxe=2321ll?EncryptionToken=REDACTED";
    const string Hello = "[2026.12.09-09.24.50:571][334]LogNet: UPendingNetGame::SendInitialJoin: Sending hello. [UNetConnection] RemoteAddr: 202.189.13.59:7000, Name: IpConnection_2147476464, Driver: PendingNetDriver IpNetDriver_2147476465, IsServer: NO, PC: NULL, Owner: NULL, UniqueId: INVALID";
    const string Welcome = "[2026.12.09-09.24.50:755][354]LogNet: Welcomed by server (Level: /Game/ConZ_Files/Maps/The_Island/The_Island, Game: /Game/ConZ_Files/Blueprints/GameModes/BP_ConZGameMode.BP_ConZGameMode_C)";
    const string RemoteLoad = "[2026.12.09-09.24.50:760][354]LogLoad: LoadMap: 202.189.13.59:7000/Game/ConZ_Files/Maps/The_Island/The_Island?user=REDACTED?game=/Game/ConZ_Files/Blueprints/GameModes/BP_ConZGameMode.BP_ConZGameMode_C";
    const string BackToMenu = "[2026.12.09-09.35.16:049][954]LogNet: Browse: /Game/ConZ_Files/Maps/Menus/NewMainMenuSnow";
    const string SoloBrowse = "[2026.12.08-11.36.29:845][715]LogNet: Browse: /Game/ConZ_Files/Maps/The_Island/The_Island?profile=7?user=REDACTED?deluxe=2321ll";
    const string SoloLoad = "[2026.12.08-11.36.29:848][715]LogLoad: LoadMap: /Game/ConZ_Files/Maps/The_Island/The_Island?profile=7?user=REDACTED?deluxe=2321ll";
    static readonly string[] Join = { RemoteBrowse, Hello, Welcome, RemoteLoad };
    static readonly string[] Disconnect = {
        "[2026.12.09-09.35.16:059][954]LogNet: UNetConnection::Close: [UNetConnection] RemoteAddr: 202.189.13.59:7000, Name: IpConnection_2147476464",
        "[2026.12.09-09.35.16:061][954]LogExit: GameNetDriver IpNetDriver_2147476465 shut down",
        "[2026.12.09-09.35.19:157][954]LogBattlEye: Display: Client Disconnected!"
    };
    static Assembly asm;
    static int failures;

    static void Check(bool ok, string message) {
        Console.WriteLine((ok ? "PASS: " : "FAIL: ") + message);
        if (!ok) failures++;
    }

    static void Run(string scenario, Action test) {
        try { test(); }
        catch (Exception e) {
            while (e is TargetInvocationException && e.InnerException != null)
                e = e.InnerException;
            Check(false, scenario + ": " + e);
        }
    }

    static Type AppType(string name) { return asm.GetType("ScumMiniMap." + name, true); }
    static object New(string name, params object[] args) {
        return Activator.CreateInstance(AppType(name), F, null, args, null);
    }
    static object Get(object o, string name) {
        var t = o.GetType();
        var field = t.GetField(name, F);
        return field != null ? field.GetValue(o) : t.GetProperty(name, F).GetValue(o, null);
    }
    static void Set(object o, string name, object value) {
        o.GetType().GetField(name, F).SetValue(o, value);
    }
    static object Call(object o, string name, params object[] args) {
        return o.GetType().InvokeMember(name, F | BindingFlags.InvokeMethod, null, o, args);
    }
    static object Static(string type, string name, params object[] args) {
        return AppType(type).InvokeMember(name, S | BindingFlags.InvokeMethod, null, null, args);
    }
    static object[] Items(object sequence) { return ((IEnumerable)sequence).Cast<object>().ToArray(); }
    static string[] Names(object sequence) { return Items(sequence).Select(x => (string)Get(x, "Name")).ToArray(); }
    static string Folder(string profile, string name) {
        string path = Path.Combine(profile, name);
        Directory.CreateDirectory(path);
        return path;
    }

    static object Parse(params string[] lines) { return Static("GameSessionLog", "Parse", (object)lines); }
    static object Server() { return Parse(Join); }
    static object OtherServer() { return Parse(Join.Select(line => line.Replace(Address, OtherAddress)).ToArray()); }
    static object Solo() { return Parse(SoloBrowse, SoloLoad); }
    static bool SessionIs(object session, string kind, string key) {
        return session != null && Get(session, "Kind").ToString() == kind &&
            (string)Get(session, "GroupKey") == key;
    }
    static string LogText(params string[] lines) { return string.Join("\n", lines) + "\n"; }

    static void ParserTests() {
        Run("1. Server join", () => {
            var session = Parse(new[] { Boot, Menu }.Concat(Join).ToArray());
            Check(SessionIs(session, "Server", ServerKey) &&
                (string)Get(session, "Address") == Address &&
                (string)Get(session, "Level") == Island && (bool)Get(session, "InGame") &&
                (string)Static("GameSessionLog", "GroupKeyFor", session) == ServerKey,
                "1. Join resolves the server address, island level, in-game state and group key");
        });
        Run("2. Address plus menu path", () => {
            Check(SessionIs(Parse(RemoteBrowse), "Server", ServerKey),
                "2. Address plus a menu path identifies the server");
        });
        Run("3. Menu and disconnect", () => {
            var menu = Parse(Join.Concat(new[] { BackToMenu }).ToArray());
            Check(SessionIs(menu, "Menu", null) &&
                Static("GameSessionLog", "GroupKeyFor", menu) == null,
                "3. Local menu browse clears the server group key");
            var disconnected = Parse(Join.Concat(Disconnect).ToArray());
            Check(SessionIs(disconnected, "Server", ServerKey) && !(bool)Get(disconnected, "InGame"),
                "3. Disconnect lines preserve the server group and clear InGame");
        });
        Run("4. Single-player profiles", () => {
            var solo = Parse(SoloBrowse);
            Check(SessionIs(solo, "SinglePlayer", SoloKey) && (int?)Get(solo, "Profile") == 7 &&
                (string)Static("GameSessionLog", "GroupKeyFor", solo) == SoloKey,
                "4. Single-player browse resolves profile 7 and sp-7");
            Check(SessionIs(Parse(SoloBrowse.Replace("profile=7?", "")), "SinglePlayer", "sp-0"),
                "4. Single-player browse without a profile uses sp-0");
        });
        Run("5. Ignored lines and group key validation", () => {
            var session = Server();
            var fields = new[] { "Kind", "Address", "Profile", "Level", "InGame", "GroupKey" };
            var before = fields.Select(field => Get(session, field)).ToArray();
            Static("GameSessionLog", "Apply", session,
                "[2026.12.09-09.24.20:190][  0]LogConfig: Setting CVar [[scum.ServerName:SCUM Server]]");
            Check(before.SequenceEqual(fields.Select(field => Get(session, field))),
                "5. ServerName config leaves the session unchanged");
            before = fields.Select(field => Get(session, field)).ToArray();
            Static("GameSessionLog", "Apply", session, "unrecognized log text");
            Static("GameSessionLog", "Apply", session, "garbage");
            Check(before.SequenceEqual(fields.Select(field => Get(session, field))),
                "5. Garbage leaves the session unchanged");
            foreach (string key in new[] { ServerKey, SoloKey })
                Check((bool)Static("GameSessionLog", "IsValidGroupKey", key), "5. Accepts " + key);
            foreach (string key in new[] { @"srv-..\x", "sp-a", "../x" })
                Check(!(bool)Static("GameSessionLog", "IsValidGroupKey", key), "5. Rejects " + key);
        });
    }

    class Sink<T> {
        public readonly List<object> Seen = new List<object>();
        public void On(T value) { Seen.Add(value); }
    }

    static void WithWatcher(string profile, string name, Action<string, object, List<object>> test) {
        string path = Path.Combine(Folder(profile, name), "SCUM.log");
        Type sessionType = AppType("GameSession");
        var sink = Activator.CreateInstance(typeof(Sink<>).MakeGenericType(sessionType));
        var callback = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(sessionType), sink, "On");
        var watcher = New("GameSessionWatcher", path, callback, 2000);
        using ((IDisposable)watcher) {
            test(path, watcher, (List<object>)Get(sink, "Seen"));
        }
    }

    static void WatcherTests(string profile) {
        Run("6. Missing and empty logs", () => WithWatcher(profile, "watcher-empty", (path, watcher, seen) => {
            Call(watcher, "PollOnce");
            Check(!(bool)Get(watcher, "LogFound") && seen.Count == 0,
                "6. Missing log leaves LogFound false and emits no callback");
            File.WriteAllText(path, "");
            Call(watcher, "PollOnce");
            Check((bool)Get(watcher, "LogFound") && seen.Count == 1 &&
                SessionIs(seen[0], "Unknown", null) && SessionIs(Get(watcher, "Current"), "Unknown", null),
                "6. Empty log emits one initial Unknown callback");
        }));
        Run("7. Appended and partial log lines", () => WithWatcher(profile, "watcher-append", (path, watcher, seen) => {
            File.WriteAllText(path, "");
            Call(watcher, "PollOnce");
            int beforeJoin = seen.Count;
            File.AppendAllText(path, LogText(Join));
            Call(watcher, "PollOnce");
            Check(seen.Count > beforeJoin && SessionIs(seen.Last(), "Server", ServerKey) &&
                SessionIs(Get(watcher, "Current"), "Server", ServerKey),
                "7. Appended join lines emit a Server callback");
            int beforeSolo = seen.Count;
            int half = SoloBrowse.Length / 2;
            File.AppendAllText(path, SoloBrowse.Substring(0, half));
            Call(watcher, "PollOnce");
            Check(seen.Count == beforeSolo && SessionIs(Get(watcher, "Current"), "Server", ServerKey),
                "7. A partial line leaves the server session and callback count unchanged");
            File.AppendAllText(path, SoloBrowse.Substring(half) + "\n");
            Call(watcher, "PollOnce");
            Check(seen.Count > beforeSolo && SessionIs(seen.Last(), "SinglePlayer", SoloKey) &&
                SessionIs(Get(watcher, "Current"), "SinglePlayer", SoloKey),
                "7. Completing the line emits a SinglePlayer sp-7 callback");
        }));
        Run("8. Log truncation", () => WithWatcher(profile, "watcher-truncate", (path, watcher, seen) => {
            File.WriteAllText(path, LogText(
                "[2026.12.08-11.52.18:327][410]LogWindows: FPlatformMisc::RequestExit(0)",
                "[2026.12.08-11.52.21:906][411]LogExit: Exiting.", SoloBrowse, SoloLoad));
            Call(watcher, "PollOnce");
            Check(SessionIs(Get(watcher, "Current"), "SinglePlayer", SoloKey),
                "8. The watcher sees sp-7 before truncation");
            File.WriteAllText(path, LogText(Boot));
            Call(watcher, "PollOnce");
            var current = Get(watcher, "Current");
            Check(SessionIs(current, "SinglePlayer", SoloKey) && !(bool)Get(current, "InGame"),
                "8. A truncated log with only BootFlowMenu retains sp-7 and clears InGame");
            File.AppendAllText(path, LogText(Join));
            Call(watcher, "PollOnce");
            Check(SessionIs(Get(watcher, "Current"), "Server", ServerKey),
                "8. A fresh join after truncation detects the server again");
        }));
        Run("9. Shared-open log", () => WithWatcher(profile, "watcher-shared", (path, watcher, seen) => {
            using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite)) {
                byte[] bytes = Encoding.UTF8.GetBytes(LogText(Join));
                writer.Write(bytes, 0, bytes.Length);
                writer.Flush();
                Call(watcher, "PollOnce");
                Check((bool)Get(watcher, "LogFound") && seen.Count > 0 &&
                    SessionIs(seen.Last(), "Server", ServerKey) &&
                    SessionIs(Get(watcher, "Current"), "Server", ServerKey),
                    "9. PollOnce reads the join while the writing handle remains open");
            }
        }));
    }

    static object Touch(object store, object session) { return Call(store, "Touch", session, DateTime.UtcNow); }
    static object Find(object store, string key) { return Call(store, "Find", key); }
    static string DisplayName(object entry) {
        return (string)Static("ServerProfileStore", "DisplayName", entry, "Save {0}");
    }
    static string Waypoints(string map, string key) {
        return (string)Static("ServerProfileStore", "WaypointsPath", map, key);
    }
    static int CountMarkers(string path) { return (int)Static("ServerProfileStore", "CountMarkers", path); }
    static string[] Backups(string map) { return Directory.GetFiles(map, "customwaypoints.legacy-*.tsv"); }
    static IList MarkerList(params object[] markers) {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(AppType("MapZone")));
        foreach (object marker in markers) list.Add(marker);
        return list;
    }
    static object Marker(string name, float x) {
        var marker = New("MapZone");
        Set(marker, "Name", name);
        Set(marker, "Points", new[] { new PointF(x, .47f) });
        Set(marker, "Layer", "Custom Waypoints");
        Set(marker, "Icon", "pin");
        Set(marker, "Category", Enum.Parse(AppType("ZoneCategory"), "Custom"));
        Set(marker, "Argb", Color.Orange.ToArgb());
        return marker;
    }
    static void Save(string path, params object[] markers) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        Static("ZoneStore", "Save", path, MarkerList(markers));
    }
    static string[] DiskNames(string path) {
        return File.Exists(path) ? Names(Static("ZoneStore", "Load", path)) : new string[0];
    }
    static bool SameNames(IEnumerable<string> actual, params string[] expected) {
        return actual.OrderBy(x => x, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal));
    }

    static void StoreTests(string profile) {
        Run("10. Touch, rename and reset", () => {
            string folder = Folder(profile, "store-names");
            var store = New("ServerProfileStore", folder);
            var server = Touch(store, Server());
            Check(server != null && Find(store, ServerKey) != null && DisplayName(server) == Address,
                "10. Touch creates a server profile that displays its address");
            Check(DisplayName(Touch(store, Solo())) == "Save 7",
                "10. An unnamed single-player profile displays Save 7");
            Call(store, "Rename", ServerKey, "My server");
            store = New("ServerProfileStore", folder);
            Check(DisplayName(Find(store, ServerKey)) == "My server", "10. Rename persists across store instances");
            Call(store, "Rename", ServerKey, "");
            store = New("ServerProfileStore", folder);
            Check(DisplayName(Find(store, ServerKey)) == Address, "10. Blank rename restores the address");
        });
        Run("11. Legacy migration", () => {
            string folder = Folder(profile, "store-migrate");
            var store = New("ServerProfileStore", folder);
            Touch(store, Server());
            string map = Folder(folder, Path.Combine("maps", "default"));
            string legacy = Waypoints(map, null);
            string target = Waypoints(map, ServerKey);
            var duplicate = Marker("Duplicate", .20f);
            Save(legacy, duplicate, Marker("Legacy only", .30f));
            Save(target, duplicate, Marker("Target only", .40f));
            byte[] original = File.ReadAllBytes(legacy);
            int count = (int)Call(store, "MigrateLegacy", ServerKey);
            Check(count == 1 && SameNames(DiskNames(target), "Duplicate", "Legacy only", "Target only"),
                "11. Migration adds only the missing marker");
            string[] backups = Backups(map);
            Check(!File.Exists(legacy) && backups.Length == 1 &&
                SameNames(DiskNames(backups[0]), "Duplicate", "Legacy only") &&
                original.SequenceEqual(File.ReadAllBytes(backups[0])),
                "11. Migration renames the original legacy file to a backup with both markers");
            string record = Path.Combine(folder, "server-markers-migrated.txt");
            Check(File.Exists(record) && (bool)Get(store, "Migrated") &&
                (string)Get(store, "MigratedKey") == ServerKey,
                "11. Migration records the destination profile key");
            byte[] merged = File.ReadAllBytes(target);
            int repeated = (int)Call(store, "MigrateLegacy", ServerKey);
            Check(repeated == 0 && !File.Exists(legacy) && File.Exists(target) &&
                merged.SequenceEqual(File.ReadAllBytes(target)) && backups.SequenceEqual(Backups(map)) &&
                backups.Length == 1 && original.SequenceEqual(File.ReadAllBytes(backups[0])) &&
                (bool)Get(store, "Migrated") && (string)Get(store, "MigratedKey") == ServerKey,
                "11. Repeating migration preserves the files and migration state");
        });
        Run("11. Reject single-player migration", () => {
            var store = New("ServerProfileStore", Folder(profile, "store-migrate-solo"));
            Touch(store, Solo());
            bool rejected = false;
            try { Call(store, "MigrateLegacy", SoloKey); }
            catch (TargetInvocationException e) {
                if (!(e.InnerException is ArgumentException)) throw;
                rejected = true;
            }
            Check(rejected, "11. Single-player migration throws ArgumentException");
        });
        Run("12. Move markers", () => {
            string map = Folder(profile, Path.Combine("store-move", "maps", "default"));
            string source = Waypoints(map, ServerKey);
            string target = Waypoints(map, SoloKey);
            var marker = Marker("Moving", .20f);
            Save(source, marker, Marker("Staying", .30f));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var list = MarkerList(marker);
            int moved = (int)Static("ServerProfileStore", "MoveMarkers", source, target, list);
            Check(moved == 1 && CountMarkers(source) == 1 && CountMarkers(target) == 1 &&
                SameNames(DiskNames(source), "Staying") && SameNames(DiskNames(target), "Moving"),
                "12. Move transfers one marker and leaves one in each profile");
            int repeated = (int)Static("ServerProfileStore", "MoveMarkers", source, target, list);
            Check(repeated == 0 && CountMarkers(source) == 1 && CountMarkers(target) == 1,
                "12. Repeating the same move transfers nothing");
        });
        Run("13. Delete profile", () => {
            string folder = Folder(profile, "store-delete");
            var store = New("ServerProfileStore", folder);
            Touch(store, Server());
            string map = Path.Combine(folder, "maps", "default");
            string path = Waypoints(map, ServerKey);
            Save(path, Marker("Archived", .20f));
            bool deleted = (bool)Call(store, "Delete", ServerKey);
            string archive = Path.Combine(map, "profiles", ".deleted");
            string[] moved = Directory.Exists(archive) ? Directory.GetDirectories(archive, ServerKey + "-*") : new string[0];
            Check(deleted && !Directory.Exists(Path.GetDirectoryName(path)) && moved.Length == 1 &&
                SameNames(DiskNames(Path.Combine(moved[0], Path.GetFileName(path))), "Archived"),
                "13. Delete moves the profile folder and its marker file into .deleted");
            Check(Find(store, ServerKey) == null &&
                !Items(Get(store, "Profiles")).Any(p => (string)Get(p, "Key") == ServerKey),
                "13. Deleted profile disappears from the profile store");
        });
    }

    class SquadWorld {
        public readonly HashSet<string> Known = new HashSet<string>();
        public readonly List<string> Calls = new List<string>();
        public string Current;
        public readonly object Target;

        public SquadWorld(string current, params string[] known) {
            Current = current;
            Known.UnionWith(known);
            Target = New("DelegateSquadTarget", (Func<string>)(() => Current),
                (Func<string, bool>)Known.Contains, (Action<string>)Disconnect, (Action<string>)Connect);
        }

        void Disconnect(string id) {
            Calls.Add("disconnect:" + id);
            if (Current == id) Current = null;
        }
        void Connect(string id) {
            Calls.Add("connect:" + id);
            Current = id;
        }
    }

    static string Id() { return Guid.NewGuid().ToString("N"); }
    static bool Bound(object store, string key, string id, bool connected) {
        var entry = Find(store, key);
        if (entry == null) return false;
        var actual = (string)Get(entry, "SquadId");
        return (id == null ? string.IsNullOrEmpty(actual) : actual == id) &&
            (bool)Get(entry, "SquadConnected") == connected;
    }
    static void Switch(object store, SquadWorld world, string from, string to) {
        Static("ServerSquadSwitcher", "Switch", store, world.Target, from, to);
    }
    static void Reconcile(object store, SquadWorld world, string key) {
        Static("ServerSquadSwitcher", "Reconcile", store, world.Target, key);
    }

    static void SquadTests(string profile) {
        Run("14. Round-trip squad switch", () => {
            var store = New("ServerProfileStore", Folder(profile, "squad-switch"));
            Touch(store, Server());
            Touch(store, OtherServer());
            string x = Id(), y = Id();
            var world = new SquadWorld(x, x, y);
            Call(store, "BindSquad", OtherKey, y, true);
            Switch(store, world, ServerKey, OtherKey);
            Check(world.Calls.SequenceEqual(new[] { "disconnect:" + x, "connect:" + y }) &&
                world.Current == y && Bound(store, ServerKey, x, true),
                "14. A to B disconnects X, connects Y and remembers X on A");
            world.Calls.Clear();
            Switch(store, world, OtherKey, ServerKey);
            Check(world.Calls.SequenceEqual(new[] { "disconnect:" + y, "connect:" + x }) &&
                world.Current == x && Bound(store, ServerKey, x, true),
                "14. B to A resumes the same X with exactly one disconnect and one connect");
        });
        Run("15. Switch to unbound single-player", () => {
            var store = New("ServerProfileStore", Folder(profile, "squad-unbound"));
            Touch(store, Server());
            Touch(store, Solo());
            string x = Id();
            var world = new SquadWorld(x, x);
            Call(store, "BindSquad", ServerKey, x, true);
            Switch(store, world, ServerKey, SoloKey);
            Check(world.Calls.SequenceEqual(new[] { "disconnect:" + x }) && world.Current == null &&
                Bound(store, SoloKey, null, false),
                "15. Switching to unbound sp-7 disconnects the current squad");
        });
        Run("16. First detection is a server", () => {
            var store = New("ServerProfileStore", Folder(profile, "squad-first-server"));
            Touch(store, Server());
            string x = Id();
            var world = new SquadWorld(x, x);
            Switch(store, world, null, ServerKey);
            Check(!world.Calls.Any(call => call.StartsWith("disconnect:", StringComparison.Ordinal)) &&
                world.Current == x && Bound(store, ServerKey, x, true),
                "16. First server detection binds the current squad without disconnecting");
        });
        Run("16. First detection is single-player", () => {
            var store = New("ServerProfileStore", Folder(profile, "squad-first-solo"));
            Touch(store, Solo());
            string x = Id();
            var world = new SquadWorld(x, x);
            Switch(store, world, null, SoloKey);
            Check(world.Calls.SequenceEqual(new[] { "disconnect:" + x }) && world.Current == null &&
                (string)Get(store, "LegacySquadId") == x && Bound(store, SoloKey, null, false),
                "16. First single-player detection disconnects and remembers the legacy squad");
            Touch(store, Server());
            world.Calls.Clear();
            Switch(store, world, SoloKey, ServerKey);
            Check(world.Calls.SequenceEqual(new[] { "connect:" + x }) &&
                world.Current == x && Bound(store, ServerKey, x, true) &&
                string.IsNullOrEmpty((string)Get(store, "LegacySquadId")),
                "16. The next server claims and connects the remembered squad");
        });
        Run("17. Reconcile squad binding", () => {
            var store = New("ServerProfileStore", Folder(profile, "squad-reconcile"));
            Touch(store, Server());
            string z = Id();
            var world = new SquadWorld(z, z);
            Reconcile(store, world, ServerKey);
            Check(Bound(store, ServerKey, z, true), "17. Reconcile binds the current squad");
            world.Current = null;
            Reconcile(store, world, ServerKey);
            Check(Bound(store, ServerKey, z, false), "17. Reconcile keeps an existing disconnected binding");
            world.Known.Remove(z);
            Reconcile(store, world, ServerKey);
            Check(Bound(store, ServerKey, null, false), "17. Reconcile clears a missing squad binding");
        });
        Run("18. RelayGroupStore ForgetInactive", () => {
            var store = New("RelayGroupStore", Folder(profile, "relay-forget"), null, 0, null, null);
            using ((IDisposable)store) {
                var groups = (IList)Get(store, "groups");
                string[] ids = { Id(), Id(), Id() };
                foreach (string id in ids) {
                    var member = New("RelayMembership");
                    Set(member, "Id", id);
                    Set(member, "Key", Static("PrivatePositions", "NewKey"));
                    Set(member, "Pending", "");
                    Set(member, "AutoConnect", false);
                    Set(member, "Name", "");
                    groups.Add(member);
                }
                DateTime used = DateTime.UtcNow;
                Set(store, "BoundSquadLastUsed", (Func<string, DateTime?>)(id => id == ids[1] ? (DateTime?)used : null));
                Call(store, "ForgetInactive", (object)null);
                Check(Items(Get(store, "groups")).Select(g => (string)Get(g, "Id")).SequenceEqual(new[] { ids[1] }),
                    "18. ForgetInactive preserves only the bound squad");
            }
        });
    }

    static IEnumerable<DependencyObject> Children(DependencyObject root) {
        foreach (object item in LogicalTreeHelper.GetChildren(root)) {
            var child = item as DependencyObject;
            if (child == null) continue;
            yield return child;
            foreach (var descendant in Children(child)) yield return descendant;
        }
    }
    static T Tagged<T>(DependencyObject root, string tag) where T : FrameworkElement {
        return Children(root).OfType<T>().FirstOrDefault(element => (element.Tag as string) == tag);
    }
    static object Markers(object engine) { return Call(engine, "WpfSavedMarkers"); }
    static string Active(object engine) { return (string)Get(engine, "WpfActiveProfileKey"); }
    static void Apply(object engine, object session) { Call(engine, "WpfApplyGameSession", session, true); }
    static bool Waypoint(object engine, string name, float x) {
        return (bool)Call(engine, "WpfWaypoint", name, (PointF?)new PointF(x, .47f));
    }
    static object ListEntry(object[] entries, string key) {
        return entries.SingleOrDefault(p => (string)Get(p, "Key") == key);
    }
    static bool ProfileListed(object[] entries, string key, bool isServer, int markers) {
        var entry = ListEntry(entries, key);
        return entry != null && (bool)Get(entry, "IsServer") == isServer && (int)Get(entry, "Markers") == markers;
    }

    static void EngineTests(string profile) {
        string app = Folder(profile, "app");
        string map = Path.Combine(app, "maps", "default");
        string legacy = Path.Combine(map, "customwaypoints.tsv");
        var language = AppType("Localization").GetProperty("Current", S);
        language.SetValue(null, Enum.ToObject(AppType("AppLanguage"), 0), null);
        var runtime = New("WpfFieldConsoleRuntime", app, true);
        try {
            var engine = Get(runtime, "engine");
            Run("19. Legacy markers before detection", () => {
                Check(Active(engine) == null, "19. No profile is active before detection");
                bool saved = Waypoint(engine, "Old camp", .43f);
                Check(saved && string.Equals((string)Get(engine, "customWaypointsPath"), legacy, StringComparison.OrdinalIgnoreCase) &&
                    SameNames(DiskNames(legacy), "Old camp"),
                    "19. Old camp is saved to maps/default/customwaypoints.tsv");
            });
            Run("20. First single-player session", () => {
                Apply(engine, Solo());
                Check(Active(engine) == SoloKey && Items(Markers(engine)).Length == 0 && File.Exists(legacy),
                    "20. sp-7 opens empty and leaves the legacy file in place");
                Check(Waypoint(engine, "Solo", .46f), "20. Saves Solo in sp-7");
            });
            Run("21. First server session", () => {
                int revision = (int)Get(engine, "WpfServerProfileRevision");
                Apply(engine, Server());
                string expected = Path.Combine(map, "profiles", ServerKey, "customwaypoints.tsv");
                Check(Active(engine) == ServerKey && SameNames(Names(Markers(engine)), "Old camp") &&
                    string.Equals((string)Get(engine, "customWaypointsPath"), expected, StringComparison.OrdinalIgnoreCase),
                    "21. The first server loads only Old camp from its profile path");
                string[] backups = Backups(map);
                Check(!File.Exists(legacy) && backups.Length == 1 && SameNames(DiskNames(backups[0]), "Old camp"),
                    "21. The first server migrates and backs up the legacy file");
                Check((int)Get(engine, "WpfServerProfileRevision") > revision,
                    "21. Applying the server increases the profile revision");
            });
            Run("22. Navigation and menu retention", () => {
                var camp = Items(Markers(engine)).Single(m => (string)Get(m, "Name") == "Old camp");
                Call(engine, "WpfTarget", camp);
                Check(ReferenceEquals(Get(engine, "searchTarget"), camp), "22. Old camp becomes the navigation target");
                Apply(engine, Solo());
                Check(Active(engine) == SoloKey && Get(engine, "searchTarget") == null &&
                    SameNames(Names(Markers(engine)), "Solo"),
                    "22. Switching to sp-7 clears navigation and loads only Solo");
                Apply(engine, Parse(BackToMenu));
                Check(Active(engine) == SoloKey, "22. The main menu retains sp-7 as the active profile");
            });
            Run("23. Move a marker and view its destination", () => {
                Apply(engine, Server());
                var markers = Items(Markers(engine));
                Check(Active(engine) == ServerKey && SameNames(Names(markers), "Old camp"),
                    "23. Returning to the server shows Old camp");
                var camp = markers.Single(m => (string)Get(m, "Name") == "Old camp");
                int moved = (int)Call(engine, "WpfMoveMarkersToProfile", MarkerList(camp), SoloKey);
                Check(moved == 1 && Items(Markers(engine)).Length == 0,
                    "23. Moving Old camp to sp-7 empties the server marker list");
                bool viewed = (bool)Call(engine, "WpfViewServerProfile", SoloKey);
                Check(viewed && Active(engine) == SoloKey && !(bool)Get(engine, "WpfActiveProfileDetected") &&
                    SameNames(Names(Markers(engine)), "Solo", "Old camp"),
                    "23. Manually viewing sp-7 shows both markers and is marked as undetected");
            });
            Run("24. Auto profile switching", () => {
                Call(engine, "WpfSetServerProfileAuto", false);
                Apply(engine, OtherServer());
                Check(!(bool)Get(engine, "WpfServerProfileAuto") && Active(engine) == SoloKey &&
                    (string)Get(engine, "WpfDetectedProfileKey") == OtherKey,
                    "24. With auto off the active profile stays sp-7 after detecting the second server");
                Call(engine, "WpfSetServerProfileAuto", true);
                Check((bool)Get(engine, "WpfServerProfileAuto") && Active(engine) == OtherKey,
                    "24. Enabling auto activates the detected second server");
            });
            Run("25. Profile list, rename and active deletion", () => {
                var entries = Items(Call(engine, "WpfServerProfileList"));
                var active = entries.Where(p => (bool)Get(p, "IsActive")).ToArray();
                Check(ProfileListed(entries, ServerKey, true, 0) && ProfileListed(entries, OtherKey, true, 0) &&
                    ProfileListed(entries, SoloKey, false, 2) && active.Length == 1 &&
                    (string)Get(active[0], "Key") == OtherKey,
                    "25. Both servers and sp-7 have the expected marker counts and one active entry");
                bool renamed = (bool)Call(engine, "WpfRenameServerProfile", ServerKey, "Main");
                var main = ListEntry(Items(Call(engine, "WpfServerProfileList")), ServerKey);
                Check(renamed && main != null && (string)Get(main, "Name") == "Main",
                    "25. The profile list shows the renamed server as Main");
                Check(!(bool)Call(engine, "WpfDeleteServerProfile", OtherKey),
                    "25. Deletion of the active server profile is rejected");
            });
            Run("26. Server profiles window", () => {
                var window = (Window)Call(runtime, "BuildServerProfiles");
                try {
                    Check(Tagged<CheckBox>(window, "server-profile-auto") != null &&
                        Tagged<Button>(window, "server-profile-rename:" + ServerKey) != null,
                        "26. Server profiles window has the auto checkbox and Main rename button");
                } finally { window.Close(); }
            });
            Run("26. Saved markers window", () => {
                // Give the active profile a row for the dialog and a marker to verify after restart.
                Check(Waypoint(engine, "Second server camp", .49f), "26. Saves a marker on the active server");
                var window = (Window)Call(runtime, "BuildSavedMarkers");
                try {
                    Check(Tagged<Button>(window, "marker-move") != null,
                        "26. Saved markers window has the move button");
                } finally { window.Close(); }
            });
            Run("27. Restart restores the profile and markers", () => {
                string lastKey = Active(engine);
                // Diagnostic runtimes never write settings.ini; allow one real save in the isolated profile.
                Set(engine, "diagnosticMode", false);
                bool savedSettings;
                try { savedSettings = (bool)Call(engine, "SaveSettings"); }
                finally { Set(engine, "diagnosticMode", true); }
                string settingsFile = (string)Get(engine, "settingsPath");
                Check(savedSettings && File.ReadAllLines(settingsFile).Contains("ServerProfile=" + OtherKey) &&
                    File.ReadAllLines(settingsFile).Contains("ServerProfileAuto=True"),
                    "27. Settings record the active profile key and auto switching");
                var previous = (IDisposable)runtime;
                runtime = null;
                previous.Dispose();
                runtime = New("WpfFieldConsoleRuntime", app, true);
                var restored = Get(runtime, "engine");
                Check(lastKey == OtherKey && Active(restored) == lastKey &&
                    SameNames(Names(Markers(restored)), "Second server camp"),
                    "27. Restart restores the last active key and loads its saved marker (" + lastKey + " -> " +
                    Active(restored) + ": " + string.Join(",", Names(Markers(restored))) + ")");
            });
        } finally {
            if (runtime != null) Run("Dispose diagnostic runtime", () => ((IDisposable)runtime).Dispose());
        }
    }

    [STAThread]
    static int Main(string[] args) {
        Run("Harness setup", () => {
            if (args.Length != 2) throw new ArgumentException("Expected an application assembly and an isolated profile path.");
            asm = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            string profile = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(profile);
            ParserTests();
            WatcherTests(profile);
            StoreTests(profile);
            SquadTests(profile);
            Run("19-27. Diagnostic runtime", () => EngineTests(profile));
        });
        Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
