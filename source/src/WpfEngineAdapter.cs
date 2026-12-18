using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.IO;

namespace ScumMiniMap {
    internal sealed class WpfMapState {
        internal BunkerFloor Bunker;
        internal System.Windows.Media.Imaging.BitmapSource BunkerImage;
        internal double BunkerScale=1;
        internal string BunkerCaption;
        internal string BunkerCurrentView;
        internal BunkerFloor BunkerCurrentFloor;
        internal Position Position;
        internal DateTime Updated;
        internal MapZone Target;
        internal RoadRoute Route;
        internal bool Calculating,Grid,Zones,Waypoints,History,Labels,Tracking,Heading,Compass,Status;
        internal int HudWidth,HudHeight,HudLeft,HudTop,PlayerColor,RouteColor,HistoryColor;
        internal bool StatusAbove;
        internal bool RotateMap;
        // The local player is flying an aircraft: draw a plane, not the arrow.
        internal bool Flying;
        internal bool PoiClustering=true;
        internal PoiStyleKind PoiStyle=WpfPoiStyles.Default;
        // With PoiClustering on: false = same-type groups (default), true = the old mixed count circles.
        internal bool PoiGroupAll;
        internal PrivatePositions.Peer[] Peers=new PrivatePositions.Peer[0];
        // Each teammate's bunker floor, parallel to Peers (null on the surface).
        internal BunkerFloor[] PeerViews=new BunkerFloor[0];
        internal BunkerFloor PeerView(PrivatePositions.Peer peer) {int i=Array.IndexOf(Peers,peer);return i>=0&&i<PeerViews.Length?PeerViews[i]:null;}
        internal SharedMapMarker[] SharedMarkers=new SharedMapMarker[0];
        internal SquadRoutePlan SquadPlan,OwnRoutePlan;
        internal SquadRouteDrawing[] OtherRoutePlans=new SquadRouteDrawing[0];
        internal SharedMapMarker[] LocalRoute=new SharedMapMarker[0];
        internal string ActiveSquadRoute,OwnRouteSummary,LocalPeerId;
        internal bool SquadPlanning,SquadNavigating,ActiveSquadShared;
        internal bool GridLabels,SmartLabels;
        internal int GridOpacity,LabelSize;
        internal int ZoneRevision;
        internal ScumMapStore Store;
        internal MapZone[] Saved;
        internal WpfZoneOption[] CustomZones;
        internal bool CustomZonesExpanded;
        internal PointF[] Trail;
        internal PointF[][] TrailSegments;
        internal string Location,Shape,RouteSummary,TrackingStatus;
        // Structured travel figures for the large navigation readout. TravelMeters<0 means no estimate.
        internal double TravelMeters=-1;
        internal int TravelMinutes;
        internal bool TravelRoad,TravelCalculating;
        internal string TravelNote;
        internal bool TrackingPaused;
        internal int Opacity,MapKey,MapScan,ChatKey,CopyKey,CopyModifier;
        internal float Zoom;
        internal PointF Pan;
        internal AppControlBindings Bindings;
    }
    internal sealed class WpfSettingDescriptor { internal string Group,GroupKey;internal int Tab;internal System.Windows.Forms.Control Control; }
    internal sealed class WpfZoneOption { internal MapZone Zone;internal string Key,Layer;internal bool Enabled,LayerEnabled; }
    public sealed partial class MapWindow {
        readonly int wpfOwnerThread=System.Threading.Thread.CurrentThread.ManagedThreadId;
        void WpfVerifyAccess() { if(System.Threading.Thread.CurrentThread.ManagedThreadId!=wpfOwnerThread)throw new InvalidOperationException("Map state belongs to the UI thread."); }
        readonly List<WpfSettingDescriptor> wpfSettings=new List<WpfSettingDescriptor>();
        int wpfDefaultsRevision;
        internal RoadRouteMode wpfRouteMode=RoadRouteMode.Shortest;
        internal RoadRouteMode WpfRouteMode { get { return wpfRouteMode; } }
        internal void WpfSetRouteMode(RoadRouteMode mode) {
            WpfVerifyAccess();if(!Enum.IsDefined(typeof(RoadRouteMode),mode)||mode==wpfRouteMode)return;
            wpfRouteMode=mode;routeGeneration++;activeRoute=null;lastRouteTarget=null;
            if(searchTarget!=null&&position!=null) {
                if(routeCalculating)wpfQueuedTarget=searchTarget;
                else UpdateRouteAsync(ToMap(position),searchTarget);
            }
            lastFrameKey=null;SaveSettings();
        }
        internal bool wpfRotateMap;
        internal ScumMapStore WpfPoiStore { get { return scumMap; } }
        internal bool wpfPoiClustering=true;
        int WpfTacticalOpacityValue { get { return fullMapZoom>1?100:0; } }
        internal void WpfRotate(bool enabled) { wpfRotateMap=enabled;SaveSettings(); }
        internal void WpfPoiClustering(bool enabled) { wpfPoiClustering=enabled;SaveSettings(); }
        internal PoiStyleKind wpfPoiStyle=WpfPoiStyles.Default;
        internal void WpfPoiStyle(PoiStyleKind style) { wpfPoiStyle=style;SaveSettings(); }
        // Marker grouping: none / same type (default) / all. Kept as the old
        // PoiClustering switch plus PoiGrouping, so old settings mean same type.
        internal bool wpfPoiGroupAll;
        internal PoiGrouping WpfPoiGroupingMode { get { return !wpfPoiClustering?PoiGrouping.None:wpfPoiGroupAll?PoiGrouping.All:PoiGrouping.SameType; } }
        internal void WpfPoiGrouping(PoiGrouping grouping) { wpfPoiClustering=grouping!=PoiGrouping.None;if(grouping!=PoiGrouping.None)wpfPoiGroupAll=grouping==PoiGrouping.All;SaveSettings(); }
        internal void WpfDefaultColours() { routeGuidanceColor=OverlayTheme.Route;playerConeColor=OverlayTheme.Accent;routeHistoryColor=Color.FromArgb(164,177,188);SettingsChanged();SaveSettings();WpfRebuildSettings(); }
        readonly HashSet<string> disabledWpfZones=new HashSet<string>(StringComparer.Ordinal);
        sealed class ZoneKeyCache { public ZoneKeyCache() {}internal string Name,Layer,Key;internal PointF[] Points;internal PointF Centre; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MapZone,ZoneKeyCache> zoneKeys=new System.Runtime.CompilerServices.ConditionalWeakTable<MapZone,ZoneKeyCache>();
        internal int wpfZoneRevision;
        int cachedZoneRevision=-1,cachedZoneCount=-1;
        List<MapZone> cachedZoneList;
        MapZone[] cachedVisibleZones;
        WpfZoneOption[] cachedZoneOptions;
        int cachedTrailRevision=-1;
        List<MapZone> appFolderZones=new List<MapZone>();
        IEnumerable<MapZone> WpfAllZones() {
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var zone in zones.Concat(appFolderZones))if(keys.Add(WpfZoneKey(zone)))yield return zone;
        }
        internal void WpfRefreshFolderZones(List<MapZone> value) {
            // Downloaded packs use the default SCUM map coordinates.
            appFolderZones=mapSidecarPaths.MapId!="default"?new List<MapZone>():value;
            SettingsChanged();
        }
        void WpfRefreshZoneCache() {
            if(cachedZoneRevision==wpfZoneRevision&&cachedZoneList==zones&&cachedZoneCount==(zones==null?0:zones.Count))return;
            var all=WpfAllZones().ToArray();
            var visible=all.Where(WpfZoneVisible).ToArray();if(cachedVisibleZones==null||!cachedVisibleZones.SequenceEqual(visible))cachedVisibleZones=visible;
            var options=all.Where(WpfCustomZone).Select(z=>new WpfZoneOption { Zone=z,Key=WpfZoneKey(z),Layer=string.IsNullOrWhiteSpace(z.Layer)?"Default":z.Layer,Enabled=!disabledWpfZones.Contains(WpfZoneKey(z)),LayerEnabled=!disabledZoneLayers.Contains(string.IsNullOrWhiteSpace(z.Layer)?"Default":z.Layer) }).ToArray();
            if(cachedZoneOptions==null||cachedZoneOptions.Length!=options.Length||cachedZoneOptions.Where((z,i)=>z.Zone!=options[i].Zone||z.Key!=options[i].Key||z.Enabled!=options[i].Enabled||z.LayerEnabled!=options[i].LayerEnabled).Any())cachedZoneOptions=options;
            cachedZoneRevision=wpfZoneRevision;cachedZoneList=zones;cachedZoneCount=zones==null?0:zones.Count;
        }
        internal static bool WpfCustomZone(MapZone zone) {
            return zone!=null&&zone.Points!=null&&zone.Points.Length>0&&!zone.IsDeathMarker&&(zone.Points.Length>1||(!string.IsNullOrWhiteSpace(zone.Layer)&&zone.Layer!="Default"&&zone.Layer!="Custom Waypoints"));
        }
        internal static string WpfZoneKey(MapZone zone) {
            var cached=zoneKeys.GetOrCreateValue(zone);if(cached.Key!=null&&cached.Name==zone.Name&&cached.Layer==zone.Layer&&cached.Points==zone.Points)return cached.Key;
            string value=zone.Layer+"\n"+zone.Name+"\n"+string.Join(";",zone.Points.Select(p=>p.X.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+p.Y.ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
            using(var hash=System.Security.Cryptography.SHA256.Create())cached.Key=Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));
            cached.Name=zone.Name;cached.Layer=zone.Layer;cached.Points=zone.Points;cached.Centre=zone.Centroid;return cached.Key;
        }
        internal static PointF WpfZoneCentre(MapZone zone) {
            var cached=zoneKeys.GetOrCreateValue(zone);if(cached.Key==null||cached.Name!=zone.Name||cached.Layer!=zone.Layer||cached.Points!=zone.Points)WpfZoneKey(zone);
            if(cached.Centre==PointF.Empty&&zone.Points.Length>0)cached.Centre=zone.Centroid;return cached.Centre;
        }
        internal void WpfZoneToggle(string key,bool enabled) {
            if(enabled) { disabledWpfZones.Remove(key);var zone=WpfAllZones().FirstOrDefault(z=>WpfCustomZone(z)&&WpfZoneKey(z)==key);if(zone!=null)disabledZoneLayers.Remove(string.IsNullOrWhiteSpace(zone.Layer)?"Default":zone.Layer);showZones=true; }
            else disabledWpfZones.Add(key);SettingsChanged();SaveSettings();
        }
        internal void WpfZoneLayerToggle(string layer,bool enabled) { if(enabled)disabledZoneLayers.Remove(layer);else disabledZoneLayers.Add(layer);if(enabled)showZones=true;SettingsChanged();SaveSettings(); }
        internal void WpfExpandZones() { sidebarZonesExpanded=!sidebarZonesExpanded;SettingsChanged();SaveSettings(); }
        internal void WpfInitializeDefaults() {
            if(scumMap!=null)foreach(var category in scumMap.Categories)category.DefaultEnabled=true;
            if(wpfDefaultsRevision>=2)return;
            if(wpfDefaultsRevision<1) { showScumMap=true;if(scumMap!=null) { scumMap.MasterEnabled=true;scumMap.SetAllEnabled(true); }fullMapOpacity=0; }
            if(labelSize==6)labelSize=16;
            wpfDefaultsRevision=2;SettingsChanged();SaveSettings();
        }
        void WpfCameraChanged() { WpfVerifyAccess();terrainKey=null;lastFrameKey=null;saveAfter=DateTime.UtcNow.AddMilliseconds(700); }
        internal void WpfUpdateCamera(WpfMapState state,bool tactical) {
            WpfVerifyAccess();if(tactical&&wpfFollowPlayer&&position!=null)fullMapPan=ToMap(position);
            state.Zoom=tactical?fullMapZoom:zoom;state.Opacity=tactical?WpfTacticalOpacityValue:mapOpacity;state.Pan=fullMapPan;ApplyBunker(state,tactical);
        }
        void WpfCaptureSettings(IEnumerable<System.Windows.Forms.Control> controls) {
            WpfSettingsRevision++;wpfSettings.Clear();string group="",groupKey=null;int tab=0;
            foreach(var control in controls) {
                if((string)control.Tag=="section") { group=control.Text;groupKey=new[]{"ShortcutHeading","SecGeneral","SecMapZones","SecAppearance","VoiceHeading","SecTrackingZoom","SecBunkerMap","SecToolsShortcuts"}.FirstOrDefault(key=>group==Localization.Get(key));tab=groupKey=="ShortcutHeading"?1:(groupKey=="SecMapZones"||groupKey=="SecAppearance")?2:0;continue; }
                wpfSettings.Add(new WpfSettingDescriptor { Group=group,GroupKey=groupKey,Tab=tab,Control=control });
            }
        }
        internal int WpfSettingsRevision { get;private set; }
        internal WpfSettingDescriptor[] WpfSettings(int tab) { return wpfSettings.Where(s=>s.Tab==tab&&!s.Control.IsDisposed).ToArray(); }
        internal void WpfRebuildSettings() { BuildSettingsPanel(); }
        bool wpfFollowPlayer=true;
        internal bool WpfFollowing { get { return displayedBunker==null?wpfFollowPlayer:bunkerFollow; } }
        // opening: the full map was just opened. Inside a bunker it then starts centred on the player's own floor (at the usual size) instead of wherever it was left.
        internal void WpfFollow(bool opening=false) { if(displayedBunker!=null) {bunkerFollow=true;bunkerManualView=null;if(opening) {bunkerFloorFocus=true;bunkerFullZoom=1;}}else wpfFollowPlayer=true; }
        internal string WpfTrackingStatus() {
            if(musicalScumbagOpen)return Localization.Get("FieldPaused")+" — MusicalScumbag";
            if(AdminPlayerWorkPaused)return Localization.Get("FieldPaused")+" — "+Localization.Get("PlayersTitle");
            return note;
        }
        internal bool WpfZoneVisible(MapZone zone) {
            return zone!=null&&(!WpfCustomZone(zone)||(!disabledZoneLayers.Contains(string.IsNullOrWhiteSpace(zone.Layer)?"Default":zone.Layer)&&!disabledWpfZones.Contains(WpfZoneKey(zone))));
        }
        internal SharedMapMarker[] WpfSharedMarkers() {
            var markers=new List<SharedMapMarker>();
            var source=zones??new List<MapZone>();
            // Publish deaths first, including legacy dated markers, before GPS and ordinary pins.
            foreach(var zone in CurrentDeathMarkers(source,DateTime.UtcNow)) {
                string name=Localization.Get("DeathName");
                DateTime? created=zone.DeathTimeUtc;
                if(created.HasValue) {
                    string suffix=" "+created.Value.ToUniversalTime().ToString(SquadState.DeathStampFormat,System.Globalization.CultureInfo.InvariantCulture);
                    if(name.Length>96-suffix.Length)name=name.Substring(0,96-suffix.Length);
                    name+=suffix;
                }
                var death=WpfSharedZone(zone,name);
                if(SharedMapMarker.Valid(death))markers.Add(death);
            }
            // A second, ordinary GPS marker at a death destination would bypass squad expiry.
            if(searchTarget!=null&&!searchTarget.IsDeathMarker&&!object.ReferenceEquals(searchTarget,wpfUnsharedTarget)&&searchTarget.Points!=null&&searchTarget.Points.Length>0) {
                var point=searchTarget.Centroid;string name=searchTarget.DisplayName??"";if(name.Length>96)name=name.Substring(0,96);
                var gps=new SharedMapMarker { Id=SharedMapMarker.GpsId,Name=name,X=point.X,Y=point.Y };
                if(SharedMapMarker.Valid(gps))markers.Add(gps);
            }
            markers.AddRange(source.Where(zone=>zone.Category==ZoneCategory.Custom&&zone.Points!=null&&zone.Points.Length==1&&!zone.IsDeathMarker)
                .Select(zone=>WpfSharedZone(zone,zone.DisplayName)).Where(SharedMapMarker.Valid).Take(128-markers.Count));
            return markers.ToArray();
        }
        static SharedMapMarker WpfSharedZone(MapZone zone,string name) {
            name=name??"";
            return new SharedMapMarker { Id=BitConverter.ToString(Convert.FromBase64String(WpfZoneKey(zone))).Replace("-",""),
                Name=name.Length>96?name.Substring(0,96):name,Death=zone.IsDeathMarker,X=zone.Points[0].X,Y=zone.Points[0].Y };
        }
        internal WpfMapState WpfSnapshot(bool tactical) {
            WpfVerifyAccess();
            WpfRefreshZoneCache();
            if(tactical&&wpfFollowPlayer&&position!=null)fullMapPan=ToMap(position);
            var state=new WpfMapState { Position=position,Updated=updated,Flying=flight.Flying,Target=searchTarget,Route=activeRoute,Calculating=routeCalculating,
                RotateMap=wpfRotateMap,PoiClustering=wpfPoiClustering,PoiGroupAll=wpfPoiGroupAll,PoiStyle=wpfPoiStyle,ZoneRevision=wpfZoneRevision,CustomZonesExpanded=sidebarZonesExpanded,CustomZones=cachedZoneOptions,
                Grid=gridBorders,GridLabels=gridLabels,GridOpacity=gridOpacity,LabelSize=labelSize,SmartLabels=smartLabelLod,Zones=showZones,Waypoints=showCustomWaypoints,History=locationHistory,Labels=showZoneLabels,Tracking=TrackingEnabled,
                Heading=showHeading,Compass=showCompass,Status=showStatus,StatusAbove=statusPos=="Above",HudWidth=overlay.MinimapBounds.Width,HudHeight=overlay.MinimapBounds.Height,HudLeft=overlay.MinimapBounds.Left,HudTop=overlay.MinimapBounds.Top,PlayerColor=playerConeColor.ToArgb(),RouteColor=routeGuidanceColor.ToArgb(),Store=scumMap,Saved=cachedVisibleZones,
                HistoryColor=routeHistoryColor.ToArgb(),TrackingStatus=WpfTrackingStatus(),TrackingPaused=IntensiveWorkPaused||chat.Paused||inventoryInputLocked,
                Location=position==null?WpfTrackingStatus():GetLocationDescription().Split(new[]{"  |  -> "},StringSplitOptions.None)[0],
                Shape=overlayShape,RouteSummary=FieldConsoleRouteSummary(),Opacity=tactical?WpfTacticalOpacityValue:mapOpacity,Zoom=tactical?fullMapZoom:zoom,Pan=fullMapPan,
                MapKey=scumMapKey,MapScan=scumMapScanCode,ChatKey=scumChatKey,CopyKey=scumCopyKey,CopyModifier=scumCopyModifierKey,Bindings=CurrentAppControls() };
            WpfApplyTravel(state);ApplyBunker(state,tactical);WpfHistoryForState(state);return state;
        }
        internal bool WpfCanPing(bool fromSquadTools) {
            WpfVerifyAccess();
            // An explicit ping may use a fresh captured position while this
            // dialog protects game input. It never resumes coordinate capture.
            return (!shortcutCaptureOpen||fromSquadTools&&panelOpening)&&!IntensiveWorkPaused&&!diagnosticMode&&!closing&&!adminCommandBusy&&!chat.Paused&&!inventoryInputLocked&&position!=null&&PrivatePositions.Fresh(updated,DateTime.UtcNow);
        }
        internal List<MapZone> WpfSearch(string text) {
            PointF? origin=position==null?(PointF?)null:ToMap(position);var matches=DestinationSearch.Find(WpfAllZones().ToList(),text,origin);
            if(scumMap!=null)matches.AddRange(DestinationSearch.FindScumMap(scumMap,text,origin,100));
            var grid=GridTarget(text);if(grid!=null)matches.Insert(0,grid);return matches;
        }
        internal MapZone WpfClickedTarget(PointF point,float hitRadius) {
            var personal=showCustomWaypoints?WpfSavedMarkers().Where(z=>!WpfCustomZone(z))
                .OrderBy(z=>(z.Points[0].X-point.X)*(z.Points[0].X-point.X)+(z.Points[0].Y-point.Y)*(z.Points[0].Y-point.Y))
                .FirstOrDefault(z=>(z.Points[0].X-point.X)*(z.Points[0].X-point.X)+(z.Points[0].Y-point.Y)*(z.Points[0].Y-point.Y)<=hitRadius*hitRadius):null;
            if(personal!=null)return personal;
            string name=null;bool mapObject=false;
            var savedPoint=WpfAllZones().Where(z=>WpfCustomZone(z)&&z.Points!=null&&z.Points.Length>0&&z.Points.Length<3)
                .Select(z=>new { Zone=z,Distance=(z.Points[0].X-point.X)*(z.Points[0].X-point.X)+(z.Points[0].Y-point.Y)*(z.Points[0].Y-point.Y) }).Where(z=>z.Distance<=hitRadius*hitRadius).OrderBy(z=>z.Distance).FirstOrDefault();
            if(savedPoint!=null) { name=savedPoint.Zone.Name;mapObject=savedPoint.Zone.IsMapObject; }
            if(string.IsNullOrWhiteSpace(name)&&!InBunker&&scumMap!=null) {
                var marker=scumMap.Markers
                    .Select(m=>new { Marker=m,Distance=(m.X-point.X)*(m.X-point.X)+(m.Y-point.Y)*(m.Y-point.Y) })
                    .Where(m=>m.Distance<=hitRadius*hitRadius).OrderBy(m=>m.Distance).FirstOrDefault();
                if(marker!=null) { name=scumMap.GetMarkerDisplayName(marker.Marker);mapObject=true; }
            }
            if(string.IsNullOrWhiteSpace(name)&&!InBunker&&zones!=null) {
                var area=WpfAllZones().Where(z=>z.Points!=null&&z.Points.Length>2&&!string.IsNullOrWhiteSpace(z.Name)&&z.Contains(point))
                    .OrderBy(z=>(z.Points.Max(p=>p.X)-z.Points.Min(p=>p.X))*(z.Points.Max(p=>p.Y)-z.Points.Min(p=>p.Y))).FirstOrDefault();
                if(area!=null) { name=area.Name;mapObject=area.IsMapObject; }
            }
            if(string.IsNullOrWhiteSpace(name)&&!InBunker&&scumMap!=null) {
                var town=scumMap.Settlements.Select(t=>new { Town=t,Distance=(t.X-point.X)*(t.X-point.X)+(t.Y-point.Y)*(t.Y-point.Y) })
                    .Where(t=>t.Distance<=t.Town.Radius*t.Town.Radius).OrderBy(t=>t.Distance).FirstOrDefault();
                if(town!=null) { name=town.Town.Name;mapObject=true; }
            }
            if(string.IsNullOrWhiteSpace(name))name=DestinationSearch.Sector(point);
            return new MapZone { Name=name,IsMapObject=mapObject,Points=new[]{point} };
        }
        MapZone wpfQueuedTarget;
        MapZone wpfUnsharedTarget;
        internal MapZone WpfCurrentTarget { get { return searchTarget; } }
        internal void WpfSquadTarget(MapZone target) { WpfVerifyAccess();wpfUnsharedTarget=target;WpfTarget(target); }
        internal void WpfTarget(MapZone target) { WpfVerifyAccess();searchTarget=target;pin=null;activeRoute=null;routeGeneration++;lastRouteTarget=null;lastFrameKey=null;saveAfter=DateTime.UtcNow.AddMilliseconds(700);if(position!=null) { if(routeCalculating)wpfQueuedTarget=target;else UpdateRouteAsync(ToMap(position),target); } }
        internal void WpfClear() { WpfVerifyAccess();ClearActiveWaypoint(); }
        internal void WpfModal(bool open) { panelOpening=open;shortcutCaptureOpen=open;Native.CancelActiveCopy();fallbackKeysArmed=false; }
        internal bool WpfSettingsKeyMatches(int key,int scan) { return MatchesAppControl(AppControlAction.Settings,key,scan); }
        internal void WpfLayer(string key,bool value) {
            switch(key) { case "zones":showZones=value;break;case "waypoints":showCustomWaypoints=value;break;case "grid":gridBorders=value;break;case "history":locationHistory=value;break;case "labels":showZoneLabels=value;break; }
            SettingsChanged();
        }
        internal void WpfAppearance(string shape,int opacity) { overlayShape=shape=="Circle"?"Circle":"Square";mapOpacity=Math.Max(30,Math.Min(100,opacity));SettingsChanged();SaveSettings(); }
        string wpfOnboardingVersion="";
        bool hideOnboardingGuide;
        internal bool WpfHideOnboardingGuide { get { return hideOnboardingGuide; } }
        internal void WpfSetHideOnboardingGuide(bool hide) { hideOnboardingGuide=hide;SaveSettings(); }
        // Only a brand-new profile (no settings.ini, or one that was never welcomed) gets the automatic guide.
        // It stays pending until Done, so closing it early shows it again next launch; updates never re-show it.
        bool onboardingPending;
        internal bool WpfNeedsOnboarding { get { return isFirstLaunch || onboardingPending; } }
        internal bool WpfIsFirstLaunch { get { return isFirstLaunch; } }
        internal void WpfCompleteOnboardingForSession() { isFirstLaunch=false;onboardingPending=false; }
        internal bool WpfCompleteOnboarding() { string previous=wpfOnboardingVersion;bool first=isFirstLaunch,pending=onboardingPending;wpfOnboardingVersion=VersionString;isFirstLaunch=false;onboardingPending=false;if(SaveSettings())return true;wpfOnboardingVersion=previous;isFirstLaunch=first;onboardingPending=pending;return false; }
        internal void WpfPreviewPosition(string value) { if(!diagnosticMode)throw new InvalidOperationException("Preview requires diagnostic mode.");Accept(value);zoom=targetZoom=4f;autoZoom=false; }
        internal void WpfTactical(bool active) { fullMapActive=active;Native.CancelActiveCopy();inputGeneration++;fallbackKeysArmed=false; }
        internal void WpfZoom(bool tactical,int direction) {
            WpfVerifyAccess();
            if(ZoomBunker(tactical,direction)) { WpfCameraChanged();return; }
            float step=1f+zoomStepPercent/100f;
            if(tactical)fullMapZoom=Math.Max(1,Math.Min(maxZoom,fullMapZoom*(float)Math.Pow(step,direction)));
            else { autoZoom=false;zoom=Math.Max(1,Math.Min(maxZoom,zoom*(float)Math.Pow(step,direction)));targetZoom=zoom; }
            WpfCameraChanged();
        }
        internal float WpfFullMapZoom { get { return fullMapZoom; } }
        internal float WpfZoomLimit { get { return maxZoom; } }
        internal int WpfZoomStepPercent { get { return zoomStepPercent; } }
        internal void WpfZoomTo(bool tactical,float value) {
            WpfVerifyAccess();
            if(value<1f)value=1f;else if(value>maxZoom)value=maxZoom;
            if(tactical)fullMapZoom=value;
            else { autoZoom=false;zoom=value;targetZoom=value; }
            WpfCameraChanged();
        }
        internal void WpfPan(PointF point) { WpfVerifyAccess();if(PanBunker(point)) { WpfCameraChanged();return; }wpfFollowPlayer=false;fullMapPan=point;WpfCameraChanged(); }
        internal string WpfBind(AppControlAction action,int key,int scan) {
            string error=AppControlBindingError(action,key,scan);if(error!=null)return error;
            var bindings=CurrentAppControls();bindings.Set(action,key,scan);ApplyAppControls(bindings);return null;
        }
        // First-run guide, page 1: while it is visible the player binds SCUM's Copy Location to any key and
        // presses it once. The coordinate that lands on the clipboard, together with the last fresh physical
        // key pressed alone just before it, tells MiniMap which key to use. Automatic copying waits meanwhile,
        // so every coordinate in that time was copied by hand.
        internal const int CopyLearnWindowMs=600;
        internal enum CopyLearnState { Waiting, Learned, Taken, Unrecognised }
        bool copyKeyLearning,copyLearnHold,copyLearnAutoConfirmed;
        CopyLearnState copyLearnState;
        bool CopyLearningHoldsTracking { get { return copyKeyLearning && copyLearnHold && !copyLearnAutoConfirmed && copyLearnState!=CopyLearnState.Learned; } }
        internal void WpfCopyKeyLearning(bool on,bool holdTracking) {
            if(on!=copyKeyLearning) {
                PhysicalKeyCapture.Learning=false;
                PhysicalKeyCapture.ResetLearn();
                copyLearnState=CopyLearnState.Waiting;copyLearnAutoConfirmed=false;
                PhysicalKeyCapture.Learning=on;
                // Keep a request already sent marked pending until its reply or timeout.
                if(on && holdTracking)Native.CancelActiveCopy();
            }
            copyKeyLearning=on;copyLearnHold=on && holdTracking;
        }
        internal bool WpfCopyKeyLearningActive { get { return copyKeyLearning; } }
        internal CopyLearnState WpfCopyLearnState { get { return copyLearnState; } }
        // An automatic copy answered while learning: the key MiniMap presses already works in SCUM.
        internal bool WpfCopyLearnAutoConfirmed { get { return copyLearnAutoConfirmed; } }
        void LearnCopyKey(bool copiedByHand,DateTime now) {
            if(!copyKeyLearning)return;
            if(!copiedByHand) { copyLearnAutoConfirmed=true;return; }
            int key,scan;
            if(!PhysicalKeyCapture.TryLearn(now,CopyLearnWindowMs,out key,out scan)) { copyLearnState=CopyLearnState.Unrecognised;return; }
            string error=WpfGameBind(2,key,scan);
            if(error==null) { if(scumCopyModifierKey!=0)WpfSingleCopyKey(true);copyLearnState=CopyLearnState.Learned; }
            else copyLearnState=CopyLearnState.Taken;
        }
        // Why the guide's status light is still grey: chat open, or SCUM not in front.
        internal string WpfGuideBlocker() {
            if(!Native.GameFocused())return Native.GameProcessRunning()?"focus":"game";
            if(chat.Paused)return "chat";
            return null;
        }
        // The player pressed one of MiniMap's own shortcuts in SCUM while learning and no coordinate followed:
        // MiniMap swallowed that key, so SCUM never saw it.
        internal bool WpfCopyLearnKeyIsShortcut() {
            int key,scan;bool modified;DateTime time;
            if(!copyKeyLearning || !PhysicalKeyCapture.LastLearn(out key,out scan,out modified,out time) || modified)return false;
            double age=(DateTime.UtcNow-time).TotalMilliseconds;
            if(age<800 || age>8000 || updated>=time)return false;
            var bindings=CurrentAppControls();
            foreach(var action in AppControlBindings.AllActions) { int bound=bindings.Key(action);if(bound!=0 && PhysicalKeyCapture.SameBinding(key,scan,bound,bindings.ScanCode(action)))return true; }
            return false;
        }
        internal void WpfVoicePreview() { PreviewVoice(); }
        internal void WpfSingleCopyKey(bool single) { Native.CancelActiveCopy();scumCopyModifierKey=single?0:0x11;inputGeneration++;SettingsChanged();SaveSettings(); }
        internal string WpfGameBind(int index,int key,int scan) {
            if(key<=0||key>=256||key==0x1B||key==0x0D||key==0x09||PhysicalKeyCapture.IsModifierKey(key))return Localization.Get("KeyWizardNonModifier");
            int[] gameKeys={scumMapKey,scumChatKey,scumCopyKey},scans={scumMapScanCode,scumChatScanCode,scumCopyScanCode};gameKeys[index]=key;scans[index]=scan;
            if(PhysicalKeyCapture.HasConflicts(gameKeys,scans))return Localization.Get("KeyWizardDifferentKeys");
            string error=CurrentAppControls().BindingError(gameKeys[0],scans[0],gameKeys[1],scans[1],gameKeys[2],scans[2]);if(error!=null)return error;
            scumMapKey=gameKeys[0];scumChatKey=gameKeys[1];scumCopyKey=gameKeys[2];scumMapScanCode=scans[0];scumChatScanCode=scans[1];scumCopyScanCode=scans[2];inputGeneration++;SettingsChanged();SaveSettings();return null;
        }
        internal bool WpfManualMap;
        internal Rectangle WpfMapBounds;
        internal void WpfPlaceMap(bool manual,Rectangle bounds) { WpfVerifyAccess();WpfManualMap=manual;WpfMapBounds=bounds;SaveSettings(); }
        internal bool WpfSave() { return SaveSettings(); }
        internal void WpfScheduleSave() { WpfVerifyAccess();saveAfter=DateTime.UtcNow.AddMilliseconds(700); }
        internal void WpfMoveHud(int left,int top) { overlay.SetMinimapLocation(new Point(left,top));SettingsChanged();SaveSettings(); }
        internal bool WpfDeleteWaypoint(MapZone marker) {
            if(marker==null||zones==null||!zones.Contains(marker)||marker.Points==null||marker.Points.Length!=1)return false;
            if(marker.IsDeathMarker)return RemoveDeathMarker(marker);
            var candidate=new List<MapZone>(zones);candidate.Remove(marker);
            if(!TryCommitZones(candidate,this))return false;
            if(searchTarget==marker)WpfClear();SettingsChanged();return true;
        }
        internal ZoneEditor WpfZoneEditor() {
            if(zonesLoadFailed||ProfileStorageBlocked)throw new InvalidOperationException(Localization.Get("NoteZonesLoadFail"));
            return new ZoneEditor(map,zones.Where(z=>!MapSidecarStore.IsWaypoint(z)).ToList(),zonesPath,ProfileZonesSaved) {
                WpfMode=true,WaypointsPath=customWaypointsPath,SaveSwitchedWaypoints=SaveSwitchedProfileZones
            };
        }
        internal bool WpfWaypoint(string name,PointF? point) {
            return WpfWaypointWithIcon(name,point,"pin");
        }
        internal bool WpfWaypointWithIcon(string name,PointF? point,string icon) {
            WpfVerifyAccess();
            if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>120||!point.HasValue&&position==null)return false;name=name.Trim();PointF destination=point.HasValue?point.Value:ToMap(position);
            var next=new List<MapZone>(zones??new List<MapZone>());next.Add(new MapZone { Name=name,Icon=WaypointIcons.Normalize(icon),Category=ZoneCategory.Custom,Argb=OverlayTheme.Route.ToArgb(),Points=new[]{destination},Layer="Custom Waypoints" });
            if(!TryCommitZones(next,this))return false;
            showCustomWaypoints=true;note=Localization.T("WaypointSaved",name);
            SettingsChanged();return true;
        }
        internal MapZone[] WpfSavedMarkers() {
            return (zones??new List<MapZone>()).Where(z=>IsCustomWaypointZone(z)&&!z.IsDeathMarker).ToArray();
        }
        internal bool WpfMarkCurrent() {
            WpfVerifyAccess();if(position==null)return false;
            var names=new HashSet<string>(WpfSavedMarkers().Select(z=>z.Name),StringComparer.CurrentCultureIgnoreCase);
            int number=1;string name;do { name=Localization.T("MarkerDefaultName",number++); }while(names.Contains(name));
            return WpfWaypoint(name,ToMap(position));
        }
        internal bool WpfRenameMarker(MapZone marker,string name) {
            return WpfUpdateMarker(marker,name,marker==null?"pin":marker.Icon);
        }
        internal bool WpfUpdateMarker(MapZone marker,string name,string icon) {
            WpfVerifyAccess();if(!WpfSavedMarkers().Contains(marker)||string.IsNullOrWhiteSpace(name)||name.Trim().Length>120)return false;
            var next=new List<MapZone>(zones);int index=next.IndexOf(marker);var renamed=marker.Clone();renamed.Name=name.Trim();renamed.Icon=WaypointIcons.Normalize(icon);next[index]=renamed;
            if(!TryCommitZones(next,this))return false;
            // Keep references held by an in-flight navigation request, but only mutate after durable save.
            marker.Name=renamed.Name;marker.Icon=renamed.Icon;zones[index]=marker;SettingsChanged();return true;
        }
        internal void WpfNativeTool(AppControlAction action) {
            switch(action) { case AppControlAction.DeathMarker:TriggerDeathMarker();break;case AppControlAction.ZoneEditor:OpenZoneImport(null);break;case AppControlAction.AdminCommands:ShowAdminCommands();break;case AppControlAction.AdminPlayers:ShowAdminPlayers();break;case AppControlAction.ResetZoom:if(displayedBunker!=null) { bunkerFullZoom=bunkerMiniZoom=1;SyncBunkerZoomOption();WpfCameraChanged();break; }fullMapZoom=zoom=targetZoom=1;SettingsChanged();break; }
        }
        internal void WpfExit() { ExitApp(); }
        internal void WpfPrepareExit() {
            WpfVerifyAccess();if(closing)return;
            closing=true;wpfAdminControlsRequested=false;adminControlsCommandReturn=false;
            Native.CancelActiveCopy();timer.Stop();SaveSettings();DisposeTerrainHeights();
            foreach(var tool in new System.Windows.Forms.Form[]{adminCommandsPanel,adminPlayersPanel,spawnCartDialog}.Concat(adminProfileWindows).ToArray())
                if(tool!=null&&!tool.IsDisposed)tool.Close();
        }
        internal string WpfDataFolder { get { return dataFolder; } }
    }
}
