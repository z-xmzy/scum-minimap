using System;
using System.Drawing;
using System.Linq;
using ScumMiniMap;
namespace ScumMiniMap { static class Program { internal static string UserDataDirectory=System.IO.Path.GetTempPath(); internal static void LogException(string scope,Exception error) { Console.WriteLine(scope+": "+error.Message); } } }
// Following a route trims it instead of searching again; leaving it asks for a new search.
class RouteTrimTests {
    static void Check(bool value,string name) { if(!value)throw new Exception(name);Console.WriteLine("PASS: "+name); }
    static PointF M(double x,double y) { return new PointF((float)(.5+x/GridRouter.MapScaleX),(float)(.5+y/GridRouter.MapScaleY)); }
    static double Length(PointF[] line) { double d=0;for(int i=1;i<line.Length;i++)d+=RoadRouter.DistanceMeters(line[i-1],line[i]);return d; }
    static void Main() {
        // An L-shaped 300 m route: 200 m east, then 100 m north, with a cue at the corner.
        var line=new[]{M(0,0),M(100,0),M(200,0),M(200,100)};
        var route=new RoadRoute { Success=true,Mode=RoadRouteMode.Quickest,Polyline=line,JunctionIndices=new[]{2},TotalDistanceMeters=300,EstimatedSeconds=60,
            PavedDistanceMeters=300,RoadDistanceMeters=300,TargetPoint=line[3],RoadEntryPoint=line[0],RoadExitPoint=line[3] };
        var trimmed=NavigationRouter.TrimToPlayer(route,M(150,6),0);
        Check(trimmed!=null&&trimmed.Success,"A player 6 m beside the route keeps following it without a new search");
        Check(RoadRouter.DistanceMeters(trimmed.Polyline[0],M(150,0))<.5&&trimmed.Polyline.Last()==line[3],"The travelled part is cut at the player's projection and the end is kept");
        Check(trimmed.JunctionIndices.Length==1&&trimmed.Polyline[trimmed.JunctionIndices[0]]==line[2],"Turn cues move with the trimmed polyline");
        Check(Math.Abs(trimmed.TotalDistanceMeters-150)<1&&Math.Abs(trimmed.EstimatedSeconds-30)<.5,"Distance and time shrink with the remaining route");
        Check(Math.Abs(Length(trimmed.Polyline)-150)<1,"The trimmed polyline is the remaining geometry");
        Check(NavigationRouter.TrimToPlayer(route,M(150,40),0)==null,"Leaving the route by more than 20 m asks for a new search");
        Check(NavigationRouter.TrimToPlayer(route,M(150,0),2)==null,"A plain route is not trimmed for a player on a bridge deck");
        var later=NavigationRouter.TrimToPlayer(route,M(200,99.8),0);
        Check(later==null,"Reaching the end leaves too little route to trim");
        var layered=new RoadRoute { Success=true,Polyline=line,BridgeLayers=new[]{0,0,3,3},JunctionIndices=new int[0],TotalDistanceMeters=300 };
        var deck=NavigationRouter.TrimToPlayer(layered,M(200,50),3);
        Check(deck!=null&&deck.BridgeLayers.Length==deck.Polyline.Length&&deck.BridgeLayers.All(l=>l==3),"Bridge layers are trimmed together with the polyline");
        Check(NavigationRouter.TrimToPlayer(layered,M(200,50),0)==null,"A player below the deck is not snapped onto the deck section");
        var surfaced=new RoadRoute { Success=true,Polyline=line,JunctionIndices=new int[0],TotalDistanceMeters=300,
            SurfaceArcs=new[]{0.0,120.0,250.0},SurfaceKinds=new[]{RoadSurface.Paved,RoadSurface.Dirt,RoadSurface.Unknown} };
        var onDirt=NavigationRouter.TrimToPlayer(surfaced,M(150,0),0);
        Check(onDirt!=null&&onDirt.SurfaceKinds.SequenceEqual(new[]{RoadSurface.Dirt,RoadSurface.Unknown})
            &&onDirt.SurfaceArcs[0]==0&&Math.Abs(onDirt.SurfaceArcs[1]-100)<1,"Surface changes move with the trimmed route and the current surface starts at the player");
        var onRoad=NavigationRouter.TrimToPlayer(surfaced,M(50,0),0);
        Check(onRoad!=null&&onRoad.SurfaceKinds.Length==3&&Math.Abs(onRoad.SurfaceArcs[1]-70)<1,"Surface changes still ahead are all kept");
        var failed=new RoadRoute { Success=false,Polyline=new PointF[0] };
        Check(NavigationRouter.TrimToPlayer(failed,M(0,0),0)==null,"A failed route is never trimmed");
    }
}
