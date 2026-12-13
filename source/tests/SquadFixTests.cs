using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using ScumMiniMap;

namespace ScumMiniMap {
    internal static class Localization {
        internal static string Get(string key) { return "Survivor"; }
    }
}

class SquadFixTests {
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly DateTime BoundDate = new DateTime(2026, 12, 9, 9, 24, 49, DateTimeKind.Utc);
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

    static object Get(object o, string name) {
        return o.GetType().GetField(name, F).GetValue(o);
    }

    static string Folder(string name) {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    static RelayGroupStore Open(string folder) {
        var store = new RelayGroupStore(folder, "127.0.0.1", 65534, null, null);
        try {
            // Keep reconnect and roster maintenance out of these synchronous tests.
            var timer = (Timer)Get(store, "maintenance");
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            store.BoundSquadLastUsed = id => BoundDate;
            return store;
        }
        catch {
            store.Dispose();
            throw;
        }
    }

    static string Code(int number) {
        byte[] key = new byte[32];
        key[0] = (byte)number;
        var membership = new RelayMembership {
            Id = number.ToString("x32"),
            Key = Convert.ToBase64String(key)
        };
        return membership.Code;
    }

    static RelayMembership Remember(RelayGroupStore store, int number) {
        var group = store.Join(Code(number));
        store.Leave(group);
        return group;
    }

    static Dictionary<string, string> LastCommands(RelayGroupStore store) {
        return (Dictionary<string, string>)Get(store, "lastCommands");
    }

    static bool CheckpointEquals(Dictionary<string, string> commands, string id, string expected) {
        string actual;
        return commands.TryGetValue(id, out actual) && actual == expected;
    }

    static void LeaveMember() {
        string folder = Folder("leave-member");

        using (var store = Open(folder)) {
            // Create performs a synchronous relay request. Valid invites exercise the
            // membership path without leaving an unresolved CREATE in this offline store.
            var a = Remember(store, 1);
            var b = Remember(store, 2);

            Check(store.Groups.Length == 2 && store.Groups.Contains(a) &&
                store.Groups.Contains(b) && store.Current == null,
                "C2. Both remembered squads survive offline setup");

            store.Connect(a);
            Check(store.Current == a && a.AutoConnect && !b.AutoConnect,
                "C2. A is current when the leave target is captured");

            RelayMembership captured = store.Current;
            store.Leave(a);
            store.Connect(b);
            DirectPositions sessionB = b.Session;

            Check(store.Current == b && sessionB != null && !a.AutoConnect &&
                a.Pending == "" && b.Pending == "",
                "C2. B becomes current before the captured leave operation runs");

            store.LeaveSquad(captured);

            Check(!store.Groups.Contains(a) && store.Groups.Length == 1 &&
                a.Session == null && !a.AutoConnect,
                "C2. Leaving the captured member squad removes A");
            Check(store.Groups.Contains(b) && store.Current == b &&
                b.AutoConnect && b.Pending == "" &&
                object.ReferenceEquals(b.Session, sessionB),
                "C2. Leaving A preserves B's membership and current session");
        }

        using (var reopened = Open(folder)) {
            Check(reopened.Groups.Length == 1 && reopened.Current != null &&
                reopened.Current.Id == RelayMembership.Parse(Code(2)).Id &&
                reopened.Current.AutoConnect,
                "C2. Reopening the store retains only the current squad B");
        }
    }

    static void LeaveOwner() {
        string folder = Folder("leave-owner");
        string owner = new string('d', 64);
        string idA;
        string idB;

        using (var store = Open(folder)) {
            // Current selects the first AutoConnect or pending entry. Keep B first
            // so A's offline DELETE journal cannot mask B during this owner case.
            var b = Remember(store, 2);
            var a = Remember(store, 1);
            idA = a.Id;
            idB = b.Id;

            // Model an already-created owner without issuing an offline CREATE.
            a.Owner = owner;
            store.Connect(a);
            RelayMembership captured = store.Current;

            Check(captured == a && a.IsOwner && a.Pending == "",
                "C2. An existing owner squad A is current before the switch");

            store.Leave(a);
            store.Connect(b);
            DirectPositions sessionB = b.Session;

            Check(store.Current == b && b.Session != null && a.Session == null &&
                store.Groups[0] == b && !b.IsOwner,
                "C2. Owner A is inactive and B is current before owner deletion");

            bool offline = false;
            try { store.LeaveSquad(captured); }
            catch (AggregateException error) {
                if (!(error.GetBaseException() is SocketException)) throw;
                offline = true;
            }
            catch (SocketException) { offline = true; }
            catch (TimeoutException) { offline = true; }

            if (offline) {
                Check(store.Groups.Contains(a) && a.IsOwner && a.Owner == owner &&
                    a.Pending == "DELETE" && !a.AutoConnect && a.Session == null,
                    "C2. An unreachable relay leaves owner A with a pending DELETE");
            }
            else {
                Check(!store.Groups.Contains(a),
                    "C2. Completed owner deletion removes only A");
            }

            Check(store.Groups.Contains(b) && store.Current == b &&
                b.AutoConnect && b.Pending == "" && !b.IsOwner &&
                object.ReferenceEquals(sessionB, b.Session),
                "C2. Owner deletion leaves B current with its original session");
        }

        using (var reopened = Open(folder)) {
            var a = reopened.Groups.SingleOrDefault(group => group.Id == idA);
            var b = reopened.Groups.SingleOrDefault(group => group.Id == idB);

            Check(b != null && reopened.Current == b && b.AutoConnect &&
                b.Pending == "" && !b.IsOwner &&
                (a == null || (a.Owner == owner && a.Pending == "DELETE" && !a.AutoConnect)),
                "C2. Persisted deletion state belongs exclusively to A");
        }
    }

    static void RejoinAtLimit() {
        string folder = Folder("rejoin-limit");
        string[] before;
        string selected;

        using (var store = Open(folder)) {
            // Every inactive squad is bound, including the oldest one.
            store.BoundSquadLastUsed = id => BoundDate.AddMinutes(
                Convert.ToInt32(id.Substring(24), 16));

            for (int number = 1; number <= 16; number++)
                Remember(store, number);

            var groups = store.Groups;
            before = groups.Select(group => group.Id)
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();

            Check(groups.Length == 16 && before.Distinct().Count() == 16 &&
                store.Current == null &&
                groups.All(group => !group.AutoConnect && group.Pending == "" &&
                    store.BoundSquadLastUsed(group.Id).HasValue),
                "H8. The store contains sixteen distinct inactive bound squads");

            var existing = groups.Single(group => group.Id == RelayMembership.Parse(Code(12)).Id);
            selected = existing.Id;
            var joined = store.Join(existing.Code);
            string[] after = store.Groups.Select(group => group.Id)
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();

            Check(store.Groups.Length == 16 && before.SequenceEqual(after),
                "H8. Rejoining an existing code at capacity forgets no squad");
            Check(object.ReferenceEquals(joined, existing) && store.Current == existing &&
                existing.AutoConnect,
                "H8. Rejoining activates the existing membership");

            store.Leave(joined);
        }

        using (var reopened = Open(folder)) {
            string[] after = reopened.Groups.Select(group => group.Id)
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            Check(after.Length == 16 && before.SequenceEqual(after) && after.Contains(selected),
                "H8. All sixteen memberships survive reopening the store");
        }
    }

    static void CommandCheckpoints() {
        string folder = Folder("command-checkpoints");
        string path = Path.Combine(folder, "private-squad-command.dat");
        string idA;
        string idB;
        string commandA;
        string commandB;

        using (var store = Open(folder)) {
            var a = Remember(store, 1);
            var b = store.Join(Code(2));
            idA = a.Id;
            idB = b.Id;

            // Use production command encoding so both IDs pass the full wire-format validator.
            commandA = RelayGroupStore.EncodeSquadCommand(1UL, a.MemberToken, "Alpha", null).Id;
            commandB = RelayGroupStore.EncodeSquadCommand(2UL, b.MemberToken, "Bravo", null).Id;

            Check(store.Groups.Length == 2 && store.Groups[0] == a &&
                !a.AutoConnect && store.Current == b && b.AutoConnect &&
                commandA.Length == 64 && commandB.Length == 64 && commandA != commandB,
                "M7. The fixture has inactive A first and active B with distinct valid command IDs");
        }

        string lineA = idA + " " + commandA;
        string lineB = idB + " " + commandB;
        File.WriteAllText(path, lineA + "\n" + lineB, Encoding.ASCII);

        using (var store = Open(folder)) {
            var commands = LastCommands(store);
            Check(commands.Count == 2 &&
                CheckpointEquals(commands, idA, commandA) &&
                CheckpointEquals(commands, idB, commandB),
                "M7. Reopening loads both lines of a multi-squad command checkpoint");
        }

        File.WriteAllText(path, commandA, Encoding.ASCII);

        using (var store = Open(folder)) {
            var commands = LastCommands(store);
            Check(store.Current != null && store.Current.Id == idB &&
                commands.Count == 1 && CheckpointEquals(commands, idB, commandA) &&
                !commands.ContainsKey(idA),
                "M7. A legacy bare 64-hex command ID belongs to the current squad B");
        }

        File.WriteAllText(path, lineA, Encoding.ASCII);

        using (var store = Open(folder)) {
            var commands = LastCommands(store);
            Check(new FileInfo(path).Length == 97 &&
                commands.Count == 1 && CheckpointEquals(commands, idA, commandA) &&
                !commands.ContainsKey(idB),
                "M7. A single 97-character scoped checkpoint still loads for inactive A");
        }
    }

    static void ConnectAfterDispose() {
        string folder = Folder("disposed-connect");
        var store = Open(folder);
        RelayMembership group;

        using (store) {
            group = store.Join(Code(1));
            Check(store.Current == group && store.Sessions.Length == 1,
                "H14. A live store can open the offline test session");
            store.Leave(group);
            Check(store.Current == null && store.Sessions.Length == 0 && !group.AutoConnect,
                "H14. The remembered membership is inactive before disposal");
        }

        bool rejected = false;
        try { store.Connect(group); }
        catch (InvalidOperationException) { rejected = true; }

        Check(rejected || (!group.AutoConnect && group.Session == null),
            "H14. Connect after Dispose is rejected or leaves the membership inactive");
        Check(store.Sessions.Length == 0 && group.Session == null && store.Current == null,
            "H14. A disposed store cannot open a new session");
    }

    static int Main(string[] args) {
        Run("F4. Squad harness setup", () => {
            if (args.Length != 1)
                throw new ArgumentException("Expected a fresh isolated work folder.");

            root = Path.GetFullPath(args[0]);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new InvalidOperationException("The isolated work folder must be empty.");

            Directory.CreateDirectory(root);

            Run("C2. Captured member leave", LeaveMember);
            Run("C2. Captured owner deletion", LeaveOwner);
            Run("H8. Rejoin at the membership limit", RejoinAtLimit);
            Run("M7. Command checkpoint compatibility", CommandCheckpoints);
            Run("H14. Connect after disposal", ConnectAfterDispose);
        });

        Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
