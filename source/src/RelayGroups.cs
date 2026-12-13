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
    // The relay accepted TLS and the request, then closed without answering: the squad
    // was disbanded or its code was changed (a network failure never gets that far).
    internal sealed class RelayRejectedException:IOException {}
    internal sealed class SquadRosterMember {
        internal string MemberId,PeerKey,Name,ColorSeed;internal bool IsOwner,IsSelf,Online,Pending;
    }
    internal sealed class RelayMembership {
        internal string Id,Key,Owner,Pending,Name,NameStamp="";
        internal DirectPositions Session;
        internal bool AutoConnect;internal string MemberToken=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
        internal DateTime RetryAt,NextRosterAt;internal int RetryCount,QuickRetries;internal RelayGroupStore.Member[] Roster=new RelayGroupStore.Member[0];
        // Peer ids that already asked for an early roster refresh (see RelayGroupStore.RefreshRosterFor).
        internal readonly HashSet<string> RosterRequested=new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> RetiredPeers=new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<string,SharedMapMarker> Commands=new Dictionary<string,SharedMapMarker>(StringComparer.OrdinalIgnoreCase);
        internal sealed class PendingProfile { internal string Name,Seed;internal DateTime Time; }
        internal readonly Dictionary<string,PendingProfile> Profiles=new Dictionary<string,PendingProfile>(StringComparer.OrdinalIgnoreCase);
        internal string[] Kicked=new string[0];
        // Kicked without the block list: hidden and repeatedly told to leave only until they are offline.
        internal readonly Dictionary<string,DateTime> TempKicks=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string,string> TempKickPeers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        // Last live name seen per member, with the relay label it replaced. A name changed without
        // reconnecting never reaches the relay, so an offline member would otherwise fall back to the old one.
        internal sealed class KnownName { internal string Name,Relay; }
        internal readonly Dictionary<string,KnownName> KnownNames=new Dictionary<string,KnownName>(StringComparer.OrdinalIgnoreCase);
        internal int Rejections;internal DateTime NextProbeAt;
        internal readonly Dictionary<string,DateTime> NextKick=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
        internal SharedMapMarker[] MapMarkers=new SharedMapMarker[0];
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
        readonly object gate=new object(),operations=new object();readonly string file,address,certificate,hideFile,commandFile,kickedFile,tempKickFile,colorFile,namesFile;readonly int port;
        readonly Random retryRandom=new Random();readonly Action<string,byte[]> persist;readonly Timer maintenance;
        int nameRevision,savedNameRevision;bool nameSaveWorker;DateTime nextNameSave;volatile string persistenceError;
        bool hidePosition,commandWorker;DateTime nextCommandAttempt;
        Dictionary<string,string> lastCommands=new Dictionary<string,string>(StringComparer.Ordinal);
        int namesRevision,savedNamesRevision;
        ulong commandRevision=(ulong)DateTime.UtcNow.Ticks;
        internal string PersistenceError { get { return persistenceError; } }
        readonly List<RelayMembership> groups=new List<RelayMembership>();bool disposed;
        internal volatile string DisplayName;
        internal volatile string MemberColorSeed;
        internal volatile string KickedFrom;
        // Set when this member left automatically because the captain disbanded the squad (or changed its code).
        internal volatile string DisbandedFrom;
        internal void ClearKickedNotice() { KickedFrom=null;DisbandedFrom=null; }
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
        // Only scoped checkpoints can safely identify their squad.
        void ReadCommandCheckpoint() {
            try {
                if(!File.Exists(commandFile))return;
                using(var reader=new BinaryReader(File.OpenRead(commandFile))) {
                    if(reader.BaseStream.Length>4096)return;
                    string text=Encoding.ASCII.GetString(reader.ReadBytes(4096));
                    // 2.8.2/2.8.3 wrote a bare id for whichever squad was active.
                    if(text.Length==64&&ValidCommandId(text)) { var active=groups.FirstOrDefault(g=>g.AutoConnect||g.Pending!="");if(active!=null)lastCommands[active.Id]=text;return; }
                    foreach(string line in text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
                        if(line.Length!=97||line[32]!=' '||!ValidCommandId(line.Substring(33)))continue;
                        string id=line.Substring(0,32).ToLowerInvariant();
                        if(Hex(id,32)&&groups.Any(g=>g.Id==id))lastCommands[id]=line.Substring(33);
                    }
                }
            }catch(IOException) { }catch(UnauthorizedAccessException) { }
        }
        // Writers hold operations. Keep disk I/O outside gate.
        void SetCommandCheckpoint(RelayMembership group,string command) {
            var next=new Dictionary<string,string>(lastCommands,StringComparer.Ordinal);
            if(command==null) { if(!next.Remove(group.Id))return; }
            else next[group.Id]=command;
            string text=string.Join("\n",next.Select(pair=>pair.Key+" "+pair.Value));
            try { persist(commandFile,Encoding.ASCII.GetBytes(text)); }
            catch(Exception error) { if(command!=null)throw;persistenceError=error.Message; }
            lock(gate)lastCommands=next;
        }
        void LoadKnownNames(RelayMembership group) {
            try {
                var info=new FileInfo(namesFile);if(!info.Exists||info.Length>65536)return;
                var lines=Encoding.UTF8.GetString(Protect(File.ReadAllBytes(namesFile),false)).Split('\n');
                if(lines.Length<1||lines[0]!=group.Id)return;
                foreach(string line in lines.Skip(1)) {
                    var fields=line.Split('\t');if(fields.Length!=3||!Hex(fields[0],64))continue;
                    string name=Text(fields[1]),relay=Text(fields[2]);if(name.Length<1||name.Length>32||name.Any(char.IsControl)||group.KnownNames.Count>=64)continue;
                    group.KnownNames[fields[0].ToLowerInvariant()]=new RelayMembership.KnownName { Name=name,Relay=relay };
                }
            }catch { /* A damaged cache only loses remembered names. */ }
        }
        void SaveKnownNames() {
            string text;int revision;
            lock(gate) {
                if(disposed||namesRevision==savedNamesRevision)return;var group=Current;revision=namesRevision;
                if(group==null) { savedNamesRevision=revision;return; }
                text=group.Id+string.Concat(group.KnownNames.Select(pair=>"\n"+pair.Key+"\t"+Base(pair.Value.Name)+"\t"+Base(pair.Value.Relay)));
            }
            try { persist(namesFile,Protect(Encoding.UTF8.GetBytes(text),true));lock(gate)savedNamesRevision=revision; }
            catch(Exception error) { persistenceError=error.Message; }
        }
        // Name to show for a roster member: the live publication when online, else the last live
        // name this client saw, as long as the relay still holds the label that name replaced.
        string MemberName(RelayMembership group,Member member,PrivatePositions.Peer peer) {
            RelayMembership.KnownName known;bool have=group.KnownNames.TryGetValue(member.Id,out known);
            if(peer!=null&&member.PeerId!=null&&peer.Id==member.PeerId) {
                if(peer.Name!=member.Name) {
                    if(!have||known.Name!=peer.Name||known.Relay!=member.Name) { if(!have&&group.KnownNames.Count>=64)return peer.Name;group.KnownNames[member.Id]=new RelayMembership.KnownName { Name=peer.Name,Relay=member.Name };namesRevision++; }
                }else if(have) { group.KnownNames.Remove(member.Id);namesRevision++; }
                return peer.Name;
            }
            if(peer!=null)return peer.Name;
            return have&&known.Relay==member.Name?known.Name:member.Name;
        }
        void ReopenActive() {
            lock(gate) {
                var group=Current;
                if(!disposed&&group!=null&&group.AutoConnect&&group.Pending==""&&group.Session!=null&&!group.Session.ReconnectBlocked) { group.QuickRetries=6;OpenSession(group); }
            }
        }
        internal void SetName(string name) { SetProfile(name,null); }
        internal void SetMemberColor(string seed) { SetProfile(null,seed); }
        internal void SetProfile(string name,string colorSeed) {
            if(name!=null) { ValidateName(name);name=name.Trim(); }
            if(colorSeed!=null) { if(!Hex(colorSeed,8))throw new ArgumentException();colorSeed=colorSeed.ToLowerInvariant(); }
            lock(operations) {
                lock(gate)if(disposed)throw new ObjectDisposedException("RelayGroupStore");
                if(name!=null&&name!=DisplayName) {
                    PersistGroups(null,name);
                    lock(gate) { DisplayName=name;var group=Current;if(group!=null&&group.Session!=null)group.Session.Name=name; }
                }
                if(colorSeed==null||string.Equals(MemberColorSeed,colorSeed,StringComparison.OrdinalIgnoreCase))return;
                try { persist(colorFile,Protect(Encoding.UTF8.GetBytes(colorSeed),true)); }
                catch(Exception error) { throw new RelayStorageException(error); }
                MemberColorSeed=colorSeed;ReopenActive();
            }
        }
        internal RelayGroupStore(string directory,string address=null,int port=0,string certificate=null,Action<string,byte[]> persist=null) {
            this.persist=persist??WriteProtectedFile;
            file=Path.Combine(directory,"private-groups.dat");this.address=address??DirectPositions.RelayAddress;this.port=port==0?DirectPositions.RelayPort:port;this.certificate=certificate??DirectPositions.RelayCertificate;
            hideFile=Path.Combine(directory,"private-squad-hide.dat");commandFile=Path.Combine(directory,"private-squad-command.dat");kickedFile=Path.Combine(directory,"private-squad-kicked.dat");tempKickFile=Path.Combine(directory,"private-squad-tempkick.dat");
            hidePosition=ReadSetting(hideFile,1)=="1";
            namesFile=Path.Combine(directory,"private-squad-names.dat");
            colorFile=Path.Combine(directory,"private-member-color.dat");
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
                if(group.IsOwner) {
                    group.Kicked=ParseKicked(ReadKickedText(kickedFile),group.Id);
                    // A kick without the block list survives a restart until the member is seen online once.
                    foreach(string id in ParseKicked(ReadKickedText(tempKickFile),group.Id))if(!group.Kicked.Contains(id))group.TempKicks[id]=DateTime.MaxValue;
                    RestoreKicks(group);
                }
            }
            var extra=groups.Where(g=>g.AutoConnect).Skip(1).ToArray();
            if(extra.Length!=0) {
                foreach(var group in extra)group.AutoConnect=false;
                try { Save(); }catch(RelayStorageException error) { persistenceError=error.Message; }
            }
            ReadCommandCheckpoint();
            var current=Current;
            if(current!=null)LoadKnownNames(current);
            if(current!=null&&current.AutoConnect&&current.Pending=="")OpenSession(current);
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
        void PersistGroups(RelayMembership excluded,string display=null) {
            string text;int revision;lock(gate) { text="3\n"+Base(display??DisplayName)+"\n"+string.Join("\n",groups.Where(g=>g!=excluded).Select(g=>g.Code+"\t"+g.Owner+"\t"+g.Pending+"\t"+Base(g.Name)+"\t"+g.NameStamp+"\t1\t"+g.MemberToken+"\t"+(g.AutoConnect?"1":"0")));revision=nameRevision; }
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
        string ReadKickedText(string path) {
            try { return File.ReadAllText(path,Encoding.ASCII); }
            catch(FileNotFoundException) { return ""; }
            catch(DirectoryNotFoundException) { return ""; }
            catch(Exception error) { throw new RelayStorageException(error); }
        }
        internal static string[] ParseKicked(string text,string squadId) {
            var ids=new List<string>();
            using(var reader=new StringReader(text??"")) {
                string line;while((line=reader.ReadLine())!=null) {
                    if(line.Length!=97||line[32]!=' '||!line.StartsWith(squadId+" ",StringComparison.OrdinalIgnoreCase))continue;
                    string id=line.Substring(33).ToLowerInvariant();if(!Hex(id,64))continue;
                    ids.Remove(id);ids.Add(id);if(ids.Count>32)ids.RemoveAt(0);
                }
            }
            return ids.ToArray();
        }
        void PersistKicked(string squadId,string[] ids) { PersistKicked(kickedFile,squadId,ids); }
        void PersistKicked(string path,string squadId,string[] ids) {
            string text=ReadKickedText(path);
            var other=text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Where(line=>!line.StartsWith(squadId+" ",StringComparison.OrdinalIgnoreCase));
            string result=string.Join("\n",other.Concat(ids.Select(id=>squadId+" "+id)))+"\n";
            try { persist(path,Encoding.ASCII.GetBytes(result)); }catch(Exception error) { throw new RelayStorageException(error); }
        }
        readonly object tempKickWrite=new object();int tempKickRevision,savedTempKickRevision;
        // Writes the kicks still waiting for an offline member. One already delivered is not kept: after a captain
        // restart it would kick a member who has since rejoined with the code. A failure only loses them across a restart.
        void SaveTempKicks(RelayMembership group) {
            string[] ids;int revision;
            lock(gate) { if(!group.IsOwner)return;revision=++tempKickRevision;ids=group.TempKicks.Where(p=>p.Value==DateTime.MaxValue).Select(p=>p.Key.ToLowerInvariant()).ToArray(); }
            lock(tempKickWrite) {
                if(revision<=savedTempKickRevision)return;
                try { PersistKicked(tempKickFile,group.Id,ids);savedTempKickRevision=revision; }
                catch(RelayStorageException error) { persistenceError=error.Message; }
            }
        }
        // Keep the obeyed kick with the identity so a quick rejoin cannot replay it.
        string IdentityFile(RelayMembership group) { return Path.Combine(Path.GetDirectoryName(file),"private-squad-identity-"+group.Id+".dat"); }
        void RememberIdentity(RelayMembership group,string kick) {
            try { persist(IdentityFile(group),Protect(Encoding.ASCII.GetBytes(group.MemberToken+"\n"+kick),true)); }
            catch(Exception error) { throw new RelayStorageException(error); }
        }
        string RestoreIdentity(RelayMembership group) {
            try {
                string path=IdentityFile(group);if(!File.Exists(path))return null;
                if(new FileInfo(path).Length>4096)throw new InvalidDataException();
                string[] fields=Encoding.ASCII.GetString(Protect(File.ReadAllBytes(path),false)).Split('\n');
                if(fields.Length>2||!Hex(fields[0],64)||fields.Length==2&&!ValidCommandId(fields[1]))throw new InvalidDataException();
                group.MemberToken=fields[0];return fields.Length==2?fields[1]:null;
            }catch(Exception error) { throw new RelayStorageException(error); }
        }
        internal RelayMembership[] Groups { get { lock(gate)return groups.ToArray(); } }
        // Background only. Serialize the pending check and both local membership changes.
        internal bool RunProfileOperation(Func<bool> action) {
            lock(operations) {
                lock(gate)if(disposed)return false;
                return action();
            }
        }
        internal sealed class View {
            internal readonly RelayMembership Member;internal readonly string Id,Name,Pending,Label,Code;internal readonly bool IsOwner;internal readonly DirectPositions Session;
            internal View(RelayMembership group) { Member=group;Id=group.Id;Name=group.Name;Pending=group.Pending;Label=group.Label;Code=group.Code;IsOwner=group.IsOwner;Session=group.Session; }
        }
        internal View[] GroupViews { get { lock(gate)return groups.Select(g=>new View(g)).ToArray(); } }
        internal bool Connected(RelayMembership group) { lock(gate)return group.Session!=null&&group.Session.Error==null; }
        internal DirectPositions[] Sessions { get { lock(gate)return groups.Where(g=>g.Session!=null).Select(g=>g.Session).ToArray(); } }
        // Local housekeeping only: never sends an owner DELETE to the relay.
        // Persist the proposed list before removing anything; keep UI reads nonblocking during I/O.
        internal void Forget(RelayMembership group) {
            lock(operations) {
                lock(gate)if(disposed||!groups.Contains(group)||group.Pending!="")throw new InvalidOperationException();
                PersistGroups(group);
                lock(gate) {
                    groups.Remove(group);group.AutoConnect=false;
                    if(group.Session!=null)group.Session.Dispose();group.Session=null;
                }
                SetCommandCheckpoint(group,null);
                CloseMemberManagement(group);
            }
        }
        // Squads remembered for another server profile survive Create/Join housekeeping.
        internal volatile Func<string,DateTime?> BoundSquadLastUsed;
        void ForgetInactive(RelayMembership keep) {
            var bound=BoundSquadLastUsed;
            var inactive=Groups.Where(g=>g!=keep&&!g.AutoConnect&&g.Pending=="")
                .Select(g=>new { Group=g,LastUsed=bound==null?(DateTime?)null:bound(g.Id) }).ToArray();
            foreach(var old in inactive)if(!old.LastUsed.HasValue)Forget(old.Group);
            if(Groups.Length<16)return;
            foreach(var old in inactive.Where(g=>g.LastUsed.HasValue).OrderBy(g=>g.LastUsed)) {
                Forget(old.Group);
                if(Groups.Length<16)break;
            }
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
                string priorKick=null;
                if(group==null) { priorKick=RestoreIdentity(parsed);ForgetInactive(null); }
                bool added=group==null;string previousKey;bool previousAuto;
                lock(gate) {
                    if(added) { if(groups.Count>=16)throw new RelayGroupLimitException();groups.Add(parsed);group=parsed; }
                    previousKey=group.Key;previousAuto=group.AutoConnect;group.Key=parsed.Key;group.AutoConnect=true;group.RetryCount=0;group.QuickRetries=3;
                }
                try { Save(); }catch { lock(gate) { group.Key=previousKey;group.AutoConnect=previousAuto;if(added)groups.Remove(group); }throw; }
                if(priorKick!=null) {
                    try { SetCommandCheckpoint(group,priorKick); }
                    catch(Exception error) { lock(gate)lastCommands[group.Id]=priorKick;persistenceError=error.Message; }
                }
                if(previousKey!=group.Key)CloseMemberManagement(group);
                if(group.Pending!="")Complete(group);
                else lock(gate) { if(!disposed&&groups.Contains(group))OpenSession(group); }
                return group;
            }
        }
        internal void Connect(RelayMembership group) {
            lock(operations) {
                bool previous;lock(gate) {
                    if(disposed||!groups.Contains(group))throw new InvalidOperationException();
                    var current=Current;if(current!=null&&current!=group)throw new SquadAlreadyJoinedException();
                    previous=group.AutoConnect;group.AutoConnect=true;group.RetryCount=0;group.QuickRetries=3;
                }
                try { Save(); }catch { lock(gate)group.AutoConnect=previous;throw; }if(group.Pending!="") { Complete(group);return; }
                lock(gate) { if(disposed||!groups.Contains(group))return;OpenSession(group); }
            }
        }
        void OpenSession(RelayMembership group) {
            if(group.Session!=null)group.Session.Dispose();
            group.Session=new DirectPositions(false,address,port,group.Key,DisplayName,false,null,true,certificate,group.Id,MemberColorSeed,group.MemberToken,group.Owner,true) { StaleLinkSeconds=6 };
            group.RetryAt=DateTime.MaxValue;group.NextRosterAt=DateTime.MinValue;group.RosterRequested.Clear();group.RetiredPeers.Clear();
            if(group.IsOwner)group.Session.UpdateMarkers(MarkersFor(group.Session,group.MapMarkers));
        }
        internal void Leave(RelayMembership group) {
            lock(operations) {
                bool previous;lock(gate) { if(disposed||!groups.Contains(group))throw new InvalidOperationException();previous=group.AutoConnect;group.AutoConnect=false; }
                try { Save(); }catch { lock(gate)group.AutoConnect=previous;throw; }
                lock(gate) { if(group.Session!=null)group.Session.Dispose();group.Session=null; }
                CloseMemberManagement(group);
            }
        }
        internal void LeaveSquad() { LeaveSquad(Current); }
        internal void LeaveSquad(RelayMembership target) {
            bool notice=false;
            lock(gate) {
                if(disposed||target==null||!groups.Contains(target))return;
                if(target.IsOwner&&target.Pending==""&&target.Session!=null&&target.Session.Ready&&!target.Commands.ContainsKey(DisbandKey)) {
                    target.Commands[DisbandKey]=EncodeSquadDisband(NextRevision(),target.Id);target.Session.UpdateMarkers(MarkersFor(target.Session,target.MapMarkers));notice=true;
                }
            }
            // Members leave on their own when they see the notice; give it a publication cycle or two
            // (one per second) to reach them before the relay drops everyone.
            if(notice)Thread.Sleep(2500);
            lock(operations) {
                lock(gate)if(disposed||!groups.Contains(target))return;
                if(target.IsOwner) { if(target.Pending=="CREATE"||target.Pending=="ROTATE")Complete(target,false);Delete(target); }
                else { string name=DisplayName;Forget(target);AnnounceLeft(target,name); }
            }
        }
        int maintaining;
        void Maintain(object unused) {
            if(Interlocked.Exchange(ref maintaining,1)!=0)return;
            try {
                SaveKnownNames();
                // Only the current squad reconnects. The roster request below runs outside the
                // registry lock: it waits on the network and the UI takes the same lock.
                RelayMembership group;DirectPositions session;bool probe=false;
                if(!Monitor.TryEnter(operations))return;
                try {
                    lock(gate) {
                        group=Current;if(disposed||group==null||!group.AutoConnect||group.Pending!="")return;
                        if(group.Session!=null&&group.Session.Error!=null&&!group.Session.ReconnectBlocked&&group.RetryAt==DateTime.MaxValue) {
                            double seconds;
                            if(group.QuickRetries>0) { group.QuickRetries--;seconds=1; }
                            else seconds=Math.Min(15,Math.Pow(2,Math.Min(group.RetryCount++,4)))+retryRandom.NextDouble();
                            group.RetryAt=DateTime.UtcNow.AddSeconds(seconds);
                        }
                        if(group.Session==null||group.Session.Error!=null&&!group.Session.ReconnectBlocked&&DateTime.UtcNow>=group.RetryAt)OpenSession(group);
                        session=group.Session;
                        if(!session.Ready||session.Error!=null) {
                            // A member whose squad was disbanded (or whose code was changed) would otherwise
                            // retry forever. Ask the relay about the squad itself every few seconds.
                            if(group.IsOwner||session.Error==null||group.RetryCount<2||DateTime.UtcNow<group.NextProbeAt)return;
                            group.NextProbeAt=DateTime.UtcNow.AddSeconds(6);probe=true;
                        }else {
                            group.RetryCount=group.QuickRetries=0;group.Rejections=0;
                            if(DateTime.UtcNow<group.NextRosterAt)return;group.NextRosterAt=DateTime.UtcNow.AddSeconds(5);
                        }
                    }
                }finally { Monitor.Exit(operations); }
                if(probe) {
                    bool gone=false;
                    try { MemberControl(group,"ROSTER",new string('0',64));lock(gate)group.Rejections=0; }
                    catch(RelayRejectedException) { lock(gate)gone=++group.Rejections>=3; }
                    catch { }
                    // One short connection per probe: do not hold a relay slot while disconnected.
                    CloseMemberManagement(group);
                    if(gone)LeaveDisbanded(group,null);
                    return;
                }
                try {
                    var roster=MemberControl(group,"ROSTER",new string('0',64));var disconnect=new List<string>();bool tempChanged=false,reissued=false;
                    lock(gate) {
                        if(disposed||group.Session!=session||group!=Current)return;
                        var now=DateTime.UtcNow;var live=session.Roster();
                        group.RetiredPeers.RemoveWhere(id=>!live.Any(p=>p.Id==id));
                        foreach(var item in roster.Items) {
                            var previous=group.Roster.FirstOrDefault(m=>m.Id==item.Id);
                            if(previous!=null&&previous.PeerId!=null&&previous.PeerId!=item.PeerId)group.RetiredPeers.Add(previous.PeerId);
                            if(!group.IsOwner||!item.Online||!IsKicked(group,item.Id))continue;
                            DateTime due;group.NextKick.TryGetValue(item.Id,out due);
                            if(previous==null||!previous.Online||previous.PeerId!=item.PeerId||due==DateTime.MinValue) {
                                // A blocked member back on a new connection gets a fresh kick: clients skip one they already obeyed.
                                if(group.Kicked.Contains(item.Id,StringComparer.OrdinalIgnoreCase)&&(previous==null||previous.PeerId!=item.PeerId)) {
                                    group.Commands[item.Id]=EncodeSquadKick(NextRevision(),item.Id);reissued=true;
                                }
                                // Give a new transport time to receive a full marker publication.
                                var grace=now.AddSeconds(6);if(due<grace)group.NextKick[item.Id]=grace;continue;
                            }
                            if(now>=due) { group.NextKick[item.Id]=now.AddSeconds(10);disconnect.Add(item.Id); }
                        }
                        // A kick without the block list ends once the member has left (their client re-registers
                        // as "left") or is back on a new connection, so they can rejoin later. Older clients
                        // never re-register; they are shown again (offline) after a minute.
                        foreach(var pair in group.TempKicks.ToArray()) {
                            var item=roster.Items.FirstOrDefault(m=>string.Equals(m.Id,pair.Key,StringComparison.OrdinalIgnoreCase));
                            if(pair.Value==DateTime.MaxValue) {
                                // Kicked while offline: wait until they connect (and receive the kick), or until they left on their own.
                                // Already gone (they obeyed before this roster saw them online): any later connection is a rejoin.
                                if(item!=null&&item.Left) { group.TempKicks[pair.Key]=now.AddSeconds(10);group.TempKickPeers[pair.Key]="";tempChanged=true; }
                                else if(item!=null&&item.Online&&item.PeerId!=null) { group.TempKicks[pair.Key]=now.AddSeconds(60);group.TempKickPeers[pair.Key]=item.PeerId;tempChanged=true; }
                                continue;
                            }
                            string kickedPeer;group.TempKickPeers.TryGetValue(pair.Key,out kickedPeer);
                            bool back=item!=null&&item.Online&&item.PeerId!=null&&kickedPeer!=null&&item.PeerId!=kickedPeer;
                            if(back||now>=pair.Value) {
                                group.TempKicks.Remove(pair.Key);group.TempKickPeers.Remove(pair.Key);group.Commands.Remove(pair.Key);group.NextKick.Remove(pair.Key);tempChanged=true;
                                if(kickedPeer!=null&&live.Any(p=>p.Id==kickedPeer))group.RetiredPeers.Add(kickedPeer);
                            }
                            // Gone: keep publishing the kick a little longer, until the other members' own
                            // roster refresh (every 5 s) has seen the "left" label too.
                            else if(item!=null&&item.Left) {
                                if(pair.Value>now.AddSeconds(10))group.TempKicks[pair.Key]=now.AddSeconds(10);
                                // The kicked connection has closed (the relay takes the "left" label only then).
                                group.TempKickPeers[pair.Key]="";
                            }
                            else if(item==null&&pair.Value>now.AddSeconds(10))group.TempKicks[pair.Key]=now.AddSeconds(10);
                        }
                        group.Roster=roster.Items;
                        if(reissued)session.UpdateMarkers(MarkersFor(session,group.MapMarkers));
                    }
                    if(tempChanged)SaveTempKicks(group);
                    foreach(string id in disconnect)try { DisconnectMember(group,id); }catch { }
                }catch { /* Keep the last roster until the relay is available. */ }
            }finally { Interlocked.Exchange(ref maintaining,0); }
        }
        // The squad no longer exists for this member: forget it and leave a notice for the squad page.
        void LeaveDisbanded(RelayMembership group,DirectPositions session) {
            lock(operations) {
                string label;
                lock(gate) { if(disposed||Current!=group||group.IsOwner||group.Pending!=""||session!=null&&group.Session!=session)return;label=group.Label; }
                Forget(group);DisbandedFrom=label;KickedFrom=null;
            }
        }
        const string LeftLabel="member-left-v1:",DisbandKey="disband";
        // Leaving keeps this member's entry in the relay's saved roster. Re-register it once with a
        // "left" label so every client hides it while it is offline (it shows again if they rejoin).
        void AnnounceLeft(RelayMembership group,string name) {
            string id=group.Id,key=group.Key,token=group.MemberToken,relayAddress=address,pin=certificate;int relayPort=port;
            Task.Run(()=> {
                for(int attempt=0;attempt<5;attempt++) {
                    // The relay refuses a second connection with the same member token until the old one has closed.
                    Thread.Sleep(attempt==0?300:1500);
                    // Back in the same squad already: a late "left" label would hide the new connection.
                    lock(gate)if(disposed||groups.Any(g=>g.Id==id&&string.Equals(g.MemberToken,token,StringComparison.OrdinalIgnoreCase)))return;
                    try { if(SendLeft(relayAddress,relayPort,pin,id,key,token,name))return; }catch { }
                }
            });
        }
        static bool SendLeft(string relayAddress,int relayPort,string pin,string id,string key,string token,string name) {
            using(var client=new System.Net.Sockets.TcpClient()) {
                if(!client.ConnectAsync(relayAddress,relayPort).Wait(5000))return false;client.ReceiveTimeout=client.SendTimeout=5000;
                using(var stream=new System.Net.Security.SslStream(client.GetStream(),false,(sender,cert,chain,errors)=> {
                    if(cert==null)return false;using(var sha=SHA256.Create())return string.Equals(BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-",""),pin,StringComparison.OrdinalIgnoreCase);
                })) {
                    stream.AuthenticateAsClient("minimap-relay",null,System.Security.Authentication.SslProtocols.Tls12,false);
                    byte[] secret=Convert.FromBase64String(key);
                    byte[] hello=Encoding.ASCII.GetBytes("SCUMGROUP4 "+id+" "+DirectPositions.RelayRoom(secret)+" "+token+" "+Convert.ToBase64String(PrivatePositions.Seal(secret,LeftLabel+name))+"\n");
                    stream.Write(hello,0,hello.Length);Array.Clear(secret,0,secret.Length);
                    var reply=new byte[3];int read=0;while(read<3) { int count=stream.Read(reply,read,3-read);if(count==0)return false;read+=count; }
                    return Encoding.ASCII.GetString(reply)=="OK\n";
                }
            }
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
        static HashSet<string> KickedPrefixes(RelayMembership group,SharedMapMarker[] markers) {
            var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(group.IsOwner) { foreach(string id in group.Kicked)prefixes.Add(id.Substring(0,24));foreach(string id in group.TempKicks.Keys)prefixes.Add(id.Substring(0,24).ToLowerInvariant()); }
            var captain=group.Roster.FirstOrDefault(m=>m.IsOwner&&m.PeerId!=null);
            if(captain!=null)foreach(var marker in markers) {
                string prefix,name,seed;bool kick;
                if(marker.OwnerId==captain.PeerId&&TryParseSquadCommand(marker,out prefix,out name,out seed,out kick)&&kick)prefixes.Add(prefix);
            }
            return prefixes;
        }
        static bool Excluded(HashSet<string> prefixes,string id) { return prefixes.Count!=0&&prefixes.Contains(id.Substring(0,24)); }
        internal SquadRosterMember[] SquadMembers() {
            lock(gate) {
                var group=Current;if(group==null)return new SquadRosterMember[0];
                var session=group.Session;bool ready=session!=null&&session.Ready;
                var live=ready?session.Roster():new PrivatePositions.Peer[0];RefreshRosterFor(group,live);
                var kicked=KickedPrefixes(group,ready?session.SnapshotMarkers():new SharedMapMarker[0]);var now=DateTime.UtcNow;
                // A pending edit for an offline member waits for them (its timer restarts below while they are away).
                foreach(string id in group.Profiles.Where(p=>(now-p.Value.Time).TotalSeconds>=120).Select(p=>p.Key).ToArray())group.Profiles.Remove(id);
                var rows=new List<SquadRosterMember>();
                var self=new SquadRosterMember { MemberId=group.MemberToken,IsSelf=true,IsOwner=group.IsOwner,Name=DisplayName,ColorSeed=MemberColorSeed,Online=ready };
                if(!Excluded(kicked,self.MemberId))rows.Add(self);
                foreach(var member in group.Roster) {
                    if(Excluded(kicked,member.Id))continue;
                    if(string.Equals(member.Id,group.MemberToken,StringComparison.OrdinalIgnoreCase)) { self.IsOwner|=member.IsOwner;continue; }
                    // Someone who left or was kicked keeps a relay entry. Coming back replaces the "left" label.
                    // A replaced or kicked connection can linger in live publications for a few seconds.
                    string id=member.PeerId;var peer=id==null||group.RetiredPeers.Contains(id)?null:live.FirstOrDefault(p=>p.Id==id);
                    // A late "left" label can land after a quick rejoin; a live publication still shows them.
                    if(member.Left&&peer==null)continue;
                    bool online=peer!=null||ready&&member.Online;
                    var row=new SquadRosterMember { MemberId=member.Id,PeerKey=id==null?null:group.Id+":"+StableId(group,id),IsOwner=member.IsOwner,
                        Name=MemberName(group,member,peer),ColorSeed=id==null?null:id.Substring(0,8),Online=online };
                    RelayMembership.PendingProfile pending;if(group.Profiles.TryGetValue(member.Id,out pending)) {
                        if(peer==null)pending.Time=now;
                        if(peer!=null&&member.Online&&(pending.Name==null||pending.Name==peer.Name)&&(pending.Seed==null||string.Equals(pending.Seed,row.ColorSeed,StringComparison.OrdinalIgnoreCase)))group.Profiles.Remove(member.Id);
                        else { row.Pending=true;row.Name=pending.Name??row.Name;row.ColorSeed=pending.Seed??row.ColorSeed; }
                    }
                    rows.Add(row);
                }
                // A publication can arrive before the relay supplies its durable member token.
                foreach(var peer in live.Where(p=>p.Id!=null&&!group.RetiredPeers.Contains(p.Id)&&!group.Roster.Any(m=>m.PeerId==p.Id)))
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
        internal static SharedMapMarker EncodeSquadKick(ulong revision,string targetMemberId) {
            var marker=EncodeSquadCommand(revision,targetMemberId,null,null);marker.Name=targetMemberId.Substring(0,24).ToLowerInvariant()+" kick ";return marker;
        }
        // A disband notice names the squad (first 24 hex of its id) instead of a member. Clients before
        // 2.8.4 reject the unknown verb, so they simply ignore it.
        internal static SharedMapMarker EncodeSquadDisband(ulong revision,string squadId) {
            if(!Hex(squadId,32))throw new ArgumentException();
            var marker=EncodeSquadCommand(revision,new string('0',64),null,null);marker.Name=squadId.Substring(0,24).ToLowerInvariant()+" disband ";return marker;
        }
        internal static bool TryParseSquadCommand(SharedMapMarker marker,out string targetPrefix,out string name,out string colorSeed,out bool kick) {
            string verb;bool valid=TryParseSquadCommand(marker,out targetPrefix,out name,out colorSeed,out verb)&&verb!="disband";
            if(!valid)targetPrefix=name=colorSeed=null;kick=valid&&verb=="kick";return valid;
        }
        internal static bool TryParseSquadCommand(SharedMapMarker marker,out string targetPrefix,out string name,out string colorSeed,out string verb) {
            targetPrefix=name=colorSeed=verb=null;
            if(!IsCommandMarker(marker)||!ValidCommandId(marker.Id)||marker.X!=0||marker.Y!=0||marker.Death||marker.Name==null||marker.Name.Length>96)return false;
            string[] parts=marker.Name.Split(new[]{' '},3,StringSplitOptions.None);
            if(parts.Length!=3||!Hex(parts[0],24)||parts[0]!=parts[0].ToLowerInvariant())return false;
            if((parts[1]=="kick"||parts[1]=="disband")&&parts[2]=="") { targetPrefix=parts[0];verb=parts[1];return true; }
            if(parts[1]!="-"&&!Hex(parts[1],8))return false;
            string value=parts[2];if(value.Length>32||value.Any(char.IsControl)||value.Length!=0&&string.IsNullOrWhiteSpace(value))return false;
            targetPrefix=parts[0];name=value.Length==0?null:value;colorSeed=parts[1]=="-"?null:parts[1].ToLowerInvariant();verb="profile";return true;
        }
        ulong NextRevision() { return commandRevision=Math.Max(checked(commandRevision+1),(ulong)DateTime.UtcNow.Ticks); }
        void RestoreKicks(RelayMembership group) {
            foreach(string id in group.Kicked.Concat(group.TempKicks.Keys))if(!group.Commands.ContainsKey(id))group.Commands[id]=EncodeSquadKick(NextRevision(),id);
        }
        internal void SetMemberProfile(string memberId,string name,string colorSeed) {
            lock(operations) {
                lock(gate) {
                    var group=Current;if(disposed||group==null)throw new InvalidOperationException();
                    if(!Hex(memberId,64))throw new ArgumentException();
                    bool self=string.Equals(memberId,group.MemberToken,StringComparison.OrdinalIgnoreCase);
                    if(!self&&!group.IsOwner)throw new InvalidOperationException();
                    if(name!=null) { ValidateName(name);name=name.Trim(); }
                    if(colorSeed!=null) { if(!Hex(colorSeed,8))throw new ArgumentException();colorSeed=colorSeed.ToLowerInvariant(); }
                    if(!self&&!group.Roster.Any(m=>string.Equals(m.Id,memberId,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException();
                    if(name==null&&colorSeed==null)return;
                    if(!self) {
                        if(IsKicked(group,memberId))throw new InvalidOperationException();
                        RelayMembership.PendingProfile previous;var now=DateTime.UtcNow;
                        if(group.Profiles.TryGetValue(memberId,out previous)&&(now-previous.Time).TotalSeconds<120) { name=name??previous.Name;colorSeed=colorSeed??previous.Seed; }
                        group.Commands[memberId]=EncodeSquadCommand(NextRevision(),memberId,name,colorSeed);
                        group.Profiles[memberId]=new RelayMembership.PendingProfile { Name=name,Seed=colorSeed,Time=now };return;
                    }
                }
                SetProfile(name,colorSeed);
            }
        }
        // block=true adds the member to the squad's block list: their client is told to leave every time it
        // rejoins with the code. block=false only removes them now; they can rejoin with the code later.
        internal void KickMember(string memberId,bool block=true) {
            lock(operations) {
                RelayMembership group;string[] next=null;string peerId;
                lock(gate) {
                    group=Current;if(disposed||group==null||!group.IsOwner||group.Pending!="")throw new InvalidOperationException();
                    if(!Hex(memberId,64))throw new ArgumentException();memberId=memberId.ToLowerInvariant();
                    if(string.Equals(memberId,group.MemberToken,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
                    var member=group.Roster.FirstOrDefault(m=>string.Equals(m.Id,memberId,StringComparison.OrdinalIgnoreCase));
                    if(member==null)throw new ArgumentException();if(group.Kicked.Contains(memberId)||!block&&group.TempKicks.ContainsKey(memberId))return;
                    peerId=member.Online?member.PeerId:null;if(block)next=group.Kicked.Skip(Math.Max(0,group.Kicked.Length-31)).Concat(new[]{memberId}).ToArray();
                }
                if(block)PersistKicked(group.Id,next);
                lock(gate) {
                    if(block) {
                        foreach(string old in group.Kicked.Except(next)) { group.Commands.Remove(old);group.NextKick.Remove(old); }
                        group.Kicked=next;group.TempKicks.Remove(memberId);group.TempKickPeers.Remove(memberId);
                    }else {
                        // Offline: the kick waits for their next connection instead of expiring unseen.
                        group.TempKicks[memberId]=peerId==null?DateTime.MaxValue:DateTime.UtcNow.AddSeconds(60);
                        if(peerId!=null)group.TempKickPeers[memberId]=peerId;
                    }
                    group.Profiles.Remove(memberId);group.Commands[memberId]=EncodeSquadKick(NextRevision(),memberId);
                    group.NextKick[memberId]=DateTime.MaxValue;
                    if(group.Session!=null)group.Session.UpdateMarkers(MarkersFor(group.Session,group.MapMarkers));
                }
                SaveTempKicks(group);if(peerId==null)return;
                Task.Delay(3000).ContinueWith(task=> {
                    try {
                        lock(gate)if(disposed||Current!=group||!IsKicked(group,memberId))return;
                        var roster=MemberControl(group,"ROSTER",new string('0',64));
                        if(roster.Items.Any(m=>m.Online&&m.Id==memberId&&m.PeerId==peerId))DisconnectMember(group,memberId);
                    }catch { }finally {
                        lock(gate)if(IsKicked(group,memberId))group.NextKick[memberId]=DateTime.UtcNow.AddSeconds(10);
                    }
                },TaskScheduler.Default);
            }
        }
        internal sealed class KickedMember { internal string MemberId,Name;internal bool Blocked; }
        // The captain's block list plus kicks still waiting for an offline member, newest first.
        internal KickedMember[] KickedMembers() {
            lock(gate) {
                var group=Current;if(group==null||!group.IsOwner)return new KickedMember[0];
                var ids=group.Kicked.Reverse().Select(id=>new { Id=id,Blocked=true })
                    .Concat(group.TempKicks.Where(p=>p.Value==DateTime.MaxValue).Select(p=>new { Id=p.Key.ToLowerInvariant(),Blocked=false }));
                return ids.Select(entry=> {
                    var member=group.Roster.FirstOrDefault(m=>string.Equals(m.Id,entry.Id,StringComparison.OrdinalIgnoreCase));
                    RelayMembership.KnownName known;
                    string name=group.KnownNames.TryGetValue(entry.Id,out known)&&(member==null||known.Relay==member.Name)?known.Name:member!=null?member.Name:null;
                    return new KickedMember { MemberId=entry.Id,Name=string.IsNullOrEmpty(name)?"#"+entry.Id.Substring(0,6):name,Blocked=entry.Blocked };
                }).ToArray();
            }
        }
        // Removes a member from the block list (or cancels a kick still waiting for them); they can rejoin with the code.
        internal void UnblockMember(string memberId) {
            if(!Hex(memberId,64))throw new ArgumentException();memberId=memberId.ToLowerInvariant();
            lock(operations) {
                RelayMembership group;string[] next;bool blocked;
                lock(gate) {
                    group=Current;if(disposed||group==null||!group.IsOwner||group.Pending!="")throw new InvalidOperationException();
                    blocked=group.Kicked.Contains(memberId,StringComparer.OrdinalIgnoreCase);
                    next=group.Kicked.Where(id=>!string.Equals(id,memberId,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(!blocked&&!group.TempKicks.ContainsKey(memberId))return;
                }
                if(blocked)PersistKicked(group.Id,next);
                lock(gate) {
                    group.Kicked=next;group.TempKicks.Remove(memberId);group.TempKickPeers.Remove(memberId);
                    group.Commands.Remove(memberId);group.NextKick.Remove(memberId);
                    if(group.Session!=null)group.Session.UpdateMarkers(MarkersFor(group.Session,group.MapMarkers));
                }
                SaveTempKicks(group);
            }
        }
        static bool IsKicked(RelayMembership group,string memberId) { return group.Kicked.Contains(memberId,StringComparer.OrdinalIgnoreCase)||group.TempKicks.ContainsKey(memberId); }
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
                string target=group.MemberToken.Substring(0,24).ToLowerInvariant(),squad=group.Id.Substring(0,24),start,best,name=null,color=null,kick=null;bool disbanded=false;
                // Command revisions come from the captain's clock, so a checkpoint only applies to its own squad.
                lock(gate) { if(!lastCommands.TryGetValue(group.Id,out start))start="";best=start; }
                foreach(var marker in session.SnapshotMarkers()) {
                    string prefix,value,seed,verb;
                    if(marker.OwnerId!=captainId||!TryParseSquadCommand(marker,out prefix,out value,out seed,out verb))continue;
                    if(verb=="disband") { if(prefix==squad) { disbanded=true;break; }continue; }
                    if(prefix!=target)continue;
                    // A kick this client already obeyed can still be published for a few seconds after it rejoins.
                    if(verb=="kick") { if(string.CompareOrdinal(marker.Id,start)>0)kick=marker.Id;continue; }
                    if(string.CompareOrdinal(marker.Id,best)>0) { best=marker.Id;name=value;color=seed; }
                }
                bool kicked=kick!=null;if(kicked) { best=kick;name=color=null; }
                if(!kicked&&!disbanded&&best==start)return;
                lock(operations) {
                    lock(gate)if(disposed||Current!=group||group.Session!=session||group.IsOwner||!group.Roster.Any(m=>m.IsOwner&&m.PeerId==captainId))return;
                    if(disbanded) { LeaveDisbanded(group,session);return; }
                    if(kicked) {
                        string label=group.Label;RememberIdentity(group,kick);
                        LeaveSquad(group);KickedFrom=label;DisbandedFrom=null;return;
                    }
                    SetProfile(name,color);
                    SetCommandCheckpoint(group,best);
                }
            }catch(Exception error) { lock(gate) { persistenceError=error.Message;nextCommandAttempt=DateTime.UtcNow.AddSeconds(2); } }
            finally { lock(gate)commandWorker=false; }
        }
        internal SharedMapMarker[] MarkersFor(DirectPositions session,SharedMapMarker[] markers) {
            lock(gate) {
                var group=Current;IEnumerable<SharedMapMarker> result=markers??new SharedMapMarker[0];
                if(session!=null&&group!=null&&group.Session==session) {
                    if(group.IsOwner) {
                        group.MapMarkers=markers??new SharedMapMarker[0];RestoreKicks(group);
                        result=group.Commands.OrderByDescending(pair=>pair.Key==DisbandKey).ThenByDescending(pair=>IsKicked(group,pair.Key)).ThenByDescending(pair=>pair.Value.Id,StringComparer.Ordinal).Select(pair=>pair.Value.Copy()).Concat(result);
                    }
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
        void Complete(RelayMembership group,bool reconnect=true) {
            // A retry must durably journal its key and owner capability as well,
            // even if an earlier local save failed before any network request.
            lock(gate) { if(disposed||!groups.Contains(group)||!group.IsOwner||group.Pending=="")throw new InvalidOperationException(); }Save();
            string action=group.Pending;
            Manage(action,group.Id,DirectPositions.RelayRoom(Convert.FromBase64String(group.Key)),group.Owner);
            if(action=="DELETE") {
                int index;lock(gate) { index=groups.IndexOf(group);groups.Remove(group); }
                try { Save(); }catch { lock(gate)if(index>=0)groups.Insert(index,group);throw; }
                SetCommandCheckpoint(group,null);return;
            }
            lock(gate) { if(disposed||!groups.Contains(group))return;group.Pending=""; }
            try { Save(); }catch { lock(gate)group.Pending=action;throw; }
            if(reconnect) {
                lock(gate)if(disposed||!groups.Contains(group))return;
                Connect(group);
            }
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
            internal string Id,Name,PeerId;internal bool IsOwner,Online=true,Left;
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
                    MemberLink link;bool fresh=false;
                    if(!memberLinks.TryGetValue(group.Id,out link)) {
                        link=new MemberLink();fresh=true;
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
                    string response;
                    try { response=ReadLine(stream); }
                    catch(Exception error) {
                        var socket=error.InnerException as System.Net.Sockets.SocketException;
                        if(fresh&&(error is EndOfStreamException||socket!=null&&socket.SocketErrorCode==System.Net.Sockets.SocketError.ConnectionReset))throw new RelayRejectedException();
                        throw;
                    }
                    if(action!="LIST"&&action!="ROSTER") { if(response!="OK")throw new IOException();return null; }
                    if(response!="OK")throw new IOException();var members=new List<Member>();
                    while(true) {
                        string row=ReadLine(stream);if(row=="END")break;if(members.Count>=(action=="ROSTER"?64:9))throw new InvalidDataException();var parts=row.Split(' ');
                        bool roster=action=="ROSTER";if(parts.Length!=(roster?4:3)||roster&&parts[2]!="0"&&parts[2]!="1"||!Hex(parts[0],64)||(parts[1]!="0"&&parts[1]!="1"))throw new InvalidDataException();
                        string label=Localization.Get("GroupOlderClient")+" · "+parts[0].Substring(0,8);
                        string encrypted=parts[roster?3:2],peerId=null;bool left=false;
                        if(encrypted!="-")try {
                            string decoded=PrivatePositions.Open(Convert.FromBase64String(group.Key),Convert.FromBase64String(encrypted));
                            if(decoded.StartsWith("member-name-v2:",StringComparison.Ordinal)) { peerId=decoded.Substring(15,32);if(!Hex(peerId,32)||decoded[47]!=':')throw new InvalidDataException();decoded=decoded.Substring(48); }
                            else if(decoded.StartsWith("member-name-v1:",StringComparison.Ordinal))decoded=decoded.Substring(15);
                            else if(decoded.StartsWith(LeftLabel,StringComparison.Ordinal)) { decoded=decoded.Substring(LeftLabel.Length);left=true; }
                            else throw new InvalidDataException();
                            ValidateName(decoded);label=decoded;
                        }catch { label=Localization.Get("PrivateGroupSurvivor")+" · "+parts[0].Substring(0,8);peerId=null;left=false; }
                        members.Add(new Member { Id=parts[0],Name=label,PeerId=peerId,IsOwner=parts[1]=="1",Online=!roster||parts[2]=="1",Left=left });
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
                if(peer.Id==null||group.RetiredPeers.Contains(peer.Id)||group.Roster.Any(m=>m.PeerId==peer.Id))continue;
                if(group.RosterRequested.Count>=64)group.RosterRequested.Clear();
                if(group.RosterRequested.Add(peer.Id))group.NextRosterAt=DateTime.MinValue;
            }
        }
        internal PrivatePositions.Peer[] Roster(bool positionsOnly=false) {
            lock(gate)return groups.Where(g=>g.Session!=null).SelectMany(g=> {
                var kicked=KickedPrefixes(g,g.Session.SnapshotMarkers());
                var live=(positionsOnly?g.Session.Snapshot():g.Session.Roster()).Where(p=>!g.RetiredPeers.Contains(p.Id)&&!g.Roster.Any(m=>m.PeerId==p.Id&&(!m.Online||Excluded(kicked,m.Id)))).ToArray();
                RefreshRosterFor(g,live);
                var offline=positionsOnly?new PrivatePositions.Peer[0]:g.Roster.Where(m=>m.Id!=g.MemberToken&&!Excluded(kicked,m.Id)&&m.PeerId!=null&&!m.Left&&!live.Any(p=>p.Id==m.PeerId)).Select(m=>new PrivatePositions.Peer { Id=m.PeerId,Name=MemberName(g,m,null),Updated=DateTime.MinValue,Online=m.Online&&g.Session.Ready }).ToArray();
                return live.Concat(offline).Select(p=>new PrivatePositions.Peer { Id=g.Id+":"+StableId(g,p.Id),Name=p.Name,Position=p.Position,Updated=p.Updated,Online=p.Online });
            }).ToArray();
        }
        static string StableId(RelayMembership group,string peer) { var member=group.Roster.FirstOrDefault(m=>m.PeerId==peer);return member==null?peer:peer.Substring(0,8)+member.Id.Substring(8,24); }
        internal SharedMapMarker[] Markers() {
            lock(gate)return groups.Where(g=>g.Session!=null).SelectMany(g=> {
                var markers=g.Session.SnapshotMarkers();var kicked=KickedPrefixes(g,markers);
                return markers.Where(m=>!RelayMembership.IsNameMarker(m)&&!IsCommandMarker(m)&&!g.RetiredPeers.Contains(m.OwnerId)&&!g.Roster.Any(member=>member.PeerId==m.OwnerId&&(!member.Online||Excluded(kicked,member.Id)))).Select(m=>new SharedMapMarker { Id=m.Id,Name=m.Name,Owner=m.Owner,OwnerId=g.Id+":"+StableId(g,m.OwnerId),X=m.X,Y=m.Y,Death=m.Death });
            }).ToArray();
        }
        public void Dispose() { lock(gate) { disposed=true;maintenance.Dispose();foreach(var group in groups)if(group.Session!=null) { group.Session.Dispose();group.Session=null; }foreach(var link in memberLinks.Values)link.Dispose();memberLinks.Clear(); } }
    }
}
