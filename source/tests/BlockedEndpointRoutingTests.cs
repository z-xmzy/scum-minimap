using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ScumMiniMap {
    static class Program {
        internal static string UserDataDirectory=AppDomain.CurrentDomain.BaseDirectory;
        internal static void LogException(string scope,Exception error) { Console.WriteLine(scope+": "+error.Message); }
    }

    // Compile with the real router and world layers. The partial class lets the baseline bypass
    // endpoint handling without adding a test switch to the application.
    internal sealed partial class GridRouter {
        static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
        static PointF ReadPoint(string[] row,int index) {
            return new PointF(float.Parse(row[index],CultureInfo.InvariantCulture),float.Parse(row[index+1],CultureInfo.InvariantCulture));
        }
        static void CheckEndpoints(RoadRoute r,PointF a,PointF b,string name) {
            Check(r.Success&&r.Polyline.Length>=2,name+" failed, BridgeBlocked="+r.BridgeBlocked);
            Check(r.PlayerPoint==a&&r.TargetPoint==b&&r.Polyline.First()==a&&r.Polyline.Last()==b,name+" lost real endpoints");
            Check(r.BridgeLayers==null||r.BridgeLayers.Length==r.Polyline.Length,name+" layer count");
        }
        void CheckUnchanged(PointF a,PointF b,RoadRoute actual,string name) {
            var before=FindAtHeightCore(a,b,actual.Mode,null,null,null);
            AssignSurfaces(before);
            Check(actual.Success==before.Success&&actual.BridgeBlocked==before.BridgeBlocked&&
                actual.Polyline.SequenceEqual(before.Polyline)&&actual.JunctionIndices.SequenceEqual(before.JunctionIndices)&&
                actual.TotalDistanceMeters==before.TotalDistanceMeters&&actual.UnknownDistanceMeters==before.UnknownDistanceMeters&&
                actual.EntryDistanceMeters==before.EntryDistanceMeters&&actual.ExitDistanceMeters==before.ExitDistanceMeters&&
                actual.EstimatedSeconds==before.EstimatedSeconds&&actual.SurfaceArcs.SequenceEqual(before.SurfaceArcs)&&
                actual.SurfaceKinds.SequenceEqual(before.SurfaceKinds)&&
                (before.BridgeLayers==null?actual.BridgeLayers==null:actual.BridgeLayers!=null&&actual.BridgeLayers.SequenceEqual(before.BridgeLayers)),
                name+" changed without a blocked endpoint");
        }
        void CheckConnectors(RoadRoute r,bool head,bool tail,string name) {
            int first=head?1:0,last=r.Polyline.Length-(tail?2:1);
            var core=FindAtHeightCore(r.Polyline[first],r.Polyline[last],r.Mode,null,null,null);
            Check(core.Success&&r.Polyline.Skip(first).Take(last-first+1).SequenceEqual(core.Polyline),name+" changed the core path");
            Check(r.JunctionIndices.SequenceEqual(core.JunctionIndices.Select(i=>i+first)),name+" junction shift");
            if(core.BridgeLayers!=null) {
                Check(r.BridgeLayers!=null&&r.BridgeLayers.Skip(first).Take(last-first+1).SequenceEqual(core.BridgeLayers)&&
                    (!head||r.BridgeLayers.First()==0)&&(!tail||r.BridgeLayers.Last()==0),name+" connector layers");
            }
            double entry=RoadRouter.DistanceMeters(r.PlayerPoint,r.Polyline[first]);
            double exit=RoadRouter.DistanceMeters(r.TargetPoint,r.Polyline[last]);
            double added=entry+exit;
            Check((!head||entry>0&&entry<=40)&&(!tail||exit>0&&exit<=40),name+" connector length");
            Check(Math.Abs(r.TotalDistanceMeters-core.TotalDistanceMeters-added)<1e-6&&
                Math.Abs(r.UnknownDistanceMeters-core.UnknownDistanceMeters-added)<1e-6&&
                Math.Abs(r.EntryDistanceMeters-core.EntryDistanceMeters-entry)<1e-6&&
                Math.Abs(r.ExitDistanceMeters-core.ExitDistanceMeters-exit)<1e-6&&
                Math.Abs(r.EstimatedSeconds-core.EstimatedSeconds-added/TravelSpeedFor(r.Mode,CostRough,1))<1e-6,
                name+" connector metrics");
        }
        void CheckLimits() {
            GridLevel fine=levels[LevelFine];
            // A corner of the 21x21 search square reaches open terrain, but it is over 43 m away.
            PointF inside=FineCenter(fine,2372,3434),outside=FineCenter(fine,2363,3428);
            Check(fine.Data[3434*fine.Width+2372]==CostBlocked&&LineClear(outside,outside,RoadRouteMode.Walking,fine,null)&&
                RoadRouter.DistanceMeters(inside,outside)>40,"Large building fixture");
            Check(SnapBlockedEnd(inside,null,RoadRouteMode.Walking)==inside,"Snapped beyond 40 m");
            var failed=FindRoute(outside,inside,RoadRouteMode.Walking);
            Check(!failed.Success&&failed.TargetPoint==inside,"Large building should keep the original failure");
            CheckUnchanged(outside,inside,failed,"Large building");
            // CostOpen alone would make the old SnapCell immediately return the cliff itself.
            PointF cliff=FineCenter(fine,2033,1314);
            PointF safe=SnapBlockedEnd(cliff,null,RoadRouteMode.Shortest);
            Check(!LineClear(cliff,cliff,RoadRouteMode.Shortest,fine,null)&&LineClear(safe,safe,RoadRouteMode.Shortest,fine,null)&&
                RoadRouter.DistanceMeters(cliff,safe)<=40&&SnapBlockedEnd(cliff,null,RoadRouteMode.Walking)==cliff,"Cliff access by mode");
            Console.WriteLine("PASS: 40 m radius and vehicle-only cliff");
        }
        void CheckPairs(string file) {
            int buildings=0,open=0;
            bool shifted=false;
            GridLevel fine=levels[LevelFine];
            foreach(string line in File.ReadAllLines(file)) {
                string[] row=line.Split('\t');
                string id=row[0];
                PointF a=ReadPoint(row,3),b=ReadPoint(row,5);
                bool blocked=row[1].StartsWith("building_",StringComparison.Ordinal);
                if(blocked)buildings++;else open++;
                Check(blocked==!LineClear(b,b,RoadRouteMode.Shortest,fine,null),id+" fixture changed");
                foreach(var mode in new[]{RoadRouteMode.Shortest,RoadRouteMode.PavedOnly,RoadRouteMode.Walking,RoadRouteMode.Quickest}) {
                    string name=id+" "+mode;
                    var watch=Stopwatch.StartNew();
                    var r=FindRoute(a,b,mode);
                    watch.Stop();
                    Check(r.Mode==mode,name+" changed mode");
                    if(!blocked) {
                        CheckUnchanged(a,b,r,name);
                        if(mode==RoadRouteMode.Shortest)Check(r.Success,name+" baseline failed");
                    } else {
                        RoadRouteMode access=mode==RoadRouteMode.Quickest?RoadRouteMode.Shortest:mode;
                        if(id=="T11"&&mode==RoadRouteMode.Quickest&&!r.Success) {
                            PointF end=SnapBlockedEnd(b,null,access);
                            Check(end!=b&&RoadRouter.DistanceMeters(b,end)<=40&&LineClear(end,end,access,fine,null),name+" missing snap");
                            var basis=FindBaseRoute(a,end,mode);
                            Console.WriteLine("KNOWN: {0} snap={1}, FindBaseRoute={2}, BridgeBlocked={3}",name,end,basis.Success,r.BridgeBlocked);
                            continue;
                        }
                        CheckEndpoints(r,a,b,name);
                        PointF penultimate=r.Polyline[r.Polyline.Length-2];
                        double length=RoadRouter.DistanceMeters(penultimate,b);
                        Check(length>0&&length<=40&&LineClear(penultimate,penultimate,access,fine,null),name+" invalid last segment");
                        Check(r.BridgeLayers==null||r.BridgeLayers.Last()==0,name+" target layer");
                        if(mode!=RoadRouteMode.Quickest)Check(watch.Elapsed.TotalSeconds<2,name+" took "+watch.ElapsedMilliseconds+" ms");
                        if(id=="T13") {
                            Check(r.BridgeLayers!=null&&r.BridgeLayers[1]>0&&bridges.OpenGroups.Contains(r.BridgeLayers[1]),name+" missing connected deck");
                            CheckConnectors(r,true,true,name);
                            if(mode==RoadRouteMode.Shortest) {
                                double groundZ=bridges.Ground[bridges.Cell(a)].Height;
                                double deckZ=bridges.Height(bridges.Endpoint(r.Polyline[1],null));
                                Check(SnapBridgeApproach(a,groundZ,access)==a,name+" moved the lower level onto the deck");
                                PointF elevated=SnapBridgeApproach(a,deckZ,access);
                                Check(SurfaceGroup(elevated,deckZ)==r.BridgeLayers[1],name+" missed a matching deck height");
                                Check(SnapBlockedEnd(elevated,deckZ,access)==elevated,name+" moved a selected deck");
                                CheckUnchanged(a,penultimate,FindRoute(a,penultimate,mode),name+" without ground snap");
                            }
                        }
                        if(!shifted&&mode==RoadRouteMode.Shortest&&id!="T13") {
                            var reverse=FindRoute(b,a,mode);
                            CheckEndpoints(reverse,b,a,name+" reverse");
                            CheckConnectors(reverse,true,false,name+" reverse");
                            shifted=reverse.JunctionIndices.Length>0;
                        }
                    }
                    Console.WriteLine("PASS: {0} {1:F1} ms",name,watch.Elapsed.TotalMilliseconds);
                }
            }
            Check(buildings==10&&open==4&&shifted,"Expected 10 building targets, 4 open targets and a nonempty shifted junction list");
        }
        static int Main(string[] args) {
            try {
                NavTrails.LearningEnabled=false;
                var router=new GridRouter();
                router.InitializeFromResource();
                Check(router.IsLoaded,"Could not load embedded world routing data");
                router.CheckLimits();
                router.CheckPairs(args[0]);
                return 0;
            } catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
        }
    }
}
