using System;
using System.IO;
using System.Linq;
using System.Threading;
using ScumMiniMap;
class SquadStateTests {
    static void Check(bool value,string name) { if(!value)throw new Exception(name);Console.WriteLine("PASS: "+name); }
    static void Await(Func<bool> condition) { for(int i=0;i<100;i++) { if(condition())return;Thread.Sleep(100); }throw new Exception("Encrypted exchange timed out"); }
    static SharedMapMarker Death(string owner,int id,DateTime? stamp) {
        string name="Death marker";
        if(stamp.HasValue)name+=" "+stamp.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",System.Globalization.CultureInfo.InvariantCulture);
        return new SharedMapMarker { OwnerId=owner,Id=id.ToString("X64"),Name=name,Death=true,X=.1+id*.01,Y=.5 };
    }
    static void TestDeathMarkers() {
        DateTime start=new DateTime(2026,2,3,12,0,0,DateTimeKind.Utc),now=start;
        var receiver=new SquadState(()=>now);
        var dated=Death("A",1,start.AddMinutes(-9));
        var legacy=Death("A",2,null);
        var future=Death("A",3,start.AddHours(1));
        var batch=new[]{dated,legacy,future};
        Check(receiver.Receive(batch).Length==3,"Nine-minute death, legacy death and skewed clock death are visible");
        now=start.AddMinutes(2);
        Check(receiver.Receive(batch).Select(m=>m.Id).SequenceEqual(new[]{legacy.Id,future.Id}),"Eleven-minute death expires by sender time");
        now=start.AddMinutes(9);
        Check(receiver.Receive(batch).Length==2,"Legacy and future timestamps use first sighting across heartbeats");
        now=start.AddMinutes(10).AddSeconds(1);
        Check(receiver.Receive(batch).Length==0,"Legacy and future timestamps expire after ten minutes from first sighting");
        for(int minute=20;minute<=80;minute+=10) {
            now=start.AddMinutes(minute);
            Check(receiver.Receive(new[]{legacy}).Length==0,"Held legacy snapshot stays expired at minute "+minute);
        }
        now=now.AddHours(1).AddSeconds(1);
        Check(receiver.Receive(new[]{legacy}).Length==1,"Legacy identity is forgotten after an hour unseen");

        now=start;receiver=new SquadState(()=>now);
        var a=Enumerable.Range(1,7).Select(i=>Death("A",i,start.AddMinutes(i-7))).ToArray();
        var b=Enumerable.Range(1,7).Select(i=>Death("B",i,start.AddMinutes(1-i))).ToArray();
        var replacement=Death("A",8,start.AddSeconds(1));
        replacement.X=a[6].X;
        var shown=receiver.Receive(a.Concat(b.Reverse()).Concat(new[]{a[6].Copy(),replacement}));
        var expectedA=a.Skip(2).Take(4).Select(m=>m.Id).Concat(new[]{replacement.Id});
        Check(shown.Where(m=>m.OwnerId=="A").Select(m=>m.Id).OrderBy(id=>id).SequenceEqual(expectedA),
            "Owner A keeps its newest five distinct deaths after a same-spot replacement");
        Check(shown.Where(m=>m.OwnerId=="B").Select(m=>m.Id).OrderBy(id=>id).SequenceEqual(b.Take(5).Select(m=>m.Id)),
            "Owner B has an independent five-death limit even with identical marker IDs");
    }
    static void Main() {
        TestDeathMarkers();
        var now=DateTime.UtcNow;var sender=new SquadState(()=>now);var receiver=new SquadState(()=>now);
        Check(sender.Ping(0,"Danger",.2,.3),"Danger ping accepted at a valid position");Check(!sender.Ping(1,"Loot",.2,.3),"Repeated ping presses are rate limited");
        var ping=sender.Local().Single();Check(SharedMapMarker.Valid(ping)&&SquadState.IsPing(ping),"Ping fits the existing encrypted marker protocol");ping.OwnerId="groupA:player";
        Check(receiver.Receive(new[]{ping}).Length==1,"Incoming ping visible");now=now.AddSeconds(59);Check(receiver.Receive(new[]{ping}).Length==1,"Heartbeat updates do not reset ping age");now=now.AddSeconds(1);
        Check(sender.Local().Length==0&&receiver.Receive(new[]{ping}).Length==0,"Both sender and receiver expire pings after 60 seconds");
        ping.OwnerId="groupB:player";Check(receiver.Receive(new[]{ping}).Length==1,"Expiry is independently scoped per group and player");Check(!sender.Ping(0,"Invalid",double.NaN,.3),"Invalid coordinates cannot become shared pings");
        for(int i=0;i<16;i++)Check(sender.AddStop("Stop "+i,.1+i*.01,.2),"Ordered route stop "+i+" accepted");Check(!sender.AddStop("Overflow",.5,.5),"Route is bounded to 16 stops");
        var route=sender.Stops.Reverse().ToArray();foreach(var m in route)m.OwnerId="A";Check(SquadState.Routes(route).Single().Select(m=>m.Name).SequenceEqual(sender.Stops.Select(m=>m.Name)),"Shuffled encrypted snapshots restore route order");
        Check(SquadState.Routes(route.Where(m=>SquadState.StopIndex(m)!=2)).Length==0,"Incomplete route cannot silently skip a missing stop");
        var other=route.Select(m=>m.Copy()).ToArray();foreach(var m in other)m.OwnerId="B";Check(SquadState.Routes(route.Concat(other)).Length==2,"Equal route IDs from different groups or owners do not merge");
        sender.RemoveLast();Check(sender.Stops.Length==15,"Removing the last stop preserves contiguous order");sender.ClearRoute();Check(sender.Stops.Length==0,"Clearing withdraws shared route stops");
        var editable=new SquadState();editable.AddStop("First",.1,.2);editable.AddStop("Second",.2,.3);editable.AddStop("Third",.3,.4);var before=editable.Stops;string routeKey=SquadState.RouteKey(before[0]);Check(before.All(m=>!SquadState.IsShared(m)),"Placed routes start as personal solo routes");editable.SetShared(true);Check(editable.Stops.All(SquadState.IsShared)&&SquadState.RouteKey(editable.Stops[0])==routeKey,"Shared mode is explicit and retains the route identity");editable.RemoveStop(editable.Stops[0].Id);Check(editable.Stops.Select(SquadState.StopIndex).SequenceEqual(new[]{0,1})&&editable.Stops[0].Id.Substring(42)==before[1].Id.Substring(42),"Removing a stage reindexes order while keeping surviving stop identities");editable.SetShared(false);Check(editable.Stops.All(m=>!SquadState.IsShared(m)),"Switching back to solo is represented in the encrypted marker identities");
        var probe=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);probe.Start();int port=((System.Net.IPEndPoint)probe.LocalEndpoint).Port;probe.Stop();string key=PrivatePositions.NewKey();
        using(var host=new DirectPositions(true,"",port,key,"Leader"))using(var client=new DirectPositions(false,"127.0.0.1",port,key,"Scout")) {
            now=now.AddSeconds(2);sender.Ping(1,"Loot",.4,.5);sender.AddStop("Bunker",.1,.2);sender.AddStop("Fuel",.3,.4);sender.AddStop("Trader",.5,.6);host.UpdateMarkers(sender.Local());
            Await(()=>client.SnapshotMarkers().Length==4);var markers=client.SnapshotMarkers();Check(markers.Count(SquadState.IsPing)==1&&SquadState.Routes(markers).Single().Length==3,"Encrypted TCP exchanges pings and complete ordered routes without protocol changes");
            now=now.AddSeconds(61);host.UpdateMarkers(sender.Local());Await(()=>client.SnapshotMarkers().Length==3);Check(!client.SnapshotMarkers().Any(SquadState.IsPing),"Expired ping is withdrawn from the network snapshot");
        }
        string folder=Path.Combine(Path.GetTempPath(),"MiniMap-squad-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);string file=Path.Combine(folder,"presets.dat");
        try {
            var preset=new MapPreset { Name="Looting",Map="default",Categories="v2;1,4",ZoneLayers="Hidden",Zones="key",Grid=true,Waypoints=true,History=false,Labels=true,ShowZones=true,Poi=true,Rotate=true,Cluster=false,Opacity=73,Zoom=4,TacticalOpacity=63,TacticalZoom=3 };
            MapPresetFile.Save(file,new[]{preset});var loaded=MapPresetFile.Load(file).Single();Check(loaded.Name==preset.Name&&loaded.Categories==preset.Categories&&loaded.Opacity==73&&loaded.Zoom==4&&loaded.TacticalOpacity==63&&loaded.TacticalZoom==3&&loaded.Rotate&&!loaded.Cluster,"Map preset persists categories, layers and both map view settings");
            preset.Opacity=92;MapPresetFile.Save(file,new[]{preset});Check(MapPresetFile.Load(file).Single().Opacity==92,"Saving replaces an existing preset file atomically");
            File.WriteAllBytes(file,new byte[]{1,2,3});bool rejected=false;try { MapPresetFile.Load(file); }catch(IOException) { rejected=true; }Check(rejected,"Truncated presets fail closed");
        }finally { foreach(string item in Directory.GetFiles(folder))File.Delete(item);Directory.Delete(folder); }
    }
}
