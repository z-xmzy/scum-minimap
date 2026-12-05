using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ScumMiniMap;

namespace ScumMiniMap { internal static class Localization { internal static string Get(string key) { return "Survivor"; } } }
class SquadCommandTests {
    static void Check(bool value,string message) { if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message); }
    static void Invalid(SharedMapMarker marker,string message) {
        string target,name,color;bool kick;Check(!RelayGroupStore.TryParseSquadCommand(marker,out target,out name,out color,out kick)&&target==null&&name==null&&color==null&&!kick,message);
    }
    static void BadEncode(string token,string name,string color,string message) {
        try { RelayGroupStore.EncodeSquadCommand(1,token,name,color); }catch(ArgumentException) { Check(true,message);return; }throw new Exception(message);
    }
    static void Commands() {
        string token=string.Concat(Enumerable.Repeat("ABCDEF01",8)),prefix=token.Substring(0,24).ToLowerInvariant();
        var marker=RelayGroupStore.EncodeSquadCommand(0x1234UL,token,"North gate scout","12AB45EF");
        Check(marker.Id.Length==64&&marker.Id.All(Uri.IsHexDigit)&&marker.Id==marker.Id.ToUpperInvariant()&&marker.Id.StartsWith("4D4D42520000000000001234")&&marker.Id.EndsWith("00000000"),"Command ID contains the prefix, fixed-width revision, random hex and trailer");
        Check(marker.Name==prefix+" 12ab45ef North gate scout"&&marker.X==0&&marker.Y==0&&!marker.Death&&SharedMapMarker.Valid(marker),"Encoded command fits the marker wire format");
        string target,name,color;bool kick;
        Check(RelayGroupStore.IsCommandMarker(marker)&&RelayGroupStore.TryParseSquadCommand(marker,out target,out name,out color,out kick)&&!kick&&target==prefix&&name=="North gate scout"&&color=="12ab45ef","Name with spaces and colour round-trip");
        var next=RelayGroupStore.EncodeSquadCommand(0x1235UL,token,null,"00000000");
        Check(string.CompareOrdinal(next.Id,marker.Id)>0&&next.Name==prefix+" 00000000 "&&RelayGroupStore.TryParseSquadCommand(next,out target,out name,out color,out kick)&&!kick&&name==null&&color=="00000000","A newer colour-only command preserves the empty name field");
        next=RelayGroupStore.EncodeSquadCommand(0,token,new string('n',32),null);
        Check(RelayGroupStore.TryParseSquadCommand(next,out target,out name,out color,out kick)&&!kick&&name.Length==32&&color==null,"A 32-character name and keep-colour sentinel round-trip");
        var removal=RelayGroupStore.EncodeSquadKick(0x1236UL,token);
        Check(SharedMapMarker.Valid(removal)&&removal.Name==prefix+" kick "&&RelayGroupStore.TryParseSquadCommand(removal,out target,out name,out color,out kick)&&kick&&target==prefix&&name==null&&color==null,"Kick round-trips with a literal kick and an empty final field");
        string field=removal.Name.Split(' ')[1];Check(!(field=="-"||field.Length==8&&field.All(Uri.IsHexDigit)),"The legacy colour-field rule rejects a kick");
        foreach(string id in new[]{null,token.Substring(1),new string('z',64)}) {
            bool rejected=false;try { RelayGroupStore.EncodeSquadKick(1,id); }catch(ArgumentException) { rejected=true; }Check(rejected,"Kick encoder rejects an invalid member token");
        }
        Check(!RelayGroupStore.IsCommandMarker(null)&&!RelayGroupStore.IsCommandMarker(new SharedMapMarker { Id="4D4D4252" }),"Command classification requires a marker and a 64-character ID");
        var bad=marker.Copy();bad.Id="4752504E"+marker.Id.Substring(8);
        Check(!RelayGroupStore.IsCommandMarker(bad),"Squad name markers are distinct from commands");Invalid(bad,"Wrong command prefix rejected");
        bad=marker.Copy();bad.Id=marker.Id.Substring(0,24)+"Z"+marker.Id.Substring(25);
        Check(RelayGroupStore.IsCommandMarker(bad),"Reserved prefix is classified even when the command is malformed");Invalid(bad,"Nonhex command ID rejected");
        bad=marker.Copy();bad.Id=marker.Id.Substring(0,63)+"1";Invalid(bad,"Incorrect ID trailer rejected");
        foreach(string payload in new[]{new string('g',24)+" - Alice",prefix+" 12zz45ef Alice",prefix+" 123 Alice",prefix+" - "+new string('a',33),prefix+" - Bad\tname",prefix+" - Bad\nname",prefix+" -",prefix+"  Alice",prefix+" kick",prefix+" kick Alice",prefix+" KICK "}) {
            bad=marker.Copy();bad.Name=payload;Invalid(bad,"Malformed command payload rejected");
        }
        bad=marker.Copy();bad.Death=true;Invalid(bad,"Death marker rejected");
        bad=marker.Copy();bad.X=.5;Invalid(bad,"Nonzero command coordinates rejected");
        BadEncode(token.Substring(1),"Alice",null,"Encoder rejects a shortened member token");
        BadEncode(token,"A\nB",null,"Encoder rejects control characters");
        BadEncode(token,new string('x',33),null,"Encoder rejects an overlong name");
        BadEncode(token,"Alice","1234567z","Encoder rejects invalid colour hex");
    }
    static void Settings(string folder) {
        string path=Path.Combine(folder,"private-squad-hide.dat");
        using(var store=new RelayGroupStore(folder,"127.0.0.1",9)) {
            Check(store.Current==null&&store.Sessions.Length==0&&store.SquadMembers().Length==0&&!store.HidePosition,"Empty offline store defaults to visible");
            store.LeaveSquad();store.ApplySquadCommands();store.SetHidePosition(true);
            Check(store.HidePosition&&File.ReadAllText(path)=="1"&&new FileInfo(path).Length==1,"Hide setting is a single plain-text byte");
        }
        using(var store=new RelayGroupStore(folder,"127.0.0.1",9)) {
            Check(store.HidePosition,"Hidden setting survives reopening the folder");store.SetHidePosition(false);
            Check(!store.HidePosition&&File.ReadAllText(path)=="0","Visible setting is persisted as zero");
        }
        using(var store=new RelayGroupStore(folder,"127.0.0.1",9))Check(!store.HidePosition,"Visible setting survives reopening the folder");
        foreach(string invalid in new[]{"","x","11","1\n"}) {
            File.WriteAllText(path,invalid);using(var store=new RelayGroupStore(folder,"127.0.0.1",9))Check(!store.HidePosition,"Garbled hide setting defaults to visible");
        }
        bool called=false;
        using(var store=new RelayGroupStore(folder,"127.0.0.1",9,null,(file,data)=> {
            called=file==path&&data.Length==1&&data[0]==(byte)'1';throw new IOException("Injected write failure");
        })) {
            bool wrapped=false;try { store.SetHidePosition(true); }catch(RelayStorageException error) { wrapped=error.InnerException is IOException; }
            Check(called&&wrapped&&!store.HidePosition,"Failed hide write uses the injected writer, wraps the error and preserves the setting");
        }
    }
    static void KickedList(string folder) {
        string squad=Guid.NewGuid().ToString("N"),other=Guid.NewGuid().ToString("N"),token=new string('b',64),otherMember=new string('c',64);
        string code="MM1-"+squad+"-"+PrivatePositions.NewKey().TrimEnd('=').Replace('+','-').Replace('/','_');
        string fixture="3\n"+Convert.ToBase64String(Encoding.UTF8.GetBytes("Captain"))+"\n"+code+"\t"+new string('d',64)+"\t\t\t\t1\t"+new string('a',64)+"\t0";
        var protect=typeof(RelayGroupStore).GetMethod("Protect",BindingFlags.NonPublic|BindingFlags.Static);
        File.WriteAllBytes(Path.Combine(folder,"private-groups.dat"),(byte[])protect.Invoke(null,new object[]{Encoding.UTF8.GetBytes(fixture),true}));
        string path=Path.Combine(folder,"private-squad-kicked.dat");
        var previous=Enumerable.Range(0,32).Select(i=>i.ToString("x8")+new string('0',56)).ToArray();
        File.WriteAllLines(path,new[]{other+" "+otherMember}.Concat(previous.Select(id=>squad+" "+id)).ToArray());
        bool fail=true;
        using(var store=new RelayGroupStore(folder,"127.0.0.1",65534,null,(file,data)=> {
            if(file!=path)throw new Exception("Unexpected persistence path");if(fail)throw new IOException("Injected kick failure");File.WriteAllBytes(file,data);
        })) {
            var group=store.Groups.Single();
            // Activate the fixture without starting maintenance or opening a transport.
            var timer=(System.Threading.Timer)typeof(RelayGroupStore).GetField("maintenance",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(store);
            timer.Change(System.Threading.Timeout.Infinite,System.Threading.Timeout.Infinite);
            group.AutoConnect=true;group.Roster=new[]{new RelayGroupStore.Member { Id=token,Name="Scout" }};
            bool wrapped=false;try { store.KickMember(token); }catch(RelayStorageException error) { wrapped=error.InnerException is IOException; }
            Check(wrapped&&!group.Commands.ContainsKey(token)&&group.Kicked.SequenceEqual(previous),"Failed kick persistence preserves the previous commands and list");
            fail=false;store.KickMember(token);
            Check(!group.Commands.ContainsKey(previous[0])&&group.Commands.ContainsKey(token)&&store.SquadMembers().All(m=>m.MemberId!=token),"Kick replaces the oldest entry and hides the target immediately");
        }
        string text=File.ReadAllText(path);
        Check(RelayGroupStore.ParseKicked(text,squad).SequenceEqual(previous.Skip(1).Concat(new[]{token}))&&RelayGroupStore.ParseKicked(text,other).SequenceEqual(new[]{otherMember}),"The plain-text rewrite retains 32 members per squad and preserves other squads");
        using(var store=new RelayGroupStore(folder,"127.0.0.1",65534)) {
            var group=store.Groups.Single();string target,name,color;bool kick;
            Check(group.Commands.Count==32&&!group.Commands.ContainsKey(otherMember)&&RelayGroupStore.TryParseSquadCommand(group.Commands[token],out target,out name,out color,out kick)&&kick&&target==token.Substring(0,24),"Reopening the store restores only this captain's kick commands");
        }
    }
    static int Main(string[] args) {
        try {
            Commands();
            string parent=Path.GetFullPath(args.Length>0?args[0]:Directory.Exists(@"D:\codex")?@"D:\codex":Path.GetTempPath());
            string folder=Path.GetFullPath(Path.Combine(parent,"MiniMap-squad-"+Guid.NewGuid().ToString("N")));
            if(!folder.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Unsafe test path");
            Directory.CreateDirectory(folder);try { Settings(folder);KickedList(folder); }finally { Directory.Delete(folder,true); }
            return 0;
        }catch(Exception error) { Console.Error.WriteLine(error);return 1; }
    }
}
