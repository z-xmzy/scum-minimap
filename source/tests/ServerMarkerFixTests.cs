using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

class ServerMarkerFixTests {
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    const string A = "srv-202.189.13.59_7000";
    const string B = "srv-10.0.0.5_7777";
    const string BrowseA = "[2026.12.09-09.24.49:401][207]LogNet: Browse: 202.189.13.59:7000/Game/ConZ_Files/Maps/The_Island/The_Island";
    const string BrowseB = "LogNet: Browse: 10.0.0.5:7777/Game/OtherIsland";
    const string ExitLine = "[t][f]LogWindows: FPlatformMisc::RequestExit(0)";
    static readonly string X = new string('a', 32);
    static readonly string Y = new string('b', 32);
    static readonly DateTime Entered = new DateTime(2026, 12, 9, 9, 24, 49, DateTimeKind.Utc);

    static Assembly asm;
    static string root;
    static int failures;

    static void Check(bool ok, string message) {
        Console.WriteLine((ok ? "PASS: " : "FAIL: ") + message);
        if (!ok) failures++;
    }

    static void Run(string scenario, Action test) {
        try { test(); }
        catch (Exception error) {
            while (error is TargetInvocationException && error.InnerException != null)
                error = error.InnerException;
            Check(false, scenario + " - " + error.GetType().Name + " - " +
                error.Message.Replace('\r', ' ').Replace('\n', ' '));
        }
    }

    static Type AppType(string name) {
        return asm.GetType("ScumMiniMap." + name, true);
    }

    static object New(string name, params object[] args) {
        return Activator.CreateInstance(AppType(name), F, null, args, null);
    }

    static object Get(object o, string name) {
        Type type = o.GetType();
        FieldInfo field = type.GetField(name, F);
        return field != null ? field.GetValue(o) : type.GetProperty(name, F).GetValue(o, null);
    }

    static void Set(object o, string name, object value) {
        Type type = o.GetType();
        FieldInfo field = type.GetField(name, F);
        if (field != null) field.SetValue(o, value);
        else type.GetProperty(name, F).SetValue(o, value, null);
    }

    static object Call(object o, string name, params object[] args) {
        return o.GetType().InvokeMember(name, F | BindingFlags.InvokeMethod, null, o, args);
    }

    static object Static(string type, string name, params object[] args) {
        return AppType(type).InvokeMember(name, S | BindingFlags.InvokeMethod, null, null, args);
    }

    static IEnumerable<System.Windows.DependencyObject> UiChildren(System.Windows.DependencyObject root) {
        foreach (object o in System.Windows.LogicalTreeHelper.GetChildren(root)) {
            var child = o as System.Windows.DependencyObject;
            if (child == null) continue;
            yield return child;
            foreach (var nested in UiChildren(child)) yield return nested;
        }
    }

    static T UiTagged<T>(System.Windows.DependencyObject root, string tag) where T : System.Windows.FrameworkElement {
        return UiChildren(root).OfType<T>().First(c => (c.Tag as string) == tag);
    }

    static void UiClick(System.Windows.Controls.Button button) {
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    static object[] Items(object sequence) {
        return ((IEnumerable)sequence).Cast<object>().ToArray();
    }

    static string[] Names(object sequence) {
        return Items(sequence).Select(item => (string)Get(item, "Name")).ToArray();
    }

    static bool SameNames(object sequence, params string[] expected) {
        return Names(sequence).OrderBy(name => name, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
    }

    static string Folder(string name) {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    static string Map(string folder, string name = "default") {
        string path = Path.Combine(folder, "maps", name);
        Directory.CreateDirectory(path);
        return path;
    }

    static object Parse(params string[] lines) {
        return Static("GameSessionLog", "Parse", (object)lines);
    }

    static object Server() { return Parse(BrowseA); }
    static object OtherServer() { return Parse(BrowseB); }

    static bool SessionIs(object session, string key, bool inGame) {
        return session != null && (string)Get(session, "GroupKey") == key &&
            (bool)Get(session, "InGame") == inGame;
    }

    static object Touch(object store, object session) {
        return Call(store, "Touch", session, Entered);
    }

    static object Find(object store, string key) {
        return Call(store, "Find", key);
    }

    static string Waypoints(string map, string key) {
        return (string)Static("ServerProfileStore", "WaypointsPath", map, key);
    }

    static IList MarkerList(params object[] markers) {
        var list = (IList)Activator.CreateInstance(
            typeof(List<>).MakeGenericType(AppType("MapZone")));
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

    static object Polygon(string name) {
        var polygon = Marker(name, .20f);
        Set(polygon, "Layer", "Test polygons");
        Set(polygon, "Points", new[] {
            new PointF(.20f, .20f),
            new PointF(.40f, .20f),
            new PointF(.30f, .40f)
        });
        return polygon;
    }

    static object DeathMarker() {
        var marker = Marker("Death", .61f);
        Set(marker, "Layer", AppType("MapZone").GetField("DeathMarkerLayer", S).GetValue(null));
        Set(marker, "DeathCreatedUtc", Entered);
        return marker;
    }

    static void Save(string path, params object[] zones) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        Static("ZoneStore", "Save", path, MarkerList(zones));
    }

    static object[] Disk(string path) {
        return File.Exists(path) ? Items(Static("ZoneStore", "Load", path)) : new object[0];
    }

    static bool FileError(TargetInvocationException error) {
        return error.InnerException is IOException ||
            error.InnerException is UnauthorizedAccessException;
    }

    static void JournalCase(bool partial) {
        string folder = Folder(partial ? "journal-partial" : "journal-empty");
        string map = Map(folder);
        string legacy = Waypoints(map, null);
        string target = Waypoints(map, A);
        string other = Waypoints(map, B);
        string journal = Path.Combine(folder, "server-markers-migrating.txt");
        string completed = Path.Combine(folder, "server-markers-migrated.txt");

        var first = Marker("First", .21f);
        var second = Marker("Second", .31f);
        Save(legacy, first, second);
        if (partial) Save(target, first);
        File.WriteAllText(journal, A + "\r\n");

        var store = New("ServerProfileStore", folder);
        Check((string)Get(store, "MigratingKey") == A,
            "H1. The constructor reads the pinned migration destination");

        int moved = (int)Call(store, "MigrateLegacy", B);
        Check(moved == (partial ? 1 : 2) &&
            SameNames(Disk(target), "First", "Second") && !File.Exists(other),
            partial
                ? "H1. Resuming a partial write adds only the missing marker to A"
                : "H1. A migration requested for B honors the journal for A");

        Check((bool)Get(store, "Migrated") &&
            (string)Get(store, "MigratedKey") == A &&
            Get(store, "MigratingKey") == null &&
            File.Exists(completed) && File.ReadAllText(completed).Trim() == A &&
            !File.Exists(journal) && !File.Exists(legacy),
            "H1. Completion records A and removes the migration journal");

        byte[] before = File.ReadAllBytes(target);
        var reopened = New("ServerProfileStore", folder);
        Check((int)Call(reopened, "MigrateLegacy", B) == 0 &&
            (string)Get(reopened, "MigratedKey") == A &&
            before.SequenceEqual(File.ReadAllBytes(target)) && !File.Exists(other),
            "H1. Repeating a completed migration leaves the destination unchanged");
    }

    static void IdentityMigrationCase(bool existing) {
        string folder = Folder(existing ? "identity-existing" : "identity-empty");
        string map = Map(folder);
        string legacy = Waypoints(map, null);
        string target = Waypoints(map, A);

        var pin = Marker("Different icons", .22f);
        var house = Marker("Different icons", .22f);
        Set(house, "Icon", "house");
        var twin = Marker("Identical", .37f);

        Save(legacy, pin, house, twin, Marker("Identical", .37f));
        if (existing) Save(target, twin);

        var store = New("ServerProfileStore", folder);
        int moved = (int)Call(store, "MigrateLegacy", A);
        var loaded = Disk(target);
        string[] icons = loaded.Where(zone => (string)Get(zone, "Name") == "Different icons")
            .Select(zone => (string)Get(zone, "Icon"))
            .OrderBy(icon => icon, StringComparer.Ordinal).ToArray();

        Check(moved == (existing ? 3 : 4) &&
            SameNames(loaded, "Different icons", "Different icons", "Identical", "Identical"),
            existing
                ? "C4. One existing identical marker consumes exactly one legacy occurrence"
                : "C4. An empty destination preserves all four legacy occurrences");

        Check(icons.SequenceEqual(new[] { "house", "pin" }),
            "C4. Markers sharing a name and position retain their distinct icons");
    }

    static void StoreTests() {
        Run("H1. Pinned migration", () => JournalCase(false));
        Run("H1. Interrupted migration", () => JournalCase(true));
        Run("C4. Empty migration destination", () => IdentityMigrationCase(false));
        Run("C4. Existing migration destination", () => IdentityMigrationCase(true));

        Run("R1. Locked migration completion marker", () => {
            string folder = Folder("retry-migration-marker");
            string path = Path.Combine(folder, "server-markers-migrated.txt");
            File.WriteAllText(path, A + "\r\n");
            object store;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                store = New("ServerProfileStore", folder);
                Check((string)Get(store, "MigratingKey") == "",
                    "R1. A locked completion marker leaves migration state unknown");
                Check(!(bool)Call(store, "RetryFailedReads") &&
                    (string)Get(store, "MigratingKey") == "",
                    "R1. A failed retry preserves the unknown migration state");
            }

            Set(store, "nextReadRetryUtc", DateTime.MaxValue);
            Check(!(bool)Call(store, "RetryFailedReads") &&
                (string)Get(store, "MigratingKey") == "",
                "R1. The retry deadline prevents an early migration read");

            Set(store, "nextReadRetryUtc", DateTime.MinValue);
            Check((bool)Call(store, "RetryFailedReads") &&
                Get(store, "MigratingKey") == null &&
                (bool)Get(store, "Migrated") && (string)Get(store, "MigratedKey") == A,
                "R1. Retry recovers the completed migration without restarting");
            Check(!(bool)Call(store, "RetryFailedReads"),
                "R1. A healthy store reports no further recovery");
        });

        Run("R1. Locked profile index recovery", () => {
            string folder = Folder("retry-profile-index");
            var original = New("ServerProfileStore", folder);
            Touch(original, Server());
            Touch(original, OtherServer());
            Call(original, "BindSquad", A, X, true);

            object store;
            using (new FileStream((string)Get(original, "FilePath"), FileMode.Open, FileAccess.Read, FileShare.None)) {
                store = New("ServerProfileStore", folder);
                Check((bool)Get(store, "LoadFailed"),
                    "R1. A locked profile index records the failed startup read");
            }

            Set(store, "nextReadRetryUtc", DateTime.MinValue);
            bool recovered = (bool)Call(store, "RetryFailedReads");
            string[] keys = Items(Get(store, "Profiles")).Select(p => (string)Get(p, "Key")).ToArray();
            Check(recovered && !(bool)Get(store, "LoadFailed") &&
                keys.Length == 2 && keys.Contains(A) && keys.Contains(B) && Bound(store, A, X, true),
                "R1. Retry restores the original profiles and squad binding without a write");
        });

        Run("H9. Locked profile index", () => {
            string folder = Folder("locked-index");
            var original = New("ServerProfileStore", folder);
            Touch(original, Server());
            Call(original, "Rename", A, "Original server");
            Call(original, "BindSquad", A, X, true);
            Touch(original, Parse("LogNet: Browse: /Game/Island?profile=7"));

            string path = (string)Get(original, "FilePath");
            object recovered;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                recovered = New("ServerProfileStore", folder);
                Check(object.Equals(Call(recovered, "SquadLastUsed", X), DateTime.MaxValue),
                    "H9. A failed index read protects squad bindings while the file is locked");
            }

            Touch(recovered, OtherServer());
            var reopened = New("ServerProfileStore", folder);
            string[] keys = File.ReadAllLines(path)
                .Where(line => line.Length != 0 && line[0] != '#')
                .Select(line => line.Split('\t')[0]).ToArray();

            Check(keys.Length == 3 && keys.Contains(A) && keys.Contains(B) && keys.Contains("sp-7") &&
                Find(reopened, A) != null && Find(reopened, B) != null &&
                Find(reopened, "sp-7") != null &&
                (string)Get(Find(reopened, A), "Name") == "Original server" &&
                Bound(reopened, A, X, true),
                "H9. Touch reloads the original index before adding another profile");
        });

        Run("M8. Profile snapshot readers", () => {
            var store = New("ServerProfileStore", Folder("snapshot"));
            var touched = Touch(store, Server());
            Set(touched, "Name", "Changed outside the store");

            bool readable;
            lock (Get(store, "gate")) {
                var reader = Task.Factory.StartNew(() => {
                    var found = Find(store, A);
                    var profiles = Items(Get(store, "Profiles"));
                    return found != null && profiles.Length == 1 &&
                        (string)Get(found, "Key") == A &&
                        (string)Get(profiles[0], "Key") == A &&
                        (DateTime)Get(found, "LastEnteredUtc") == Entered &&
                        (string)Get(found, "Name") == "";
                });
                readable = reader.Wait(5000) && reader.Result;
            }
            Check(readable,
                "M8. Find and Profiles read the published snapshot while the writer lock is held");

            var copy = Find(store, A);
            Set(copy, "Name", "Mutated copy");
            Check((string)Get(Find(store, A), "Name") == "",
                "M8. Mutating a returned profile leaves the store snapshot unchanged");
        });

        Run("H3. Read-only source rollback", () => {
            string map = Map(Folder("move-rollback"));
            string source = Waypoints(map, A);
            string target = Waypoints(map, B);
            var moving = Marker("Moving", .24f);

            Save(source, moving, Marker("Staying", .32f));
            Save(target, Marker("Original destination", .43f));
            byte[] originalSource = File.ReadAllBytes(source);
            byte[] originalTarget = File.ReadAllBytes(target);
            FileAttributes attributes = File.GetAttributes(source);
            bool rejected = false;

            try {
                File.SetAttributes(source, attributes | FileAttributes.ReadOnly);
                try {
                    Static("ServerProfileStore", "MoveMarkers", source, target, MarkerList(moving));
                }
                catch (TargetInvocationException error) {
                    if (!FileError(error)) throw;
                    rejected = true;
                }
            }
            finally {
                if (File.Exists(source)) File.SetAttributes(source, attributes);
            }

            Check(rejected, "H3. Moving from a read-only source throws a file error");
            Check(File.Exists(source) && originalSource.SequenceEqual(File.ReadAllBytes(source)) &&
                SameNames(Disk(source), "Moving", "Staying"),
                "H3. A failed move preserves every source marker");
            Check(File.Exists(target) && originalTarget.SequenceEqual(File.ReadAllBytes(target)) &&
                SameNames(Disk(target), "Original destination"),
                "H3. A failed source write restores the exact destination content");
        });

        Run("H3. Full marker identity", () => {
            string map = Map(Folder("move-colour"));
            string source = Waypoints(map, A);
            string target = Waypoints(map, B);
            var orange = Marker("Shared name", .27f);
            var blue = Marker("Shared name", .27f);
            Set(blue, "Argb", Color.Blue.ToArgb());
            Save(source, orange, blue);

            int moved = (int)Static("ServerProfileStore", "MoveMarkers",
                source, target, MarkerList(blue));
            var remaining = Disk(source);
            var transferred = Disk(target);

            Check(moved == 1 && remaining.Length == 1 && transferred.Length == 1 &&
                (int)Get(remaining[0], "Argb") == Color.Orange.ToArgb() &&
                (int)Get(transferred[0], "Argb") == Color.Blue.ToArgb() &&
                SameNames(remaining, "Shared name") && SameNames(transferred, "Shared name"),
                "H3. Moving the blue marker leaves the otherwise identical orange marker in place");
        });

        Run("H10. Profile deletion rollback", () => {
            string folder = Folder("delete-rollback");
            var store = New("ServerProfileStore", folder);
            Touch(store, Server());
            Map(folder, "first");
            Map(folder, "second");

            // Use the store's actual enumeration order for the injected second-map failure.
            string[] maps = (string[])Call(store, "MapFolders");
            if (maps.Length != 2) throw new Exception("Expected exactly two map folders.");

            string first = Waypoints(maps[0], A);
            string second = Waypoints(maps[1], A);
            Save(first, Marker("First map", .22f));
            Save(second, Marker("Second map", .33f));
            string blocker = Path.Combine(maps[1], "profiles", ".deleted");
            File.WriteAllText(blocker, "Block archive directory creation");

            bool rejected = false;
            try { rejected = !(bool)Call(store, "Delete", A); }
            catch (TargetInvocationException error) {
                if (!FileError(error)) throw;
                rejected = true;
            }

            Check(rejected, "H10. Delete fails when the second map cannot create its archive");
            Check(Directory.Exists(Path.GetDirectoryName(first)) &&
                Directory.Exists(Path.GetDirectoryName(second)) &&
                SameNames(Disk(first), "First map") &&
                SameNames(Disk(second), "Second map"),
                "H10. Failed deletion restores the first map and preserves the second map");
            Check(Find(store, A) != null && Find(New("ServerProfileStore", folder), A) != null,
                "H10. Failed deletion preserves the profile in memory and on disk");
        });

        Run("H10. Cross-map marker counts", () => {
            string folder = Folder("count-all");
            var store = New("ServerProfileStore", folder);
            Touch(store, Server());
            string first = Waypoints(Map(folder, "first"), A);
            string second = Waypoints(Map(folder, "second"), A);

            Save(first, Marker("One", .20f), DeathMarker());
            Save(second, Marker("Two", .30f), Marker("Three", .40f), DeathMarker());
            Check((int)Call(store, "CountAllMarkers", A) == 3,
                "H10. CountAllMarkers sums ordinary markers across both maps");

            Save(second, Polygon("Invalid waypoint record"));
            Check((int)Call(store, "CountAllMarkers", A) == -1,
                "H10. CountAllMarkers returns minus one when a waypoint file contains a polygon");
        });

        Run("R6. Death-only profile deletion count", () => {
            string folder = Folder("count-death-only");
            var store = New("ServerProfileStore", folder);
            Touch(store, Server());
            Save(Waypoints(Map(folder), A), DeathMarker());

            Check((int)Call(store, "CountAllMarkers", A) == 0,
                "R6. The default profile count excludes death markers");
            Check((int)Call(store, "CountAllMarkers", A, true) == 1,
                "R6. The deletion count includes a profile's only death marker");
        });

        Run("L1. Death marker exclusion", () => {
            string path = Waypoints(Map(Folder("death-count")), A);
            Save(path, Marker("Camp", .20f), DeathMarker());
            var loaded = Disk(path);
            Check(loaded.Length == 2 && loaded.Count(zone => (bool)Get(zone, "IsDeathMarker")) == 1,
                "L1. The count fixture contains one ordinary marker and one death marker");
            Check((int)Static("ServerProfileStore", "CountMarkers", path) == 1,
                "L1. CountMarkers excludes death markers");
        });

        Run("L2. Last entry timestamps", () => {
            string folder = Folder("entry-time");
            var store = New("ServerProfileStore", folder);
            var session = Server();
            Set(session, "InGame", false);

            var initial = Call(store, "Touch", session, Entered);
            Check(initial != null && Find(store, A) != null &&
                (DateTime)Get(initial, "LastEnteredUtc") == DateTime.MinValue,
                "L2. Touch creates an inactive profile without recording an entry time");

            Set(session, "InGame", true);
            DateTime joined = Entered.AddMinutes(2);
            var active = Call(store, "Touch", session, joined);
            Check((DateTime)Get(active, "LastEnteredUtc") == joined,
                "L2. An in-game session updates LastEnteredUtc");

            Set(session, "InGame", false);
            Call(store, "Touch", session, joined.AddHours(1));
            var reopened = New("ServerProfileStore", folder);
            Check((DateTime)Get(Find(reopened, A), "LastEnteredUtc") == joined,
                "L2. A later inactive session preserves the persisted entry time");
        });

        Run("M1. Combined zone capacity", () => {
            string folder = Folder("zone-limit");
            string map = Map(folder);
            string polygons = Path.Combine(map, "zones.tsv");
            string legacy = Waypoints(map, null);
            string target = Waypoints(map, A);
            int maximum = (int)AppType("ZoneStore").GetField("MaxZones", S).GetValue(null);

            // Each file is valid independently. The proposed merge exceeds the limit by one.
            Save(polygons, Enumerable.Repeat(Polygon("Boundary"), maximum - 1).ToArray());
            Save(target, Marker("Existing", .22f));
            Save(legacy, Marker("Incoming", .31f));

            Check(((IList)Static("ZoneStore", "Load", polygons)).Count == maximum - 1 &&
                Disk(target).Length == 1 && Disk(legacy).Length == 1,
                "M1. The existing polygons and destination marker exactly fill the map");

            var store = New("ServerProfileStore", folder);
            bool rejected = false;
            try { Call(store, "MigrateLegacy", A); }
            catch (TargetInvocationException error) {
                if (!(error.InnerException is InvalidDataException)) throw;
                rejected = true;
            }

            Check(rejected, "M1. Migration rejects a combined polygon and marker count above MaxZones");
            Check(!(bool)Get(store, "Migrated") &&
                !File.Exists((string)Get(store, "MigrationMarkerPath")) &&
                SameNames(Disk(legacy), "Incoming") &&
                SameNames(Disk(target), "Existing"),
                "M1. Capacity rejection preserves both waypoint files and leaves migration incomplete");
        });
    }

    class Sink<T> {
        public readonly List<object> Seen = new List<object>();
        public void On(T value) { Seen.Add(value); }
    }

    static void WithWatcher(string name, Action<string, object, List<object>> test) {
        string path = Path.Combine(Folder(name), "SCUM.log");
        Type sessionType = AppType("GameSession");
        object sink = Activator.CreateInstance(typeof(Sink<>).MakeGenericType(sessionType));
        Delegate callback = Delegate.CreateDelegate(
            typeof(Action<>).MakeGenericType(sessionType), sink, "On");
        var watcher = New("GameSessionWatcher", path, callback, 2000);
        using ((IDisposable)watcher) {
            // Poll synchronously without starting the watcher's timer.
            test(path, watcher, (List<object>)Get(sink, "Seen"));
        }
    }

    static void LogTests() {
        Run("M5. Anchored log parsing", () => {
            const string chat = "[t][f]LogChat: hi LogNet: Browse: 1.2.3.4:7777/Game/X";
            const string fakeExit = "LogTemp: text LogExit: Exiting.";

            var ignored = Parse(chat);
            Check(Get(ignored, "GroupKey") == null &&
                Get(ignored, "Kind").ToString() == "Unknown" &&
                !(bool)Get(ignored, "InGame"),
                "M5. A Browse marker embedded in chat cannot create a server session");

            var joined = Parse(BrowseA);
            Check(SessionIs(joined, A, true) &&
                Get(joined, "Kind").ToString() == "Server" &&
                (string)Get(joined, "Address") == "202.189.13.59:7000",
                "M5. A timestamped LogNet Browse line still identifies the server");

            Check(SessionIs(Parse(BrowseA, chat), A, true),
                "M5. Embedded chat text cannot replace an active server");
            Check(SessionIs(Parse(BrowseA, fakeExit), A, true),
                "M5. An exit marker embedded in LogTemp leaves the session in game");
            Check(SessionIs(Parse(BrowseA, ExitLine), A, false),
                "M5. A genuine LogWindows RequestExit clears InGame and retains the group key");
        });

        Run("M4. Missing log transition", () => WithWatcher("watcher-missing", (path, watcher, seen) => {
            File.WriteAllText(path, BrowseA + "\n", Encoding.ASCII);
            Call(watcher, "PollOnce");
            Check((bool)Get(watcher, "LogFound") && seen.Count == 1 &&
                SessionIs(seen[0], A, true),
                "M4. The initial poll publishes the active server");

            WithEngine(Folder("missing-log-engine"), engine => {
                Apply(engine, Get(watcher, "Current"));
                Check((int)Get(engine, "WpfServerProfileStatus") == 1 && Active(engine) == A,
                    "M4. The engine initially reports a detected server");

                seen.Clear();
                File.Move(path, path + ".renamed");
                Call(watcher, "PollOnce");

                Check(seen.Count == 1 && SessionIs(seen[0], A, false) &&
                    !(bool)Get(watcher, "LogFound") &&
                    SessionIs(Get(watcher, "Current"), A, false),
                    "M4. A missing log emits one inactive notification with the previous group key");

                Call(watcher, "PollOnce");
                Check(seen.Count == 1 && !(bool)Get(watcher, "LogFound"),
                    "M4. A second missing-log poll emits no additional notification");

                object session = seen.Count == 1 ? seen[0] : Get(watcher, "Current");
                Call(engine, "WpfApplyGameSession", session, false);
                Check((int)Get(engine, "WpfServerProfileStatus") == 2 &&
                    Get(engine, "WpfDetectedProfileKey") == null,
                    "M4. The engine reports a missing log after receiving LogFound false");
            });
        }));

        Run("H13. In-place log replacement", () => WithWatcher("watcher-rewrite", (path, watcher, seen) => {
            byte[] original = Encoding.ASCII.GetBytes(BrowseA.PadRight(320) + "\n");
            byte[] replacement = Encoding.ASCII.GetBytes(BrowseB.PadRight(320) + "\n");
            File.WriteAllBytes(path, original);
            DateTime creation = File.GetCreationTimeUtc(path);
            Call(watcher, "PollOnce");

            Check(seen.Count == 1 && SessionIs(seen[0], A, true),
                "H13. The watcher reads server A before the in-place rewrite");
            long oldOffset = (long)Get(watcher, "offset");

            // Overwrite the existing bytes without truncating or recreating the file.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                stream.Position = 0;
                stream.Write(replacement, 0, replacement.Length);
                stream.Flush();
            }

            Check(new FileInfo(path).Length == oldOffset &&
                File.GetCreationTimeUtc(path) == creation &&
                original[0] != replacement[0],
                "H13. The replacement changes the file head while retaining its length and creation time");

            Call(watcher, "PollOnce");
            Check(seen.Count == 2 && SessionIs(seen[1], B, true) &&
                SessionIs(Get(watcher, "Current"), B, true),
                "H13. A changed file head resets parsing even when the old offset is still valid");
        }));
    }

    class SquadWorld {
        public string Current;
        public bool Pending;
        public bool FailConnect;
        public bool FailDisconnect;
        public readonly List<string> Calls = new List<string>();
        public readonly object Target;

        public SquadWorld(string current) {
            Current = current;
            Target = New("DelegateSquadTarget",
                (Func<string>)(() => Current),
                (Func<string, bool>)(id => id == X || id == Y),
                (Action<string>)Disconnect,
                (Action<string>)Connect,
                (Func<bool>)(() => Pending));
        }

        void Disconnect(string id) {
            Calls.Add("disconnect:" + id);
            if (FailDisconnect) throw new IOException("Injected disconnect failure");
            if (Current == id) Current = null;
        }

        void Connect(string id) {
            Calls.Add("connect:" + id);
            if (FailConnect) throw new IOException("Injected connect failure");
            Current = id;
        }
    }

    static bool Bound(object store, string key, string id, bool connected) {
        var profile = Find(store, key);
        if (profile == null) return false;
        string actual = (string)Get(profile, "SquadId");
        return (id == null ? string.IsNullOrEmpty(actual) : actual == id) &&
            (bool)Get(profile, "SquadConnected") == connected;
    }

    static object SwitchStore(string name, bool boundDestination) {
        var store = New("ServerProfileStore", Folder(name));
        Touch(store, Server());
        Touch(store, OtherServer());
        if (boundDestination) Call(store, "BindSquad", B, Y, true);
        else Set(store, "LegacySquadId", Y);
        return store;
    }

    static bool TrySwitch(object store, SquadWorld world, out string want) {
        object[] args = { store, world.Target, A, B, null };
        bool result = (bool)Static("ServerSquadSwitcher", "TrySwitch", args);
        want = (string)args[4];
        return result;
    }

    static void SwitcherTests() {
        Run("G5. First-server restart with a connected squad", () => {
            string folder = Folder("restart-first-squad");
            var store = New("ServerProfileStore", folder);
            Map(folder);
            Touch(store, Server());
            Call(store, "MigrateLegacy", A);
            var world = new SquadWorld(X);
            Check(Bound(store, A, null, false),
                "G5. The first detected server starts without a squad binding");

            object[] args = { store, world.Target, null, A, null };
            bool switched = (bool)Static("ServerSquadSwitcher", "TrySwitch", args);
            Check(switched && (string)args[4] == X && world.Current == X &&
                world.Calls.Count == 0 && Bound(store, A, X, true),
                "G5. First-server adoption binds the current squad without disconnecting or connecting");
        });

        Run("G6. Restart on the already migrated server", () => {
            string folder = Folder("restart-same-squad");
            var original = New("ServerProfileStore", folder);
            Map(folder);
            Touch(original, Server());
            Call(original, "MigrateLegacy", A);
            Call(original, "BindSquad", A, X, true);

            var store = New("ServerProfileStore", folder);
            var world = new SquadWorld(X);
            Check((bool)Get(store, "Migrated") && Bound(store, A, X, true),
                "G6. Restart restores the completed migration and connected squad binding");

            Static("ServerSquadSwitcher", "Reconcile", store, world.Target, A);
            Check(world.Calls.Count == 0 && world.Current == X && Bound(store, A, X, true),
                "G6. Reconciliation preserves the current squad without relay calls");

            object[] args = { store, world.Target, A, A, true, null };
            bool switched = (bool)Static("ServerSquadSwitcher", "ApplySwitch", args);
            Check(switched && (string)args[5] == X && world.Calls.Count == 0 &&
                world.Current == X && Bound(store, A, X, true),
                "G6. Applying the same server succeeds without disconnecting or connecting");
        });

        Run("R4. Switching with a failed index read", () => {
            var original = SwitchStore("switch-locked-index", true);
            string folder = (string)Get(original, "DataFolder");
            object store;
            using (new FileStream((string)Get(original, "FilePath"), FileMode.Open, FileAccess.Read, FileShare.None))
                store = New("ServerProfileStore", folder);

            Check((bool)Get(store, "LoadFailed"),
                "R4. The switch fixture starts with an unavailable index");
            var world = new SquadWorld(X);
            string want;
            bool switched = TrySwitch(store, world, out want);
            Check(!switched && want == null && world.Calls.Count == 0 && world.Current == X,
                "R4. A failed index read prevents disconnect and connect calls");

            Static("ServerSquadSwitcher", "Reconcile", store, world.Target, B);
            Check((bool)Get(store, "LoadFailed") && world.Calls.Count == 0 &&
                Bound(New("ServerProfileStore", folder), B, Y, true),
                "R4. Reconcile leaves the destination binding intact until index recovery");
        });

        Run("R5. Missing source profile", () => {
            string folder = Folder("switch-missing-source");
            var store = New("ServerProfileStore", folder);
            Touch(store, OtherServer());
            Call(store, "BindSquad", B, Y, true);
            var world = new SquadWorld(X);
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(switched && want == Y && world.Current == Y &&
                world.Calls.SequenceEqual(new[] { "disconnect:" + X, "connect:" + Y }),
                "R5. A missing source still permits switching to the destination squad");
            Check(Find(store, A) == null && Find(New("ServerProfileStore", folder), A) == null,
                "R5. Capturing the source squad cannot recreate a missing profile");
        });

        Run("H5. Pending squad switch", () => {
            var store = SwitchStore("switch-pending", true);
            var world = new SquadWorld(X);
            world.Pending = true;
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(!switched && world.Calls.Count == 0 && world.Current == X,
                "H5. A pending current squad prevents disconnect and connect calls");
            Check(Bound(store, A, null, false) && Bound(store, B, Y, true),
                "H5. A pending switch preserves the source and destination bindings");
        });

        Run("H6. Failed connection to an existing binding", () => {
            var store = SwitchStore("switch-connect-bound", true);
            var world = new SquadWorld(X);
            world.FailConnect = true;
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(!switched && world.Current == null &&
                world.Calls.SequenceEqual(new[] { "disconnect:" + X, "connect:" + Y }),
                "H6. A throwing Connect returns false after the source disconnects");
            Check(Bound(store, B, Y, true),
                "H6. A failed connection preserves the existing destination binding");
        });

        Run("H6. Failed adoption", () => {
            var store = SwitchStore("switch-connect-adopt", false);
            var world = new SquadWorld(X);
            world.FailConnect = true;
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(!switched && world.Calls.SequenceEqual(
                new[] { "disconnect:" + X, "connect:" + Y }) &&
                Bound(store, B, null, false) && (string)Get(store, "LegacySquadId") == Y,
                "H6. Failed legacy adoption leaves the destination unbound and retains the legacy squad");
        });

        Run("H6. Failed disconnection", () => {
            var store = SwitchStore("switch-disconnect", true);
            var world = new SquadWorld(X);
            world.FailDisconnect = true;
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(!switched && world.Current == X &&
                world.Calls.SequenceEqual(new[] { "disconnect:" + X }),
                "H6. A throwing Disconnect prevents any Connect attempt");
            Check(Bound(store, B, Y, true),
                "H6. Disconnect failure preserves the destination binding");
        });

        Run("H5. Successful switch", () => {
            var store = SwitchStore("switch-success", false);
            var world = new SquadWorld(X);
            string want;
            bool switched = TrySwitch(store, world, out want);

            Check(switched && want == Y && world.Current == Y &&
                world.Calls.SequenceEqual(new[] { "disconnect:" + X, "connect:" + Y }),
                "H5. A healthy switch disconnects X and connects Y in order");
            Check(Bound(store, A, X, true) && Bound(store, B, Y, true) &&
                Get(store, "LegacySquadId") == null,
                "H6. Successful adoption records both bindings and consumes the legacy squad");
        });

        Run("M3. Pending reconciliation", () => {
            var store = SwitchStore("switch-reconcile", true);
            var world = new SquadWorld(X);
            world.Pending = true;
            Static("ServerSquadSwitcher", "Reconcile", store, world.Target, B);

            Check(Bound(store, B, Y, true) && world.Current == X && world.Calls.Count == 0,
                "M3. Reconcile leaves an existing binding unchanged while the current squad is pending");

            world.Pending = false;
            Static("ServerSquadSwitcher", "Reconcile", store, world.Target, B);
            Check(Bound(store, B, X, true),
                "M3. Reconcile resumes recording the current squad after pending clears");
        });
    }

    static string Active(object engine) {
        return (string)Get(engine, "WpfActiveProfileKey");
    }

    static object Markers(object engine) {
        return Call(engine, "WpfSavedMarkers");
    }

    static void Apply(object engine, object session) {
        Call(engine, "WpfApplyGameSession", session, true);
    }

    static bool Waypoint(object engine, string name, float x) {
        // Invoke the exact nullable PointF signature on the .NET Framework reflection binder.
        MethodInfo method = engine.GetType().GetMethod("WpfWaypoint", F, null,
            new[] { typeof(string), typeof(PointF?) }, null);
        return (bool)method.Invoke(engine, new object[] { name, new PointF(x, .47f) });
    }

    static bool SamePath(string left, string right) {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);
    }

    static void WithEngine(string app, Action<object> test) {
        using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
            var engine = Get(runtime, "engine");
            if (!(bool)Get(engine, "diagnosticMode") ||
                !SamePath((string)Get(engine, "dataFolder"), app) ||
                !SamePath((string)Get(engine, "settingsPath"), Path.Combine(app, "settings.ini")))
                throw new InvalidOperationException("The diagnostic runtime is outside its isolated profile.");
            test(engine);
        }
    }

    static void EditorCase(bool roundTrip) {
        string app = Folder(roundTrip ? "editor-round-trip" : "editor-same-profile");
        string map = Map(app);
        string pathA = Waypoints(map, A);
        string pathB = Waypoints(map, B);
        string zonesPath = Path.Combine(map, "zones.tsv");
        string description = roundTrip ? "after A to B to A" : "on the original profile";

        WithEngine(app, engine => {
            Apply(engine, Server());
            Check(Active(engine) == A && Waypoint(engine, "M1", .21f) &&
                SameNames(Disk(pathA), "M1"),
                "C3. Profile A has M1 before the zone editor opens");

            using (var editor = (IDisposable)Call(engine, "WpfZoneEditor")) {
                string editorPath = (string)Get(editor, "WaypointsPath");
                Check(SamePath(editorPath, pathA),
                    "C3. The unopened editor captures profile A's waypoint path");

                Check(Waypoint(engine, "M2", .32f) &&
                    SameNames(Markers(engine), "M1", "M2") &&
                    SameNames(Disk(pathA), "M1", "M2"),
                    "C3. M2 is saved while the zone editor remains open");

                if (roundTrip) {
                    Apply(engine, OtherServer());
                    Check(Active(engine) == B && Items(Markers(engine)).Length == 0,
                        "C3. Switching to B hides A's markers");
                    Check(Waypoint(engine, "B only", .43f),
                        "C3. B accepts its own marker while A's editor remains open");

                    Apply(engine, Server());
                    Check(Active(engine) == A && SameNames(Markers(engine), "M1", "M2"),
                        "C3. Returning to A restores both markers before editor save");
                }

                IList polygons = MarkerList(Polygon("Editor polygon"));
                bool saved = (bool)Call(engine, "SaveSwitchedProfileZones", editorPath, polygons);
                Check(saved, "C3. The editor save succeeds " + description);
                if (saved) Call(engine, "ProfileZonesSaved", polygons);

                Check(Active(engine) == A && SameNames(Disk(pathA), "M1", "M2"),
                    "C3. The waypoint file retains M1 and M2 " + description);
                Check(SameNames(Markers(engine), "M1", "M2"),
                    "C3. Engine markers retain M1 and M2 " + description);

                var diskPolygons = Disk(zonesPath);
                Check(SameNames(diskPolygons, "Editor polygon") &&
                    ((PointF[])Get(diskPolygons[0], "Points")).Length == 3 &&
                    SameNames(Get(engine, "zones"), "Editor polygon", "M1", "M2"),
                    "C3. The polygon is saved to zones.tsv and retained in engine memory " + description);

                if (roundTrip)
                    Check(SameNames(Disk(pathB), "B only"),
                        "C3. Saving A's editor preserves B's separate waypoint file");
            }
        });
    }

    static void EngineTests() {
        Run("C3. Editor save on the same profile", () => EditorCase(false));
        Run("C3. Editor save after a profile round trip", () => EditorCase(true));

        Run("C5. Migration into a manually active destination", () => {
            string app = Folder("active-migration");
            string map = Map(app);
            string legacy = Waypoints(map, null);
            string target = Waypoints(map, A);
            var initial = New("ServerProfileStore", app);
            Touch(initial, Server());
            Save(legacy, Marker("L", .26f));

            WithEngine(app, engine => {
                var store = Get(engine, "WpfServerProfileStore");
                Check(!(bool)Get(store, "Migrated") &&
                    (bool)Call(engine, "WpfViewServerProfile", A) &&
                    Active(engine) == A && Items(Markers(engine)).Length == 0 &&
                    SameNames(Disk(legacy), "L"),
                    "C5. The manual view opens A before legacy migration");

                Apply(engine, Server());
                Check((bool)Get(store, "Migrated") && (string)Get(store, "MigratedKey") == A &&
                    SameNames(Disk(target), "L"),
                    "C5. Detection migrates L into the already active destination");
                Check(Active(engine) == A && SameNames(Markers(engine), "L"),
                    "C5. The engine reloads L even though the active profile key is unchanged");
            });
        });

        Run("H2. Failed switch and H4 retry", () => {
            string app = Folder("failed-switch");
            string map = Map(app);
            string target = Waypoints(map, A);
            string legacy = Waypoints(map, null);

            // No legacy waypoint file exists, so migration can finish before the target load fails.
            Save(Path.Combine(map, "zones.tsv"), Polygon("Healthy polygon"));
            Save(target, Polygon("Invalid waypoint"));

            WithEngine(app, engine => {
                var store = Get(engine, "WpfServerProfileStore");
                Check(Active(engine) == null && !(bool)Get(store, "Migrated") &&
                    !File.Exists(legacy),
                    "H2. The fixture starts in legacy mode without a legacy waypoint file");

                Apply(engine, Server());
                Check((bool)Get(store, "Migrated") && (string)Get(store, "MigratedKey") == A &&
                    Active(engine) == null && (string)Get(engine, "pendingSwitchKey") == A,
                    "H2. An invalid destination leaves the migrated engine without an active profile");

                bool saved = Waypoint(engine, "Blocked marker", .36f);
                Check(!saved && !File.Exists(legacy) &&
                    SameNames(Disk(target), "Invalid waypoint") &&
                    !Names(Markers(engine)).Contains("Blocked marker"),
                    "H2. Marker saving is refused while migrated storage has no active profile");

                Save(target, Marker("Recovered", .45f));
                Set(engine, "nextSwitchRetryUtc", DateTime.MinValue);
                Call(engine, "WpfRetryProfileSwitch");

                Check(Active(engine) == A && Get(engine, "pendingSwitchKey") == null &&
                    SameNames(Markers(engine), "Recovered") &&
                    SamePath((string)Get(engine, "customWaypointsPath"), target),
                    "H4. An immediate retry switches to the repaired destination without another log event");
                Check(Waypoint(engine, "After retry", .52f) &&
                    SameNames(Disk(target), "Recovered", "After retry"),
                    "H4. Marker saving resumes in the repaired profile");
            });
        });

        Run("H11. Healthy profile recovery", () => {
            string app = Folder("load-recovery");
            string map = Map(app);
            string target = Waypoints(map, B);

            WithEngine(app, engine => {
                Apply(engine, Server());
                Check(Active(engine) == A, "H11. Profile A is active before the load failure");
                Save(target, Marker("Healthy", .25f));
                Set(engine, "zonesLoadFailed", true);

                Apply(engine, OtherServer());
                Check(Active(engine) == B && !(bool)Get(engine, "zonesLoadFailed") &&
                    SameNames(Markers(engine), "Healthy"),
                    "H11. A healthy profile reload clears the previous zonesLoadFailed flag");
                Check(Waypoint(engine, "Saved after recovery", .35f) &&
                    SameNames(Disk(target), "Healthy", "Saved after recovery"),
                    "H11. Waypoint saving succeeds after recovery");
            });
        });

        Run("H12. Navigation target surviving a full-map reload", () => {
            string app = Folder("navigation-reload");
            WithEngine(app, engine => {
                Apply(engine, Server());
                Check(Active(engine) == A && Waypoint(engine, "Destination", .29f),
                    "H12. A navigation marker is saved on A");

                object marker = Items(Markers(engine)).Single();
                Call(engine, "WpfTarget", marker);
                Check(object.ReferenceEquals(Get(engine, "searchTarget"), marker),
                    "H12. The saved marker becomes the current navigation target");

                object reloaded = Static("MapSidecarStore", "Reload", Get(engine, "mapSidecarPaths"));
                Set(engine, "zones", reloaded);
                var copies = Items(Markers(engine));

                Check(copies.Length == 1 && !object.ReferenceEquals(copies[0], marker) &&
                    SameNames(copies, "Destination") &&
                    object.ReferenceEquals(Get(engine, "searchTarget"), marker),
                    "H12. Reloaded zones contain a copy while navigation still references the original marker");

                Apply(engine, OtherServer());
                Check(Active(engine) == B && Get(engine, "searchTarget") == null &&
                    Get(engine, "WpfCurrentTarget") == null,
                    "H12. Switching profiles clears navigation even after marker references change");
            });
        });

        Run("C6/M2. Saved markers window", () => {
            string app = Folder("saved-markers-window");
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var engine = Get(runtime, "engine");
                Apply(engine, Server());
                Check(Active(engine) == A && Waypoint(engine, "On A", .31f),
                    "C6. A marker is saved on A");

                var alone = (System.Windows.Window)Call(runtime, "BuildSavedMarkers");
                Check(UiTagged<System.Windows.Controls.Button>(alone, "marker-move").Visibility != System.Windows.Visibility.Visible,
                    "C6. Move to server is hidden while A is the only profile");
                alone.Close();

                Apply(engine, OtherServer());
                Check(Active(engine) == B && Waypoint(engine, "On B", .33f),
                    "C6. A marker is saved on B");
                Apply(engine, Server());
                Check(Active(engine) == A, "C6. The engine is back on A");

                // The window must decide from the profile index, not by opening other profiles' marker files.
                string other = Waypoints(Map(app), B);
                System.Windows.Window dialog;
                using (new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.None))
                    dialog = (System.Windows.Window)Call(runtime, "BuildSavedMarkers");
                var list = UiTagged<System.Windows.Controls.ListBox>(dialog, "marker-list");
                Check(UiTagged<System.Windows.Controls.Button>(dialog, "marker-move").Visibility == System.Windows.Visibility.Visible &&
                    list.Items.Count == 1,
                    "C6. Move to server is visible from the profile index while B's marker file is locked");

                list.SelectedIndex = 0;
                object stale = ((System.Windows.Controls.ListBoxItem)list.SelectedItem).Tag;
                Apply(engine, OtherServer());
                Check(Active(engine) == B && Get(engine, "searchTarget") == null,
                    "M2. The profile switches to B while the window still lists A's marker");

                UiClick(UiTagged<System.Windows.Controls.Button>(dialog, "marker-navigate"));
                var current = Items(Markers(engine));
                var listed = list.Items.Cast<System.Windows.Controls.ListBoxItem>().Select(item => item.Tag).ToArray();
                Check(!object.ReferenceEquals(Get(engine, "searchTarget"), stale) && Get(engine, "searchTarget") == null,
                    "M2. Navigate does not target the marker of the previous profile");
                Check(listed.Length == current.Length && listed.All(tag => current.Contains(tag)) && SameNames(listed, "On B"),
                    "M2. The window rebuilds its list from the current profile");
                dialog.Close();
            }
        });

        Run("M9. Manual view and H7 restart", () => {
            string app = Folder("manual-settings");
            string settings = Path.Combine(app, "settings.ini");

            WithEngine(app, engine => {
                // A is the migration fallback. B must be restored from the saved real selection.
                Apply(engine, Server());
                Check(Active(engine) == A && Waypoint(engine, "A marker", .20f),
                    "M9. Profile A is established as the migration destination");

                Apply(engine, OtherServer());
                Check(Active(engine) == B && Waypoint(engine, "B marker", .30f) &&
                    (string)Get(engine, "WpfLastRealProfileKey") == B &&
                    (string)Get(Get(engine, "WpfServerProfileStore"), "MigratedKey") == A,
                    "M9. The last real profile differs from the migration fallback");

                bool viewed = (bool)Call(engine, "WpfViewServerProfile", A);
                Check(viewed && Active(engine) == A &&
                    !(bool)Get(engine, "WpfActiveProfileDetected") &&
                    SameNames(Markers(engine), "A marker"),
                    "M9. A manual view displays A while B remains the detected server");
                Check((string)Get(engine, "WpfLastRealProfileKey") == B,
                    "M9. A manual view leaves the last real profile key unchanged");

                bool previous = (bool)Get(engine, "diagnosticMode");
                bool saved;
                Set(engine, "diagnosticMode", false);
                try { saved = (bool)Call(engine, "SaveSettings"); }
                finally { Set(engine, "diagnosticMode", previous); }

                string[] profileLines = File.Exists(settings)
                    ? File.ReadAllLines(settings)
                        .Where(line => line.StartsWith("ServerProfile=", StringComparison.Ordinal)).ToArray()
                    : new string[0];

                Check(saved && profileLines.SequenceEqual(new[] { "ServerProfile=" + B }),
                    "M9. settings.ini records the last real server key during a manual view");
            });

            WithEngine(app, restored => {
                Check(Active(restored) == B &&
                    (string)Get(restored, "WpfLastRealProfileKey") == B &&
                    SameNames(Markers(restored), "B marker"),
                    "H7. Restart restores B and its markers instead of the manually viewed profile");
            });
        });
    }

    static void SeedUpgrade(string app, params object[] markers) {
        // Generate real returning-player settings without copying the notice flag.
        string seed = Folder("notice-settings");
        string settings = Path.Combine(seed, "settings.ini");
        if (!File.Exists(settings)) {
            WithEngine(seed, engine => {
                Set(engine, "diagnosticMode", false);
                try {
                    if (!(bool)Call(engine, "WpfCompleteOnboarding"))
                        throw new IOException("Could not save the upgrade fixture settings.");
                }
                finally { Set(engine, "diagnosticMode", true); }
            });
        }
        File.Copy(settings, Path.Combine(app, "settings.ini"), true);
        Save(Waypoints(Map(app), null), markers);
    }

    static string[] NoticeBody(object runtime) {
        var window = (System.Windows.Window)Call(runtime, "BuildServerNotice");
        try {
            var body = UiTagged<System.Windows.Controls.StackPanel>(window, "server-notice-body");
            return UiChildren(body).OfType<System.Windows.Controls.TextBlock>()
                .Select(text => text.Text).ToArray();
        }
        finally { window.Close(); }
    }

    static void ClickNotice(object runtime, string tag) {
        var window = (System.Windows.Window)Call(runtime, "BuildServerNotice");
        UiClick(UiTagged<System.Windows.Controls.Button>(window, tag));
    }

    static void NoticeRestartCase(bool withSquad) {
        string id = withSquad ? "P4" : "P3";
        string app = Folder(withSquad ? "notice-restart-squad" : "notice-restart-markers");
        SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));

        using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
            var engine = Get(runtime, "engine");
            Set(engine, "WpfLegacySquadLabel", new Func<string>(() => withSquad ? "Alpha" : null));
            Apply(engine, Server());
            var store = Get(engine, "WpfServerProfileStore");
            Check((bool)Get(store, "Migrated") && !(bool)Get(store, "NoticeShown"),
                id + ". Migration completes without acknowledging the pending notice");
        }

        using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
            var engine = Get(runtime, "engine");
            string name = (string)Call(engine, "WpfProfileName", A);
            string expected = (string)Static("Localization", "T", "ServerNoticeMarkersDone",
                new object[] { 2, name });
            string[] lines = NoticeBody(runtime);

            Check((bool)Get(runtime, "serverNoticePending") &&
                (int)Get(engine, "WpfMigratedCount") == 2 &&
                (string)Get(engine, "WpfMigratedKey") == A &&
                lines.Contains(expected),
                id + ". Restart restores the pending notice with its migrated marker count and destination");
            Check(!(bool)Get(Get(engine, "WpfServerProfileStore"), "NoticeShown"),
                id + ". Closing the notice without a button leaves it unacknowledged");

            if (withSquad) {
                string squad = (string)Static("Localization", "T", "ServerNoticeSquadDone",
                    new object[] { "Alpha", name });
                Check((string)Get(engine, "WpfMigratedSquad") == "Alpha" && lines.Contains(squad),
                    "P4. Restart restores the original squad label in the completed notice");
            }
            else {
                Check(Get(engine, "WpfMigratedSquad") == null,
                    "P3. An empty squad summary restores a null label");
            }

            ClickNotice(runtime, "server-notice-ok");
        }

        using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
            Check(!(bool)Get(runtime, "serverNoticePending") &&
                (bool)Get(Get(runtime, "engine"), "WpfServerProfileStore").GetType()
                    .GetProperty("NoticeShown", F).GetValue(Get(Get(runtime, "engine"), "WpfServerProfileStore"), null) &&
                File.Exists(Path.Combine(app, "server-markers-notice-pending.txt")),
                id + ". Acknowledgement suppresses the next notice and retains the migration summary");
        }
    }

    static void NoticeTests() {
        Run("G1. Server notice readiness", () => {
            bool matches = true;
            for (int blockers = 0; blockers < 32; blockers++) {
                bool pending = (blockers & 1) == 0;
                bool dialogs = (blockers & 2) != 0;
                bool setup = (blockers & 4) != 0;
                bool onboarding = (blockers & 8) != 0;
                bool update = (blockers & 16) != 0;
                Func<bool, bool, bool> ready = (game, map) =>
                    (bool)Static("WpfFieldConsoleRuntime", "ServerNoticeReady",
                        pending, dialogs, setup, onboarding, update, game, map);
                bool clear = blockers == 0;
                matches &= !ready(true, false);
                matches &= ready(true, true) == clear;
                matches &= ready(false, false) == clear;
                matches &= ready(false, true) == clear;
            }
            Check(matches,
                "G1. All 128 notice states respect game focus, map visibility and modal blockers");
        });

        Run("G2. Migration completes before the pending notice", () => {
            string app = Folder("notice-migration-done");
            SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));
            // One existing occurrence makes the moved count differ from the startup count.
            Save(Waypoints(Map(app), A), Marker("One", .20f));
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var engine = Get(runtime, "engine");
                Check((bool)Get(runtime, "serverNoticePending") &&
                    (int)Get(runtime, "serverNoticeMarkers") == 2,
                    "G2. The returning player starts with two legacy markers and a pending notice");

                Apply(engine, Server());
                string name = (string)Call(engine, "WpfProfileName", A);
                string expected = (string)Static("Localization", "T",
                    "ServerNoticeMarkersDone", new object[] { 1, name });
                string single = (string)Static("Localization", "Get", "ServerNoticeSingle");
                string[] lines = NoticeBody(runtime);

                Check((bool)Get(runtime, "serverNoticePending") &&
                    (int)Get(engine, "WpfMigratedCount") == 1 &&
                    (string)Get(engine, "WpfMigratedKey") == A &&
                    SameNames(Disk(Waypoints(Map(app), A)), "One", "Two"),
                    "G2. Migration retains the pending notice and records the actual moved count");
                Check(lines.Contains(expected) && !lines.Contains(single),
                    "G2. The completed notice names the destination and omits the single-player explanation");
            }
        });

        Run("G3. Migration notice retains the squad", () => {
            string app = Folder("notice-migration-squad");
            SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var engine = Get(runtime, "engine");
                Set(engine, "WpfLegacySquadLabel", new Func<string>(() => "Alpha"));
                Apply(engine, Server());
                Set(engine, "WpfLegacySquadLabel", null);
                Apply(engine, OtherServer());

                string expected = (string)Static("Localization", "T", "ServerNoticeSquadDone",
                    new object[] { "Alpha", Call(engine, "WpfProfileName", A) });
                Check(Active(engine) == B && (string)Get(engine, "WpfMigratedSquad") == "Alpha" &&
                    NoticeBody(runtime).Contains(expected),
                    "G3. The completed notice retains Alpha and its original migration destination");
            }
        });

        Run("G4. Migration HUD toast", () => {
            string app = Folder("notice-migration-toast");
            SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));
            WithEngine(app, engine => {
                Set(engine, "WpfLegacySquadLabel", new Func<string>(() => null));
                Apply(engine, Server());
                string expected = (string)Static("Localization", "T", "ServerMigratedNote",
                    new object[] { 2 });

                Check((string)Get(engine, "WpfToastText") == expected &&
                    (string)Get(engine, "note") == expected &&
                    Get(engine, "WpfToastShortText") == null &&
                    (int)Get(engine, "WpfToastSeconds") == 8 &&
                    (DateTime)Get(engine, "WpfToastUntilUtc") == DateTime.MinValue,
                    "G4. The migration toast waits for a visible HUD with its full eight seconds");

                DateTime now = DateTime.UtcNow;
                Call(engine, "WpfStartToast");
                DateTime until = (DateTime)Get(engine, "WpfToastUntilUtc");
                Check(until.Kind == DateTimeKind.Utc &&
                    until >= now.AddSeconds(7) && until <= now.AddSeconds(9) &&
                    (int)Get(engine, "WpfToastSeconds") == 0,
                    "G4. Starting the toast sets its eight-second deadline and clears the waiting state");
            });
        });

        Run("N1. Legacy upgrade notice", () => {
            string app = Folder("notice-legacy");
            SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f), DeathMarker());
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                Check(!(bool)Get(Get(runtime, "engine"), "WpfIsFirstLaunch") &&
                    (bool)Get(runtime, "serverNoticePending") &&
                    (int)Get(runtime, "serverNoticeMarkers") == 3,
                    "N1. The pending upgrade notice counts ordinary and death markers");

                var window = (System.Windows.Window)Call(runtime, "BuildServerNotice");
                try {
                    var body = UiTagged<System.Windows.Controls.StackPanel>(window, "server-notice-body");
                    string expected = (string)Static("Localization", "T",
                        "ServerNoticeMarkers", new object[] { 3 });
                    Check(UiChildren(body).OfType<System.Windows.Controls.TextBlock>()
                        .Any(text => text.Text == expected),
                        "N1. The notice displays the localized legacy marker count");
                    Check(UiTagged<System.Windows.Controls.Button>(window, "server-notice-ok") != null &&
                        UiTagged<System.Windows.Controls.Button>(window, "server-notice-open") != null,
                        "N1. The notice contains both tagged actions");
                }
                finally { window.Close(); }
            }
        });

        Action<string> acknowledge = tag => {
            string app = Folder("notice-shown-" + tag);
            SeedUpgrade(app, Marker("One", .20f));
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                Check((bool)Get(runtime, "serverNoticePending"),
                    "N2. The upgrade notice is initially pending");
                var store = Get(Get(runtime, "engine"), "WpfServerProfileStore");
                ClickNotice(runtime, tag);
                Check((bool)Get(store, "NoticeShown") &&
                    File.ReadAllLines(Path.Combine(app, "server-markers-notice.txt"))
                        .SequenceEqual(new[] { "1" }),
                    "N2. Acknowledgement persists the notice flag");
            }
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                Check(!(bool)Get(runtime, "serverNoticePending"),
                    "N2. An acknowledged notice stays suppressed after restart through " + tag);
            }
        };
        Run("N2. Acknowledge with OK", () => acknowledge("server-notice-ok"));
        Run("N2. Acknowledge with Open", () => acknowledge("server-notice-open"));

        Run("N3. Fresh installation", () => {
            string app = Folder("notice-fresh");
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var store = Get(Get(runtime, "engine"), "WpfServerProfileStore");
                Check(!(bool)Get(runtime, "serverNoticePending") &&
                    (bool)Get(store, "NoticeShown"),
                    "N3. A fresh installation records the notice without displaying it");
            }
            SeedUpgrade(app, Marker("Later", .25f));
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                Check(!(bool)Get(Get(runtime, "engine"), "WpfIsFirstLaunch") &&
                    !(bool)Get(runtime, "serverNoticePending"),
                    "N3. Data added after the first launch cannot trigger an upgrade notice");
            }
        });

        Run("N4. Completed migration", () => {
            string app = Folder("notice-migrated");
            SeedUpgrade(app, Marker("Legacy", .25f));
            File.WriteAllText(Path.Combine(app, "server-markers-migrated.txt"), A + "\r\n");
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var store = Get(Get(runtime, "engine"), "WpfServerProfileStore");
                Check((bool)Get(store, "Migrated") &&
                    !(bool)Get(runtime, "serverNoticePending") &&
                    !(bool)Get(store, "NoticeShown"),
                    "N4. A completed migration skips notice initialization despite legacy data");
            }
        });

        Run("N5. Migration message with a squad", () => {
            string app = Folder("notice-toast-squad");
            SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));
            WithEngine(app, engine => {
                Set(engine, "WpfLegacySquadLabel", new Func<string>(() => "Alpha"));
                Apply(engine, Server());
                string expected = (string)Static("Localization", "T", "ServerMigratedNoteSquad",
                    new object[] { 2 });
                Check((string)Get(engine, "note") == expected &&
                    (string)Get(engine, "WpfToastText") == expected &&
                    (string)Get(engine, "WpfMigratedSquad") == "Alpha",
                    "N5. The short migration message retains the squad label separately for the notice");
            });
        });

        foreach (string mode in new[] { "auto", "off", "manual" }) {
            Run("N6. Marker migration message " + mode, () => {
                string app = Folder("notice-toast-" + mode);
                SeedUpgrade(app, Marker("One", .20f), Marker("Two", .30f));
                WithEngine(app, engine => {
                    Set(engine, "WpfLegacySquadLabel", new Func<string>(() => null));
                    if (mode != "auto") Call(engine, "WpfSetServerProfileAuto", false);
                    if (mode == "manual") {
                        Touch(Get(engine, "WpfServerProfileStore"), OtherServer());
                        Check((bool)Call(engine, "WpfViewServerProfile", B) && Active(engine) == B,
                            "N6. The manual fixture starts on a different profile");
                    }

                    Apply(engine, Server());
                    string expected = (string)Static("Localization", "T", "ServerMigratedNote",
                        new object[] { 2 });
                    Check((string)Get(engine, "note") == expected &&
                        (string)Get(engine, "WpfToastText") == expected &&
                        Active(engine) == (mode == "manual" ? B : A),
                        "N6. The marker migration message survives detection in mode " + mode);

                    Set(engine, "note", "");
                    Apply(engine, Server());
                    Check((string)Get(engine, "note") != expected &&
                        Get(engine, "pendingMigrationNote") == null,
                        "N6. Repeated detection cannot replay the migration message in mode " + mode);
                });
            });
        }

        Run("P1. HUD toast readiness", () => {
            bool matches = true;
            for (int state = 0; state < 64; state++) {
                bool ready = (bool)Static("WpfFieldConsoleRuntime", "ToastCanStart",
                    (state & 1) != 0, (state & 2) != 0, (state & 4) != 0,
                    (state & 8) != 0, (state & 16) != 0, (state & 32) != 0);
                matches &= ready == (state == (1 | 32));
            }
            Check(matches,
                "P1. All 64 toast states require a waiting toast, visible HUD and no blockers");
        });

        Run("P2. Deferred dialog priority", () => {
            bool matches = true;
            for (int state = 0; state < 256; state++) {
                bool update = (state & 1) != 0, notice = (state & 2) != 0;
                bool game = (state & 64) != 0, map = (state & 128) != 0;
                string actual = (string)Static("WpfFieldConsoleRuntime", "NextDeferredDialog",
                    update, notice, (state & 4) != 0, (state & 8) != 0,
                    (state & 16) != 0, (state & 32) != 0, game, map);
                string expected = (state & 60) != 0 || (game && !map)
                    ? null : update ? "update" : notice ? "notice" : null;
                matches &= actual == expected;
            }
            Check(matches,
                "P2. All 256 dialog states respect blockers and game focus, with update results first");
        });

        Run("P3. Unacknowledged migration notice after restart", () => NoticeRestartCase(false));
        Run("P4. Migrated squad summary after restart", () => NoticeRestartCase(true));

        Run("P5. Single-player legacy waiting toast", () => {
            var session = Parse("LogNet: Browse: /Game/Island?profile=7");
            string expected = (string)Static("Localization", "Get", "ServerLegacyWaitingNote");
            string shortText = (string)Static("Localization", "Get", "ServerLegacyWaitingShort");

            foreach (bool automatic in new[] { true, false }) {
                string app = Folder(automatic ? "notice-single-auto" : "notice-single-off");
                SeedUpgrade(app, Marker("Legacy", .20f));
                WithEngine(app, engine => {
                    Set(engine, "WpfLegacySquadLabel", new Func<string>(() => null));
                    if (!automatic) Call(engine, "WpfSetServerProfileAuto", false);
                    Apply(engine, session);

                    Check((string)Get(engine, "WpfToastText") == expected &&
                        (string)Get(engine, "WpfToastShortText") == shortText &&
                        (int)Get(engine, "WpfToastSeconds") == 8 &&
                        (DateTime)Get(engine, "WpfToastUntilUtc") == DateTime.MinValue &&
                        !(bool)Get(Get(engine, "WpfServerProfileStore"), "Migrated"),
                        "P5. Single-player detection retains legacy data and queues both texts with auto " + automatic);

                    Call(engine, "WpfStartToast");
                    DateTime until = (DateTime)Get(engine, "WpfToastUntilUtc");
                    Apply(engine, session);
                    Check((int)Get(engine, "WpfToastSeconds") == 0 &&
                        (DateTime)Get(engine, "WpfToastUntilUtc") == until,
                        "P5. Repeated single-player detection preserves the original toast deadline");
                });
            }

            string empty = Folder("notice-single-empty");
            SeedUpgrade(empty);
            WithEngine(empty, engine => {
                Set(engine, "WpfLegacySquadLabel", new Func<string>(() => null));
                Apply(engine, session);
                Check(Get(engine, "WpfToastText") == null &&
                    (int)Get(engine, "WpfToastSeconds") == 0 &&
                    !(bool)Get(Get(engine, "WpfServerProfileStore"), "Migrated"),
                    "P5. A single-player session without legacy data queues no toast");
            });

            string squadOnly = Folder("notice-single-squad");
            SeedUpgrade(squadOnly);
            WithEngine(squadOnly, engine => {
                Set(engine, "WpfLegacySquadLabel", new Func<string>(() => "Alpha"));
                Call(engine, "WpfSetServerProfileAuto", false);
                Set(engine, "note", "Existing note");
                Apply(engine, session);
                Check((string)Get(engine, "WpfToastText") == expected &&
                    (int)Get(engine, "WpfToastSeconds") == 8 &&
                    (string)Get(engine, "note") == "Existing note" &&
                    !(bool)Get(Get(engine, "WpfServerProfileStore"), "Migrated"),
                    "P5. A legacy squad alone queues the waiting toast without replacing the engine note");
            });
        });

        Run("P6. HUD toast text selection", () => {
            Func<string, double, int> counter = (value, width) =>
                value == "long" && width < 200 ? 3 : 2;
            Func<double, string, string> fit = (width, shortText) =>
                (string)Static("WpfFieldConsoleRuntime", "FitHudToast",
                    "long", shortText, width, counter);

            Check(fit(200, "short") == "long" &&
                fit(160, "short") == "short" &&
                fit(160, null) == "long",
                "P6. The short text is selected only when the full text exceeds two lines and a fallback exists");
        });

        Run("P7. Chinese toast fit at minimum minimap width", () => {
            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", Folder("notice-hud-fit"), true)) {
                try {
                    Static("Localization", "SetLanguage", "zh-CN");
                    if (Get(runtime, "hudToast") == null) Call(runtime, "BuildHudStatus");
                    var sample = (System.Windows.Controls.TextBlock)Get(runtime, "hudToast");
                    const double w = 240 - 80;
                    Func<string, double, int> counter = (value, width) =>
                        (int)Static("WpfFieldConsoleRuntime", "HudToastLines", sample, value, width);

                    string waiting = (string)Static("WpfFieldConsoleRuntime", "FitHudToast",
                        Static("Localization", "Get", "ServerLegacyWaitingNote"),
                        Static("Localization", "Get", "ServerLegacyWaitingShort"), w, counter);

                    foreach (string text in new[] {
                        (string)Static("Localization", "T", "ServerMigratedNoteSquad", new object[] { 9999 }),
                        (string)Static("Localization", "T", "ServerMigratedNote", new object[] { 9999 }),
                        (string)Static("Localization", "Get", "ServerMigratedNoteSquadOnly"),
                        waiting
                    }) {
                        int lines = counter(text, w);
                        Check(lines >= 1 && lines <= 2,
                            "P7. Chinese toast fits two lines at 160 pixels - " + text);
                    }
                }
                finally { Static("Localization", "SetLanguage", "en"); }
            }
        });

        Run("P8. Profile marker counts and address display", () => {
            string app = Folder("notice-profile-panel");
            Save(Waypoints(Map(app), A), Marker("One", .20f), Marker("Two", .30f), DeathMarker());

            using (var runtime = (IDisposable)New("WpfFieldConsoleRuntime", app, true)) {
                var engine = Get(runtime, "engine");
                Apply(engine, Server());
                var active = Items(Call(engine, "WpfServerProfileList"))
                    .Single(p => (string)Get(p, "Key") == A);
                Check((int)Get(active, "Markers") == 2 && (int)Get(active, "Deaths") == 1,
                    "P8. The active profile separates ordinary and death markers in memory");

                var session = OtherServer();
                Apply(engine, session);
                var profile = Items(Call(engine, "WpfServerProfileList"))
                    .Single(p => (string)Get(p, "Key") == A);
                Check(Active(engine) == B && (int)Get(profile, "Markers") == 2 &&
                    (int)Get(profile, "Deaths") == 1,
                    "P8. The inactive profile separates ordinary and death markers on disk");

                string expected = (string)Static("Localization", "T", "ServerProfileMarkersDeath",
                    new object[] { 2, 1 });
                string address = (string)Get(session, "Address");
                var window = (System.Windows.Window)Call(runtime, "BuildServerProfiles");
                try {
                    Check(UiChildren(window).OfType<System.Windows.Controls.TextBlock>()
                        .Any(text => text.Text.Contains(expected)),
                        "P8. The profile panel displays both localized marker counts");

                    var auto = UiTagged<System.Windows.FrameworkElement>(window, "server-profile-auto");
                    var body = (System.Windows.Controls.StackPanel)auto.Parent;
                    var top = UiChildren(body.Children[0]).OfType<System.Windows.Controls.TextBlock>().ToArray();
                    Check((string)Get(engine, "WpfActiveProfileName") == address &&
                        top.Count(text => text.Text == address) == 1 &&
                        top.Count(text => text.Text.Contains(address)) == 1,
                        "P8. The active unnamed server address appears only once in the top card");
                }
                finally { window.Close(); }
            }
        });
    }

    static void LoadIsolatedApplication(string executable) {
        // Program.LogException can use Program.UserDataDirectory independently of the engine.
        // Load a private executable copy and select its local data directory before fault injection.
        string copy = Path.Combine(root, Path.GetFileName(executable));
        File.Copy(executable, copy);
        // The engine verifies its installation assets beside the executable it was loaded from.
        string assets = Path.Combine(Path.GetDirectoryName(executable), "assets");
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        foreach (string asset in new[] { "map-tiles.bin", "roads.bin" })
            File.Copy(Path.Combine(assets, asset), Path.Combine(root, "assets", asset));
        asm = Assembly.LoadFrom(copy);

        Type program = AppType("Program");
        FieldInfo local = program.GetField("IsLocalBuild", S);
        if (local != null && !local.IsLiteral && !(bool)local.GetValue(null))
            local.SetValue(null, true);

        PropertyInfo directory = program.GetProperty("UserDataDirectory", S);
        if (directory == null)
            throw new InvalidOperationException("Cannot verify the application's diagnostic data directory.");

        string data = Path.GetFullPath((string)directory.GetValue(null, null));
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;

        if (!data.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Application logging is outside the isolated profile.");

        Directory.CreateDirectory(data);
        AppType("Localization").GetProperty("Current", S)
            .SetValue(null, Enum.ToObject(AppType("AppLanguage"), 0), null);
    }

    [STAThread]
    static int Main(string[] args) {
        Run("F4. Server marker harness setup", () => {
            if (args.Length != 2)
                throw new ArgumentException("Expected an application executable and a fresh isolated profile path.");

            string executable = Path.GetFullPath(args[0]);
            root = Path.GetFullPath(args[1]);

            if (!File.Exists(executable)) throw new FileNotFoundException("Application executable missing.", executable);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidOperationException("The isolated profile must be empty.");

            Directory.CreateDirectory(root);
            LoadIsolatedApplication(executable);

            StoreTests();
            SwitcherTests();
            LogTests();
            EngineTests();
            NoticeTests();
        });

        Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
