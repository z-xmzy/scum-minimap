
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ScumMiniMap {
    internal sealed partial class GridRouter {
        readonly object fineGate=new object();
        FineSession fineSession;
        static readonly CultureInfo FineCulture=CultureInfo.InvariantCulture;
        static string FinePoint(PointF p) {
            return ((double)p.X).ToString("R",FineCulture)+","+((double)p.Y).ToString("R",FineCulture);
        }
        static PointF FineParse(string x,string y) {
            var p=new PointF(float.Parse(x,FineCulture),float.Parse(y,FineCulture));
            if(!Finite(p.X)||!Finite(p.Y)||p.X<0||p.Y<0||p.X>1||p.Y>1)throw new InvalidDataException("Fine coordinate");
            return p;
        }
        internal RoadRoute FindRoute(PointF a,PointF b,RoadRouteMode mode) {
            return FindCurrentRoute(a,b,mode,null);
        }
        internal RoadRoute FindCurrentRoute(PointF a,PointF b,RoadRouteMode mode,Func<bool> current) {
            return FindAtHeight(a,b,mode,current,null,null);
        }
        internal RoadRoute FindAtHeight(PointF a,PointF b,RoadRouteMode mode,Func<bool> current,double? startHeight,double? endHeight) {
            PointF start=a,end=b;
            if(isLoaded&&ValidRouteRequest(a,b,mode)) {
                RoadRouteMode access=mode==RoadRouteMode.Quickest?RoadRouteMode.Shortest:mode;
                start=SnapBlockedEnd(a,startHeight,access);
                end=SnapBlockedEnd(b,endHeight,access);
                // A projected road can cover water just outside the surveyed deck footprint.
                // Only resolve this ambiguity on a trip that already needed a ground snap.
                if(start==a&&end!=b)start=SnapBridgeApproach(a,startHeight,access);
                else if(end==b&&start!=a)end=SnapBridgeApproach(b,endHeight,access);
            }
            RoadRoute route=FindAtHeightCore(start,end,mode,current,startHeight,endHeight);
            if(route!=null&&(start!=a||end!=b)) {
                route.PlayerPoint=a;route.TargetPoint=b;
                if(route.Success)AddEndConnectors(route,a,b,start!=a,end!=b);
                // Still failing after the snap: keep the original handling of the real points,
                // including the external fine router, so a snap never makes a trip worse.
                else if(current==null||current())route=FindAtHeightCore(a,b,mode,current,startHeight,endHeight);
            }
            AssignSurfaces(route);
            return route;
        }
        static bool ValidRouteRequest(PointF a,PointF b,RoadRouteMode mode) {
            return Finite(a.X)&&Finite(a.Y)&&Finite(b.X)&&Finite(b.Y)&&
                a.X>=0&&a.Y>=0&&b.X>=0&&b.Y>=0&&a.X<1&&a.Y<1&&b.X<1&&b.Y<1&&Enum.IsDefined(typeof(RoadRouteMode),mode);
        }
        const int BlockedEndCells=10;
        const double BlockedEndMeters=40;
        PointF SnapBlockedEnd(PointF p,double? height,RoadRouteMode access) {
            GridLevel fine=levels[LevelFine];int cell;
            if(SurfaceGroup(p,height)!=0||LineClear(p,p,access,fine,null))return p;
            if(!SnapCell(fine,p.X,p.Y,access,null,BlockedEndCells,out cell,c=>{
                if(!LineClear(c,c,access,fine,null))return false;
                BridgeGround ground;
                if(bridges==null||!bridges.Ground.TryGetValue(bridges.Cell(c),out ground))return true;
                return SurfaceGroup(c,height)==0&&Passable(access,ground.Cost)&&(access==RoadRouteMode.Walking||ground.Class<4);
            }))return p;
            return FineCenter(fine,cell%fine.Width,cell/fine.Width);
        }
        PointF SnapBridgeApproach(PointF p,double? height,RoadRouteMode access) {
            GridLevel fine=levels[LevelFine];BridgeGround ground;int cell;
            if(bridges==null||!bridges.Ground.TryGetValue(bridges.Cell(p),out ground)||
                ground.Cost!=CostWater||SurfaceGroup(p,height)!=0||!LineClear(p,p,RoadRouteMode.Quickest,fine,null))return p;
            // Follow only continuous road pixels to a marked deck with real ground connections.
            // BridgeSection must still find the route through the deck and its entrances.
            if(!SnapCell(fine,p.X,p.Y,access,null,BlockedEndCells,out cell,c=>{
                int deck;
                if(!bridges.MarkedDeck.TryGetValue(bridges.Cell(c),out deck))return false;
                if(height.HasValue&&Math.Abs(height.Value-ground.Height)<=Math.Abs(height.Value-bridges.Height(deck)))return false;
                int group=bridges.Group(deck);
                return bridges.OpenGroups.Contains(group)&&SurfaceGroup(c,height)==group&&
                    RoadRouter.DistanceMeters(c,bridges.Point(deck))<=1.2&&LineClear(p,c,RoadRouteMode.Quickest,fine,null)&&
                    LineClear(p,c,access,fine,null);
            }))return p;
            return FineCenter(fine,cell%fine.Width,cell/fine.Width);
        }
        static void AddEndConnectors(RoadRoute route,PointF start,PointF end,bool snappedStart,bool snappedEnd) {
            var line=new List<PointF>(route.Polyline);
            var layers=route.BridgeLayers==null?null:new List<int>(route.BridgeLayers);
            double head=0,tail=0;
            if(line[0]!=start) {
                head=RoadRouter.DistanceMeters(start,line[0]);
                line.Insert(0,start);
                // BridgeSection can omit an unsnapped point offset from a surveyed deck node.
                if(layers!=null)layers.Insert(0,snappedStart?0:layers[0]);
                if(route.JunctionIndices!=null)for(int i=0;i<route.JunctionIndices.Length;i++)route.JunctionIndices[i]++;
            }
            if(line[line.Count-1]!=end) {
                tail=RoadRouter.DistanceMeters(line[line.Count-1],end);
                line.Add(end);
                if(layers!=null)layers.Add(snappedEnd?0:layers[layers.Count-1]);
            }
            route.Polyline=line.ToArray();
            if(layers!=null)route.BridgeLayers=layers.ToArray();
            route.TotalDistanceMeters+=head+tail;
            route.UnknownDistanceMeters+=head+tail;
            route.EstimatedSeconds+=(head+tail)/TravelSpeedFor(route.Mode,CostRough,1.0);
            route.EntryDistanceMeters+=head;
            route.ExitDistanceMeters+=tail;
        }
        const double SurfaceSampleMeters=2.0,SurfaceMinRunMeters=30.0;
        // Splits a finished route into paved, dirt and off-road runs for the voice cues
        // ("进入土路", "开始越野"). Runs under 30 m are raster edges or cut corners and are merged away.
        void AssignSurfaces(RoadRoute route) {
            if(route==null||!route.Success||route.Polyline==null||route.Polyline.Length<2||!isLoaded||route.Mode==RoadRouteMode.Walking)return;
            GridLevel fine=levels[LevelFine];PointF[] line=route.Polyline;int[] layers=route.BridgeLayers;
            if(layers!=null&&(layers.Length!=line.Length||bridges==null))layers=null;
            var kinds=new List<RoadSurface>();var lengths=new List<double>();
            for(int i=1;i<line.Length;i++) {
                PointF a=line[i-1],b=line[i];double len=RoadRouter.DistanceMeters(a,b);
                int steps=Math.Max(1,(int)Math.Ceiling(len/SurfaceSampleMeters));double slice=len/steps;
                for(int j=0;j<steps;j++) {
                    double t=(j+.5)/steps;
                    double x=a.X+(b.X-a.X)*t,y=a.Y+(b.Y-a.Y)*t;
                    int id=ClampCell((int)(y*fine.Height),fine.Height)*fine.Width+ClampCell((int)(x*fine.Width),fine.Width);
                    byte cost=fine.Data[id];
                    if(layers!=null) {
                        BridgeGround ground;
                        if(layers[i-1]>0||layers[i]>0)cost=CostPaved;
                        else if(bridges.Ground.TryGetValue(id,out ground))cost=ground.Cost;
                    }
                    RoadSurface kind=cost==CostPaved?RoadSurface.Paved:cost==CostDirt?RoadSurface.Dirt:RoadSurface.Unknown;
                    int last=kinds.Count-1;
                    if(last>=0&&kinds[last]==kind)lengths[last]+=slice;else{kinds.Add(kind);lengths.Add(slice);}
                }
            }
            for(;;) {
                int shortest=-1;double min=SurfaceMinRunMeters;
                for(int k=0;k<kinds.Count;k++)if(lengths[k]<min){min=lengths[k];shortest=k;}
                if(shortest<0||kinds.Count<2)break;
                int into=shortest==0?1:shortest==kinds.Count-1?shortest-1:lengths[shortest-1]>=lengths[shortest+1]?shortest-1:shortest+1;
                lengths[into]+=lengths[shortest];kinds.RemoveAt(shortest);lengths.RemoveAt(shortest);
                for(int k=kinds.Count-1;k>0;k--)if(kinds[k]==kinds[k-1]){lengths[k-1]+=lengths[k];kinds.RemoveAt(k);lengths.RemoveAt(k);}
            }
            var arcs=new double[kinds.Count];
            for(int k=1;k<arcs.Length;k++)arcs[k]=arcs[k-1]+lengths[k-1];
            route.SurfaceArcs=arcs;route.SurfaceKinds=kinds.ToArray();
        }
        RoadRoute FindAtHeightCore(PointF a,PointF b,RoadRouteMode mode,Func<bool> current,double? startHeight,double? endHeight) {
            bool valid=ValidRouteRequest(a,b,mode);
            if(bridges!=null && valid){
                int group=SurfaceGroup(a,startHeight);
                double span=RoadRouter.DistanceMeters(a,b);
                bool localUnder=group==0 && span<=120 && TouchesBridge(a,b);
                int endGroup=SurfaceGroup(b,endHeight);
                bool localChange=group!=endGroup && span<=140 && bridges.Ground.ContainsKey(bridges.Cell(a)) && bridges.Ground.ContainsKey(bridges.Cell(b));
                if(localChange||((group!=0||localUnder) && group==endGroup)){
                    var same=new BridgePath();
                    if(BridgeSection(a,b,mode,current,startHeight,endHeight,same,!localChange)){
                        lock(searchLock){
                            var route=FineResult(same.Points,mode,new HashSet<PointF>(),same.Layers);
                            if(localChange||group!=0||route.TotalDistanceMeters<=span*1.45+8){
                                route.BridgeLayers=same.Layers.ToArray();route.PlayerPoint=a;route.TargetPoint=b;return route;
                            }
                        }
                    }
                }
            }
            // A short crossing can start and end on terrain while requiring a deck in between.
            // Search the connected surfaces together before trusting the projected route at either end.
            if(bridges!=null && valid && RoadRouter.DistanceMeters(a,b)<=800 &&
                bridges.Ground.ContainsKey(bridges.Cell(a)) && bridges.Ground.ContainsKey(bridges.Cell(b))){
                var crossing=new BridgePath();
                if(BridgeSection(a,b,mode,current,startHeight,endHeight,crossing)){
                    lock(searchLock){
                        var route=FineResult(crossing.Points,mode,new HashSet<PointF>(),crossing.Layers);
                        route.BridgeLayers=crossing.Layers.ToArray();route.PlayerPoint=a;route.TargetPoint=b;
                        return route;
                    }
                }
            }
            var first=FindUnlayered(a,b,mode,current);
            if(bridges==null||!valid)return first;
            return ApplyBridgeLayers(first,a,b,mode,current,startHeight,endHeight);
        }
        RoadRoute FindUnlayered(PointF a,PointF b,RoadRouteMode mode,Func<bool> current) {
            RoadRoute first=FindBaseRoute(a,b,mode);
            if(first.Success||!isLoaded||worldGrade==null||mode==RoadRouteMode.Walking||
                !Enum.IsDefined(typeof(RoadRouteMode),mode)||!Finite(a.X)||!Finite(a.Y)||!Finite(b.X)||!Finite(b.Y)||
                Math.Min(a.X,a.Y)<0||Math.Min(b.X,b.Y)<0||Math.Max(a.X,a.Y)>=1||Math.Max(b.X,b.Y)>=1)return first;
            while(!Monitor.TryEnter(fineGate,50))if(current!=null&&!current())return first;
            try {
                if(current!=null&&!current())return first;
                // A cancelled query leaves its answer in the pipe. Finish reading it instead of
                // killing the worker, so cancelling does not cost a new interpreter start-up.
                if(fineSession!=null&&fineSession.Pending)DrainFine(current);
                if(fineSession==null)fineSession=new FineSession();
                var timeout=Stopwatch.StartNew();
                var cues=new HashSet<PointF>();
                fineSession.Send(mode+" "+FinePoint(a).Replace(',',' ')+" "+FinePoint(b).Replace(',',' '));
                fineSession.Pending=true;fineSession.Clock=timeout;
                for(;;) {
                    string line=fineSession.Receive(current,timeout);
                    if(line=="NONE"){fineSession.Pending=false;return first;}
                    if(line.StartsWith("BASE ",StringComparison.Ordinal)) {
                        if(current!=null&&!current()){fineSession.Send("-");throw new OperationCanceledException();}
                        var fields=line.Split(' ');
                        if(fields.Length!=5)throw new InvalidDataException("Fine connector query");
                        var route=FindBaseRoute(FineParse(fields[1],fields[2]),FineParse(fields[3],fields[4]),mode);
                        if(!route.Success){fineSession.Send("-");continue;}
                        if(route.JunctionIndices!=null)foreach(int i in route.JunctionIndices)
                            if(i>0&&i<route.Polyline.Length-1)cues.Add(route.Polyline[i]);
                        fineSession.Send(string.Join(";",route.Polyline.Select(FinePoint)));
                        continue;
                    }
                    if(!line.StartsWith("OK ",StringComparison.Ordinal))throw new InvalidDataException("Fine response");
                    fineSession.Pending=false;
                    if(current!=null&&!current())return first;
                    var path=new List<PointF>();
                    foreach(string item in line.Substring(3).Split(';')) {
                        var xy=item.Split(',');if(xy.Length!=2)throw new InvalidDataException("Fine geometry");
                        var p=FineParse(xy[0],xy[1]);
                        if(path.Count==0||p!=path[path.Count-1])path.Add(p);
                    }
                    if(path.Count==0||path[0]!=a||path[path.Count-1]!=b)throw new InvalidDataException("Fine endpoints");
                    lock(searchLock)return FineResult(path,mode,cues);
                }
            } catch(Exception ex) {
                // Cancelled: the worker keeps running and its pending answer is drained next time.
                if(ex is OperationCanceledException&&fineSession!=null&&fineSession.Pending)return first;
                if(fineSession!=null){fineSession.Dispose();fineSession=null;}
                if(!(ex is OperationCanceledException))Program.LogException("Fine routing",ex);
                return first;
            } finally {Monitor.Exit(fineGate);}
        }
        // Reads the rest of a cancelled conversation; connector requests are declined so the
        // worker finishes quickly. Cancellation leaves it pending, and the original 90 s limit holds.
        void DrainFine(Func<bool> current) {
            var session=fineSession;
            while(session.Pending) {
                string line=session.Receive(current,session.Clock);
                if(line=="NONE"||line.StartsWith("OK ",StringComparison.Ordinal)){session.Pending=false;break;}
                if(!line.StartsWith("BASE ",StringComparison.Ordinal))throw new InvalidDataException("Fine response");
                session.Send("-");
            }
        }
        RoadRoute FineResult(List<PointF> path,RoadRouteMode mode,HashSet<PointF> cues,List<int> layers=null) {
            // Callers read layers back after this call, so both lists are cleaned in place together.
            if(layers!=null)RemoveBridgeBacktracks(path,layers);
            // Junction cues come from the finished path itself: the fine worker's own sections
            // used to have none (only the base-road connectors it asked for carried cues).
            int[] layerCues = BuildRouteJunctionIndices(path, false, false, layers);
            var r=new RoadRoute{Success=true,Mode=mode,PlayerPoint=path[0],TargetPoint=path[path.Count-1],Polyline=path.ToArray()};
            var indices=new List<int>();var fine=levels[LevelFine];bool road=false;double lastRoad=0;
            var overlay=trailOverlay==null?null:trailOverlay.Fine;
            for(int i=1;i<path.Count;i++) {
                PointF a=path[i-1],b=path[i];double len=RoadRouter.DistanceMeters(a,b);
                int steps=Math.Max(1,(int)Math.Ceiling(len/2));double slice=len/steps;
                for(int j=0;j<steps;j++){
                    double t=(j+.5)/steps;
                    var sample=new PointF((float)(a.X+(b.X-a.X)*t),(float)(a.Y+(b.Y-a.Y)*t));
                    int id=ClampCell((int)(sample.Y*fine.Height),fine.Height)*fine.Width+ClampCell((int)(sample.X*fine.Width),fine.Width);
                    byte cost=TrailCost(overlay,id,fine.Data[id]);
                        if(layers!=null){
                            BridgeGround ground;
                            if(layers[i-1]>0||layers[i]>0)cost=CostPaved;
                            else if(bridges.Ground.TryGetValue(id,out ground))cost=ground.Cost;
                        }
                    if(cost==CostBlocked||cost==CostWater||cost==CostUndefined)cost=CostRough;
                    if(cost==CostPaved||cost==CostDirt){
                        if(!road){road=true;r.EntryDistanceMeters=r.TotalDistanceMeters+j*slice;r.RoadEntryPoint=sample;}
                        r.RoadExitPoint=sample;lastRoad=r.TotalDistanceMeters+(j+1)*slice;
                    }
                    if(cost==CostPaved)r.PavedDistanceMeters+=slice;else if(cost==CostDirt)r.DirtDistanceMeters+=slice;else r.UnknownDistanceMeters+=slice;
                    r.EstimatedSeconds+=slice/TravelSpeedFor(mode,cost,TrailMultiplier(overlay,id));
                }
                r.TotalDistanceMeters+=len;
                if(i<path.Count-1&&cues.Contains(b))indices.Add(i);
            }
            r.RoadDistanceMeters=r.PavedDistanceMeters+r.DirtDistanceMeters;
            if(road)r.ExitDistanceMeters=Math.Max(0,r.TotalDistanceMeters-lastRoad);
            else {r.RoadEntryPoint=r.PlayerPoint;r.RoadExitPoint=r.TargetPoint;r.EntryDistanceMeters=r.TotalDistanceMeters;}
            r.JunctionIndices=layerCues ?? indices.ToArray();return r;
        }
        // A Windows job owns both the portable interpreter and its raster worker, including on abrupt map exit.
        sealed class FineSession:IDisposable {
            readonly string work;
            Process process; SafeFileHandle job;
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
            [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetInformationJobObject(SafeFileHandle job,int kind,IntPtr limits,uint size);
            [DllImport("kernel32.dll",SetLastError=true)]static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
            [StructLayout(LayoutKind.Sequential)]struct BasicLimits {
                public long processTime,jobTime;public uint flags;public UIntPtr minWorking,maxWorking;
                public uint maxProcesses;public UIntPtr affinity;public uint priority,scheduling;
            }
            [StructLayout(LayoutKind.Sequential)]struct Limits {
                public BasicLimits basic;public ulong a,b,c,d,e,f;public UIntPtr g,h,i,j;
            }
            internal FineSession(){
                string root=Path.Combine(Path.GetDirectoryName(typeof(GridRouter).Assembly.Location),"fine");
                string runtime=Path.Combine(root,@"runtime\python.exe");
                if(!File.Exists(runtime))throw new FileNotFoundException("Fine routing runtime",runtime);
                work=Path.Combine(Program.UserDataDirectory,"fine-work",Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(work);
                try {
                    job=CreateJobObject(IntPtr.Zero,null);
                    var lim=new Limits();lim.basic.flags=0x2000;
                    int size=Marshal.SizeOf(lim);IntPtr buf=Marshal.AllocHGlobal(size);
                    try {Marshal.StructureToPtr(lim,buf,false);
                        if(job.IsInvalid||!SetInformationJobObject(job,9,buf,(uint)size))throw new System.ComponentModel.Win32Exception();
                    } finally {Marshal.FreeHGlobal(buf);}
                    var info=new ProcessStartInfo(runtime,"-B -I -u serve.py \""+work+"\""){
                        WorkingDirectory=root,CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true
                    };
                    info.EnvironmentVariables["TEMP"]=work;info.EnvironmentVariables["TMP"]=work;
                    info.EnvironmentVariables["OPENBLAS_NUM_THREADS"]="1";info.EnvironmentVariables["OMP_NUM_THREADS"]="1";
                    process=Process.Start(info);
                    if(!AssignProcessToJobObject(job,process.Handle))throw new System.ComponentModel.Win32Exception();
                    process.PriorityClass=ProcessPriorityClass.BelowNormal;
                    AppDomain.CurrentDomain.ProcessExit+=OnExit;
                } catch {Dispose();throw;}
            }
            void OnExit(object sender,EventArgs e){Dispose();}
            // A query was sent and its final OK/NONE line has not been read yet.
            internal bool Pending;
            internal Stopwatch Clock;
            // An unfinished read survives a cancellation, so no output line is ever lost.
            Task<string> read;
            internal void Send(string s){process.StandardInput.WriteLine(s);process.StandardInput.Flush();}
            internal string Receive(Func<bool> current,Stopwatch elapsed) {
                if(read==null)read=process.StandardOutput.ReadLineAsync();
                while(!read.Wait(50)){
                    if(current!=null&&!current())throw new OperationCanceledException();
                    if(elapsed.Elapsed.TotalSeconds>90)throw new TimeoutException("Fine routing timed out");
                }
                string line=read.Result;read=null;
                if(line==null)throw new EndOfStreamException("Fine routing stopped");
                return line;
            }
            public void Dispose(){
                lock(this){
                    AppDomain.CurrentDomain.ProcessExit-=OnExit;
                    if(job!=null){job.Dispose();job=null;}
                    if(process!=null){
                        try {if(!process.HasExited){process.Kill();process.WaitForExit(750);}}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                        process.Dispose();process=null;
                    }
                    try{foreach(string file in Directory.GetFiles(work,"work.*"))File.Delete(file);Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
    }
}
