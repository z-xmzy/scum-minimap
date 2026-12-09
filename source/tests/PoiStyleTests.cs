using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

// Map marker styles (Classic / Badge / Tactical / Pin / Minimal): icon data,
// frozen stamp caches, style persistence, tier-3 hiding and cache invalidation.
class PoiStyleTests {
    const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    const BindingFlags S=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
    static int failures;
    static void Check(bool ok,string message) { Console.WriteLine((ok?"PASS: ":"FAIL: ")+message);if(!ok)failures++; }
    static object Get(object o,string n) { var t=o.GetType();var f=t.GetField(n,F);return f!=null?f.GetValue(o):t.GetProperty(n,F).GetValue(o,null); }
    static void Set(object o,string n,object v) { o.GetType().GetField(n,F).SetValue(o,v); }
    static object Call(object o,string n,params object[] a) { return o.GetType().GetMethod(n,F).Invoke(o,a); }
    static object Static(Type t,string n,params object[] a) { return t.GetMethod(n,S).Invoke(null,a); }
    static void Pump() { var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>frame.Continue=false),DispatcherPriority.ApplicationIdle);Dispatcher.PushFrame(frame);System.Threading.Thread.Sleep(5); }
    static IEnumerable<DependencyObject> Children(DependencyObject root) { foreach(object child in LogicalTreeHelper.GetChildren(root)) { var item=child as DependencyObject;if(item==null)continue;yield return item;foreach(var nested in Children(item))yield return nested; } }
    static void Draw(object surface) { var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen())Call(surface,"OnRender",dc); }
    static void Settle(object surface) {
        var timer=Stopwatch.StartNew();do { Draw(surface);Pump();if((bool)Get(surface,"PoiViewportReady")&&!(bool)Get(surface,"poiBatchRunning"))return; }while(timer.ElapsedMilliseconds<20000);
        throw new Exception("Visible POI stream did not settle");
    }
    [STAThread]static int Main(string[] args) {
        var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var styles=assembly.GetType("ScumMiniMap.WpfPoiStyles");var icons=assembly.GetType("ScumMiniMap.WpfIcons");var kindEnum=assembly.GetType("ScumMiniMap.PoiStyleKind");
        Func<int,object> style=i=>Enum.ToObject(kindEnum,i);

        // 1. Every icon the category table can use exists and parses as WPF path data.
        var names=((IEnumerable)styles.GetProperty("IconNames",S).GetValue(null,null)).Cast<string>().ToArray();
        Check(names.Length>=60&&names.Contains("map-pin"),"Icon list covers the category table ("+names.Length+" names)");
        foreach(var name in names) {
            string data=(string)Static(icons,"PathData",name);bool parsed=false;
            try { var geometry=Geometry.Parse(data);parsed=!geometry.Bounds.IsEmpty&&geometry.Bounds.Width>0&&geometry.Bounds.Width<=24.5&&geometry.Bounds.Height<=24.5; } catch(Exception) { }
            Check(data!=null&&parsed,"Lucide icon parses on the 24 grid: "+name);
        }

        // 2. Category table: families, tiers and the Section fallback.
        var categoryType=assembly.GetType("ScumMiniMap.ScumMapCategory");
        Func<int,string,object> category=(id,section)=> { var c=Activator.CreateInstance(categoryType);categoryType.GetField("Id").SetValue(c,id);categoryType.GetField("Section").SetValue(c,section);categoryType.GetField("Name").SetValue(c,"x");return c; };
        Func<object,string> family=kind=>(string)Get(kind,"Family");Func<object,int> tier=kind=>(int)Get(kind,"Tier");Func<object,string> icon=kind=>(string)Get(kind,"Icon");
        var bunker=Static(styles,"Kind",category(1,"Bunkers"));Check(family(bunker)=="mil"&&tier(bunker)==1&&icon(bunker)=="shield","Bunkers are tier-1 military shields");
        var village=Static(styles,"Kind",category(27,"Points of interest"));Check(family(village)=="poi"&&tier(village)==1,"Villages are tier-1 places");
        var crop=Static(styles,"Kind",category(52,"Crops"));Check(family(crop)=="crop"&&tier(crop)==3,"Strawberries are tier-3 crop dots");
        var unknown=Static(styles,"Kind",category(99999,"Crops"));Check(family(unknown)=="crop"&&tier(unknown)==2&&icon(unknown)=="map-pin","Unlisted category falls back by section");
        var other=Static(styles,"Kind",category(99998,"Hunting"));Check(family(other)=="oth","Unknown section falls back to other");
        var none=Static(styles,"Kind",new object[]{null});Check(family(none)=="oth"&&tier(none)==2,"Missing category is a tier-2 other marker");
        string[] families={"mil","out","poi","med","veh","bld","wat","crop","mat","qst","rad","oth"};
        Check(families.Select(f=>(Color)Static(styles,"FamilyColor",f)).Distinct().Count()==12,"Twelve distinct family colours");
        var brush=(Brush)Static(styles,"FamilyBrush","mil");Check(brush is SolidColorBrush&&brush.IsFrozen,"Family brushes are frozen solid brushes");

        // 3. Stamps: frozen, cached per style/family/icon/tier, Classic drawn elsewhere.
        Check(Static(styles,"Marker",style(0),"mil","shield",1)==null&&Static(styles,"Cluster",style(0),"mil",5)==null,"Classic has no styled stamp");
        bool frozen=true,cached=true,sized=true;
        for(int s=1;s<=4;s++)foreach(var f in families)for(int t=1;t<=3;t++) {
            var stamp=(DrawingGroup)Static(styles,"Marker",style(s),f,"shield",t);
            if(stamp==null||!stamp.IsFrozen)frozen=false;
            if(!ReferenceEquals(stamp,Static(styles,"Marker",style(s),f,"shield",t)))cached=false;
            if(stamp!=null&&(stamp.Bounds.IsEmpty||stamp.Bounds.Width>40||stamp.Bounds.Height>48))sized=false;
        }
        Check(frozen,"All styled single-marker stamps are frozen");Check(cached,"Styled stamps are created once per key");Check(sized,"Styled stamps stay within 40x48 DIPs");
        Check(!ReferenceEquals(Static(styles,"Marker",style(1),"mil","shield",1),Static(styles,"Marker",style(2),"mil","shield",1)),"Different styles never share a stamp");
        bool clusters=true;
        for(int s=1;s<=4;s++)foreach(int count in new[]{2,9,10,99,150}) { var stamp=(DrawingGroup)Static(styles,"Cluster",style(s),"veh",count);if(stamp==null||!stamp.IsFrozen||stamp.Bounds.IsEmpty)clusters=false; }
        Check(clusters,"Cluster stamps exist and are frozen for every style");
        var pin=(DrawingGroup)Static(styles,"Marker",style(3),"med","hospital",1);Check(pin.Bounds.Bottom<=3.5&&pin.Bounds.Top<-30,"Pin tip sits on the map point");
        Check((int)Static(styles,"Parse","pin")==3&&(int)Static(styles,"Parse","bogus")==1&&(int)Static(styles,"Parse",new object[]{null})==1,"Style ids parse case-insensitively; unknown is colour badges");
        for(int s=0;s<=4;s++)Check((int)Static(styles,"Parse",(string)Static(styles,"Id",style(s)))==s,"Style id round-trips: "+Static(styles,"Id",style(s)));

        // 4. Interface text exists in English, Simplified and Traditional Chinese.
        var localization=assembly.GetType("ScumMiniMap.Localization");var language=assembly.GetType("ScumMiniMap.AppLanguage");
        foreach(string code in new[]{"English","Chinese","ChineseTraditional"}) {
            object value;try { value=Enum.Parse(language,code); } catch(Exception) { continue; }
            localization.GetProperty("Current",S).SetValue(null,value,null);
            foreach(string key in new[]{"PoiStyle","PoiStyleClassic","PoiStyleBadge","PoiStyleTactical","PoiStylePin","PoiStyleMinimal","PoiGroupingNone","PoiGroupingSameType","PoiGroupingAll"}) {
                string text=(string)Static(localization,"Get",key);Check(!string.IsNullOrWhiteSpace(text)&&text!=key,code+" text for "+key+": "+text);
            }
        }
        localization.GetProperty("Current",S).SetValue(null,Enum.ToObject(language,0),null);

        // 5. Engine: default, persistence, tier-3 hiding, cache invalidation, streaming.
        string profile=Path.GetFullPath(args[1]);Directory.CreateDirectory(profile);
        var runtime=Activator.CreateInstance(assembly.GetType("ScumMiniMap.WpfFieldConsoleRuntime"),F,null,new object[]{profile,true},null);
        try {
            var engine=Get(runtime,"engine");Call(engine,"WpfPreviewPosition","{X=-336602.375 Y=-270302.625 Z=18853.264|P=0 Y=90 R=0}");
            Check((int)Get(engine,"wpfPoiStyle")==1,"New profiles default to colour badges");
            var state=Call(engine,"WpfSnapshot",true);Check((int)Get(state,"PoiStyle")==1,"Snapshots carry the marker style");
            var store=Get(state,"Store");Call(store,"SetAllEnabled",true);Set(store,"MasterEnabled",true);
            Set(state,"Saved",Array.CreateInstance(assembly.GetType("ScumMiniMap.MapZone"),0));Set(state,"Trail",new System.Drawing.PointF[0]);Set(state,"Opacity",0);Set(state,"Zones",false);Set(state,"Labels",false);Set(state,"History",false);Set(state,"Grid",false);Set(state,"GridLabels",false);
            var surfaceType=assembly.GetType("ScumMiniMap.WpfMapSurface");var categories=(IDictionary)Get(store,"CategoryById");
            Func<object,int> markerTier=marker=> { object c=categories.Contains(Get(marker,"CategoryId"))?categories[Get(marker,"CategoryId")]:null;return (int)Get(Static(styles,"Kind",c),"Tier"); };
            Func<object[]> layout=()=>((IEnumerable)Static(surfaceType,"PoiClusters",state,800d,600d,false)).Cast<object>().ToArray();
            Func<object,object[]> members=c=>((IEnumerable)Get(c,"Members")).Cast<object>().ToArray();
            Set(state,"PoiClustering",false);Set(state,"Zoom",1f);
            var far=layout();Check(far.Length>0&&far.SelectMany(members).All(m=>markerTier(m)<3),"Zoomed out: tier-3 dots are hidden ("+far.Length+" markers)");
            Set(state,"Zoom",8f);var near=layout();Check(near.SelectMany(members).Any(m=>markerTier(m)==3)&&near.Length>far.Length,"Zoomed in: tier-3 dots appear ("+near.Length+" markers)");
            Set(state,"PoiStyle",style(0));Set(state,"Zoom",1f);var classic=layout();Check(!ReferenceEquals(classic,far)&&classic.SelectMany(members).All(m=>markerTier(m)<3),"Classic also hides tier-3 dots when zoomed out");
            Set(state,"Zoom",8f);Check(layout().SelectMany(members).Any(m=>markerTier(m)==3),"Classic shows tier-3 dots when zoomed in");Set(state,"Zoom",1f);
            Set(state,"PoiStyle",style(2));var again=layout();Check(!ReferenceEquals(again,classic)&&again.Length==far.Length,"Switching style rebuilds the marker layout");
            Set(state,"PoiClustering",true);Set(state,"Zoom",1f);var grouped=layout();
            Check(grouped.Where(c=>members(c).Length>1).SelectMany(members).All(m=>markerTier(m)!=1),"Tier-1 places never merge into a count");
            Check(grouped.Where(c=>members(c).Length>1).All(c=>Get(c,"Family")!=null),"Counts take their colour from a family");
            // Same-type grouping (default): one kind per group, crowded kinds shrink to dots, nothing groups from 4x.
            Func<object,int> kinds=c=>members(c).Select(m=>Get(m,"CategoryId")).Distinct().Count();
            Check(!(bool)Get(state,"PoiGroupAll")&&grouped.All(c=>kinds(c)==1),"Same-type groups never mix kinds");
            Check(grouped.Any(c=>(bool)Get(c,"TypeGroup")&&members(c).Length>1),"Same-type groups form when zoomed out");
            Check(grouped.Any(c=>(bool)Get(c,"Minor"))&&grouped.Where(c=>(bool)Get(c,"Minor")).All(c=>markerTier(members(c)[0])!=1),"Crowded kinds shrink to dots; tier-1 places never do");
            Set(state,"Zoom",3.5f);Check(layout().Any(c=>members(c).Length>1),"Same type still groups below 4x");
            Set(state,"Zoom",4f);Check(layout().All(c=>members(c).Length==1),"Nothing groups at 4x and above");
            Set(state,"PoiGroupAll",true);Set(state,"Zoom",1f);var mixed=layout();Check(!ReferenceEquals(mixed,grouped)&&mixed.Any(c=>kinds(c)>1),"Group-all mode keeps the old mixed counts");
            Set(state,"Zoom",4f);Check(layout().Any(c=>members(c).Length>1),"Group-all mode still groups at 4x");
            Set(state,"PoiGroupAll",false);
            foreach(int s in new[]{0,2,3}) {
                Set(state,"PoiStyle",style(s));Set(state,"PoiClustering",true);Set(state,"Zoom",1.5f);
                var surface=(FrameworkElement)Activator.CreateInstance(surfaceType,true);Set(surface,"State",state);surface.Measure(new Size(800,600));surface.Arrange(new Rect(0,0,800,600));
                Settle(surface);var visible=((IEnumerable)Static(surfaceType,"VisiblePoiClusters",state,800d,600d,false)).Cast<object>().ToArray();
                var groups=visible.Where(c=>(bool)Get(c,"TypeGroup")&&!(bool)Get(c,"Minor")).ToArray();string id=(string)Static(styles,"Id",style(s));
                Check(groups.Length>0&&groups.All(c=>s==0?Get(c,"Badge")!=null:Get(c,"Stamp")!=null),id+": same-type groups carry a count badge ("+groups.Length+")");
                Check(visible.Where(c=>(bool)Get(c,"Minor")).All(c=>Get(c,"Stamp")!=null),id+": crowded dots are prepared stamps");
                if(s==2) {
                    // Clicking a group: zoom when the map can, otherwise fan the members out.
                    var group=groups.OrderByDescending(c=>members(c).Length).First();var at=(System.Drawing.PointF)Get(group,"Point");
                    System.Drawing.PointF focus=new System.Drawing.PointF();float wanted=0;
                    Set(surface,"FocusRequested",new Func<System.Drawing.PointF,float,bool>((p,z)=> { focus=p;wanted=z;return true; }));
                    Check((bool)Call(surface,"ExpandPoiGroup",at)&&wanted>1.5f*1.19f&&(int)Get(surface,"SpiderLegCount")==0,"Clicking a group zooms in on it (to "+wanted.ToString("F2")+"x)");
                    Check(Math.Abs(focus.X-at.X)<.05&&Math.Abs(focus.Y-at.Y)<.05,"The zoom centres on the group");
                    Set(surface,"FocusRequested",new Func<System.Drawing.PointF,float,bool>((p,z)=>false));
                    Check((bool)Call(surface,"ExpandPoiGroup",at)&&(int)Get(surface,"SpiderLegCount")==members(group).Length,"At the zoom limit the group fans out ("+members(group).Length+" legs)");
                    bool fanned=true;try { Draw(surface);Pump(); } catch(Exception error) { fanned=false;Console.WriteLine(error); }
                    Check(fanned&&(int)Get(surface,"SpiderLegCount")==members(group).Length,"The fan draws and stays open while the view is unchanged");
                    Set(state,"Zoom",1.6f);Draw(surface);Check((int)Get(surface,"SpiderLegCount")==0,"Zooming folds the fan");Set(state,"Zoom",1.5f);
                }
                Call(surface,"ResetPoiStream");
            }

            foreach(int s in new[]{0,1,2,3,4}) {
                Set(state,"PoiStyle",style(s));Set(state,"PoiClustering",true);Set(state,"Zoom",4f);
                var surface=(FrameworkElement)Activator.CreateInstance(surfaceType,true);Set(surface,"State",state);surface.Measure(new Size(800,600));surface.Arrange(new Rect(0,0,800,600));
                Settle(surface);int built=(int)Get(surface,"PoiTilesBuilt");
                var visible=((IEnumerable)Static(surfaceType,"VisiblePoiClusters",state,800d,600d,false)).Cast<object>().ToArray();
                Check(visible.Length>0&&(s==0||visible.All(c=>Get(c,"Stamp")!=null)),Static(styles,"Id",style(s))+": visible markers have prepared stamps ("+visible.Length+")");
                var samples=new double[60];for(int i=0;i<samples.Length;i++) { var watch=Stopwatch.StartNew();Draw(surface);watch.Stop();samples[i]=watch.Elapsed.TotalMilliseconds; }
                Array.Sort(samples);Console.WriteLine("TIMING "+Static(styles,"Id",style(s))+" settled frame median="+samples[30].ToString("F3")+" ms p95="+samples[57].ToString("F3")+" ms tiles="+built);
                Check(samples[30]<25,Static(styles,"Id",style(s))+": settled large-map frame stays cheap");
                Call(surface,"ResetPoiStream");
            }
            // Compact (minimap) path draws stamps directly, rotated upright.
            var hud=Call(engine,"WpfSnapshot",false);Set(hud,"Store",store);Set(hud,"PoiStyle",style(3));Set(hud,"RotateMap",true);
            var mini=(FrameworkElement)Activator.CreateInstance(surfaceType,true);Set(mini,"State",hud);Set(mini,"Compact",true);mini.Measure(new Size(300,300));mini.Arrange(new Rect(0,0,300,300));
            bool drawn=true;try { for(int i=0;i<5;i++) { Draw(mini);Pump(); } } catch(Exception error) { drawn=false;Console.WriteLine(error); }
            Check(drawn,"Minimap draws styled markers");

            // Diagnostic runtimes never write settings.ini; check the engine and snapshot follow the choice.
            Call(engine,"WpfPoiStyle",style(4));Check((int)Get(engine,"wpfPoiStyle")==4&&(int)Get(Call(engine,"WpfSnapshot",true),"PoiStyle")==4,"Choosing a style reaches the next map snapshot");
            var grouping=assembly.GetType("ScumMiniMap.PoiGrouping");
            Check((int)Get(engine,"WpfPoiGroupingMode")==1,"Grouping defaults to the same type (old 'on' setting)");
            foreach(int g in new[]{2,0,1}) {
                Call(engine,"WpfPoiGrouping",Enum.ToObject(grouping,g));var snap=Call(engine,"WpfSnapshot",true);
                Check((int)Get(engine,"WpfPoiGroupingMode")==g&&(bool)Get(snap,"PoiClustering")==(g!=0)&&(g==0||(bool)Get(snap,"PoiGroupAll")==(g==2)),"Grouping choice "+g+" reaches the map snapshot");
            }
            // Settings > Appearance: a "Map markers" section first, with five style cards and three
            // grouping cards, each a live preview drawn by the map's marker code; a click applies at once.
            Call(engine,"WpfPoiStyle",style(1)); // back to the default after the checks above
            var settings=(Window)Call(runtime,"BuildSettings",2);
            try {
                Func<string,System.Windows.Controls.Button> card=tag=>Children(settings).OfType<System.Windows.Controls.Button>().Single(b=>(b.Tag as string)==tag);
                Func<string,IEnumerable<System.Windows.Controls.Button>> cards=prefix=>Children(settings).OfType<System.Windows.Controls.Button>().Where(b=>(b.Tag as string)!=null&&((string)b.Tag).StartsWith(prefix,StringComparison.Ordinal));
                Func<System.Windows.Controls.Button,bool> current=b=>b.BorderThickness.Left>1.5;
                Action<System.Windows.Controls.Button> click=b=>b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var sections=Children(settings).OfType<System.Windows.Controls.Expander>().Select(x=>x.Tag as string).Where(x=>x!=null&&x.StartsWith("settings-section:",StringComparison.Ordinal)).ToList();
                Check(sections.Count>1&&sections[0]=="settings-section:UiTheme"&&sections[1]=="settings-section:MapMarkers","Appearance page: interface theme first, map markers right below it");
                Check(Children(settings).OfType<System.Windows.Controls.Expander>().Single(x=>(x.Tag as string)=="settings-section:MapMarkers").IsExpanded,"Map markers section opens expanded");
                Check(cards("poi-style:").Count()==5&&cards("poi-grouping:").Count()==3,"Settings show five style cards and three grouping cards");
                Check(current(card("poi-style:Badge"))&&cards("poi-style:").Count(current)==1,"The chosen style's card (colour badges) is marked current");
                Check(current(card("poi-grouping:SameType"))&&cards("poi-grouping:").Count(current)==1,"Same-type grouping card is marked current by default");
                Check(!Children(settings).OfType<System.Windows.Controls.ComboBox>().Any(b=>(b.Tag as string)=="poi-grouping"||(b.Tag as string)=="poi-style"),"The old style and grouping drop-downs are gone");
                Check(!Children(settings).OfType<System.Windows.Controls.CheckBox>().Any(b=>(b.Tag as string)=="poi-clustering"),"The old on/off grouping switch is replaced on the settings page");
                // Every card's preview is a live map surface in preview mode that draws without errors.
                bool previews=true;int surfaces=0;
                foreach(var b in cards("poi-").ToList()) foreach(var surface in Children(b).Where(c=>c.GetType()==surfaceType)) {
                    surfaces++;var fe=(FrameworkElement)surface;fe.Measure(new Size(160,84));fe.Arrange(new Rect(0,0,160,84));
                    try { if(Get(surface,"PreviewClusters")==null)previews=false;Draw(surface); } catch(Exception error) { previews=false;Console.WriteLine(error); }
                }
                Check(previews&&surfaces==8,"All eight card previews are live marker drawings ("+surfaces+")");
                var previewType=surfaceType;bool allModes=true;var geography=Get(runtime,"geography");var poiStore=Get(engine,"WpfPoiStore");
                for(int s=0;s<5;s++)for(int g=0;g<3;g++) {
                    try { var p=(FrameworkElement)previewType.GetMethod("PoiPreview",S).Invoke(null,new object[]{geography,poiStore,style(s),Enum.ToObject(grouping,g),84.0});p.Measure(new Size(160,84));p.Arrange(new Rect(0,0,160,84));Draw(p);
                        var previewClusters=(IList)Get(p,"PreviewClusters");if(previewClusters==null||previewClusters.Count<3)allModes=false; } catch(Exception error) { allModes=false;Console.WriteLine(error); }
                }
                Check(allModes,"Previews draw for every style and grouping mode");
                click(card("poi-style:Tactical"));Check((int)Get(engine,"wpfPoiStyle")==2&&(int)Get(Call(engine,"WpfSnapshot",true),"PoiStyle")==2,"Clicking a style card switches the map style at once");
                Check(current(card("poi-style:Tactical"))&&!current(card("poi-style:Badge")),"The clicked style card becomes the current one");
                click(card("poi-grouping:All"));Check((int)Get(engine,"WpfPoiGroupingMode")==2&&(bool)Get(Call(engine,"WpfSnapshot",false),"PoiGroupAll"),"Choosing 'group everything' in settings reaches the minimap");
                click(card("poi-grouping:None"));Check(!(bool)Get(Call(engine,"WpfSnapshot",false),"PoiClustering")&&!(bool)Get(Call(engine,"WpfSnapshot",true),"PoiClustering"),"Choosing 'don't group' in settings updates both maps");
                click(card("poi-grouping:SameType"));Check((int)Get(engine,"WpfPoiGroupingMode")==1&&current(card("poi-grouping:SameType")),"Same type can be chosen again");
                click(card("poi-style:Badge"));Check((int)Get(engine,"wpfPoiStyle")==1,"Colour badges can be chosen again");
            } finally { settings.Close(); }
            // The large map's side rail has a direct "Map markers" button.
            var tactical=Get(runtime,"tactical") as Window;bool builtHere=tactical==null;
            try {
                if(builtHere)tactical=(Window)Call(runtime,"BuildTactical");
                var railPin=Children(tactical).OfType<System.Windows.Controls.Button>().SingleOrDefault(b=>(b.Tag as string)=="tooltip:MapMarkers");
                Check(railPin!=null&&railPin.ToolTip as string==(string)Static(assembly.GetType("ScumMiniMap.Localization"),"Get","MapMarkers"),"Large map rail has a 'Map markers' button");
            } catch(Exception error) { Check(false,"Large map rail has a 'Map markers' button: "+error.GetBaseException().Message); }
            finally { if(builtHere&&tactical!=null)tactical.Close(); }
            // That button opens Appearance scrolled to "Map markers" (now below the theme section).
            Set(runtime,"settingsFocusSection","MapMarkers");var focused=(Window)Call(runtime,"BuildSettings",2);
            try {
                Check(Get(runtime,"settingsFocusSection")==null,"The section request is used once");
                focused.ShowActivated=false;focused.Left=focused.Top=-32000;focused.Height=720;focused.Show();for(int i=0;i<6;i++)Pump();
                var markersSection=Children(focused).OfType<System.Windows.Controls.Expander>().Single(x=>(x.Tag as string)=="settings-section:MapMarkers");
                var viewer=Children(focused).OfType<System.Windows.Controls.ScrollViewer>().First(v=>Children(v).Contains(markersSection));
                double top=markersSection.TransformToAncestor(viewer).Transform(new Point(0,0)).Y;
                Check(markersSection.IsExpanded&&viewer.VerticalOffset>0&&top>=-1&&top<=40,"The 'Map markers' button scrolls Appearance to the map markers section (offset "+viewer.VerticalOffset.ToString("0")+", top "+top.ToString("0")+")");
            } finally { focused.Close(); }
        } finally { try { Call(runtime,"Dispose"); } catch(Exception) { } }
        Console.WriteLine(failures==0?"ALL POI STYLE CHECKS PASSED":failures+" POI STYLE CHECK(S) FAILED");
        return failures==0?0:1;
    }
}
