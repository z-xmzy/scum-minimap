using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ScumMiniMap {
    internal sealed class SquadRoutePlan {
        internal int Revision;
        internal PointF[][] Legs;
        internal bool[] Verified;
        internal double Distance,EstimatedSeconds;
        // B2 (navA27): distance is reported in two explicit calibres so a failed
        // leg is never presented as a real 0 m road leg.  Distance stays the legacy
        // facing total (planned + estimated straight line) for existing UI/tests.
        internal double PlannedDistance,EstimatedDistance;
        internal int UnplannedLegs;
        internal bool AllFailed;
        internal RoadRouteMode Mode;
        internal bool HasOrigin;
        internal int MissingRoads { get { return Verified.Count(v=>!v); } }
    }
    internal sealed class SquadRouteDrawing { internal string Key,Name;internal bool Shared;internal SquadRoutePlan Plan; }
    // A single bounded worker coalesces edits and abandons obsolete work between
    // legs. All road searches run away from the WPF dispatcher.
    internal sealed class SquadRoutePlanner:IDisposable {
        sealed class Request { internal int Revision;internal RoadRouteMode Mode;internal double? OriginHeight;internal PointF? Origin;internal PointF[] Stops; }
        readonly object gate=new object();readonly Func<PointF,PointF,RoadRouteMode,Func<bool>,double?,double?,RoadRoute> calculate;
        static readonly SemaphoreSlim calculations=new SemaphoreSlim(2);
        int revision;bool worker,disposed,busy;Request pending;SquadRoutePlan plan;
        // The plan on screen stays until its replacement is ready when only the origin moved,
        // so a moving player does not see the route fall back to dotted lines every update.
        PointF[] planStops;RoadRouteMode planMode;
        // Legs between two fixed stops do not depend on the player's position. They are reused
        // across updates (and across planners: own, active and teammates' routes share stops).
        struct LegKey:IEquatable<LegKey> {
            internal float FromX,FromY,ToX,ToY;internal RoadRouteMode Mode;
            public bool Equals(LegKey o) { return FromX==o.FromX&&FromY==o.FromY&&ToX==o.ToX&&ToY==o.ToY&&Mode==o.Mode; }
            public override bool Equals(object o) { return o is LegKey&&Equals((LegKey)o); }
            public override int GetHashCode() { unchecked { return (((FromX.GetHashCode()*397^FromY.GetHashCode())*397^ToX.GetHashCode())*397^ToY.GetHashCode())*397^(int)Mode; } }
        }
        const int LegCacheLimit=256;
        static readonly Dictionary<LegKey,RoadRoute> legCache=new Dictionary<LegKey,RoadRoute>();
        static RoadRoute CachedLeg(LegKey key) { lock(legCache) { RoadRoute route;return legCache.TryGetValue(key,out route)?route:null; } }
        static void StoreLeg(LegKey key,RoadRoute route) { lock(legCache) { if(legCache.Count>=LegCacheLimit)legCache.Clear();legCache[key]=route; } }
        internal static void ClearLegCache() { lock(legCache)legCache.Clear(); }
        internal SquadRoutePlanner(Func<PointF,PointF,RoadRoute> calculate):this((a,b,mode)=>calculate(a,b)) {}
        internal SquadRoutePlanner(Func<PointF,PointF,RoadRouteMode,RoadRoute> calculate) :this((a,b,m,current)=>calculate(a,b,m)) {}
        internal SquadRoutePlanner(Func<PointF,PointF,RoadRouteMode,Func<bool>,RoadRoute> calculate):this((a,b,m,current,z,endZ)=>calculate(a,b,m,current)) {}
        internal SquadRoutePlanner(Func<PointF,PointF,RoadRouteMode,Func<bool>,double?,double?,RoadRoute> calculate) { this.calculate=calculate; }
        // Planners built on the shared world router reuse each other's fixed legs.
        readonly bool shareLegs;
        internal SquadRoutePlanner(Func<PointF,PointF,RoadRouteMode,Func<bool>,double?,double?,RoadRoute> calculate,bool shareLegs):this(calculate) { this.shareLegs=shareLegs; }
        // Busy only while nothing usable is on screen; refreshing a kept plan is not "calculating".
        internal bool Busy { get { lock(gate)return busy&&plan==null; } }
        internal SquadRoutePlan Plan { get { lock(gate)return plan; } }
        static bool Valid(PointF p) { return !float.IsNaN(p.X)&&!float.IsNaN(p.Y)&&p.X>=0&&p.X<=1&&p.Y>=0&&p.Y<=1; }
        internal void Update(PointF? origin,PointF[] stops,RoadRouteMode mode=RoadRouteMode.Shortest) {
            UpdateAtHeight(origin,stops,mode,null);
        }
        internal void UpdateAtHeight(PointF? origin,PointF[] stops,RoadRouteMode mode,double? height) {
            if(!Enum.IsDefined(typeof(RoadRouteMode),mode))throw new ArgumentOutOfRangeException("mode");
            if(stops==null||stops.Length<1||(stops.Length>16 && !(stops.Length==17 && stops[0]==stops[stops.Length-1]))||stops.Any(p=>!Valid(p))||origin.HasValue&&!Valid(origin.Value))throw new ArgumentException();
            lock(gate) {
                if(disposed)return;pending=new Request { Revision=++revision,Mode=mode,Origin=origin,OriginHeight=height,Stops=(PointF[])stops.Clone() };
                if(plan!=null&&(planMode!=mode||planStops==null||!planStops.SequenceEqual(stops)||plan.HasOrigin!=origin.HasValue))plan=null;
                busy=true;
                if(!worker) { worker=true;Task.Run((Func<Task>)Work); }
            }
        }
        bool Current(Request request) { lock(gate)return !disposed&&request.Revision==revision; }
        // A fixed leg stays worth finishing while the newest request still contains it: a moving
        // player re-plans every couple of seconds, and cancelling a slow leg each time meant it
        // never completed. The finished leg is cached and picked up by the newer request.
        bool LegWanted(Request request,LegKey key) {
            lock(gate) {
                if(disposed)return false;
                if(request.Revision==revision)return true;
                var latest=pending;
                if(latest==null||latest.Revision!=revision||latest.Mode!=key.Mode)return false;
                for(int i=1;i<latest.Stops.Length;i++) {
                    PointF a=latest.Stops[i-1],b=latest.Stops[i];
                    if(a.X==key.FromX&&a.Y==key.FromY&&b.X==key.ToX&&b.Y==key.ToY)return true;
                }
                return false;
            }
        }
        RoadRoute CalculateBackground(PointF from,PointF to,Request request,double? height,Func<bool> alive) {
            var thread=Thread.CurrentThread;var previous=thread.Priority;
            try { thread.Priority=ThreadPriority.BelowNormal;return calculate(from,to,request.Mode,alive,height,null); }
            finally { thread.Priority=previous; }
        }
        async Task Work() {
            while(true) {
                Request request;lock(gate) { if(disposed||pending==null) { worker=false;return; }request=pending;pending=null; }
                await Task.Delay(150);if(!Current(request))continue;
                var legs=new List<PointF[]>();var verified=new List<bool>();double planned=0,estimated=0,seconds=0;int unplanned=0;
                PointF from=request.Origin??request.Stops[0];int first=request.Origin.HasValue?0:1;
                for(int i=first;i<request.Stops.Length;i++) {
                    if(!Current(request))break;PointF to=request.Stops[i];RoadRoute route=null;
                    // Only the leg from the player's own position depends on the origin.
                    bool fixedLeg=shareLegs&&!(request.Origin.HasValue&&i==0);
                    var key=new LegKey { FromX=from.X,FromY=from.Y,ToX=to.X,ToY=to.Y,Mode=request.Mode };
                    if(fixedLeg)route=CachedLeg(key);
                    if(route==null) {
                        await calculations.WaitAsync();
                        Func<bool> alive=fixedLeg?(Func<bool>)(()=>LegWanted(request,key)):()=>Current(request);
                        try { if(alive())route=await Task.Run(()=>CalculateBackground(from,to,request,i==0?request.OriginHeight:null,alive)); }catch(Exception) { }finally { calculations.Release(); }
                        // Failures are not kept: they may come from layers that were still loading,
                        // and a leg that lost its last request may have been cut short.
                        if(fixedLeg&&route!=null&&route.Success&&alive())StoreLeg(key,route);
                        if(!Current(request))break;
                    }
                    if(!Current(request))break;
                    bool good=route!=null&&route.Success&&route.Polyline!=null&&route.Polyline.Length>0&&route.Polyline.All(Valid);
                    double straight=RoadRouter.DistanceMeters(from,to);
                    if(good)legs.Add(route.BridgeLayers==null?new[]{from}.Concat(route.Polyline).Concat(new[]{to}).ToArray():route.Polyline);
                    else legs.Add(route!=null&&route.BridgeBlocked?new PointF[0]:new[]{from,to});verified.Add(good);
                    if(good) {
                        double length=route.TotalDistanceMeters;
                        planned+=!double.IsNaN(length)&&!double.IsInfinity(length)&&length>=0?length:straight;
                        seconds+=route.EstimatedSeconds;
                    } else { estimated+=straight;unplanned++; }
                    from=to;
                }
                lock(gate)if(!disposed&&request.Revision==revision) { plan=new SquadRoutePlan { Revision=request.Revision,Legs=legs.ToArray(),Verified=verified.ToArray(),Distance=planned+estimated,PlannedDistance=planned,EstimatedDistance=estimated,UnplannedLegs=unplanned,AllFailed=verified.Count>0&&unplanned==verified.Count,EstimatedSeconds=seconds,Mode=request.Mode,HasOrigin=request.Origin.HasValue };planStops=request.Stops;planMode=request.Mode;busy=false; }
            }
        }
        internal void Clear() { lock(gate) { revision++;pending=null;plan=null;planStops=null;busy=false; } }
        public void Dispose() { lock(gate) { disposed=true;revision++;pending=null;plan=null;busy=false; } }
    }
}
