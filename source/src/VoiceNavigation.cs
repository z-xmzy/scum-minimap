using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ScumMiniMap {
    internal static class VoicePacks {
        internal const string DefaultName="Lyan (Female US)";
        internal const string RussianName="Mira (Russian)";
        internal const string GermanName="Mila (German)";
        internal const string SpanishName="Isabel (Spanish Argentine)";
        internal const string FinnishName="Noora (Suomi)";
        internal const string LithuanianName="Ona (Lietuvių)";
        internal const string SwahiliName="Zuri (Kiswahili)";
        internal const string ChineseName="晓晓 (中文)";
        internal static readonly string[] BundledNames={DefaultName,RussianName,GermanName,SpanishName,FinnishName,LithuanianName,SwahiliName,ChineseName};
        static bool DistanceOnly(string name) { return name==RussianName || name==GermanName || name==FinnishName || name==LithuanianName || name==SwahiliName || name==ChineseName; }
        // Chinese interfaces start with the Mandarin navigator; every other language keeps the English default.
        internal static string DefaultFor(string languageCode) {
            return languageCode!=null && languageCode.StartsWith("zh",StringComparison.OrdinalIgnoreCase)?ChineseName:DefaultName;
        }
        internal static string[] RequiredClips(string name) { return Clips.Where(clip=>clip!="11_in.mp3" || !DistanceOnly(name)).ToArray(); }
        internal static string[] Compose(string voiceName,IEnumerable<string> clips) {
            // Russian «В» and German north-specific examples are not reusable
            // distance prefixes. Finnish, Lithuanian, Swahili and Chinese distance clips
            // already include their language's equivalent of the distance prefix.
            // Those voices say the distance followed by action.
            return clips.Where(clip=>!DistanceOnly(voiceName) || clip!="11_in.mp3").ToArray();
        }
        internal const string RecalculatingClip="13_recalculating.mp3";
        // "您已偏航，请掉头": the wrong-way warning when the pack has it (otherwise "请掉头").
        internal const string OffRouteClip="17_off_route.mp3";
        internal static bool IsClip(string name) {
            return Clips.Contains(name) || name==RecalculatingClip || name==OffRouteClip || IsSurfaceClip(name) || Array.IndexOf(SentenceClips,name)>=0;
        }
        // Optional surface-change clips ("进入大路", "进入小路", "进入越野路段"). Packs without all three
        // stay valid and simply give no surface cues.
        internal static readonly string[] SurfaceClips={"14_onto_paved.mp3","15_onto_dirt.mp3","16_off_road.mp3"};
        internal static string SurfaceClip(RoadSurface kind) { return SurfaceClips[SurfaceIndex(kind)]; }
        internal static int SurfaceIndex(RoadSurface kind) { return kind==RoadSurface.Paved?0:kind==RoadSurface.Dirt?1:2; }
        internal static bool IsSurfaceClip(string name) { return name!=null && Array.IndexOf(SurfaceClips,name)>=0; }
        internal static bool HasSurfaceClips(string directory) {
            return directory!=null && SurfaceClips.All(clip=>File.Exists(Path.Combine(directory,clip)));
        }
        // Optional whole-sentence junction prompts. Only two prompts per junction:
        //   n_200_j_left_dirt.mp3     = "前方两百米路口左转进入小路"
        //   n_200_x_straight_paved.mp3 = "前方两百米十字路口直行进入大路" (crossroads: no off-road variant)
        //   n_0_j_right_offroad.mp3   = "即将右转进入越野路段"
        // A clip without the surface part ("前方两百米路口左转") serves routes without surface data.
        // s_0_<surface>.mp3 = "即将进入小路" for a surface change away from any junction.
        internal const int SentenceDistance=200;
        static readonly string[] SentenceActions={"left","right","straight"};
        static readonly string[] SentenceSurfaces={"paved","dirt","offroad"};
        internal static readonly string[] SentenceClips=BuildSentenceClips();
        static string[] BuildSentenceClips() {
            var names=new List<string>();
            foreach(string stage in new[]{"200_j","200_x","0_j"})
                foreach(string action in SentenceActions) {
                    names.Add("n_"+stage+"_"+action+".mp3");
                    foreach(string surface in SentenceSurfaces)
                        if(stage!="200_x" || surface!="offroad") names.Add("n_"+stage+"_"+action+"_"+surface+".mp3");
                }
            foreach(string surface in SentenceSurfaces) names.Add("s_0_"+surface+".mp3");
            return names.ToArray();
        }
        internal static bool HasSentenceClips(string directory) {
            return directory!=null && SentenceClips.All(clip=>File.Exists(Path.Combine(directory,clip)));
        }
        // surface: 0 paved, 1 dirt, 2 off-road, -1 unknown. action: Left, Right or Straight.
        internal static string Sentence(int stage,bool crossroads,JunctionAction action,int surface) {
            int a=action==JunctionAction.Left?0:action==JunctionAction.Right?1:action==JunctionAction.Straight?2:-1;
            if(a<0 || (stage!=0 && stage!=SentenceDistance)) return null;
            string kind=stage!=0 && crossroads && surface!=2?"x":"j";
            return "n_"+stage+"_"+kind+"_"+SentenceActions[a]+(surface>=0 && surface<=2?"_"+SentenceSurfaces[surface]:"")+".mp3";
        }
        internal static string SurfaceSentence(int surface) { return surface>=0 && surface<=2?"s_0_"+SentenceSurfaces[surface]+".mp3":null; }
        internal static readonly string[] Clips={"01_500_meters.mp3","02_250_meters.mp3","03_100_meters.mp3","04_50_meters.mp3",
            "05_continue_straight.mp3","06_turn_left.mp3","07_turn_right.mp3","08_keep_left.mp3","09_keep_right.mp3",
            "10_make_a_u_turn.mp3","11_in.mp3","12_you_have_arrived.mp3"};
        internal static string[] Discover(string root) {
            if(!Directory.Exists(root)) return new string[0];
            return Directory.GetDirectories(root).Where(dir=>RequiredClips(Path.GetFileName(dir)).All(file=>File.Exists(Path.Combine(dir,file))))
                .Select(Path.GetFileName).OrderBy(name=>name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        // True when the file already holds exactly the bytes of the stream; the stream is rewound.
        internal static bool SameContent(string path,Stream source) {
            try {
                if(!File.Exists(path) || new FileInfo(path).Length!=source.Length) return false;
                byte[] a=new byte[65536],b=new byte[65536];
                using(FileStream file=File.OpenRead(path)) {
                    while(true) {
                        int n=source.Read(a,0,a.Length);
                        if(n==0) return file.Read(b,0,1)==0;
                        int m=0; while(m<n) { int r=file.Read(b,m,n-m); if(r==0) return false; m+=r; }
                        for(int i=0;i<n;i++) if(a[i]!=b[i]) return false;
                    }
                }
            // A file that cannot be read right now (held open elsewhere) could not be replaced
            // either: leave it, as the old size-only check did.
            } catch(IOException) { return true; } catch(UnauthorizedAccessException) { return true; }
            finally { source.Position=0; }
        }
        internal static void InstallBundled(string root) {
            Assembly assembly=typeof(VoicePacks).Assembly;
            foreach(string resource in assembly.GetManifestResourceNames()) {
                if(!resource.StartsWith("voice-navigation/",StringComparison.Ordinal)) continue;
                string[] parts=resource.Split('/');
                if(parts.Length!=3 || parts[1]!=Path.GetFileName(parts[1]) || !IsClip(parts[2])) continue;
                string directory=Path.Combine(root,parts[1]); Directory.CreateDirectory(directory);
                string path=Path.Combine(directory,parts[2]);
                using(Stream source=assembly.GetManifestResourceStream(resource)) {
                    // Replace a bundled clip that a newer build changed; identical clips are left alone.
                    // Compared by content: a re-recorded clip of the same duration has the same size.
                    if(SameContent(path,source)) continue;
                    // One clip that cannot be replaced (read-only, in use) must not stop the rest.
                    try { using(FileStream destination=File.Create(path)) source.CopyTo(destination); }
                    catch(IOException) { } catch(UnauthorizedAccessException) { }
                }
            }
        }
    }

    // MCI can block while opening an MP3. Keep every audio call off the rendering/input thread.
    internal sealed class VoicePlayer:IDisposable {
        [DllImport("winmm.dll",CharSet=CharSet.Unicode)] static extern int mciSendString(string command,StringBuilder result,int size,IntPtr callback);
        readonly string alias="scumvoice"+Guid.NewGuid().ToString("N");
        readonly object gate=new object();
        readonly System.Threading.AutoResetEvent wake=new System.Threading.AutoResetEvent(false);
        readonly System.Threading.Thread worker;
        string[] pending;
        int generation,pendingVolume;
        bool disposed;
        volatile bool busy;
        volatile string lastError;
        internal int Volume=80;
        internal string LastError { get { return lastError; } }
        internal bool Busy { get { return busy; } }
        internal bool WaitForExit(int milliseconds) { return worker.Join(milliseconds); }
        internal VoicePlayer() {
            worker=new System.Threading.Thread(Run) { IsBackground=true,Name="MiniMap voice playback" };
            worker.SetApartmentState(System.Threading.ApartmentState.STA);
            worker.Start();
        }
        void Command(string command) {
            int error=mciSendString(command,null,0,IntPtr.Zero);
            if(error!=0) throw new InvalidOperationException("Audio playback error "+error+".");
        }
        int PlaybackTime(string field) {
            var value=new StringBuilder(32);int milliseconds;
            return mciSendString("status "+alias+" "+field,value,value.Capacity,IntPtr.Zero)==0&&int.TryParse(value.ToString(),System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out milliseconds)?milliseconds:-1;
        }
        bool Cancelled(int version) { lock(gate) return disposed || generation!=version; }
        internal void Speak(string directory,IEnumerable<string> clips) {
            string[] names=VoicePacks.Compose(Path.GetFileName(directory),clips);
            if(names.Any(name=>!VoicePacks.IsClip(name))) return;
            string[] paths=names.Select(name=>Path.Combine(directory,name)).ToArray();
            lock(gate) {
                if(disposed) return;
                generation++; pending=paths; pendingVolume=Volume; lastError=null; busy=paths.Length>0;
                wake.Set();
            }
        }
        void Run() {
            Application.OleRequired();
            try {
                while(true) {
                    wake.WaitOne();
                    string[] files; int version,volume;
                    lock(gate) {
                        if(disposed) break;
                        files=pending; pending=null; version=generation; volume=pendingVolume;
                    }
                    if(files==null) continue;
                    try {
                        foreach(string path in files) {
                            if(Cancelled(version)) break;
                            bool open=false;
                            try {
                                if(!File.Exists(path)) throw new FileNotFoundException("Voice clip missing.",path);
                                Command("open \""+path+"\" type mpegvideo alias "+alias); open=true;
                                if(Cancelled(version)) break;
                                Command("set "+alias+" time format milliseconds");int length=PlaybackTime("length");
                                Command("setaudio "+alias+" volume to "+(Math.Max(0,Math.Min(100,volume))*10));
                                Command("play "+alias);
                                DateTime until=DateTime.UtcNow.AddSeconds(20);
                                while(!Cancelled(version)) {
                                    Application.DoEvents(); // Pump only the audio thread's native driver messages.
                                    StringBuilder mode=new StringBuilder(32);
                                    if(mciSendString("status "+alias+" mode",mode,mode.Capacity,IntPtr.Zero)!=0)
                                        throw new InvalidOperationException("Voice playback status failed.");
                                    if(mode.ToString().Equals("stopped",StringComparison.OrdinalIgnoreCase)) break;
                                    // Some MCI decoders keep reporting "playing" at EOF.
                                    // The actual playback position still reaches the clip length.
                                    if(length>0&&PlaybackTime("position")>=length)break;
                                    if(DateTime.UtcNow>until) throw new TimeoutException("Voice clip timed out.");
                                    // Do not consume the request signal here; the next outer iteration owns it.
                                    System.Threading.Thread.Sleep(20);
                                }
                            } finally { if(open) mciSendString("close "+alias,null,0,IntPtr.Zero); }
                        }
                    } catch(Exception ex) {
                        bool report;lock(gate) { report=!disposed&&generation==version;if(report)lastError=ex.Message; }
                        if(report)Program.LogException("VoiceNavigation",ex);
                    } finally { lock(gate) { if(generation==version) busy=false; } }
                }
            } finally { wake.Dispose(); }
        }
        internal void Stop() {
            // The sampler calls this every frame while nothing is being said;
            // only wake the audio thread when there is something to cancel.
            lock(gate) { if(disposed || (!busy && pending==null)) return; generation++; pending=null; busy=false; wake.Set(); }
        }
        public void Dispose() {
            lock(gate) { if(disposed) return; disposed=true; generation++; pending=null; busy=false; wake.Set(); }
        }
    }
    internal sealed class VoiceCue {
        internal PointF Point;
        internal double Distance;
        // The clip naming the action in the piece-by-piece phrase: a turn, "continue straight",
        // a U-turn or a surface change.
        internal string Action;
        // A surface change right after the turn is spoken with it: "左转" + "进入小路".
        internal string Suffix;
        internal PointF SuffixPoint;
        // A junction decision: a turn, a fork, or straight on across a crossroads.
        internal bool Junction;
        internal JunctionAction Turn=JunctionAction.None;
        internal bool Crossroads;
        // The road after the junction or surface change: 0 paved, 1 dirt, 2 off-road, -1 unknown.
        internal int SurfaceAfter=-1;
    }
    internal sealed class VoiceNavigator {
        sealed class Spoken { internal PointF Point; internal string Action; internal int Stage; }
        // The entries the latest phrase added: forgotten again when that phrase is cut off.
        readonly List<Spoken> lastAnnounced=new List<Spoken>();
        DateTime lastAnnouncedAt=DateTime.MinValue;
        // Playback was stopped part way (chat opened, game left): the cut phrase may be
        // announced again once guidance resumes, instead of counting as heard.
        internal void ForgetUnfinished(DateTime now) {
            if((now-lastAnnouncedAt).TotalSeconds<8 && lastAnnounced.Count>0) {
                foreach(var item in lastAnnounced) spoken.Remove(item);
                // The phrase was cut, so its pause before the next phrase does not apply either.
                lastSpoken=DateTime.MinValue;
            }
            lastAnnounced.Clear();
        }
        readonly List<Spoken> spoken=new List<Spoken>();
        readonly Dictionary<string,JunctionInfo> junctions=new Dictionary<string,JunctionInfo>();
        DateTime lastSpoken=DateTime.MinValue,lastWrongWarning=DateTime.MinValue;
        RoadRoute route;
        PointF[] path;
        double[] distances;
        int junctionOffset;
        int deviationSamples;
        PointF deviationPoint;
        DateTime deviationSince=DateTime.MinValue;
        bool outsideCorridor;
        PointF previousPlayer;
        int previousSegment;
        bool hasPrevious;
        DateTime previousTime;
        double backwardsMetres;
        bool continueSpoken;
        VoiceCue previousCue;
        internal VoiceCue CurrentCue { get; private set; }
        // The next real turn, even while a surface cue comes first; the auto zoom follows it.
        internal VoiceCue CurrentTurn { get; private set; }
        // Set when the selected voice pack has the surface clips.
        internal bool SurfaceCues;
        // Set when the selected voice pack has the whole-sentence junction prompts (Chinese):
        // each junction is then announced only at 200 m and just before it.
        internal bool Sentences;
        internal bool NeedsReroute { get; private set; }
        internal bool WrongWay { get; private set; }
        internal double Speed { get; private set; }
        double nearest,along;
        int nearestSegment;
        double previousAlong;
        PointF projectedPlayer;
        bool hasProjection;
        // Packs without the sentences keep their 250 m distance clip as the early prompt.
        internal int FarStage { get { return Sentences?VoicePacks.SentenceDistance:250; } }
        internal void Reset() {
            spoken.Clear(); route=null; path=null; lastSpoken=lastWrongWarning=DateTime.MinValue;
            hasPrevious=false; backwardsMetres=0; previousCue=CurrentCue=CurrentTurn=null;
            NeedsReroute=WrongWay=false; Speed=0; continueSpoken=false;
            deviationSamples=0; deviationSince=DateTime.MinValue; outsideCorridor=false;
            hasProjection=false;
        }
        internal void RouteReplaced() {
            route=null; previousCue=CurrentCue=CurrentTurn=null; spoken.Clear(); lastSpoken=DateTime.MinValue;
            hasPrevious=false; backwardsMetres=0; WrongWay=NeedsReroute=false; continueSpoken=false;
            deviationSamples=0; deviationSince=DateTime.MinValue; outsideCorridor=false;
            hasProjection=false;
        }
        static double SegmentProjection(PointF p,PointF a,PointF b,out double t) {
            double dx=(b.X-a.X)*15216.18,dy=(b.Y-a.Y)*15236.18;
            double px=(p.X-a.X)*15216.18,py=(p.Y-a.Y)*15236.18;
            t=dx*dx+dy*dy<.0001?0:Math.Max(0,Math.Min(1,(px*dx+py*dy)/(dx*dx+dy*dy)));
            return Math.Sqrt((px-dx*t)*(px-dx*t)+(py-dy*t)*(py-dy*t));
        }
        internal static string Turn(double degrees) {
            if(Math.Abs(degrees)<15) return null;
            if(Math.Abs(degrees)>=150) return VoicePacks.Clips[9];
            // A branch decision is a turn. Keep-left/right requires lane/fork metadata we do not have.
            return VoicePacks.Clips[degrees<0?5:6];
        }
        static string ActionClip(JunctionAction action) {
            switch(action) {
                case JunctionAction.Left: return VoicePacks.Clips[5];
                case JunctionAction.Right: return VoicePacks.Clips[6];
                case JunctionAction.UTurn: return VoicePacks.Clips[9];
                default: return VoicePacks.Clips[4];
            }
        }
        PointF At(double distance) {
            if(distance<=0) return path[0];
            for(int i=1;i<path.Length;i++) if(distances[i]>=distance) {
                double length=distances[i]-distances[i-1];
                double t=length<.001?0:(distance-distances[i-1])/length;
                return new PointF((float)(path[i-1].X+(path[i].X-path[i-1].X)*t),(float)(path[i-1].Y+(path[i].Y-path[i-1].Y)*t));
            }
            return path[path.Length-1];
        }
        // The router's view of this junction for the way the route passes it. Cached across the
        // trimmed copies of a route (positions are stable); bounded so long drives do not grow it.
        JunctionInfo Describe(PointF before,PointF at,PointF after,int layer) {
            string key=Key(before)+"|"+Key(at)+"|"+Key(after)+"|"+layer;
            JunctionInfo info;
            if(junctions.TryGetValue(key,out info)) return info;
            if(junctions.Count>512) junctions.Clear();
            info=NavigationRouter.DescribeJunction(before,at,after,layer);
            junctions[key]=info;
            return info;
        }
        static string Key(PointF p) {
            return ((int)Math.Round(p.X*15216.18/2)).ToString(System.Globalization.CultureInfo.InvariantCulture)+","+((int)Math.Round(p.Y*15236.18/2)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        // Road kind at a distance along the path: 0 paved, 1 dirt, 2 off-road, -1 unknown.
        int SurfaceAt(RoadRoute current,double distance) {
            double[] arcs=current.SurfaceArcs; RoadSurface[] kinds=current.SurfaceKinds;
            if(arcs==null || kinds==null || arcs.Length==0 || arcs.Length!=kinds.Length) return -1;
            double arc=distance-distances[junctionOffset];
            int k=0;
            while(k+1<arcs.Length && arcs[k+1]<=arc) k++;
            return VoicePacks.SurfaceIndex(kinds[k]);
        }
        internal VoiceCue NextCue(RoadRoute current,PointF player) {
            NeedsReroute=false; CurrentCue=CurrentTurn=null; outsideCorridor=false;
            if(current==null || !current.Success || current.Polyline==null || current.Polyline.Length<2) return null;
            if(!Object.ReferenceEquals(route,current)) {
                route=current;
                hasProjection=false;
                var complete=new List<PointF>(); junctionOffset=0;
                // Polyline contains the road section; the renderer also draws these connectors.
                if(current.BridgeLayers==null && current.EntryDistanceMeters>15 && RoadRouter.DistanceMeters(current.PlayerPoint,current.Polyline[0])>1) {
                    complete.Add(current.PlayerPoint); junctionOffset=1;
                }
                complete.AddRange(current.Polyline);
                if(current.BridgeLayers==null && current.ExitDistanceMeters>15 && RoadRouter.DistanceMeters(current.TargetPoint,current.Polyline[current.Polyline.Length-1])>1)
                    complete.Add(current.TargetPoint);
                path=complete.ToArray();
                distances=new double[path.Length];
                for(int i=1;i<path.Length;i++) distances[i]=distances[i-1]+RoadRouter.DistanceMeters(path[i-1],path[i]);
            }
            nearest=double.MaxValue; along=0; nearestSegment=1;
            double bestContinuity=double.MaxValue;
            double movement=hasProjection?RoadRouter.DistanceMeters(projectedPlayer,player):0;
            bool continuous=hasProjection && movement<100;
            double closest=double.MaxValue;
            for(int i=1;i<path.Length;i++) {
                double t,d=SegmentProjection(player,path[i-1],path[i],out t);
                if(d<closest) closest=d;
            }
            for(int i=1;i<path.Length;i++) {
                double t,d=SegmentProjection(player,path[i-1],path[i],out t);
                double candidateAlong=distances[i-1]+t*(distances[i]-distances[i-1]);
                // A planned hairpin can run back beside its incoming leg. Prefer the projection
                // matching both the GPS fix and the distance advanced since the preceding fix.
                double continuity=continuous?Math.Abs(candidateAlong-(previousAlong+movement))+d:0;
                if(d<=closest+8 && (continuity<bestContinuity || (continuity==bestContinuity && d<nearest))) {
                    nearest=d; along=candidateAlong; nearestSegment=i; bestContinuity=continuity;
                }
            }
            // Deviation is geometric: a continuity preference must not turn a valid
            // position near another part of the route into a false off-route sample.
            outsideCorridor=closest>35;
            if(outsideCorridor) return null;
            nearest=closest;
            previousAlong=along; projectedPlayer=player; hasProjection=true;
            bool router=NavigationRouter.Ready;
            foreach(int junction in current.JunctionIndices ?? new int[0]) {
                int i=junction+junctionOffset;
                if(i<=0 || i>=path.Length-1 || distances[i]<=along+3) continue;
                JunctionAction action; bool crossroads=false;
                if(router) {
                    // The router checks the road arms there: which one the route takes, whether
                    // it is a crossroads, and drops points that are not real junctions after all.
                    int layer=current.BridgeLayers!=null && junction<current.BridgeLayers.Length?current.BridgeLayers[junction]:0;
                    JunctionInfo info=Describe(At(distances[i]-30),path[i],At(distances[i]+30),layer);
                    if(info==null) continue;
                    action=info.Action; crossroads=info.Crossroads;
                    if(action==JunctionAction.None || (action==JunctionAction.Straight && !crossroads)) continue;
                } else {
                    // No world layers (tests, start-up): the route's own shape decides.
                    PointF before=At(distances[i]-35),after=At(distances[i]+35);
                    double ax=(path[i].X-before.X)*15216.18,ay=(path[i].Y-before.Y)*15236.18;
                    double bx=(after.X-path[i].X)*15216.18,by=(after.Y-path[i].Y)*15236.18;
                    double degrees=Math.Atan2(ax*by-ay*bx,ax*bx+ay*by)*180/Math.PI;
                    if(Math.Abs(degrees)<15) continue;
                    action=Math.Abs(degrees)>=150?JunctionAction.UTurn:degrees<0?JunctionAction.Left:JunctionAction.Right;
                }
                CurrentTurn=new VoiceCue { Point=path[i],Distance=distances[i]-along,Action=ActionClip(action),Junction=true,Turn=action,
                    Crossroads=crossroads,SurfaceAfter=SurfaceAt(current,distances[i]+30) };
                break;
            }
            VoiceCue turn=CurrentTurn,surface=SurfaceCues || Sentences?NextSurface(current):null;
            if(surface!=null) {
                if(turn!=null && surface.Distance>=turn.Distance-15 && surface.Distance<=turn.Distance+40) {
                    turn.Suffix=surface.Action; turn.SuffixPoint=surface.Point; turn.SurfaceAfter=surface.SurfaceAfter;
                } else if(turn==null || surface.Distance<turn.Distance) return CurrentCue=surface;
            }
            if(turn!=null) return CurrentCue=turn;
            return CurrentCue=new VoiceCue { Point=path[path.Length-1],Distance=distances[path.Length-1]-along,Action=VoicePacks.Clips[4] };
        }
        // The next change between paved road, dirt road and off-road ahead of the player.
        VoiceCue NextSurface(RoadRoute current) {
            double[] arcs=current.SurfaceArcs; RoadSurface[] kinds=current.SurfaceKinds;
            if(arcs==null || kinds==null || arcs.Length!=kinds.Length) return null;
            // Surface positions are measured from Polyline[0]; the path may start with the entry connector.
            double start=distances[junctionOffset],end=distances[path.Length-1];
            for(int k=1;k<arcs.Length;k++) {
                double arc=arcs[k]+start;
                if(arc<=along+3 || kinds[k]==kinds[k-1]) continue;
                // A change in the last few metres is the destination itself.
                if(arc>=end-15) return null;
                return new VoiceCue { Point=At(arc),Distance=arc-along,Action=VoicePacks.SurfaceClip(kinds[k]),SurfaceAfter=VoicePacks.SurfaceIndex(kinds[k]) };
            }
            return null;
        }
        void TrackMovement(PointF player,DateTime now,bool usableRoute) {
            if(!hasPrevious) { previousPlayer=player; previousTime=now; previousSegment=nearestSegment; hasPrevious=true; return; }
            double travel=RoadRouter.DistanceMeters(previousPlayer,player),dt=(now-previousTime).TotalSeconds;
            if(dt>5 || travel>150) { previousPlayer=player; previousTime=now; previousSegment=nearestSegment; backwardsMetres=0; WrongWay=false; Speed=0; return; }
            if(travel<3 || dt<=0) return;
            Speed=Math.Min(100,travel/dt);
            if(usableRoute && nearest<35) {
                PointF a=path[nearestSegment-1],b=path[nearestSegment];
                double mx=(player.X-previousPlayer.X)*15216.18,my=(player.Y-previousPlayer.Y)*15236.18;
                double dx=(b.X-a.X)*15216.18,dy=(b.Y-a.Y)*15236.18;
                double length=Math.Sqrt(dx*dx+dy*dy);
                double alignment=length<.001?0:(mx*dx+my*dy)/(travel*length);
                // Across a hairpin one fix can land on the outgoing leg while the movement since
                // the last fix still follows the incoming one: only call it wrong way when the
                // movement also runs against the segment the previous fix was on.
                if(alignment<-.6 && previousSegment!=nearestSegment && previousSegment>=1 && previousSegment<path.Length) {
                    PointF pa=path[previousSegment-1],pb=path[previousSegment];
                    double px=(pb.X-pa.X)*15216.18,py=(pb.Y-pa.Y)*15236.18,plength=Math.Sqrt(px*px+py*py);
                    // Only a movement that clearly follows the previous segment forward is excused;
                    // backing through a run of short bends stays wrong way.
                    if(plength>=.001 && (mx*px+my*py)/(travel*plength)>=.5) alignment=0;
                }
                backwardsMetres=alignment<-.6?backwardsMetres+travel:0;
                WrongWay=backwardsMetres>=10;
            } else { WrongWay=false; backwardsMetres=0; }
            previousPlayer=player; previousTime=now; previousSegment=nearestSegment;
        }
        // The prompt for a cue at a stage (0 = just before it, otherwise the early distance).
        string[] Phrase(VoiceCue cue,int stage) {
            bool surfaceOnly=!cue.Junction;
            if(Sentences) {
                if(surfaceOnly) { string clip=VoicePacks.SurfaceSentence(cue.SurfaceAfter); return clip==null?null:new[]{clip}; }
                if(cue.Turn==JunctionAction.UTurn) return stage==0?new[]{VoicePacks.Clips[9]}:null;
                string sentence=VoicePacks.Sentence(stage,cue.Crossroads,cue.Turn,cue.SurfaceAfter);
                return sentence==null?null:new[]{sentence};
            }
            string[] phrase=stage==0?new[]{cue.Action}:new[]{VoicePacks.Clips[10],VoicePacks.Clips[1],cue.Action};
            return cue.Suffix==null?phrase:phrase.Concat(new[]{cue.Suffix}).ToArray();
        }
        internal string[] Update(RoadRoute current,PointF player,DateTime now,bool busy=false) {
            VoiceCue cue=NextCue(current,player);
            if(current==null || !current.Success || current.Polyline==null || current.Polyline.Length<2) {
                outsideCorridor=false; WrongWay=false; backwardsMetres=0;
            }
            if(!outsideCorridor) { deviationSamples=0; deviationSince=DateTime.MinValue; }
            else if(deviationSamples==0 || RoadRouter.DistanceMeters(deviationPoint,player)>=2) {
                if(deviationSamples==0) deviationSince=now;
                deviationPoint=player; deviationSamples++;
            }
            NeedsReroute=outsideCorridor && deviationSamples>=3 && (now-deviationSince).TotalSeconds>=.5;
            TrackMovement(player,now,current!=null && current.Success && current.Polyline!=null && current.Polyline.Length>1);
            if(WrongWay) {
                NeedsReroute=true;
                if((now-lastWrongWarning).TotalSeconds>=12) {
                    lastWrongWarning=now; lastSpoken=now; spoken.Clear(); previousCue=null;
                    // "您已偏航，请掉头"; the player falls back to "请掉头" for packs without it.
                    return new[]{VoicePacks.OffRouteClip};
                }
                return null;
            }
            if(cue==null) return null;
            bool plain=!cue.Junction && !VoicePacks.IsSurfaceClip(cue.Action);
            if(plain || cue.Distance>600) {
                if(!busy) previousCue=cue;
                // "继续直行" once at the start of a long stretch, not every minute and a half.
                if(busy || continueSpoken || (now-lastSpoken).TotalSeconds<90) return null;
                continueSpoken=true; lastSpoken=now; return new[]{VoicePacks.Clips[4]};
            }
            string[] phrase=Announce(cue,now,busy);
            // A surface change shortly ahead must not swallow the next junction's early prompt.
            if(phrase==null && CurrentTurn!=null && !Object.ReferenceEquals(CurrentTurn,cue) && CurrentTurn.Distance<=600) phrase=Announce(CurrentTurn,now,busy);
            if(!busy) previousCue=CurrentTurn ?? cue;
            return phrase;
        }
        string[] Announce(VoiceCue cue,DateTime now,bool busy) {
            // Speech takes about a second and a half: start the early prompt a little ahead.
            double leadDistance=Math.Max(0,cue.Distance-Speed*1.5);
            int stage=-1,far=FarStage;
            bool surfaceOnly=!cue.Junction;
            // Two prompts per junction: at the early distance and just before it. A surface change
            // away from any junction is announced once, just before it.
            if(cue.Distance<=Math.Max(35,Speed*4)) stage=0;
            else if(cue.Junction) {
                bool crossed=previousCue!=null && previousCue.Junction && previousCue.Action==cue.Action && RoadRouter.DistanceMeters(previousCue.Point,cue.Point)<30
                    && previousCue.Distance-Speed*1.5>far && leadDistance<=far && leadDistance>=far*.65;
                if(Math.Abs(leadDistance-far)<=Math.Max(12,far*.08) || crossed) stage=far;
            }
            if(stage<0 || (busy && stage!=0) || (now-lastSpoken).TotalSeconds<(stage==0?.5:1.2)) return null;
            if(surfaceOnly ? spoken.Any(item=>item.Action==cue.Action && RoadRouter.DistanceMeters(item.Point,cue.Point)<60)
                : spoken.Any(item=>item.Action==cue.Action && item.Stage<=stage && RoadRouter.DistanceMeters(item.Point,cue.Point)<30)) return null;
            string[] phrase=Phrase(cue,stage);
            if(phrase==null) return null;
            var announced=new Spoken { Point=cue.Point,Action=cue.Action,Stage=stage };
            spoken.Add(announced); lastAnnounced.Clear(); lastAnnounced.Add(announced); lastAnnouncedAt=now;
            // The surface change spoken with this turn is not announced again on its own.
            if(cue.Suffix!=null) { var suffix=new Spoken { Point=cue.SuffixPoint,Action=cue.Suffix,Stage=0 }; spoken.Add(suffix); lastAnnounced.Add(suffix); }
            while(spoken.Count>256) spoken.RemoveAt(0);
            lastSpoken=now; continueSpoken=false;
            return phrase;
        }
    }
}
