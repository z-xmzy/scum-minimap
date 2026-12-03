using System;
using System.IO;
using System.Linq;
using ScumMiniMap;

namespace ScumMiniMap { internal static class Localization { internal static string Get(string key) { return "Survivor"; } } }
class SquadCommandTests {
    static void Check(bool value,string message) { if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message); }
    static void Invalid(SharedMapMarker marker,string message) {
        string target,name,color;Check(!RelayGroupStore.TryParseSquadCommand(marker,out target,out name,out color)&&target==null&&name==null&&color==null,message);
    }
    static void BadEncode(string token,string name,string color,string message) {
        try { RelayGroupStore.EncodeSquadCommand(1,token,name,color); }catch(ArgumentException) { Check(true,message);return; }throw new Exception(message);
    }
    static void Commands() {
        string token=string.Concat(Enumerable.Repeat("ABCDEF01",8)),prefix=token.Substring(0,24).ToLowerInvariant();
        var marker=RelayGroupStore.EncodeSquadCommand(0x1234UL,token,"North gate scout","12AB45EF");
        Check(marker.Id.Length==64&&marker.Id.All(Uri.IsHexDigit)&&marker.Id==marker.Id.ToUpperInvariant()&&marker.Id.StartsWith("4D4D42520000000000001234")&&marker.Id.EndsWith("00000000"),"Command ID contains the prefix, fixed-width revision, random hex and trailer");
        Check(marker.Name==prefix+" 12ab45ef North gate scout"&&marker.X==0&&marker.Y==0&&!marker.Death&&SharedMapMarker.Valid(marker),"Encoded command fits the marker wire format");
        string target,name,color;
        Check(RelayGroupStore.IsCommandMarker(marker)&&RelayGroupStore.TryParseSquadCommand(marker,out target,out name,out color)&&target==prefix&&name=="North gate scout"&&color=="12ab45ef","Name with spaces and colour round-trip");
        var next=RelayGroupStore.EncodeSquadCommand(0x1235UL,token,null,"00000000");
        Check(string.CompareOrdinal(next.Id,marker.Id)>0&&next.Name==prefix+" 00000000 "&&RelayGroupStore.TryParseSquadCommand(next,out target,out name,out color)&&name==null&&color=="00000000","A newer colour-only command preserves the empty name field");
        next=RelayGroupStore.EncodeSquadCommand(0,token,new string('n',32),null);
        Check(RelayGroupStore.TryParseSquadCommand(next,out target,out name,out color)&&name.Length==32&&color==null,"A 32-character name and keep-colour sentinel round-trip");
        Check(!RelayGroupStore.IsCommandMarker(null)&&!RelayGroupStore.IsCommandMarker(new SharedMapMarker { Id="4D4D4252" }),"Command classification requires a marker and a 64-character ID");
        var bad=marker.Copy();bad.Id="4752504E"+marker.Id.Substring(8);
        Check(!RelayGroupStore.IsCommandMarker(bad),"Squad name markers are distinct from commands");Invalid(bad,"Wrong command prefix rejected");
        bad=marker.Copy();bad.Id=marker.Id.Substring(0,24)+"Z"+marker.Id.Substring(25);
        Check(RelayGroupStore.IsCommandMarker(bad),"Reserved prefix is classified even when the command is malformed");Invalid(bad,"Nonhex command ID rejected");
        bad=marker.Copy();bad.Id=marker.Id.Substring(0,63)+"1";Invalid(bad,"Incorrect ID trailer rejected");
        foreach(string payload in new[]{new string('g',24)+" - Alice",prefix+" 12zz45ef Alice",prefix+" 123 Alice",prefix+" - "+new string('a',33),prefix+" - Bad\tname",prefix+" - Bad\nname",prefix+" -",prefix+"  Alice"}) {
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
    static int Main(string[] args) {
        try {
            Commands();
            string parent=Path.GetFullPath(args.Length>0?args[0]:Directory.Exists(@"D:\codex")?@"D:\codex":Path.GetTempPath());
            string folder=Path.GetFullPath(Path.Combine(parent,"MiniMap-squad-"+Guid.NewGuid().ToString("N")));
            if(!folder.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Unsafe test path");
            Directory.CreateDirectory(folder);try { Settings(folder); }finally { Directory.Delete(folder,true); }
            return 0;
        }catch(Exception error) { Console.Error.WriteLine(error);return 1; }
    }
}
