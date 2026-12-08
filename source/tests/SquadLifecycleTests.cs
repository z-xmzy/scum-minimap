using System;
using System.IO;
using System.Linq;
using System.Threading;
using ScumMiniMap;

namespace ScumMiniMap { internal static class Localization { internal static string Get(string key) { return "Survivor"; } } }
// Squad lifecycle against a relay (2.8.4): names after a member goes offline, kick with and
// without the block list, leaving, and disbanding / code changes reaching members.
class SquadLifecycleTests {
    static void Check(bool value,string message) { if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message); }
    static void Await(Func<bool> condition,string message,int seconds=30) {
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<seconds*1000L) { if(condition()) { Check(true,message);return; }Thread.Sleep(100); }throw new Exception(message);
    }
    static void Never(Func<bool> condition,int seconds,string message) {
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<seconds*1000L) { if(condition())throw new Exception(message+" (failed after "+timer.ElapsedMilliseconds+" ms)");Thread.Sleep(100); }Check(true,message);
    }
    static readonly object pumpGate=new object();static RelayGroupStore[] pumped=new RelayGroupStore[0];
    // Stands in for the UI refresh: publish markers, sync squad names and apply captain commands.
    static void Pump() {
        while(true) {
            RelayGroupStore[] stores;lock(pumpGate)stores=pumped;
            foreach(var store in stores)try { foreach(var session in store.Sessions)session.UpdateMarkers(store.MarkersFor(session,new SharedMapMarker[0]));store.SynchronizeNames();store.ApplySquadCommands(); }catch { }
            Thread.Sleep(200);
        }
    }
    static void Pumped(params RelayGroupStore[] stores) { lock(pumpGate)pumped=stores; }
    static SquadRosterMember Row(RelayGroupStore store,string id) { return store.SquadMembers().FirstOrDefault(m=>m.MemberId==id); }
    static void Main(string[] args) {
        string address=args.Length>0?args[0]:DirectPositions.RelayAddress;int port=args.Length>1?int.Parse(args[1]):DirectPositions.RelayPort;
        string certificate=args.Length>2&&!string.IsNullOrEmpty(args[2])?args[2]:null;
        string parent=Directory.Exists(@"D:\codex")?@"D:\codex":Path.GetTempPath();
        string root=Path.Combine(parent,"MiniMap-lifecycle-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string ownerFolder=Path.Combine(root,"owner"),memberFolder=Path.Combine(root,"member"),thirdFolder=Path.Combine(root,"third");
        RelayGroupStore owner=null,member=null,third=null;
        AppDomain.CurrentDomain.UnhandledException+=(s,e)=> { var error=e.ExceptionObject as Exception;Console.WriteLine("FAIL: "+(error==null?"?":error.Message));Environment.Exit(1); };
        new Thread(Pump) { IsBackground=true }.Start();
        try {
            owner=new RelayGroupStore(ownerFolder,address,port,certificate);member=new RelayGroupStore(memberFolder,address,port,certificate);third=new RelayGroupStore(thirdFolder,address,port,certificate);
            owner.SetName("Captain");member.SetName("Alice");third.SetName("Carol");Pumped(owner,member,third);
            var squad=owner.Create("Squad A");var joined=member.Join(squad.Code);var witness=third.Join(squad.Code);string token=joined.MemberToken;
            Await(()=>Row(owner,token)!=null&&Row(owner,token).Online&&Row(third,token)!=null&&Row(third,token).Online&&member.SquadMembers().Any(m=>m.IsOwner&&m.Online),"Captain and two members see each other");

            // 1. A captain's rename survives the member closing the app.
            owner.SetMemberProfile(token,"Bob",null);
            Await(()=>member.DisplayName=="Bob","The member applies the captain's rename");
            Await(()=> { var row=Row(owner,token);var seen=Row(third,token);return row!=null&&row.Name=="Bob"&&!row.Pending&&seen!=null&&seen.Name=="Bob"; },"Captain and the other member see the new name live");
            Thread.Sleep(1500);Pumped(owner,third);member.Dispose();member=null;
            Await(()=>Row(owner,token)!=null&&!Row(owner,token).Online&&Row(third,token)!=null&&!Row(third,token).Online,"The member shows offline after closing the app");
            Thread.Sleep(6000);
            Check(Row(owner,token).Name=="Bob"&&Row(third,token).Name=="Bob","The offline member keeps the new name for the captain and the other member");
            owner.Dispose();owner=new RelayGroupStore(ownerFolder,address,port,certificate);squad=owner.Current;Pumped(owner,third);
            Await(()=>squad.Session.Ready&&Row(owner,token)!=null,"Restarted captain reconnects and loads the roster");
            Check(Row(owner,token).Name=="Bob"&&!Row(owner,token).Online,"A restarted captain still shows the offline member's new name");
            member=new RelayGroupStore(memberFolder,address,port,certificate);joined=member.Current;Pumped(owner,member,third);
            Await(()=>Row(owner,token)!=null&&Row(owner,token).Online&&Row(owner,token).Name=="Bob","The member comes back as Bob");

            // 2. Kick without the block list: the member leaves, disappears, and can rejoin with the code.
            owner.KickMember(token,false);
            Check(Row(owner,token)==null,"The captain hides a kicked member at once");
            Await(()=>member.Current==null&&member.KickedFrom!=null,"The kicked member leaves the squad and gets the notice");
            Await(()=>Row(third,token)==null,"The other member no longer lists the kicked member");
            Never(()=>Row(owner,token)!=null||Row(third,token)!=null,15,"The kicked member never reappears while leaving and offline");
            member.ClearKickedNotice();joined=member.Join(squad.Code);
            Await(()=>joined.Session.Ready&&Row(owner,token)!=null&&Row(owner,token).Online,"A member kicked without the block list can rejoin with the code");
            Thread.Sleep(15000);
            Check(member.Current==joined&&member.KickedFrom==null&&Row(owner,token)!=null,"The rejoined member is not kicked again");

            // 3. Leaving: the member who left does not linger as an offline row.
            member.LeaveSquad();
            Check(member.Current==null,"The member leaves");
            Await(()=>Row(owner,token)==null&&Row(third,token)==null,"Captain and others drop a member who left",25);
            Never(()=>Row(owner,token)!=null||Row(third,token)!=null,10,"A member who left does not come back as a ghost row");
            joined=member.Join(squad.Code);token=joined.MemberToken;
            Await(()=>joined.Session.Ready&&Row(owner,token)!=null&&Row(owner,token).Online,"The member rejoins after leaving");

            // 4. Kick with the block list: rejoining with the code is refused again.
            owner.KickMember(token,true);
            Await(()=>member.Current==null&&member.KickedFrom!=null,"A blocked member leaves the squad");
            member.ClearKickedNotice();joined=member.Join(squad.Code);
            Await(()=>member.Current==null&&member.KickedFrom!=null,"A blocked member who rejoins is removed again",25);
            Check(Row(owner,token)==null,"The blocked member stays hidden");
            member.ClearKickedNotice();
            Check(owner.KickedMembers().Any(k=>k.MemberId==token&&k.Blocked),"The captain's kicked list shows the blocked member");
            owner.UnblockMember(token);
            Check(!owner.KickedMembers().Any(k=>k.MemberId==token),"Unblocking removes the member from the list");
            joined=member.Join(squad.Code);
            Await(()=>joined.Session.Ready&&Row(owner,token)!=null&&Row(owner,token).Online,"An unblocked member can rejoin with the code");
            Thread.Sleep(12000);
            Check(member.Current==joined&&member.KickedFrom==null&&Row(owner,token)!=null,"The unblocked member is not kicked again");

            // 4b. Kick an offline member without the block list: it waits for their next connection, across a captain restart.
            Thread.Sleep(1500);Pumped(owner,third);member.Dispose();member=null;
            Await(()=>Row(owner,token)!=null&&!Row(owner,token).Online,"The member is offline before the kick");
            owner.KickMember(token,false);
            Check(owner.KickedMembers().Any(k=>k.MemberId==token&&!k.Blocked),"The captain lists the kick as waiting for the member");
            owner.Dispose();owner=new RelayGroupStore(ownerFolder,address,port,certificate);squad=owner.Current;Pumped(owner,third);
            Await(()=>squad.Session.Ready&&owner.KickedMembers().Any(k=>k.MemberId==token&&!k.Blocked),"The waiting kick survives a captain restart");
            Thread.Sleep(8000);
            Check(owner.KickedMembers().Any(k=>k.MemberId==token&&!k.Blocked),"The waiting kick does not expire while the member stays offline");
            member=new RelayGroupStore(memberFolder,address,port,certificate);Pumped(owner,member,third);
            Await(()=>member.Current==null&&member.KickedFrom!=null,"The member is kicked when they next connect",40);
            Await(()=>!owner.KickedMembers().Any(k=>k.MemberId==token),"The waiting kick ends once it is applied",40);
            member.ClearKickedNotice();joined=member.Join(squad.Code);
            Await(()=>joined.Session.Ready&&Row(owner,token)!=null&&Row(owner,token).Online,"After that kick the member can rejoin with the code");
            Thread.Sleep(12000);
            Check(member.Current==joined&&member.KickedFrom==null,"The rejoined member is not kicked again");

            // 5. Disbanding: members leave on their own and can join another squad right away.
            owner.LeaveSquad();
            Check(owner.Current==null,"The captain disbands the squad");
            Await(()=>third.Current==null&&third.DisbandedFrom=="Squad A"&&member.Current==null&&member.DisbandedFrom=="Squad A","Members leave a disbanded squad on their own and get a notice",10);
            var second=owner.Create("Squad B");
            Check(third.Join(second.Code)!=null,"That member can join another squad");
            Await(()=>third.Current.Session.Ready&&third.SquadMembers().Any(m=>m.IsOwner&&m.Online)&&owner.SquadMembers().Any(m=>!m.IsSelf&&m.Online),"The member connects to the other squad without a restart");

            // 6. A changed code, or a squad deleted without the notice (an older captain), is detected too.
            member.ClearKickedNotice();var other=member.Join(second.Code);
            Await(()=>other.Session.Ready&&owner.SquadMembers().Count(m=>!m.IsSelf&&m.Online)==2,"A second member joins squad B");
            third.ClearKickedNotice();owner.Rotate(second);
            Await(()=>member.Current==null&&member.DisbandedFrom!=null&&third.Current==null&&third.DisbandedFrom!=null,"Members on a changed code leave on their own",45);
            third.ClearKickedNotice();var last=third.Join(second.Code);
            Await(()=>last.Session.Ready&&owner.SquadMembers().Any(m=>!m.IsSelf&&m.Online),"A member joins with the new code");
            owner.Delete(second);
            Await(()=>third.Current==null&&third.DisbandedFrom!=null,"A member notices a squad deleted without the notice",45);
        }finally {
            Pumped();
            if(owner!=null)owner.Dispose();if(member!=null)member.Dispose();if(third!=null)third.Dispose();
            string full=Path.GetFullPath(root),expected=Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(full.StartsWith(expected,StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(full).StartsWith("MiniMap-lifecycle-",StringComparison.Ordinal))try { Directory.Delete(full,true); }catch { }
        }
    }
}
