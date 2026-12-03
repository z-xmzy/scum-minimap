using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using ScumMiniMap;
class SquadRoutePlannerTests {
    static void Check(bool value,string name) { if(!value)throw new Exception(name);Console.WriteLine("PASS: "+name); }
    static void Await(Func<bool> condition) { var end=DateTime.UtcNow.AddSeconds(5);while(DateTime.UtcNow<end) { if(condition())return;Thread.Sleep(10); }throw new Exception("Route planning timed out"); }
    static RoadRoute Route(PointF from,PointF to) { return new RoadRoute { Success=true,Polyline=new[]{from,new PointF((from.X+to.X)/2,(from.Y+to.Y)/2),to},TotalDistanceMeters=100 }; }
    static void Main() {
        var stops=new[]{new PointF(.2f,.2f),new PointF(.3f,.3f),new PointF(.4f,.4f)};
        using(var planner=new SquadRoutePlanner(Route)) {
            planner.Update(new PointF(.1f,.1f),stops);Await(()=>planner.Plan!=null);var plan=planner.Plan;
            Check(plan.Legs.Length==3&&plan.Verified.All(v=>v)&&plan.Distance==300,"Every stage is road-calculated automatically, including the player-to-first-stop leg");
            Check(plan.Legs[1].First()==stops[0]&&plan.Legs[1].Last()==stops[1],"Route stages preserve the placed stop order");
            planner.Update(null,stops);Await(()=>planner.Plan!=null);Check(planner.Plan.Legs.Length==2,"Inter-stop routes still calculate without a fresh player origin");
            var captured=(PointF[])stops.Clone();planner.Update(null,captured);captured[1]=new PointF(.9f,.9f);Await(()=>planner.Plan!=null);Check(planner.Plan.Legs[0].Last()==stops[1],"Pending work owns an immutable copy of placed markers");
            bool rejected=false;try { planner.Update(null,new[]{new PointF(float.NaN,.2f)}); }catch(ArgumentException) { rejected=true; }Check(rejected,"Invalid coordinates never enter a route search");
        }
        using(var entered=new ManualResetEvent(false))using(var release=new ManualResetEvent(false)) {
            int calls=0;
            using(var planner=new SquadRoutePlanner((a,b)=> { if(Interlocked.Increment(ref calls)==1) { entered.Set();release.WaitOne(3000); }return Route(a,b); })) {
                planner.Update(new PointF(.1f,.1f),stops);Check(entered.WaitOne(3000),"Route calculation runs off the calling thread");
                var latest=new[]{new PointF(.7f,.7f),new PointF(.8f,.8f)};planner.Update(new PointF(.6f,.6f),latest);release.Set();Await(()=>planner.Plan!=null);
                Check(planner.Plan.Legs.Length==2&&planner.Plan.Legs.Last().Last()==latest.Last(),"An edited route discards obsolete results and calculates the newest stops");
                Check(calls==3,"Obsolete work stops between legs rather than finishing the old route");
            }
        }
        using(var entered=new ManualResetEvent(false))using(var release=new ManualResetEvent(false)) {
            int calls=0;
            using(var planner=new SquadRoutePlanner((a,b,mode)=> {
                if(Interlocked.Increment(ref calls)==1) { entered.Set();release.WaitOne(3000); }
                var r=Route(a,b);r.Mode=mode;r.EstimatedSeconds=mode==RoadRouteMode.Quickest?12:24;return r;
            })) {
                planner.Update(stops[0],new[]{stops[1]},RoadRouteMode.Shortest);Check(entered.WaitOne(3000),"Mode-change fixture starts its old request");
                planner.Update(stops[0],new[]{stops[1],stops[2]},RoadRouteMode.Quickest);release.Set();Await(()=>planner.Plan!=null);
                Check(planner.Plan.Mode==RoadRouteMode.Quickest&&planner.Plan.EstimatedSeconds==24,"Mode changes discard old work and sum the selected mode ETA across legs");
            }
        }
        int searches=0;using(var planner=new SquadRoutePlanner((a,b)=> { Interlocked.Increment(ref searches);return Route(a,b); })) {
            for(int i=0;i<100;i++)planner.Update(null,new[]{new PointF(.1f,.1f),new PointF(.2f+i*.001f,.3f)});
            Await(()=>planner.Plan!=null);Check(searches<5&&Math.Abs(planner.Plan.Legs[0].Last().X-.299f)<.0001,"Rapid marker placement is coalesced without flooding the road router");
            planner.Clear();Check(planner.Plan==null&&!planner.Busy,"Clearing a route immediately removes its preview and busy state");
        }
        using(var planner=new SquadRoutePlanner((a,b)=> { throw new InvalidOperationException(); })) {
            planner.Update(new PointF(.1f,.1f),stops);Await(()=>planner.Plan!=null);Check(planner.Plan.MissingRoads==3&&planner.Plan.Verified.All(v=>!v)&&planner.Plan.Distance>0,"Failed road legs remain explicitly unverified direct guidance");
        }
        using(var entered=new ManualResetEvent(false))using(var release=new ManualResetEvent(false)) {
            var planner=new SquadRoutePlanner((a,b)=> { entered.Set();release.WaitOne(3000);return Route(a,b); });planner.Update(new PointF(.1f,.1f),stops);Check(entered.WaitOne(3000),"Disposal fixture starts a route search");planner.Dispose();release.Set();Thread.Sleep(200);Check(planner.Plan==null&&!planner.Busy,"Closing the app cannot publish late route results");
        }
        {
            // Moving players re-plan with the same stops: the shown plan stays and fixed legs are reused.
            SquadRoutePlanner.ClearLegCache();
            int calls=0;Func<PointF,PointF,RoadRouteMode,Func<bool>,double?,double?,RoadRoute> shared=(a,b,m,current,z,endZ)=> { Interlocked.Increment(ref calls);return Route(a,b); };
            using(var planner=new SquadRoutePlanner(shared,true)) {
                planner.UpdateAtHeight(new PointF(.1f,.1f),stops,RoadRouteMode.Shortest,null);Await(()=>planner.Plan!=null);
                Check(calls==3,"First shared plan calculates every leg");
                var shown=planner.Plan;planner.UpdateAtHeight(new PointF(.11f,.11f),stops,RoadRouteMode.Shortest,null);
                Check(object.ReferenceEquals(planner.Plan,shown)&&!planner.Busy,"An origin-only update keeps the previous plan on screen instead of clearing it");
                Await(()=>!object.ReferenceEquals(planner.Plan,shown));
                Check(calls==4&&planner.Plan.Legs[0][0]==new PointF(.11f,.11f),"Only the player's own leg is searched again; legs between fixed stops come from the cache");
                planner.UpdateAtHeight(new PointF(.11f,.11f),new[]{stops[0],stops[2]},RoadRouteMode.Shortest,null);
                Check(planner.Plan==null&&planner.Busy,"Changed stops clear the old plan");
            }
            using(var planner=new SquadRoutePlanner(shared,true)) {
                int before=calls;planner.UpdateAtHeight(null,stops,RoadRouteMode.Shortest,null);Await(()=>planner.Plan!=null);
                Check(calls==before,"Another planner with the same stops reuses the shared legs");
            }
            SquadRoutePlanner.ClearLegCache();
        }
        using(var entered=new ManualResetEvent(false))using(var release=new ManualResetEvent(false)) {
            // A slow fixed leg is finished, not cancelled, when the newer request still needs it.
            SquadRoutePlanner.ClearLegCache();
            int calls=0;bool cancelled=false;
            Func<PointF,PointF,RoadRouteMode,Func<bool>,double?,double?,RoadRoute> slow=(a,b,m,current,z,endZ)=> {
                if(Interlocked.Increment(ref calls)==1) { entered.Set();release.WaitOne(3000);if(!current())cancelled=true; }
                return Route(a,b);
            };
            using(var planner=new SquadRoutePlanner(slow,true)) {
                planner.UpdateAtHeight(null,stops,RoadRouteMode.Shortest,null);Check(entered.WaitOne(3000),"Slow-leg fixture starts its first fixed leg");
                planner.UpdateAtHeight(new PointF(.1f,.1f),stops,RoadRouteMode.Shortest,null);release.Set();
                Await(()=>planner.Plan!=null&&planner.Plan.HasOrigin);
                Check(!cancelled&&calls==3,"A fixed leg survives a newer request that still contains it and is not searched twice");
            }
            SquadRoutePlanner.ClearLegCache();
        }
    }
}
