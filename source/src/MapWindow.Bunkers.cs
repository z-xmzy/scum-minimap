using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ScumMiniMap {
    public sealed partial class MapWindow {
        Task<BunkerAtlas> bunkerLoad;
        BunkerTracker bunkerTracker;
        string bunkerError;
        // A floor image that failed to load. Unlike bunkerError (atlas missing), it
        // clears once an image loads or the player leaves, and the floor is retried.
        string bunkerImageError;
        readonly Dictionary<string,DateTime> bunkerImageRetry=new Dictionary<string,DateTime>();
        BunkerFloor displayedBunker;
        string bunkerManualView;
        // The bunker minimap keeps its own saved zoom (Settings > Bunker map), separate
        // from the surface minimap. 1 shows about 30 m across; below 1 shows more.
        internal const float BunkerMiniZoomMin=.25f,BunkerMiniZoomMax=8f;
        float bunkerMiniZoom=1,bunkerFullZoom=1;
        // Settings > Bunker map control; kept in step when zoom keys change the value inside a bunker.
        System.Windows.Forms.NumericUpDown bunkerZoomOption;
        bool syncingBunkerZoom;
        decimal BunkerZoomOptionValue(System.Windows.Forms.NumericUpDown option) {return Math.Max(option.Minimum,Math.Min(option.Maximum,(decimal)Math.Round(bunkerMiniZoom,2)));}
        void SyncBunkerZoomOption() {
            var option=bunkerZoomOption;if(option==null||option.IsDisposed)return;decimal value=BunkerZoomOptionValue(option);if(option.Value==value)return;
            syncingBunkerZoom=true;try {option.Value=value;}finally {syncingBunkerZoom=false;}
        }
        static float ClampBunkerMiniZoom(float value) {return float.IsNaN(value)||float.IsInfinity(value)?1:Math.Max(BunkerMiniZoomMin,Math.Min(BunkerMiniZoomMax,value));}
        PointF bunkerPan;
        bool bunkerFollow=true;
        // All-floors full map: centre the player's own floor rather than the whole bunker. Set each time the full map opens; zooming out at the usual size, or picking "all floors", centres every floor.
        bool bunkerFloorFocus=true;
        readonly Dictionary<string,Task<BitmapSource>> bunkerImages=new Dictionary<string,Task<BitmapSource>>();
        readonly Queue<string> bunkerImageOrder=new Queue<string>();
        internal bool InBunker { get { return bunkerTracker!=null&&bunkerTracker.Current!=null&&mapSidecarPaths.MapId=="default"; } }
        void BeginBunkers() {
            // In-memory hosts (the Add-Type based canonical stability check) have no
            // assembly location, so there are no bunker assets to resolve; leave the
            // atlas unloaded instead of failing window construction on an empty path.
            string location=typeof(MapWindow).Assembly.Location;
            if(string.IsNullOrEmpty(location))return;
            string folder=Path.Combine(Path.GetDirectoryName(location),"assets","bunkers");
            bunkerLoad=Task.Run(()=>BunkerAtlas.Load(folder));
        }
        void ObserveBunker() {
            if(bunkerLoad==null||!bunkerLoad.IsCompleted||position==null)return;
            if(bunkerTracker==null) {
                if(bunkerLoad.IsFaulted) {
                    // Log the load failure once: a missing assets\bunkers folder otherwise only shows as a status suffix.
                    if(bunkerError==null)Program.LogException("BunkerAtlas.Load",bunkerLoad.Exception.GetBaseException());
                    bunkerError=Localization.Get("BunkerUnavailable");return;
                }
                if(bunkerLoad.IsCanceled)return;
                bunkerTracker=new BunkerTracker(bunkerLoad.Result.Floors);
            }
            bunkerTracker.Observe(position.X,position.Y,position.Z,updated);
        }
        // The full map shows every floor of the bunker at once unless one floor is picked.
        internal const string BunkerAllFloorsView="*all";
        bool bunkerAllFloors=true;
        readonly Dictionary<string,Task<Tuple<BunkerFloor,BitmapSource>>> bunkerComposites=new Dictionary<string,Task<Tuple<BunkerFloor,BitmapSource>>>();
        readonly Dictionary<string,DateTime> bunkerCompositeRetry=new Dictionary<string,DateTime>();
        readonly Dictionary<string,int> bunkerCompositeFailures=new Dictionary<string,int>();
        Tuple<BunkerFloor,BitmapSource> BunkerAllFloors(string bunkerId) {
            Task<Tuple<BunkerFloor,BitmapSource>> task;
            DateTime retry;
            if(!bunkerComposites.TryGetValue(bunkerId,out task)) {
                if(bunkerCompositeRetry.TryGetValue(bunkerId,out retry)&&DateTime.UtcNow<retry)return null;
                var views=bunkerLoad.Result.Views.Where(v=>v.BunkerId==bunkerId&&v.Level>0).ToArray();if(views.Length<2)return null;
                if(bunkerComposites.Count>=2)bunkerComposites.Clear();
                task=Task.Run(()=> {var composite=BunkerComposite.Layout(views);return Tuple.Create(composite,BunkerComposite.Paint(composite,LoadBunkerImage));});
                task.ContinueWith(t=> { var ignored=t.Exception; },TaskContinuationOptions.OnlyOnFaulted);
                bunkerComposites.Add(bunkerId,task);
            }
            if(task.IsFaulted) {
                // Fall back to one floor at a time. The failure is logged once and the composite is
                // built again after a pause (a floor image briefly locked by antivirus or an update).
                Program.LogException("BunkerComposite",task.Exception.GetBaseException());
                // 30 s, then longer pauses up to 10 min, so a floor image that stays missing is not
                // repainted and logged every half minute.
                int failures;bunkerCompositeFailures.TryGetValue(bunkerId,out failures);bunkerCompositeFailures[bunkerId]=failures+1;
                bunkerComposites.Remove(bunkerId);bunkerCompositeRetry[bunkerId]=DateTime.UtcNow.AddSeconds(Math.Min(600,30<<Math.Min(failures,5)));
                return null;
            }
            if(task.Status!=TaskStatus.RanToCompletion)return null;
            // Back-off counts only failures in a row.
            bunkerCompositeFailures.Remove(bunkerId);bunkerCompositeRetry.Remove(bunkerId);
            return task.Result;
        }
        static BitmapSource LoadBunkerImage(BunkerFloor floor) {
            byte[] bytes=File.ReadAllBytes(floor.ImagePath);
            using(var sha=SHA256.Create())if(!sha.ComputeHash(bytes).SequenceEqual(floor.ImageHash))throw new InvalidDataException("Bunker image checksum mismatch.");
            using(var stream=new MemoryStream(bytes,false)) {
                var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();
                if(image.PixelWidth!=floor.Width||image.PixelHeight!=floor.Height)throw new InvalidDataException("Bunker image size mismatch.");
                image.Freeze();return ShadeSlopes(floor,image);
            }
        }
        // Floor that is lower or higher than the floor's main level (its largest flat area) is
        // tinted by how far: blues going down, ambers going up, deeper the further. A ramp that
        // loops under or over the corridor then reads as going down or up and stands apart from
        // the level it crosses. Only plain floor (near-white) is tinted; rooms and walls keep theirs.
        static readonly byte[] DownNear={240,222,185},DownFar={185,90,35},UpNear={160,220,245},UpFar={40,140,230}; // B,G,R
        static BitmapSource ShadeSlopes(BunkerFloor floor,BitmapSource image) {
            int w=image.PixelWidth,h=image.PixelHeight;var z=new float[w*h];var bins=new Dictionary<int,int>();
            for(int row=0;row<h;row++)for(int col=0;col<w;col++) {
                float v=floor.CellHeight(row,col);z[row*w+col]=v;if(float.IsNaN(v))continue;
                int bin=(int)Math.Floor(v/10);int count;bins.TryGetValue(bin,out count);bins[bin]=count+1;
            }
            if(bins.Count==0)return image;
            double main=bins.OrderByDescending(pair=>pair.Value).First().Key*10+5;
            var source=new FormatConvertedBitmap(image,System.Windows.Media.PixelFormats.Bgra32,null,0);var pixels=new byte[w*h*4];source.CopyPixels(pixels,w*4,0);bool changed=false;
            for(int i=0;i<w*h;i++) {
                if(float.IsNaN(z[i]))continue;int p=i*4;if(pixels[p]<225||pixels[p+1]<225||pixels[p+2]<225)continue;
                double rise=z[i]-main;if(Math.Abs(rise)<40)continue;
                double t=Math.Min(1,(Math.Abs(rise)-40)/410);var near=rise<0?DownNear:UpNear;var far=rise<0?DownFar:UpFar;
                for(int k=0;k<3;k++)pixels[p+k]=(byte)(near[k]+(far[k]-near[k])*t);changed=true;
            }
            if(!changed)return image;
            var shaded=BitmapSource.Create(w,h,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,w*4);shaded.Freeze();return shaded;
        }
        BitmapSource BunkerImage(BunkerFloor floor) {
            Task<BitmapSource> task;
            DateTime retry;
            if(!bunkerImages.TryGetValue(floor.Id,out task)&&bunkerImageRetry.TryGetValue(floor.Id,out retry)&&DateTime.UtcNow<retry)return null;
            if(task==null) {
                bunkerImageRetry.Remove(floor.Id);
                // Only four decoded floors are retained. Loading and hashing never run on the UI thread.
                while(bunkerImageOrder.Count>=4)bunkerImages.Remove(bunkerImageOrder.Dequeue());
                task=Task.Run<BitmapSource>(()=>LoadBunkerImage(floor));
                // Observe failures even if a rapidly changing floor has evicted the task.
                task.ContinueWith(t=> { var ignored=t.Exception; },TaskContinuationOptions.OnlyOnFaulted);
                bunkerImages.Add(floor.Id,task);bunkerImageOrder.Enqueue(floor.Id);
            }
            if(task.IsFaulted) {
                // Drop the failed load so this floor is read again after a pause (a file
                // briefly locked by antivirus or an update otherwise stayed broken until restart).
                var observed=task.Exception;bunkerImageError=Localization.Get("BunkerUnavailable");
                bunkerImages.Remove(floor.Id);var kept=bunkerImageOrder.Where(id=>id!=floor.Id).ToArray();bunkerImageOrder.Clear();foreach(var id in kept)bunkerImageOrder.Enqueue(id);
                bunkerImageRetry[floor.Id]=DateTime.UtcNow.AddSeconds(10);return null;
            }
            if(task.Status!=TaskStatus.RanToCompletion)return null;
            bunkerImageError=null;return task.Result;
        }
        void ApplyBunker(WpfMapState state,bool tactical) {
            ObserveBunker();
            state.Bunker=null;state.BunkerImage=null;state.BunkerScale=1;state.BunkerCaption=null;state.BunkerCurrentFloor=null;
            BunkerFloor floor=InBunker&&DateTime.UtcNow-updated<TimeSpan.FromSeconds(15)?bunkerTracker.Current:null;
            if(floor==null) { displayedBunker=null;bunkerManualView=null;bunkerImageError=null;if(bunkerError!=null)state.TrackingStatus+=" — "+bunkerError;return; }
            if(displayedBunker==null||displayedBunker.BunkerId!=floor.BunkerId) { bunkerFullZoom=1;bunkerFollow=true;bunkerManualView=null;bunkerFloorFocus=true; }
            floor=bunkerLoad.Result.ViewFor(floor,position.X,position.Y,position.Z);
            state.BunkerCurrentView=floor.Id;state.BunkerCurrentFloor=floor;
            if(tactical&&bunkerManualView!=null)floor=bunkerLoad.Result.Views.FirstOrDefault(v=>v.Id==bunkerManualView&&v.BunkerId==floor.BunkerId)??floor;
            displayedBunker=floor;
            var image=BunkerImage(floor);
            // Keep the world map until a complete, validated floor image is available.
            if(image==null) { state.TrackingStatus+=" — "+(bunkerImageError??bunkerError??Localization.Get("BunkerLoading"));return; }
            state.Bunker=floor;state.BunkerImage=image;
            if(tactical&&bunkerManualView==null&&bunkerAllFloors) {
                var all=BunkerAllFloors(floor.BunkerId);
                if(all!=null) {state.Bunker=all.Item1;state.BunkerImage=all.Item2;}
            }
            state.BunkerScale=tactical?1:1521618.0/3000.0;
            state.Zoom=tactical?bunkerFullZoom:bunkerMiniZoom;state.Opacity=100;
            if(bunkerFollow&&position!=null)bunkerPan=ToMap(BunkerComposite.Place(state.Bunker,floor,position));
            state.Pan=bunkerPan;
            // The player's floor panel on the all-floors view, centred with its title above it.
            var focus=tactical&&bunkerFloorFocus?BunkerComposite.PanelFor(state.Bunker,floor):null;
            if(tactical&&bunkerFollow&&(bunkerFullZoom==1||bunkerManualView!=null))state.Pan=focus!=null
                ?ToMap(new Position { X=(focus.View.MinX+focus.View.MaxX)/2+focus.OffsetX,Y=focus.View.MinY+(focus.View.MaxY-focus.View.MinY)*.55+focus.OffsetY })
                :ToMap(new Position { X=(state.Bunker.MinX+state.Bunker.MaxX)/2,Y=(state.Bunker.MinY+state.Bunker.MaxY)/2 });
            state.BunkerCaption=floor.BunkerId.Replace('_',' ')+" · "+BunkerComposite.Title(floor);
            state.Location=state.BunkerCaption;
            state.Grid=state.GridLabels=false;state.Store=null;state.Route=null;
            BunkerRouteState(state);
            // Existing point markers remain in world coordinates; surface road routes do not describe indoor paths.
        }
        // Squadmates' bunker floors, so a teammate on another floor (or on the surface above)
        // is not drawn as if standing in the next room. Positions are rescored only when they change.
        sealed class PeerLayer {internal double X,Y,Z;internal DateTime At;internal BunkerFloor View;}
        readonly Dictionary<string,PeerLayer> peerLayers=new Dictionary<string,PeerLayer>();
        internal BunkerFloor WpfPeerBunkerView(string key,Position p) {
            if(p==null||key==null||mapSidecarPaths.MapId!="default"||bunkerLoad==null||bunkerLoad.Status!=TaskStatus.RanToCompletion)return null;
            PeerLayer last;peerLayers.TryGetValue(key,out last);
            if(last!=null&&last.X==p.X&&last.Y==p.Y&&last.Z==p.Z)return last.View;
            var atlas=bunkerLoad.Result;var view=atlas.ViewFor(atlas.FindFloor(p.X,p.Y,p.Z),p.X,p.Y,p.Z);
            var next=new PeerLayer {X=p.X,Y=p.Y,Z=p.Z,At=DateTime.UtcNow,View=view};
            // A sample taken on stairs or a ramp can miss every floor; keep the last floor for a
            // few seconds nearby instead of briefly reporting the teammate on the surface.
            if(view==null&&last!=null&&last.View!=null&&next.At-last.At<TimeSpan.FromSeconds(5)&&(p.X-last.X)*(p.X-last.X)+(p.Y-last.Y)*(p.Y-last.Y)<3000.0*3000) {next.View=last.View;next.At=last.At;}
            if(last==null&&peerLayers.Count>=64)peerLayers.Clear();
            peerLayers[key]=next;return next.View;
        }
        internal BunkerFloor[] WpfBunkerViews() {return InBunker?bunkerLoad.Result.Views.Where(v=>v.BunkerId==bunkerTracker.Current.BunkerId).OrderBy(v=>v.Rank).ToArray():new BunkerFloor[0];}
        internal string WpfBunkerViewSelection {get{return bunkerManualView??(bunkerAllFloors&&WpfBunkerViews().Count(v=>v.Level>0)>1?BunkerAllFloorsView:null);}}
        internal void WpfSelectBunkerView(string id) {
            WpfVerifyAccess();bunkerAllFloors=id==BunkerAllFloorsView;bunkerFloorFocus=false;
            bunkerManualView=id!=null&&WpfBunkerViews().Any(v=>v.Id==id)?id:null;bunkerFullZoom=1;bunkerFollow=true;
        }
        // Floors counted from the top (1 = highest), as the all-floors view and the floor list name them.
        internal static int BunkerLevel(BunkerFloor[] views,BunkerFloor view) {return view.Level;}
        string HistoryContext(LocationHistoryPoint sample) {
            if(sample.Context!=null)return sample.Context;
            if(sample.MapId!="default"||sample.WorldPosition==null)return sample.Context=sample.MapId+"/surface";
            if(bunkerLoad!=null&&(bunkerLoad.IsFaulted||bunkerLoad.IsCanceled))return sample.Context=sample.MapId+"/surface";
            if(bunkerLoad==null||bunkerLoad.Status!=TaskStatus.RanToCompletion)return null;
            var p=sample.WorldPosition;var atlas=bunkerLoad.Result;var floor=atlas.FindFloor(p.X,p.Y,p.Z);var view=atlas.ViewFor(floor,p.X,p.Y,p.Z);
            return sample.Context=view==null?"default/surface":"default/"+view.Id;
        }
        sealed class HistoryProjection {internal PointF[] Points;internal PointF[][] Segments;}
        readonly Dictionary<string,HistoryProjection> historyProjections=new Dictionary<string,HistoryProjection>();
        bool cachedHistoryReady;
        internal void WpfHistoryForState(WpfMapState state) {
            string context=mapSidecarPaths.MapId+"/"+(state.Bunker==null?"surface":state.Bunker.Id);
            bool ready=bunkerLoad!=null&&bunkerLoad.Status==TaskStatus.RanToCompletion;
            if(cachedTrailRevision!=locationHistoryRevision||cachedHistoryReady!=ready) {historyProjections.Clear();cachedTrailRevision=locationHistoryRevision;cachedHistoryReady=ready;}
            HistoryProjection projection;
            if(!historyProjections.TryGetValue(context,out projection)) {
                var segments=new List<PointF[]>();var segment=new List<PointF>();LocationHistoryPoint previous=null;
                foreach(var sample in locationHistoryPoints) {
                    bool matches=HistoryContext(sample)==context;
                    bool gap=previous!=null&&((sample.SampledAtUtc-previous.SampledAtUtc).TotalSeconds>30||DestinationSearch.Metres(previous.MapPoint,sample.MapPoint)>200);
                    if(!matches||gap) {if(segment.Count>0)segments.Add(segment.ToArray());segment.Clear();}
                    if(matches)segment.Add(sample.MapPoint);previous=sample;
                }
                if(segment.Count>0)segments.Add(segment.ToArray());projection=new HistoryProjection {Segments=segments.ToArray(),Points=segments.SelectMany(s=>s).ToArray()};historyProjections.Add(context,projection);
            }
            state.Trail=projection.Points;state.TrailSegments=projection.Segments;
        }
        internal static void BunkerRouteState(WpfMapState state) {
            if(state.Bunker==null)return;
            state.Route=null;state.Calculating=state.SquadPlanning=false;
            state.RouteSummary=state.Target==null||state.Position==null?"":DestinationSearch.Distance(DestinationSearch.Metres(ToMap(state.Position),state.Target.Centroid))+" ("+Localization.Get("FieldDirect")+")";
            state.OwnRouteSummary=Localization.Get("FieldDirect");
            state.TravelRoad=state.TravelCalculating=false;state.TravelNote=null;
            state.TravelMeters=state.Target==null||state.Position==null?-1:DestinationSearch.Metres(ToMap(state.Position),state.Target.Centroid);
            state.TravelMinutes=0;
        }
        bool ZoomBunker(bool tactical,int direction) {
            if(displayedBunker==null)return false;
            float factor=(float)Math.Pow(1f+zoomStepPercent/100f,direction);
            if(tactical) {
                // Zooming out at the usual size, centred on the player's floor, centres the whole bunker.
                if(direction<0&&bunkerFloorFocus&&bunkerFullZoom<=1) {bunkerFloorFocus=false;bunkerFollow=true;return true;}
                bunkerFullZoom=Math.Max(1,Math.Min(32,bunkerFullZoom*factor));
            }
            else { bunkerMiniZoom=ClampBunkerMiniZoom(bunkerMiniZoom*factor);SyncBunkerZoomOption(); }
            return true;
        }
        bool PanBunker(PointF point) {
            if(displayedBunker==null)return false;bunkerFollow=false;bunkerPan=point;return true;
        }
    }
    internal static class BunkerComposite {
        // "Level B2" style title, falling back to the generated name or height layer.
        internal static string Title(BunkerFloor floor) { return floor.Stairwell?Localization.Get("BunkerStairwell"):floor.Level>0?Localization.T("BunkerFloorNumber",floor.Level):floor.DisplayName??Localization.T("BunkerHeightLayer",floor.Rank,floor.Count); }
        // Lays every floor of a bunker out in rows (top floor first) with room above each for its
        // title. The top floor keeps its true position, so surface markers still line up with it.
        internal static BunkerFloor Layout(BunkerFloor[] views) {
            var ordered=views.OrderByDescending(v=>v.SurfaceZ).ThenBy(v=>v.Rank).ToArray();
            int n=ordered.Length;
            double tallest=ordered.Max(v=>v.MaxY-v.MinY),widest=ordered.Max(v=>v.MaxX-v.MinX);
            double header=Math.Max(1500,.1*tallest),gap=Math.Max(1500,.08*Math.Max(tallest,widest));
            // Pick the number of floors per row that shows them largest on a wide (16:10) map.
            int columns=1;double best=0;
            for(int c=1;c<=n;c++) {
                double w=0,h=0;
                for(int start=0;start<n;start+=c) {
                    var row=ordered.Skip(start).Take(c).ToArray();
                    w=Math.Max(w,row.Sum(v=>v.MaxX-v.MinX)+gap*(row.Length-1));h+=header+row.Max(v=>v.MaxY-v.MinY)+(start>0?gap:0);
                }
                double fit=Math.Min(1.6/w,1/h);if(fit>best) {best=fit;columns=c;}
            }
            double anchorX=ordered[0].MaxX,anchorY=ordered[0].MaxY;
            var panels=new BunkerPanel[n];double y=0;
            for(int row=0;row*columns<n;row++) {
                double x=0,height=0;
                for(int i=row*columns;i<Math.Min(n,(row+1)*columns);i++) {
                    var v=ordered[i];double rowY=y+(row==0?0:header);
                    panels[i]=new BunkerPanel {View=v,Level=v.Level>0?v.Level:i+1,OffsetX=(anchorX-x)-v.MaxX,OffsetY=(anchorY-rowY)-v.MaxY};
                    x+=v.MaxX-v.MinX+gap;height=Math.Max(height,v.MaxY-v.MinY);
                }
                y+=(row==0?0:header)+height+gap;
            }
            double minX=panels.Min(p=>p.View.MinX+p.OffsetX),maxX=panels.Max(p=>p.View.MaxX+p.OffsetX);
            double minY=panels.Min(p=>p.View.MinY+p.OffsetY),maxY=panels.Max(p=>p.View.MaxY+p.OffsetY)+header;
            double cell=ordered.Max(v=>v.CellSize);
            while(Math.Max((maxX-minX)/cell,(maxY-minY)/cell)>4096)cell*=1.25;
            int width=(int)Math.Ceiling((maxX-minX)/cell),height2=(int)Math.Ceiling((maxY-minY)/cell);
            maxX=minX+width*cell;minY=maxY-height2*cell;
            var labels=new List<BunkerLabel>();
            foreach(var p in panels)foreach(var l in p.View.Labels)
                labels.Add(new BunkerLabel {X=l.X+p.OffsetX,Y=l.Y+p.OffsetY,MinX=l.MinX+p.OffsetX,MaxX=l.MaxX+p.OffsetX,MinY=l.MinY+p.OffsetY,MaxY=l.MaxY+p.OffsetY,Text=l.Text,Colour=l.Colour,Kind=l.Kind,Bounded=l.Bounded,Target=l.Target});
            var first=ordered[0];
            return new BunkerFloor {Id="all:"+first.BunkerId,BunkerId=first.BunkerId,Kind=first.Kind,Rank=1,Count=1,MinX=minX,MaxX=maxX,MinY=minY,MaxY=maxY,SurfaceZ=first.SurfaceZ,CellSize=cell,Width=width,Height=height2,Labels=labels.ToArray(),Panels=panels};
        }
        // Copies each decoded floor image into one transparent picture (nearest pixel; floors are flat colour).
        internal static System.Windows.Media.Imaging.BitmapSource Paint(BunkerFloor composite,Func<BunkerFloor,System.Windows.Media.Imaging.BitmapSource> load) {
            int width=composite.Width,height=composite.Height;var pixels=new byte[width*height*4];
            foreach(var panel in composite.Panels) {
                var v=panel.View;var source=new System.Windows.Media.Imaging.FormatConvertedBitmap(load(v),System.Windows.Media.PixelFormats.Bgra32,null,0);
                int sw=source.PixelWidth,sh=source.PixelHeight;var src=new byte[sw*sh*4];source.CopyPixels(src,sw*4,0);
                int c0=Math.Max(0,(int)((composite.MaxX-(v.MaxX+panel.OffsetX))/composite.CellSize)),c1=Math.Min(width,(int)Math.Ceiling((composite.MaxX-(v.MinX+panel.OffsetX))/composite.CellSize));
                int r0=Math.Max(0,(int)((composite.MaxY-(v.MaxY+panel.OffsetY))/composite.CellSize)),r1=Math.Min(height,(int)Math.Ceiling((composite.MaxY-(v.MinY+panel.OffsetY))/composite.CellSize));
                for(int r=r0;r<r1;r++) {
                    int sy=(int)((v.MaxY+panel.OffsetY-(composite.MaxY-(r+.5)*composite.CellSize))/v.CellSize);if(sy<0||sy>=sh)continue;
                    for(int c=c0;c<c1;c++) {
                        int sx=(int)((v.MaxX+panel.OffsetX-(composite.MaxX-(c+.5)*composite.CellSize))/v.CellSize);if(sx<0||sx>=sw)continue;
                        Buffer.BlockCopy(src,(sy*sw+sx)*4,pixels,(r*width+c)*4,4);
                    }
                }
            }
            var image=System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,width*4);image.Freeze();return image;
        }
        internal static BunkerPanel PanelFor(BunkerFloor shown,BunkerFloor view) {
            if(shown==null||shown.Panels==null||view==null)return null;
            foreach(var panel in shown.Panels)if(panel.View.Id==view.Id)return panel;
            // A stairwell has no panel of its own: it is drawn on the floor nearest its height.
            if(view.BunkerId!=shown.BunkerId)return null;
            return shown.Panels.OrderBy(panel=>Math.Abs(panel.View.SurfaceZ-view.SurfaceZ)).First();
        }
        // Where a world position on the given floor is drawn: moved onto that floor's panel.
        internal static Position Place(BunkerFloor shown,BunkerFloor view,Position p) {
            var panel=PanelFor(shown,view);if(p==null||panel==null)return p;
            return new Position {X=p.X+panel.OffsetX,Y=p.Y+panel.OffsetY,Z=p.Z,Yaw=p.Yaw};
        }
        // A clicked point on a floor's panel back to its real world position.
        internal static bool Unplace(BunkerFloor shown,ref double x,ref double y) {
            if(shown==null||shown.Panels==null)return false;
            foreach(var panel in shown.Panels) {
                var v=panel.View;double px=x-panel.OffsetX,py=y-panel.OffsetY;
                if(px>=v.MinX&&px<v.MaxX&&py>=v.MinY&&py<v.MaxY) {x=px;y=py;return true;}
            }
            return false;
        }
    }
}
