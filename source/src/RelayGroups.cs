using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ScumMiniMap {
    internal sealed class RelayStorageException:IOException { internal RelayStorageException(Exception error):base("Private group storage failed",error) {} }
    internal sealed class RelayGroupLimitException:InvalidOperationException {}
    internal sealed class SquadAlreadyJoinedException:InvalidOperationException {}
    internal sealed class SquadRosterMember {
        internal string MemberId,PeerKey,Name,ColorSeed;internal bool IsOwner,IsSelf,Online;
    }
    internal sealed class RelayMembership {
        internal string Id,Key,Owner,Pending,Name,NameStamp="";
        internal DirectPositions Session;
        internal bool AutoConnect;internal string MemberToken=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
        internal DateTime RetryAt,NextRosterAt;internal int RetryCount;internal RelayGroupStore.Member[] Roster=new RelayGroupStore.Member[0];
        // Peer ids that already asked for an early roster refresh (see RelayGroupStore.RefreshRosterFor).
        internal readonly HashSet<string> RosterRequested=new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<string,SharedMapMarker> Commands=new Dictionary<string,SharedMapMarker>(StringComparer.OrdinalIgnoreCase);
        internal string Code { get { return "MM1-"+Id+"-"+Key.TrimEnd('=').Replace('+','-').Replace('/','_'); } }
        internal bool IsOwner { get { return !string.IsNullOrEmpty(Owner); } }
        internal string Label { get { return string.IsNullOrWhiteSpace(Name)?Localization.Get("PrivateGroupLabel")+" "+Id.Substring(0,8):Name; } }
        internal static bool IsNameMarker(SharedMapMarker marker) { return marker!=null&&marker.Id!=null&&marker.Id.Length==64&&marker.Id.StartsWith("4752504E",StringComparison.Ordinal); }
        internal static void ValidateGroupName(string value) { if(string.IsNullOrWhiteSpace(value)||value.Length>48||value.Any(char.IsControl))throw new ArgumentException(); }
        internal void Rename(string value) {
            ValidateGroupName(value);ulong revision=0;if(NameStamp.Length==64&&!ulong.TryParse(NameStamp.Substring(8,16),System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out revision))throw new InvalidDataException();
            if(revision==ulong.MaxValue)throw new InvalidOperationException();Name=value.Trim();NameStamp="4752504E"+(revision+1).ToString("X16")+Guid.NewGuid().ToString("N").ToUpperInvariant()+"00000000";
        }
        internal static RelayMembership Parse(string code) {
            code=(code??"").Trim();
            if(code.Length!=80||!code.StartsWith("MM1-",StringComparison.Ordinal)||code[36]!='-')throw new ArgumentException();
            string id=code.Substring(4,32),key=code.Substring(37).Replace('-','+').Replace('_','/')+"=";
            if(!id.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f')||Convert.FromBase64String(key).Length!=32)throw new ArgumentException();
            var result=new RelayMembership { Id=id,Key=key,Owner="",Pending="",Name="" };
            if(result.Code!=code)throw new ArgumentException();return result;
        }
    }
    internal sealed class RelayGroupStore:IDisposable {
        readonly object gate=new object(),operations=new object();readonly string file,address,certificate,hideFile,commandFile;readonly int port;
        readonly Random retryRandom=new Random();readonly Action<string,byte[]> persist;readonly Timer maintenance;
        int nameRevision,savedNameRevision;bool nameSaveWorker;DateTime nextNameSave;volatile string persistenceError;
        bool hidePosition,commandWorker;string lastCommand;DateTime nextCommandAttempt;
        ulong commandRevision=(ulong)DateTime.UtcNow.Ticks;
        internal string PersistenceError { get { return persistenceError; } }
        readonly List<RelayMembership> groups=new List<RelayMembership>();bool disposed;
        internal volatile string DisplayName;
        internal volatile string MemberColorSeed;
        internal RelayMembership Current { get { lock(gate)return groups.FirstOrDefault(g=>g.AutoConnect||g.Pending!=""); } }
        internal bool HidePosition { get { lock(gate)return hidePosition; } }
        internal void SetHidePosition(bool hide) {
            lock(operations) {
                lock(gate)if(disposed)throw new ObjectDisposedException("RelayGroupStore");
                try { persist(hideFile,Encoding.ASCII.GetBytes(hide?"1":"0")); }
                catch(Exception error) { throw new RelayStorageException(error); }
                lock(gate)hidePosition=hide;
            }
        }
        static bool Hex(string value,int length) { return value!=null&&value.Length==length&&value.All(Uri.IsHexDigit); }
        static string ReadSetting(string path,int length) {
            var info=new FileInfo(path);if(!info.Exists||info.Length!=length)return "";
            return Encoding.ASCII.GetString(File.ReadAllBytes(path));
        }
        void ReopenActive() {
            lock(gate) {
                var group=Current;
                if(!disposed&&group!=null&&group.AutoConnect&&group.Pending==""&&group.Session!=null&&!group.Session.ReconnectBlocked)OpenSession(group);
            }
        }
        internal void SetMemberColor(string seed) {
            if(!Hex(seed,8))throw new ArgumentException();seed=seed.ToLowerInvariant();
            lock(operations) {
                lock(gate) { if(disposed)throw new ObjectDisposedException("RelayGroupStore");if(MemberColorSeed==seed)return; }
                try { persist(Path.Combine(Path.GetDirectoryName(file),"private-member-color.dat"),Protect(Encoding.UTF8.GetBytes(seed),true)); }
                catch(Exception error) { throw new RelayStorageException(error); }
                MemberColorSeed=seed;ReopenActive();
            }
        }
        internal RelayGroupStore(string directory,string address=null,int port=0,string certificate=null,Action<string,byte[]> persist=null) {
            this.persist=persist??WriteProtectedFile;
            file=Path.Combine(directory,"private-groups.dat");this.address=address??DirectPositions.RelayAddress;this.port=port==0?DirectPositions.RelayPort:port;this.certificate=certificate??DirectPositions.RelayCertificate;
            hideFile=Path.Combine(directory,"private-squad-hide.dat");commandFile=Path.Combine(directory,"private-squad-command.dat");
            hidePosition=ReadSetting(hideFile,1)=="1";lastCommand=ReadSetting(commandFile,64);
            if(!ValidCommandId(lastCommand))lastCommand="";
            string colorFile=Path.Combine(directory,"private-member-color.dat");
            if(File.Exists(colorFile)) {
                if(new FileInfo(colorFile).Length>4096)throw new InvalidDataException();
                MemberColorSeed=Encoding.UTF8.GetString(Protect(File.ReadAllBytes(colorFile),false));
                if(!Hex(MemberColorSeed,8))throw new InvalidDataException();
            }else {
                MemberColorSeed=Guid.NewGuid().ToString("N").Substring(0,8);
                WriteProtectedFile(colorFile,Protect(Encoding.UTF8.GetBytes(MemberColorSeed),true));
            }
            DisplayName=Localization.Get("PrivateGroupSurvivor")+" "+Guid.NewGuid().ToString("N").Substring(0,4);
            if(!File.Exists(file)) { maintenance=new Timer(Maintain,null,500,500);return; }
            if(new FileInfo(file).Length>65536)throw new InvalidDataException();
            var lines=Encoding.UTF8.GetString(Protect(File.ReadAllBytes(file),false)).Split('\n');
            if(lines.Length<2||lines[0]!="1"&&lines[0]!="2"&&lines[0]!="3")throw new InvalidDataException();bool version3=lines[0]=="3",version2=lines[0]!="1";DisplayName=Text(lines[1]);ValidateName(DisplayName);
            foreach(string line in lines.Skip(2).Where(value=>value.Length>0)) {
                var fields=line.Split('\t');if(fields.Length!=(version3?8:version2?6:5))throw new InvalidDataException();var group=RelayMembership.Parse(fields[0]);
                group.Owner=fields[1];group.Pending=fields[2];group.Name=Text(fields[3]);
                group.NameStamp=version2?fields[4]:"";
                if(version3) { if(!Hex(fields[6],64)||fields[7]!="0"&&fields[7]!="1")throw new InvalidDataException();group.MemberToken=fields[6];group.AutoConnect=fields[7]=="1"; }
                if(group.Name.Length>48||group.Name.Any(char.IsControl)||group.NameStamp!=""&&(group.NameStamp.Length!=64||!group.NameStamp.All(Uri.IsHexDigit)||!group.NameStamp.StartsWith("4752504E",StringComparison.Ordinal)))throw new InvalidDataException();
                if(fields[version2?5:4]!="1"||group.Owner.Length!=0&&!Hex(group.Owner,64)||group.Pending!=""&&group.Pending!="CREATE"&&group.Pending!="ROTATE"&&group.Pending!="DELETE"||groups.Any(g=>g.Id==group.Id)||groups.Count>=16)throw new InvalidDataException();groups.Add(group);
            }
            var extra=groups.Where(g=>g.AutoConnect).Skip(1).ToArray();
            if(extra.Length!=0) {
                foreach(var group in extra)group.AutoConnect=false;
                try { Save(); }catch(RelayStorageException error) { persistenceError=error.Message; }
            }
            var current=Current;if(current!=null&&current.AutoConnect&&current.Pending=="")OpenSession(current);
            maintenance=new Timer(Maintain,null,500,500);
        }
        static string Text(string value) { return new UTF8Encoding(false,true).GetString(Convert.FromBase64String(value)); }
        static string Base(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value??"")); }
        static byte[] Protect(byte[] bytes,bool encrypt) {
            var type=Type.GetType("System.Security.Cryptography.ProtectedData, System.Security, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a",true);
            var scope=type.Assembly.GetType("System.Security.Cryptography.DataProtectionScope",true);
            return (byte[])type.GetMethod(encrypt?"Protect":"Unprotect").Invoke(null,new object[]{bytes,Encoding.UTF8.GetBytes("SCUM MiniMap private groups v1"),Enum.ToObject(scope,0)});
        }
        static void ValidateName(string name) { if(string.IsNullOrWhiteSpace(name)||name.Length>32||name.Any(char.IsControl))throw new ArgumentException(); }
        void Save() { PersistGroups(null); }
        void PersistGroups(RelayMembership excluded) {
            string text;int revision;lock(gate) { text="3\n"+Base(DisplayName)+"\n"+string.Join("\n",groups.Where(g=>g!=excluded).Select(g=>g.Code+"\t"+g.Owner+"\t"+g.Pending+"\t"+Base(g.Name)+"\t"+g.NameStamp+"\t1\t"+g.MemberToken+"\t"+(g.AutoConnect?"1":"0")));revision=nameRevision; }
            try {
                byte[] plain=Encoding.UTF8.GetBytes(text);byte[] encrypted;try { encrypted=Protect(plain,true); }finally { Array.Clear(plain,0,plain.Length); }
                persist(file,encrypted);lock(gate)savedNameRevision=Math.Max(savedNameRevision,revision);persistenceError=null;
            }catch(Exception error) { throw new RelayStorageException(error); }
        }
        static void WriteProtectedFile(string file,byte[] encrypted) {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp=file+".tmp";using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)) { stream.Write(encrypted,0,encrypted.Length);stream.Flush(true); }
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
        }
        internal RelayMembership[] Groups { get { lock(gate)return groups.ToArray(); } }
        internal sealed class View {
            internal readonly RelayMembership Member;internal readonly string Id,Name,Pending,Label,Code;internal readonly bool IsOwner;internal readonly DirectPositions Session;
            internal View(RelayMembership group) { Member=group;Id=group.Id;Name=group.Name;Pending=group.Pending;Label=group.Label;Code=group.Code;IsOwner=group.IsOwner;Session=group.Session; }
        }
        internal View[] GroupViews { get { lock(gate)return groups.Select(g=>new View(g)).ToArray(); } }
        internal bool Connected(RelayMembership group) { lock(gate)return group.Session!=null&&group.Session.Error==null; }
        internal DirectPositions[] Sessions { get { lock(gate)return groups.Where(g=>g.Session!=null).Select(g=>g.Session).ToArray(); } }
        internal void SetName(string name) {
            ValidateName(name);name=name.Trim();lock(operations) {
                string previous;lock(gate) { if(disposed)throw new ObjectDisposedException("RelayGroupStore");previous=DisplayName;if(previous==name)return;DisplayName=name; }
                try { Save(); }catch { lock(gate)DisplayName=previous;throw; }ReopenActive();
            }
        }
        // Local housekeeping only: never sends an owner DELETE to the relay.
        // Persist the proposed list before removing anything; keep UI reads nonblocking during I/O.
        internal void Forget(RelayMembership group) {
            lock(operations) {
                lock(gate)if(disposed||!groups.Contains(group)||group.Pending!="")throw new InvalidOperationException();
                PersistGroups(group);
                lock(gate) {
                    groups.Remove(group);
                    if(group.Session!=null)group.Session.Dispose();group.Session=null;
                }
                CloseMemberManagement(group);
            }
        }
        void ForgetInactive(RelayMembership keep) {
            foreach(var old in Groups)if(old!=keep&&!old.AutoConnect&&old.Pending=="")Forget(old);
        }
        internal RelayMembership Create(string name="") {
            lock(operations) {
                lock(gate) { if(disposed)throw new ObjectDisposedException("RelayGroupStore");if(Current!=null)throw new SquadAlreadyJoinedException(); }
                var group=new RelayMembership { Id=Guid.NewGuid().ToString("N"),Key=PrivatePositions.NewKey(),Owner=BitConverter.ToString(Convert.FromBase64String(PrivatePositions.NewKey())).Replace("-","").ToLowerInvariant(),Pending="CREATE",Name="",AutoConnect=true };
                if(!string.IsNullOrWhiteSpace(name))group.Rename(name);
                ForgetInactive(null);
                lock(gate) { if(groups.Count>=16)throw new RelayGroupLimitException();groups.Add(group); }
                try { Save(); }catch { lock(gate)groups.Remove(group);throw; }
                Complete(group);return group;
            }
        }
        internal RelayMembership Join(string code) {
            var parsed=RelayMembership.Parse(code);
            lock(operations) {
                RelayMembership group;lock(gate) {
                    if(disposed)throw new ObjectDisposedException("RelayGroupStore");
                    var current=Current;if(current!=null&&current.Id!=parsed.Id)throw new SquadAlreadyJoinedException();
                    group=groups.FirstOrDefault(g=>g.Id==parsed.Id);
                    if(group!=null&&group.Pending!=""&&group.Key!=parsed.Key)throw new InvalidOperationException();
                }
                ForgetInactive(group);
                bool added=group==null;string previousKey;bool previousAuto;
                lock(gate) {
                    if(added) { if(groups.Count>=16)throw new RelayGroupLimitException();groups.Add(parsed);group=parsed; }
                    previousKey=group.Key;previousAuto=group.AutoConnect;group.Key=parsed.Key;group.AutoConnect=true;group.RetryCount=0;
                }
                try { Save(); }catch { lock(gate) { group.Key=previousKey;group.AutoConnect=previousAuto;if(added)groups.Remove(group); }throw; }
                if(previousKey!=group.Key)CloseMemberManagement(group);
                if(group.Pending!="")Complete(group);else lock(gate)OpenSession(group);
                return group;
            }
        }
        internal void Connect(RelayMembership group) {
            lock(operations) {
                bool previous;lock(gate) {
                    if(disposed||!groups.Contains(group))throw new InvalidOperationException();
                    var current=Current;if(current!=null&&current!=group)throw new SquadAlreadyJoinedException();
                    previous=group.AutoConnect;group.AutoConnect=true;group.RetryCount=0;
                }
                try { Save(); }catch { lock(gate)group.AutoConnect=previous;throw; }if(group.Pending!="") { Complete(group);return; }
                lock(gate)OpenSession(group);
            }
        }
        void OpenSession(RelayMembership group) {
            if(group.Session!=null)group.Session.Dispose();
            group.Session=new DirectPositions(false,address,port,group.Key,DisplayName,false,null,true,certificate,group.Id,MemberColorSeed,group.MemberToken,group.Owner,true);
            group.RetryAt=DateTime.MaxValue;group.NextRosterAt=DateTime.MinValue;
        }
        internal void Leave(RelayMembership group) {
            lock(operations) {
                bool previous;lock(gate) { if(disposed||!groups.Contains(group))throw new InvalidOperationException();previous=group.AutoConnect;group.AutoConnect=false; }
                try { Save(); }catch { lock(gate)group.AutoConnect=previous;throw; }
                lock(gate) { if(group.Session!=null)group.Session.Dispose();group.Session=null; }
                CloseMemberManagement(group);
            }
        }
        internal void LeaveSquad() {
            lock(operations) {
                var group=Current;if(group==null)return;
                if(group.IsOwner) { if(group.Pending=="CREATE"||group.Pending=="ROTATE")Complete(group);Delete(group); }
                else { Leave(group);Forget(group); }
            }
        }
        int maintaining;
        void Maintain(object unused) {
            if(Interlocked.Exchange(ref maintaining,1)!=0)return;
            try {
                // Only the current squad reconnects. The roster request below runs outside the
                // registry lock: it waits on the network and the UI takes the same lock.
                RelayMembership group;DirectPositions session;
                if(!Monitor.TryEnter(operations))return;
                try {
                    lock(gate) {
                        group=Current;if(disposed||group==null||!group.AutoConnect||group.Pending!="")return;
                        if(group.Session!=null&&group.Session.Error!=null&&!group.Session.ReconnectBlocked&&group.RetryAt==DateTime.MaxValue) {
                            double seconds=Math.Min(30,Math.Pow(2,Math.Min(group.RetryCount++,5)));group.RetryAt=DateTime.UtcNow.AddSeconds(seconds+retryRandom.NextDouble());
                        }
                        if(group.Session==null||group.Session.Error!=null&&!group.Session.ReconnectBlocked&&DateTime.UtcNow>=group.RetryAt)OpenSession(group);
                        session=group.Session;if(!session.Ready)return;group.RetryCount=0;
                        if(DateTime.UtcNow<group.NextRosterAt)return;group.NextRosterAt=DateTime.UtcNow.AddSeconds(5);
                    }
                }finally { Monitor.Exit(operations); }
                try {
                    var roster=MemberControl(group,"ROSTER",new string('0',64));
                    lock(gate)if(!disposed&&group.Session==session&&group==Current)group.Roster=roster.Items;
                }catch { /* Keep the last roster until the relay is available. */ }
            }finally { Interlocked.Exchange(ref maintaining,0); }
        }
        internal void Rename(RelayMembership group,string name) { lock(operations) { string previous,stamp;lock(gate) { if(disposed||!groups.Contains(group))throw new InvalidOperationException();previous=group.Name;stamp=group.NameStamp;group.Rename(name); }try { Save(); }catch { lock(gate) { group.Name=previous;group.NameStamp=stamp; }throw; } } }
        internal void SynchronizeNames() {
            lock(gate) {
                bool changed=false;foreach(var group in groups.Where(g=>g.Session!=null)) {
                    var latest=group.Session.SnapshotMarkers().Where(RelayMembership.IsNameMarker).Where(m=>m.Name.Length<=48).OrderByDescending(m=>m.Id,StringComparer.Ordinal).FirstOrDefault();
                    if(latest!=null&&string.CompareOrdinal(latest.Id,group.NameStamp)>0) { group.Name=latest.Name;group.NameStamp=latest.Id;changed=true; }
                }
                if(changed)nameRevision++;
                if(nameRevision!=savedNameRevision&&!nameSaveWorker&&DateTime.UtcNow>=nextNameSave) { nameSaveWorker=true;Task.Run((Action)SaveSynchronizedNames); }
            }
        }
        void SaveSynchronizedNames() {
            try {
                while(true) {
                    int revision;lock(operations) { lock(gate) { if(disposed) { nameSaveWorker=false;return; }revision=nameRevision; }Save(); }
                    lock(gate)if(revision==nameRevision) { nameSaveWorker=false;return; }
                }
            }catch(Exception error) { lock(gate) { persistenceError=error.Message;nextNameSave=DateTime.UtcNow.AddSeconds(2);nameSaveWorker=false; } }
        }
        internal SquadRosterMember[] SquadMembers() {
            lock(gate) {
                var group=Current;if(group==null)return new SquadRosterMember[0];
                var session=group.Session;bool ready=session!=null&&session.Ready;
                var live=ready?session.Roster():new PrivatePositions.Peer[0];RefreshRosterFor(group,live);
                var rows=new List<SquadRosterMember>();
                var self=new SquadRosterMember { MemberId=group.MemberToken,IsSelf=true,IsOwner=group.IsOwner,Name=DisplayName,ColorSeed=MemberColorSeed,Online=ready };
                rows.Add(self);
                foreach(var member in group.Roster) {
                    if(string.Equals(member.Id,group.MemberToken,StringComparison.OrdinalIgnoreCase)) { self.IsOwner|=member.IsOwner;continue; }
                    string id=member.PeerId;var peer=id==null?null:live.FirstOrDefault(p=>p.Id==id);
                    rows.Add(new SquadRosterMember { MemberId=member.Id,PeerKey=id==null?null:group.Id+":"+StableId(group,id),IsOwner=member.IsOwner,
                        Name=peer==null?member.Name:peer.Name,ColorSeed=id==null?null:id.Substring(0,8),Online=peer!=null||ready&&member.Online });
                }
                // A publication can arrive before the relay supplies its durable member token.
                foreach(var peer in live.Where(p=>p.Id!=null&&!group.Roster.Any(m=>m.PeerId==p.Id)))
                    rows.Add(new SquadRosterMember { PeerKey=group.Id+":"+peer.Id,Name=peer.Name,ColorSeed=peer.Id.Substring(0,8),Online=true });
                return rows.OrderByDescending(m=>m.IsOwner).ThenByDescending(m=>m.IsSelf).ThenBy(m=>m.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
        }
        internal bool CanEdit(SquadRosterMember member) {
            lock(gate) { var group=Current;return group!=null&&member!=null&&(member.IsSelf||group.IsOwner); }
        }
        // Captain edits of another member travel as markers in the captain's own publication
        // (Id prefix 4D4D4252, "MMBR"). Only the target member's client applies them, and only
        // when the relay roster says the publisher is the owner; the member can change them later.
        const string CommandPrefix="4D4D4252";
        internal static bool IsCommandMarker(SharedMapMarker marker) {
            return marker!=null&&marker.Id!=null&&marker.Id.Length==64&&marker.Id.StartsWith(CommandPrefix,StringComparison.Ordinal);
        }
        static bool ValidCommandId(string id) {
            return Hex(id,64)&&id.StartsWith(CommandPrefix,StringComparison.Ordinal)&&id.EndsWith("00000000",StringComparison.Ordinal)&&id==id.ToUpperInvariant();
        }
        internal static SharedMapMarker EncodeSquadCommand(ulong revision,string targetMemberId,string name,string colorSeed) {
            if(!Hex(targetMemberId,64)||colorSeed!=null&&!Hex(colorSeed,8))throw new ArgumentException();
            if(!string.IsNullOrEmpty(name))ValidateName(name);
            return new SharedMapMarker { Id=CommandPrefix+revision.ToString("X16")+Guid.NewGuid().ToString("N").ToUpperInvariant()+"00000000",
                Name=targetMemberId.Substring(0,24).ToLowerInvariant()+" "+(colorSeed==null?"-":colorSeed.ToLowerInvariant())+" "+(name??""),X=0,Y=0,Death=false };
        }
        internal static bool TryParseSquadCommand(SharedMapMarker marker,out string targetPrefix,out string name,out string colorSeed) {
            targetPrefix=name=colorSeed=null;
            if(!IsCommandMarker(marker)||!ValidCommandId(marker.Id)||marker.X!=0||marker.Y!=0||marker.Death||marker.Name==null||marker.Name.Length>96)return false;
            string[] parts=marker.Name.Split(new[]{' '},3,StringSplitOptions.None);
            if(parts.Length!=3||!Hex(parts[0],24)||parts[0]!=parts[0].ToLowerInvariant()||parts[1]!="-"&&!Hex(parts[1],8))return false;
            string value=parts[2];if(value.Length>32||value.Any(char.IsControl)||value.Length!=0&&string.IsNullOrWhiteSpace(value))return false;
            targetPrefix=parts[0];name=value.Length==0?null:value;colorSeed=parts[1]=="-"?null:parts[1].ToLowerInvariant();return true;
        }
        internal void SetMemberProfile(string memberId,string name,string colorSeed) {
            lock(operations) {
                lock(gate) {
                    var group=Current;if(disposed||group==null)throw new InvalidOperationException();
                    if(!Hex(memberId,64))throw new ArgumentException();
                    bool self=string.Equals(memberId,group.MemberToken,StringComparison.OrdinalIgnoreCase);
                    if(!self&&!group.IsOwner)throw new InvalidOperationException();
                    if(name!=null)ValidateName(name);if(colorSeed!=null&&!Hex(colorSeed,8))throw new ArgumentException();
                    if(!self&&!group.Roster.Any(m=>string.Equals(m.Id,memberId,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException();
                    if(name==null&&colorSeed==null)return;
                    if(!self) {
                        commandRevision=Math.Max(checked(commandRevision+1),(ulong)DateTime.UtcNow.Ticks);
                        group.Commands[memberId]=EncodeSquadCommand(commandRevision,memberId,name,colorSeed);return;
                    }
                }
                if(name!=null)SetName(name);if(colorSeed!=null)SetMemberColor(colorSeed);
            }
        }
        internal void ApplySquadCommands() {
            if(!Monitor.TryEnter(gate))return;
            try {
                var group=Current;
                if(disposed||commandWorker||group==null||group.IsOwner||group.Session==null||!group.Session.Ready||DateTime.UtcNow<nextCommandAttempt)return;
                var captain=group.Roster.FirstOrDefault(m=>m.IsOwner&&m.PeerId!=null);if(captain==null)return;
                var session=group.Session;string peerId=captain.PeerId;commandWorker=true;
                Task.Run(()=>ApplyLatestCommand(group,session,peerId));
            }finally { Monitor.Exit(gate); }
        }
        void ApplyLatestCommand(RelayMembership group,DirectPositions session,string captainId) {
            try {
                string target=group.MemberToken.Substring(0,24).ToLowerInvariant(),best,name=null,color=null;
                lock(gate)best=lastCommand;
                foreach(var marker in session.SnapshotMarkers()) {
                    string prefix,value,seed;
                    if(marker.OwnerId!=captainId||string.CompareOrdinal(marker.Id,best)<=0||!TryParseSquadCommand(marker,out prefix,out value,out seed)||prefix!=target)continue;
                    best=marker.Id;name=value;color=seed;
                }
                lock(gate)if(best==lastCommand)return;
                lock(operations) {
                    lock(gate)if(disposed||Current!=group||group.Session!=session||group.IsOwner||!group.Roster.Any(m=>m.IsOwner&&m.PeerId==captainId))return;
                    if(name!=null)SetName(name);if(color!=null)SetMemberColor(color);
                    persist(commandFile,Encoding.ASCII.GetBytes(best));lock(gate)lastCommand=best;
                }
            }catch(Exception error) { lock(gate) { persistenceError=error.Message;nextCommandAttempt=DateTime.UtcNow.AddSeconds(2); } }
            finally { lock(gate)commandWorker=false; }
        }
        internal SharedMapMarker[] MarkersFor(DirectPositions session,SharedMapMarker[] markers) {
            lock(gate) {
                var group=Current;IEnumerable<SharedMapMarker> result=markers??new SharedMapMarker[0];
                if(session!=null&&group!=null&&group.Session==session) {
                    if(group.IsOwner&&group.Commands.Count!=0)result=group.Commands.Values.OrderByDescending(m=>m.Id,StringComparer.Ordinal).Select(m=>m.Copy()).Concat(result);
                    if(group.NameStamp!="")result=new[]{new SharedMapMarker { Id=group.NameStamp,Name=group.Name,X=0,Y=0 }}.Concat(result);
                }
                return result.Take(128).ToArray();
            }
        }
        internal void Rotate(RelayMembership group) {
            lock(operations) { lock(gate) {
                if(disposed||!groups.Contains(group)||!group.IsOwner||group.Pending=="DELETE")throw new InvalidOperationException();
                if(group.Pending=="") { if(group.Session!=null)group.Session.Dispose();group.Session=null;group.Key=PrivatePositions.NewKey();group.Pending="ROTATE"; }
            }Save();Complete(group); }
        }
        internal void Delete(RelayMembership group) {
            lock(operations) { lock(gate) {
                if(disposed||!groups.Contains(group)||!group.IsOwner||group.Pending!=""&&group.Pending!="DELETE")throw new InvalidOperationException();
                CloseMemberManagement(group);
                if(group.Session!=null)group.Session.Dispose();group.Session=null;group.Pending="DELETE";
            }Save();Complete(group); }
        }
        void Complete(RelayMembership group) {
            // A retry must durably journal its key and owner capability as well,
            // even if an earlier local save failed before any network request.
            lock(gate) { if(disposed||!groups.Contains(group)||!group.IsOwner||group.Pending=="")throw new InvalidOperationException(); }Save();
            string action=group.Pending;
            Manage(action,group.Id,DirectPositions.RelayRoom(Convert.FromBase64String(group.Key)),group.Owner);
            if(action=="DELETE") { int index;lock(gate) { index=groups.IndexOf(group);groups.Remove(group); }try { Save(); }catch { lock(gate)if(index>=0)groups.Insert(index,group);throw; }return; }
            lock(gate) { if(disposed)return;group.Pending=""; }
            try { Save(); }catch { lock(gate)group.Pending=action;throw; }
            Connect(group);
        }
        void Manage(string action,string id,string room,string owner) {
            using(var client=new System.Net.Sockets.TcpClient()) {
                var task=client.ConnectAsync(address,port);if(!task.Wait(5000))throw new TimeoutException();client.ReceiveTimeout=client.SendTimeout=5000;
                using(var stream=new System.Net.Security.SslStream(client.GetStream(),false,(sender,cert,chain,errors)=> {
                    if(cert==null)return false;using(var sha=SHA256.Create())return string.Equals(BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-",""),certificate,StringComparison.OrdinalIgnoreCase);
                })) {
                    stream.AuthenticateAsClient("minimap-relay",null,System.Security.Authentication.SslProtocols.Tls12,false);
                    byte[] request=Encoding.ASCII.GetBytes("SCUM"+action+"1 "+id+" "+room+" "+owner+"\n");stream.Write(request,0,request.Length);Array.Clear(request,0,request.Length);
                    if(stream.ReadByte()!='O'||stream.ReadByte()!='K'||stream.ReadByte()!='\n')throw new IOException("Group operation rejected");
                }
            }
        }
        internal sealed class Member {
            internal string Id,Name,PeerId;internal bool IsOwner,Online=true;
        }
        internal sealed class Members {
            internal Member[] Items;
        }
        sealed class MemberLink:IDisposable {
            internal readonly System.Net.Sockets.TcpClient Client=new System.Net.Sockets.TcpClient();internal System.Net.Security.SslStream Stream;
            public void Dispose() { Client.Close();if(Stream!=null)Stream.Dispose(); }
        }
        readonly System.Collections.Concurrent.ConcurrentDictionary<string,MemberLink> memberLinks=new System.Collections.Concurrent.ConcurrentDictionary<string,MemberLink>();
        internal void CloseMemberManagement(RelayMembership group) { MemberLink link;if(memberLinks.TryRemove(group.Id,out link))link.Dispose(); }
        internal Members ReadMembers(RelayMembership group) {
            lock(gate)if(disposed||!groups.Contains(group)||!group.IsOwner)throw new InvalidOperationException();
            var saved=MemberControl(group,"ROSTER",new string('0',64));var live=MemberControl(group,"LIST",new string('0',64));return new Members { Items=saved.Items.Concat(live.Items.Where(m=>!saved.Items.Any(previous=>previous.Id==m.Id))).ToArray() };
        }
        internal void DisconnectMember(RelayMembership group,string id) { MemberControl(group,"KICK",id); }
        // One request at a time per store on the shared member links. Not the registry lock:
        // a slow relay must never hold up name, colour or membership changes.
        readonly object memberRequests=new object();
        Members MemberControl(RelayMembership group,string action,string id) {
            lock(memberRequests) {
                lock(gate)if(disposed||!groups.Contains(group)||action!="ROSTER"&&!group.IsOwner||group.Pending!=""||id==null||id.Length!=64||!id.All(Uri.IsHexDigit))throw new InvalidOperationException();
                try {
                    MemberLink link;
                    if(!memberLinks.TryGetValue(group.Id,out link)) {
                        link=new MemberLink();
                        try {
                            lock(gate) { if(disposed)throw new ObjectDisposedException("RelayGroupStore");memberLinks[group.Id]=link; }
                            if(!link.Client.ConnectAsync(address,port).Wait(5000))throw new TimeoutException();link.Client.ReceiveTimeout=link.Client.SendTimeout=5000;
                            link.Stream=new System.Net.Security.SslStream(link.Client.GetStream(),false,(sender,cert,chain,errors)=> {
                                if(cert==null)return false;using(var sha=SHA256.Create())return string.Equals(BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-",""),certificate,StringComparison.OrdinalIgnoreCase);
                            });
                            link.Stream.AuthenticateAsClient("minimap-relay",null,System.Security.Authentication.SslProtocols.Tls12,false);
                            lock(gate) { MemberLink current;if(disposed||!memberLinks.TryGetValue(group.Id,out current)||current!=link)throw new ObjectDisposedException("Member management"); }
                        }catch { link.Dispose();throw; }
                    }
                    var stream=link.Stream;
                    byte[] request=Encoding.ASCII.GetBytes((action=="ROSTER"?"SCUMROSTER3 "+group.Id+" "+DirectPositions.RelayRoom(Convert.FromBase64String(group.Key)):"SCUMMEMBERS2 "+action+" "+group.Id+" "+DirectPositions.RelayRoom(Convert.FromBase64String(group.Key))+" "+group.Owner+" "+id.ToLowerInvariant())+"\n");stream.Write(request,0,request.Length);Array.Clear(request,0,request.Length);
                    string response=ReadLine(stream);
                    if(action!="LIST"&&action!="ROSTER") { if(response!="OK")throw new IOException();return null; }
                    if(response!="OK")throw new IOException();var members=new List<Member>();
                    while(true) {
                        string row=ReadLine(stream);if(row=="END")break;if(members.Count>=(action=="ROSTER"?64:9))throw new InvalidDataException();var parts=row.Split(' ');
                        bool roster=action=="ROSTER";if(parts.Length!=(roster?4:3)||roster&&parts[2]!="0"&&parts[2]!="1"||!Hex(parts[0],64)||(parts[1]!="0"&&parts[1]!="1"))throw new InvalidDataException();
                        string label=Localization.Get("GroupOlderClient")+" · "+parts[0].Substring(0,8);
                        string encrypted=parts[roster?3:2],peerId=null;
                        if(encrypted!="-")try {
                            string decoded=PrivatePositions.Open(Convert.FromBase64String(group.Key),Convert.FromBase64String(encrypted));
                            if(decoded.StartsWith("member-name-v2:",StringComparison.Ordinal)) { peerId=decoded.Substring(15,32);if(!Hex(peerId,32)||decoded[47]!=':')throw new InvalidDataException();decoded=decoded.Substring(48); }
                            else if(decoded.StartsWith("member-name-v1:",StringComparison.Ordinal))decoded=decoded.Substring(15);else throw new InvalidDataException();
                            ValidateName(decoded);label=decoded;
                        }catch { label=Localization.Get("PrivateGroupSurvivor")+" · "+parts[0].Substring(0,8);peerId=null; }
                        members.Add(new Member { Id=parts[0],Name=label,PeerId=peerId,IsOwner=parts[1]=="1",Online=!roster||parts[2]=="1" });
                    }
                    return new Members { Items=members.ToArray() };
                }catch { CloseMemberManagement(group);throw; }
            }
        }
        static string ReadLine(Stream stream) { var text=new StringBuilder();for(int i=0;i<1024;i++) { int value=stream.ReadByte();if(value<0)throw new EndOfStreamException();if(value==10)return text.ToString();if(value<32||value>126)throw new InvalidDataException();text.Append((char)value); }throw new InvalidDataException(); }
        // A teammate who reconnects gets a new peer id. Until the roster maps it to their
        // member id they would show up as a new player, so fetch the roster on the next
        // maintenance pass (about half a second) instead of waiting for the 5 s schedule.
        // Once per unknown id: older clients that never appear in the roster cannot loop.
        static void RefreshRosterFor(RelayMembership group,PrivatePositions.Peer[] live) {
            foreach(var peer in live) {
                if(peer.Id==null||group.Roster.Any(m=>m.PeerId==peer.Id))continue;
                if(group.RosterRequested.Count>=64)group.RosterRequested.Clear();
                if(group.RosterRequested.Add(peer.Id))group.NextRosterAt=DateTime.MinValue;
            }
        }
        internal PrivatePositions.Peer[] Roster(bool positionsOnly=false) {
            lock(gate)return groups.Where(g=>g.Session!=null).SelectMany(g=> {
                var live=(positionsOnly?g.Session.Snapshot():g.Session.Roster()).Where(p=>!g.Roster.Any(m=>m.PeerId==p.Id&&!m.Online)).ToArray();
                RefreshRosterFor(g,live);
                var offline=positionsOnly?new PrivatePositions.Peer[0]:g.Roster.Where(m=>m.Id!=g.MemberToken&&m.PeerId!=null&&!live.Any(p=>p.Id==m.PeerId)).Select(m=>new PrivatePositions.Peer { Id=m.PeerId,Name=m.Name,Updated=DateTime.MinValue,Online=m.Online&&g.Session.Ready }).ToArray();
                return live.Concat(offline).Select(p=>new PrivatePositions.Peer { Id=g.Id+":"+StableId(g,p.Id),Name=p.Name,Position=p.Position,Updated=p.Updated,Online=p.Online });
            }).ToArray();
        }
        static string StableId(RelayMembership group,string peer) { var member=group.Roster.FirstOrDefault(m=>m.PeerId==peer);return member==null?peer:peer.Substring(0,8)+member.Id.Substring(8,24); }
        internal SharedMapMarker[] Markers() {
            lock(gate)return groups.Where(g=>g.Session!=null).SelectMany(g=>g.Session.SnapshotMarkers().Where(m=>!RelayMembership.IsNameMarker(m)&&!IsCommandMarker(m)&&!g.Roster.Any(member=>member.PeerId==m.OwnerId&&!member.Online)).Select(m=>new SharedMapMarker { Id=m.Id,Name=m.Name,Owner=m.Owner,OwnerId=g.Id+":"+StableId(g,m.OwnerId),X=m.X,Y=m.Y,Death=m.Death })).ToArray();
        }
        public void Dispose() { lock(gate) { disposed=true;maintenance.Dispose();foreach(var group in groups)if(group.Session!=null) { group.Session.Dispose();group.Session=null; }foreach(var link in memberLinks.Values)link.Dispose();memberLinks.Clear(); } }
    }
}
