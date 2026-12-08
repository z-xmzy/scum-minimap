using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using ScumMiniMap;

namespace ScumMiniMap { internal static class Localization { internal static string Get(string key) { return "Survivor"; } } }
class PersistentGroupTests {
    static void Check(bool value,string message) { if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message); }
    static void Await(Func<bool> condition,string message,int seconds=30) {
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<seconds*1000L) { if(condition()&&timer.ElapsedMilliseconds<seconds*1000L) { Check(true,message);return; }Thread.Sleep(100); }throw new Exception(message);
    }
    static void Reject<T>(Action action,string message) where T:Exception {
        try { action(); }catch(T) { Check(true,message);return; }throw new Exception(message);
    }
    static void CheckLegacyProfiles(string root,byte[] saved,RelayMembership squad) {
        var protect=typeof(RelayGroupStore).GetMethod("Protect",BindingFlags.NonPublic|BindingFlags.Static);
        var lines=Encoding.UTF8.GetString((byte[])protect.Invoke(null,new object[]{saved,false})).Split('\n');
        string[] fields=lines[2].Split('\t');string folder=Path.Combine(root,"legacy");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"private-groups.dat");
        Action<string> write=value=>File.WriteAllBytes(path,(byte[])protect.Invoke(null,new object[]{Encoding.UTF8.GetBytes(value),true}));
        write("1\n"+lines[1]+"\n"+string.Join("\t",fields.Take(4).Concat(new[]{fields[5]})));
        using(var legacy=new RelayGroupStore(folder,"127.0.0.1",65534))Check(legacy.Groups.Single().Code==squad.Code&&legacy.Groups[0].IsOwner&&legacy.Current==null&&legacy.Sessions.Length==0,"A v1 profile retains its invite and ownership without enabling sharing");

        var other=(string[])fields.Clone();other[0]="MM1-"+Guid.NewGuid().ToString("N")+fields[0].Substring(36);
        write(string.Join("\n",lines)+"\n"+string.Join("\t",other));
        using(var migrated=new RelayGroupStore(folder,"127.0.0.1",65534))Check(migrated.Current.Code==squad.Code&&migrated.Sessions.Length==1&&!migrated.Groups[1].AutoConnect&&migrated.Groups[1].Session==null,"Only the first previously active group opens a session");
        var stored=Encoding.UTF8.GetString((byte[])protect.Invoke(null,new object[]{File.ReadAllBytes(path),false})).Split('\n');
        Check(stored[2].EndsWith("\t1")&&stored[3].EndsWith("\t0"),"The single-squad migration is saved");
        fields[7]=other[7]="0";write("3\n"+lines[1]+"\n"+string.Join("\t",fields)+"\n"+string.Join("\t",other));
        using(var migrated=new RelayGroupStore(folder,"127.0.0.1",65534)) {
            var joined=migrated.Join(squad.Code);Check(migrated.Groups.Length==1&&joined.IsOwner&&joined.MemberToken==squad.MemberToken,"Rejoining a saved squad keeps its identity and forgets other inactive entries");
        }
    }
    static void Main(string[] args) {
        string address=args.Length>0?args[0]:DirectPositions.RelayAddress;int port=args.Length>1?int.Parse(args[1]):DirectPositions.RelayPort;
        string certificate=args.Length>2&&!string.IsNullOrEmpty(args[2])?args[2]:null;
        string parent=Directory.Exists(@"D:\codex")?@"D:\codex":Path.GetTempPath();
        string root=Path.Combine(parent,"MiniMap-groups-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string ownerFolder=Path.Combine(root,"owner"),memberFolder=Path.Combine(root,"member");
        RelayGroupStore owner=null,member=null,outside=null;
        AppDomain.CurrentDomain.UnhandledException+=(s,e)=> { var error=e.ExceptionObject as Exception;Console.WriteLine("FAIL: "+(error==null?"?":error.Message));Environment.Exit(1); };
        try {
            owner=new RelayGroupStore(ownerFolder,address,port,certificate);member=new RelayGroupStore(memberFolder,address,port,certificate);
            outside=new RelayGroupStore(Path.Combine(root,"outside"),address,port,certificate);
            owner.SetName("Synthetic owner");member.SetProfile("Synthetic member","01020304");outside.SetName("Synthetic old-code check");
            var squad=owner.Create("Bunker crew");string old=squad.Code;
            using(var badPin=new DirectPositions(false,address,port,squad.Key,"Synthetic bad pin",false,null,true,new string('0',64),squad.Id))Await(()=>badPin.Error!=null&&!badPin.Ready,"Incorrect relay certificate pin fails closed");
            var joined=member.Join(old);string token=joined.MemberToken;
            string different="MM1-"+Guid.NewGuid().ToString("N")+old.Substring(36);
            Reject<SquadAlreadyJoinedException>(()=>member.Join(different),"Joining a different squad while joined is rejected");
            Reject<SquadAlreadyJoinedException>(()=>owner.Create("Second squad"),"Creating a second squad is rejected");
            Check(member.Current==joined&&member.Groups.Length==1&&owner.Current==squad,"Rejected operations preserve both memberships");
            Check(member.SquadMembers().Any(m=>m.IsSelf&&m.MemberId==token&&m.Name==member.DisplayName&&m.ColorSeed==member.MemberColorSeed&&m.PeerKey==null),"The member always has a local profile row");
            Await(()=>squad.Session.Ready&&joined.Session.Ready,"Captain and member connect to one squad over pinned TLS");
            Await(()=>owner.SquadMembers().Any(m=>m.MemberId==token&&m.Online)&&member.SquadMembers().Any(m=>m.IsOwner&&m.PeerKey!=null),"Both stores receive the durable roster");
            var rows=member.SquadMembers();var captain=rows.First();var self=rows.Single(m=>m.IsSelf);
            Check(captain.IsOwner&&!captain.IsSelf&&member.CanEdit(self)&&!member.CanEdit(captain)&&owner.SquadMembers().All(owner.CanEdit),"Captain sorts first and editing permissions match the role");
            Reject<InvalidOperationException>(()=>member.SetMemberProfile(captain.MemberId,"Unauthorized",null),"A normal member cannot edit the captain");
            Reject<InvalidOperationException>(()=>member.KickMember(captain.MemberId),"A normal member cannot kick");
            Reject<InvalidOperationException>(()=>owner.KickMember(squad.MemberToken),"A captain cannot kick itself");
            Reject<ArgumentException>(()=>owner.KickMember(new string('f',64)),"A missing roster token cannot be kicked");
            Reject<InvalidOperationException>(()=>member.ReadMembers(joined),"A normal member cannot open captain management");
            Reject<InvalidOperationException>(()=>member.Rotate(joined),"A normal member cannot rotate the code");
            Reject<InvalidOperationException>(()=>member.Delete(joined),"A normal member cannot disband the squad");

            var roster=owner.ReadMembers(squad);
            Check(roster.Items.Length==2&&roster.Items.Single(m=>m.IsOwner).Name=="Synthetic owner"&&roster.Items.Single(m=>!m.IsOwner).Name=="Synthetic member","Captain reads both encrypted relay names");
            owner.DisconnectMember(squad,token);
            Await(()=>joined.Session.ReconnectBlocked&&joined.Session.Error!=null&&!joined.Session.Ready,"Captain disconnect blocks automatic reconnect");
            Check(squad.Session.Ready&&!owner.ReadMembers(squad).Items.Single(m=>m.Id==token).Online,"Disconnected member remains in the durable roster");
            var blocked=joined.Session;member.SetName("Synthetic member two");Check(joined.Session==blocked,"Changing a name respects the relay reconnect block");
            Check(member.Join(old)==joined,"Joining the current code reuses the membership");
            Await(()=>joined.Session.Ready,"Explicit rejoin reconnects a disconnected member");
            Await(()=>owner.ReadMembers(squad).Items.Any(m=>m.Id==token&&m.Name=="Synthetic member two"&&m.Online),"Rejoin retains the durable token and refreshes the relay name");
            Reject<IOException>(()=>owner.DisconnectMember(squad,squad.MemberToken),"A captain cannot disconnect its own connection");

            var mark=new SharedMapMarker { Id=new string('A',64),Name="Synthetic squad marker",X=.2,Y=.3 };
            squad.Session.Update(new Position { X=100,Y=200,Yaw=90 },DateTime.UtcNow);
            squad.Session.UpdateMarkers(owner.MarkersFor(squad.Session,new[]{mark}));
            Await(()=>member.Roster(true).Any(p=>p.Name=="Synthetic owner")&&member.Markers().Any(m=>m.Id==mark.Id&&m.Owner=="Synthetic owner"),"Positions and map markers use the plain player name");
            Await(()=> { member.SynchronizeNames();return joined.Name=="Bunker crew"; },"Encrypted squad name reaches the member");
            captain=member.SquadMembers().First();
            Check(member.Roster().Any(p=>p.Id==captain.PeerKey)&&member.Markers().Single(m=>m.Id==mark.Id).OwnerId==captain.PeerKey,"Squad row, follow target and marker layer use the same peer key");
            member.Rename(joined,"Rescue crew");joined.Session.UpdateMarkers(member.MarkersFor(joined.Session,new SharedMapMarker[0]));
            Await(()=> { owner.SynchronizeNames();return squad.Name=="Rescue crew"; },"Squad renaming propagates");Check(squad.Code==old,"Squad renaming preserves the invite");

            var before=squad.Session;owner.SetMemberProfile(squad.MemberToken,"Synthetic owner",null);
            Check(before==squad.Session,"An unchanged self name keeps the active transport");
            var memberSession=joined.Session;member.SetMemberProfile(token,"Radio scout","01020304");
            Await(()=>owner.SquadMembers().Any(m=>m.MemberId==token&&m.Name=="Radio scout"),"A changed name reaches the captain in live publications");
            Check(memberSession==joined.Session&&memberSession.Ready,"Name-only edits keep the same connected session");
            Reject<ArgumentException>(()=>member.SetProfile("Invalid colour edit","xyz"),"Both profile fields are validated before saving");
            Check(member.DisplayName=="Radio scout"&&memberSession==joined.Session,"Invalid colour preserves the name and connection");
            owner.SetMemberProfile(token,"Earlier choice",null);owner.SetMemberProfile(token,"Rescue scout","12AB45EF");
            Check(owner.SquadMembers().Any(m=>m.MemberId==token&&m.Pending&&m.Name=="Rescue scout"&&m.ColorSeed=="12ab45ef"),"Captain sees the pending profile before the member applies it");
            var full=owner.MarkersFor(squad.Session,Enumerable.Repeat(mark,128).ToArray());
            Check(full.Length==128&&RelayMembership.IsNameMarker(full[0])&&RelayGroupStore.IsCommandMarker(full[1])&&full.Count(RelayGroupStore.IsCommandMarker)==1,"Latest command for a target takes one slot immediately after the squad name");
            squad.Session.UpdateMarkers(owner.MarkersFor(squad.Session,new[]{mark}));
            string checkpoint=Path.Combine(memberFolder,"private-squad-command.dat");
            Await(()=> {
                member.ApplySquadCommands();return member.DisplayName=="Rescue scout"&&member.MemberColorSeed=="12ab45ef"&&File.Exists(checkpoint)&&File.ReadAllText(checkpoint)==joined.Id+" "+full[1].Id;
            },"Captain command round-trips through publications and durably changes the member name and colour");
            Await(()=>joined.Session!=memberSession&&joined.Session.Ready&&owner.ReadMembers(squad).Items.Any(m=>m.Id==token&&m.Name=="Rescue scout"&&m.PeerId==joined.Session.LocalId),"A changed colour refreshes the encrypted relay hello");
            Await(()=> { var current=owner.SquadMembers();return current.Length==2&&current.Any(m=>m.MemberId==token&&!m.Pending&&m.Name=="Rescue scout"&&m.ColorSeed=="12ab45ef"); },"Matching live publication clears pending and the replaced transport has no extra row");
            var mapMarkers=member.Markers();Check(!mapMarkers.Any(m=>RelayMembership.IsNameMarker(m)||RelayGroupStore.IsCommandMarker(m)),"Control markers stay off the map");

            member.SetHidePosition(true);member.Dispose();member=new RelayGroupStore(memberFolder,address,port,certificate);joined=member.Current;
            Check(member.HidePosition&&joined.MemberToken==token&&member.DisplayName=="Rescue scout"&&member.MemberColorSeed=="12ab45ef","Hide setting, applied profile and membership survive restart");
            member.SetMemberProfile(token,"Local choice",null);
            Await(()=>joined.Session.Ready&&joined.Session.SnapshotMarkers().Any(m=>m.Id==full[1].Id)&&member.SquadMembers().Any(m=>m.IsOwner&&m.PeerKey!=null),"Restarted member receives the captain's repeated command");
            for(int i=0;i<20;i++) { member.ApplySquadCommands();Thread.Sleep(50); }
            Check(member.DisplayName=="Local choice","A checkpointed command cannot overwrite a later self edit after restart");

            var interrupted=joined.Session;
            var links=(System.Collections.IEnumerable)typeof(DirectPositions).GetField("links",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(interrupted);
            foreach(var link in links.Cast<object>().ToArray())((System.Net.Sockets.TcpClient)link.GetType().GetField("Client",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(link)).Close();
            Await(()=>interrupted.Error!=null,"Dropped transport is detected");
            Await(()=>joined.Session!=interrupted&&joined.Session.Ready,"Dropped transport reconnects automatically");

            RelayMembership retired=null;
            // The live relay intermittently refuses rotation (seen 2026-12-03 and 2026-12-05); MINIMAP_SKIP_ROTATE=1 skips only this block.
            if(Environment.GetEnvironmentVariable("MINIMAP_SKIP_ROTATE")!="1") {
            owner.Rotate(squad);Check(squad.Code!=old,"Captain rotation changes the squad code");
            Await(()=>joined.Session.Error!=null&&!joined.Session.Ready&&joined.Session.Snapshot().Length==0,"Rotation disconnects the old transport and clears received positions");
            retired=outside.Join(old);Await(()=>retired.Session.Error!=null&&!retired.Session.Ready,"Retired code cannot connect");
            Check(member.Join(squad.Code)==joined&&joined.MemberToken==token,"Joining the rotated code preserves the member identity");
            Await(()=>joined.Session.Ready,"Rotated code restores membership");
            }else Console.WriteLine("SKIP: relay key rotation");
            byte[] saved=File.ReadAllBytes(Path.Combine(ownerFolder,"private-groups.dat"));string bytes=Encoding.UTF8.GetString(saved);
            Check(!bytes.Contains(squad.Code)&&!bytes.Contains(squad.Owner)&&!bytes.Contains("Synthetic owner"),"DPAPI protects saved codes, owner credentials and names");
            CheckLegacyProfiles(root,saved,squad);
            Check(RelayMembership.Parse(squad.Code).Code==squad.Code,"Invite code round-trips");
            foreach(string invalid in new[]{"",old.Replace("MM1-","MM2-"),old+"a",old.Substring(1)})Reject<ArgumentException>(()=>RelayMembership.Parse(invalid),"Malformed invite rejected");

            member.LeaveSquad();member.LeaveSquad();
            Check(member.Current==null&&member.Groups.Length==0&&member.Sessions.Length==0&&member.SquadMembers().Length==0,"Member LeaveSquad disconnects and forgets locally");
            member.Dispose();member=new RelayGroupStore(memberFolder,address,port,certificate);
            Check(member.Current==null&&member.Groups.Length==0&&member.HidePosition,"Member stays out of the squad after restart");
            joined=member.Join(squad.Code);Await(()=>joined.Session.Ready,"A member leaving locally preserves the squad for a later join");

            string invite=squad.Code;token=joined.MemberToken;var witness=outside.Join(invite);
            Await(()=>witness.Session.Ready&&member.SquadMembers().Any(m=>m.IsOwner&&m.PeerKey!=null)&&owner.SquadMembers().Any(m=>m.MemberId==token&&m.Online),"Captain and rejoined member have each other's roster identities");
            Await(()=> { member.SynchronizeNames();return joined.Name==squad.Name; },"Rejoined member knows the squad label");
            var targetMark=new SharedMapMarker { Id=new string('B',64),Name="Target marker",X=.4,Y=.6 };
            joined.Session.Update(new Position { X=100,Y=200,Yaw=90 },DateTime.UtcNow);
            joined.Session.UpdateMarkers(member.MarkersFor(joined.Session,new[]{targetMark}));
            Await(()=>outside.Markers().Any(m=>m.Id==targetMark.Id)&&outside.SquadMembers().Any(m=>m.MemberId==token&&m.Online),"Another member sees the target and its marker before the kick");
            owner.KickMember(token);
            Check(!owner.SquadMembers().Any(m=>m.MemberId==token)&&!owner.Markers().Any(m=>m.Id==targetMark.Id),"Captain immediately hides the kicked member and its marker");
            Await(()=> {
                member.ApplySquadCommands();return member.Current==null&&member.Groups.Length==0&&member.KickedFrom==squad.Label&&!owner.SquadMembers().Any(m=>m.MemberId==token);
            },"A verified kick removes the local membership and records the squad label within 15 seconds",15);
            Await(()=>!outside.SquadMembers().Any(m=>m.MemberId==token)&&!outside.Markers().Any(m=>m.Id==targetMark.Id),"A third member filters the kicked roster entry and its marker");
            member.ClearKickedNotice();Check(member.KickedFrom==null,"Clearing the kicked notice removes it");

            member.Dispose();File.WriteAllText(checkpoint,"4D4D4252"+new string('F',48)+"00000000");
            member=new RelayGroupStore(memberFolder,address,port,certificate);joined=member.Join(invite);
            Check(joined.MemberToken==token,"Joining the old invite after restart retains the kicked identity");
            Await(()=> {
                member.SynchronizeNames();member.ApplySquadCommands();return member.Current==null&&member.KickedFrom!=null&&!owner.SquadMembers().Any(m=>m.MemberId==token);
            },"Rejoining the old invite is kicked again within 15 seconds even with a newer persisted profile checkpoint",15);

            owner.Dispose();owner=null;
            Await(()=>outside.Roster().Any(p=>p.Name=="Synthetic owner"&&!p.Online&&p.Position==null),"Offline captain remains visible without a position");
            using(var offline=new RelayGroupStore(ownerFolder,"127.0.0.1",65534)) {
                Check(offline.Current.IsOwner&&offline.Current.Code==squad.Code&&offline.Current.Name=="Rescue crew","Captain ownership, code and squad name survive restart");
                string target,name,seed;bool kick;
                Check(offline.MarkersFor(offline.Current.Session,null).Any(m=>RelayGroupStore.TryParseSquadCommand(m,out target,out name,out seed,out kick)&&kick&&target==token.Substring(0,24)),"Restarted captain republishes the persisted kick");
                bool failed=false;try { offline.LeaveSquad(); }catch(IOException) { failed=true; }catch(AggregateException) { failed=true; }catch(TimeoutException) { failed=true; }
                Check(failed&&offline.Current.Pending=="DELETE","Offline captain leave journals the deletion for retry");
            }
            owner=new RelayGroupStore(ownerFolder,address,port,certificate);
            Check(owner.Current.Pending=="DELETE"&&owner.Sessions.Length==0,"Pending captain deletion survives restart without opening a session");
            owner.LeaveSquad();Check(owner.Current==null&&owner.Groups.Length==0,"Captain LeaveSquad completes the disband after relay acknowledgement");
            Await(()=>witness.Session.Error!=null&&!witness.Session.Ready&&witness.Session.Snapshot().Length==0,"Disband disconnects members and clears locations");
            var again=outside.Join(squad.Code);Await(()=>again.Session.Error!=null&&!again.Session.Ready,"Disbanded squad code cannot reconnect");
            owner.Dispose();owner=new RelayGroupStore(ownerFolder,address,port,certificate);
            Check(owner.Current==null&&owner.Groups.Length==0,"Disbanded squad stays absent after restart");
        }finally {
            if(owner!=null)owner.Dispose();if(member!=null)member.Dispose();if(outside!=null)outside.Dispose();
            string full=Path.GetFullPath(root),expected=Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(!full.StartsWith(expected,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("MiniMap-groups-",StringComparison.Ordinal))throw new Exception("Unsafe test cleanup");
            Directory.Delete(full,true);
        }
    }
}
