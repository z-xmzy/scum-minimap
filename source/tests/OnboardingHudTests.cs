using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// The in-game overlay shows setup progress only while a new player's guide window is open,
// and the minimap must come back on every way out of the guide.
class OnboardingHudTests {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static int failures;
    static void Check(bool ok,string name) { Console.WriteLine((ok?"PASS: ":"FAIL: ")+name);if(!ok)failures++; }
    static object Get(object v,string n) { var f=v.GetType().GetField(n,Flags);if(f!=null)return f.GetValue(v);return v.GetType().GetProperty(n,Flags).GetValue(v,null); }
    static void Set(object v,string n,object d) { v.GetType().GetField(n,Flags).SetValue(v,d); }
    static object Call(object v,string n,params object[] a) { return v.GetType().GetMethod(n,Flags).Invoke(v,a); }
    static IEnumerable<DependencyObject> Children(DependencyObject parent) { foreach(object item in LogicalTreeHelper.GetChildren(parent)) { var child=item as DependencyObject;if(child==null)continue;yield return child;foreach(var nested in Children(child))yield return nested; } }
    static void Pump(int times=1) { for(int i=0;i<times;i++) { System.Windows.Forms.Application.DoEvents();System.Threading.Thread.Sleep(20); } }
    static void Await(Func<bool> test,string what) { var end=DateTime.UtcNow.AddSeconds(8);while(DateTime.UtcNow<end) { if(test())return;Pump(); }throw new Exception("Timed out: "+what); }

    static Assembly assembly;static string root;
    sealed class Session {
        internal object Runtime,Engine;internal string Profile;
        internal Window Guide { get { return (Window)Get(Runtime,"setupWindow"); } }
        internal FrameworkElement Find(string tag) { var guide=Guide;return guide==null?null:Children(guide).OfType<FrameworkElement>().FirstOrDefault(c=>c.Tag as string==tag); }
        internal void Click(string tag) { var element=Find(tag);if(element==null)throw new Exception("Missing control "+tag);element.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Pump(3); }
        internal bool Needs { get { return (bool)Get(Engine,"WpfNeedsOnboarding"); } }
        internal bool CardShown { get { Call(Runtime,"Refresh");Pump(2);return ((UIElement)Get(Runtime,"hudSetup")).Visibility==Visibility.Visible; } }
        // What decides whether the player sees the minimap: map layer drawn, card gone, HUD switched on and sized from the settings.
        internal bool MapShown(out string why) {
            Call(Runtime,"Refresh");Pump(2);
            var map=(UIElement)Get(Runtime,"hudMap");var card=(UIElement)Get(Runtime,"hudSetup");var hud=(Window)Get(Runtime,"hud");var state=Call(Engine,"WpfSnapshot",false);
            int width=(int)state.GetType().GetField("HudWidth",Flags).GetValue(state);
            bool enabled=(bool)Get(Runtime,"hudEnabled"),setup=(bool)Get(Runtime,"HudSetupMode");
            why="map="+map.Visibility+" card="+card.Visibility+" enabled="+enabled+" setupMode="+setup+" width="+hud.Width+"/"+width;
            return map.Visibility==Visibility.Visible&&card.Visibility==Visibility.Collapsed&&enabled&&!setup&&Math.Abs(hud.Width-width)<.5;
        }
        internal void Ready() {
            var start=Get(Runtime,"guideStart");start.GetType().GetField("Ready",Flags).SetValue(start,true);
            Await(()=>Find("setup-next")!=null&&Find("setup-next").IsEnabled,"green light enables Next");
        }
        internal void Dispose() { ((IDisposable)Runtime).Dispose();Pump(3); }
    }
    static Session Open(string name,string settings=null) {
        string profile=Path.Combine(root,name);Directory.CreateDirectory(profile);
        if(settings!=null&&!File.Exists(Path.Combine(profile,"settings.ini")))File.WriteAllText(Path.Combine(profile,"settings.ini"),settings);
        var type=assembly.GetType("ScumMiniMap.WpfFieldConsoleRuntime");
        var session=new Session { Profile=profile,Runtime=Activator.CreateInstance(type,Flags,null,new object[]{profile,true},null) };
        session.Engine=Get(session.Runtime,"engine");
        // Production gating (diagnostic runtimes otherwise never show the card).
        Set(session.Runtime,"hudSetupPreview",true);
        return session;
    }
    static void ExpectMap(Session s,string name) { string why;bool ok=s.MapShown(out why);Check(ok,name+(ok?"":" ["+why+"]")); }
    static void StartNew(Session s,string name) {
        Call(s.Runtime,"ShowSetupWindow",false);Pump(5);
        Check(s.Guide!=null&&s.Needs&&s.CardShown,name+": a new player's guide shows the setup card instead of the map");
    }

    [STAThread]static int Main(string[] args) {
        try {
            assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));root=Path.GetFullPath(args[1]);Directory.CreateDirectory(root);
            if(args.Length>2&&args[2]=="restart") {
                var r=Open("closed");Check(r.Needs,"The next launch still needs the guide");StartNew(r,"Restarted");r.Ready();
                for(int i=0;i<7;i++)r.Click("setup-next");
                Check(r.Guide==null&&!r.Needs,"The restarted guide completes");ExpectMap(r,"The minimap shows after the restarted guide");r.Dispose();
                return failures==0?0:1;
            }

            // 1. Page 7 "Start playing".
            var s=Open("finish");StartNew(s,"Finish");
            Await(()=>(bool)Get(s.Engine,"WpfCopyKeyLearningActive"),"page 1 listens for the key");
            Check((bool)Get(s.Engine,"CopyLearningHoldsTracking"),"A new player's automatic copy waits on page 1 until the key is known");
            Check(!s.Find("setup-next").IsEnabled&&!s.Find("onb2-rail-1").IsEnabled&&s.Find("onb2-close")==null,"A new player's page 1 stays gated until the green light");
            s.Ready();
            for(int i=0;i<6;i++)s.Click("setup-next");
            s.Click("setup-next");
            Check(s.Guide==null&&!s.Needs,"Start playing on page 7 completes the guide");ExpectMap(s,"The minimap shows after Start playing");s.Dispose();

            // 2. "Skip the tour and play" on pages 2–6.
            for(int page=2;page<=6;page++) {
                s=Open("skip-tour-"+page);StartNew(s,"Skip tour "+page);s.Ready();
                for(int i=1;i<page;i++)s.Click("setup-next");
                s.Click("onb2-skip-tour");
                Check(s.Guide==null&&!s.Needs,"Skip the tour on page "+page+" completes the guide");ExpectMap(s,"The minimap shows after skipping the tour on page "+page);s.Dispose();
            }

            // 3. Page 1 "skip for now" after 60 s, then the rest of the guide.
            s=Open("skip-start");StartNew(s,"Skip start");
            var start=Get(s.Runtime,"guideStart");start.GetType().GetField("Opened",Flags).SetValue(start,DateTime.UtcNow.AddSeconds(-61));
            Await(()=>s.Find("onb2-skip")!=null&&s.Find("onb2-skip").Visibility==Visibility.Visible,"skip link after 60 s");
            s.Click("onb2-skip");
            Check(s.CardShown,"After skipping page 1 the card stays until the guide ends");
            for(int i=0;i<6;i++)s.Click("setup-next");
            Check(s.Guide==null&&!s.Needs,"Skipping page 1 and finishing completes the guide");ExpectMap(s,"The minimap shows after skipping page 1");s.Dispose();

            // 4. The settings cannot be saved.
            s=Open("save-fails");StartNew(s,"Save fails");s.Ready();
            Set(s.Engine,"diagnosticMode",false);Set(s.Engine,"settingsPath",Path.Combine(s.Profile,"missing","folder","settings.ini"));
            bool warned=false;
            var closer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
            closer.Tick+=(o,e)=> { foreach(var w in OpenDialogs().ToArray()) { warned=true;w.Close(); } };
            closer.Start();
            try { for(int i=0;i<6;i++)s.Click("setup-next");s.Click("setup-next"); } finally { closer.Stop();Set(s.Engine,"diagnosticMode",true); }
            Check(warned,"A failed save shows the save warning");
            Check(s.Guide==null&&!s.Needs,"A failed save still ends the guide for this run");ExpectMap(s,"The minimap shows even when the settings could not be saved");
            Check(!File.Exists(Path.Combine(s.Profile,"settings.ini")),"Nothing was saved, so the guide returns next launch");s.Dispose();

            // 5. The guide window disappears without finishing (exit, crash), then the app starts again.
            s=Open("closed");StartNew(s,"Closed");
            s.Guide.Close();Pump(5);
            Check(s.Guide==null&&s.Needs,"Closing the window without finishing leaves the guide pending");ExpectMap(s,"With no guide window the minimap shows");
            s.Dispose();
            // A real restart is a new process (WPF keeps the first run's fonts cached in this one).
            var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location,"\""+args[0]+"\" \""+args[1]+"\" restart") { UseShellExecute=false,RedirectStandardOutput=true });
            string childOutput=child.StandardOutput.ReadToEnd();child.WaitForExit();Console.Write(childOutput);
            Check(child.ExitCode==0,"The restarted run passes its checks");

            // 6. An existing player opens the guide from ? and closes it.
            s=Open("existing","Welcomed=True\nWpfDefaultsRevision=1\n");
            Check(!s.Needs,"An existing player does not need the guide");
            Call(s.Runtime,"ShowSetupWindow",true);Pump(5);
            Check(s.Guide!=null&&!s.CardShown,"Opening the guide again keeps the minimap");
            Await(()=>(bool)Get(s.Engine,"WpfCopyKeyLearningActive"),"page 1 listens for the key");
            Check(!(bool)Get(s.Engine,"CopyLearningHoldsTracking"),"An existing player's automatic copy keeps running while page 1 is open");ExpectMap(s,"The minimap stays while an existing player reads the guide");
            string savedSettings=File.ReadAllText(Path.Combine(s.Profile,"settings.ini"));
            var reopened=Get(s.Runtime,"guideStart");Check(!(bool)reopened.GetType().GetField("Ready",Flags).GetValue(reopened),"The existing player has no position yet (not in a sandbox or server)");
            Await(()=>s.Find("setup-next")!=null&&s.Find("setup-next").IsEnabled,"an existing player's Next works without the green light");
            Check(s.Find("setup-next").IsEnabled&&s.Find("onb2-finish-first").Visibility!=Visibility.Visible&&s.Find("onb2-skip").Visibility!=Visibility.Visible,"An existing player can leave page 1 without going through it again");
            bool railOpen=true;for(int i=0;i<7;i++)railOpen&=s.Find("onb2-rail-"+i)!=null&&s.Find("onb2-rail-"+i).IsEnabled;
            Check(railOpen,"Every step on the left is open to an existing player");
            s.Click("onb2-rail-4");
            Check(s.Find("onb2-squad-create")!=null||s.Find("setup-private-positions")!=null,"An existing player jumps straight to page 5");
            Check(s.Find("onb2-close")!=null&&s.Find("onb2-skip-tour")==null,"An existing player sees Close instead of Skip the tour");
            s.Click("setup-back");s.Click("onb2-rail-0");s.Click("setup-next");
            Check(s.Find("onb2-squad-create")==null&&s.Find("setup-preview")!=null,"Next on page 1 goes to page 2 for an existing player");
            s.Click("onb2-close");
            Check(s.Guide==null&&!s.Needs,"Close shuts the guide for an existing player");
            Check(File.ReadAllText(Path.Combine(s.Profile,"settings.ini"))==savedSettings,"Closing the guide changes no settings");
            ExpectMap(s,"The minimap stays after an existing player closes the guide");s.Dispose();
            s=Open("existing-x","Welcomed=True\nWpfDefaultsRevision=1\n");Call(s.Runtime,"ShowSetupWindow",true);Pump(5);
            s.Guide.Close();Pump(5);Check(s.Guide==null,"An existing player can close the guide window itself");ExpectMap(s,"The minimap stays after the window is closed");s.Dispose();

            // 7. The player hid the overlay with the show/hide key during the guide.
            s=Open("hidden");StartNew(s,"Hidden");s.Ready();
            Set(s.Runtime,"hudEnabled",false);
            for(int i=0;i<7;i++)s.Click("setup-next");
            Check(s.Guide==null&&!s.Needs,"The guide completes after hiding the overlay");ExpectMap(s,"The minimap shows after the guide even if it was hidden before");s.Dispose();

            // 8. The card follows page 1's state.
            s=Open("card");StartNew(s,"Card");
            var keyText=(TextBlock)Get(s.Runtime,"hudSetupKey");var light=(TextBlock)Get(s.Runtime,"hudSetupLight");var done=(TextBlock)Get(s.Runtime,"hudSetupDone");
            Call(s.Runtime,"Refresh");Pump(2);
            Check(done.Visibility==Visibility.Collapsed&&light.Text.Length>0&&keyText.Text.Length>0,"The card asks for the key and waits for a position");
            Func<string,string> text=key=>(string)assembly.GetType("ScumMiniMap.Localization").GetMethod("Get",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic,null,new[]{typeof(string)},null).Invoke(null,new object[]{key});
            var hint=(TextBlock)Get(s.Runtime,"hudSetupHint");var windowMark=(TextBlock)Get(s.Runtime,"hudSetupWindowMark");
            Check(hint.Visibility==Visibility.Visible&&hint.Text==text("Onb2HudStartGame")&&windowMark.Text!="✓","Without SCUM running the card asks to open the game and leaves window mode unticked");
            // Repeated refreshes must not resize or redraw the overlay (that made it flicker).
            var hudWindow=(Window)Get(s.Runtime,"hud");int resized=0;hudWindow.SizeChanged+=(o,e)=>resized++;foreach(var size in new[]{FrameworkElement.WidthProperty,FrameworkElement.HeightProperty})System.ComponentModel.DependencyPropertyDescriptor.FromProperty(size,typeof(Window)).AddValueChanged(hudWindow,(o,e)=>resized++);
            double width=hudWindow.Width,height=hudWindow.Height;var signature=Get(s.Runtime,"hudSetupSignature");int textChanges=0;
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock)).AddValueChanged(light,(o,e)=>textChanges++);
            for(int i=0;i<20;i++) { Set(s.Runtime,"lastRefresh",-1000L);Call(s.Runtime,"Refresh");Pump(); }
            Check(hudWindow.Width==width&&hudWindow.Height==height&&resized==0&&textChanges==0&&object.Equals(signature,Get(s.Runtime,"hudSetupSignature")),"The setup card stays still across refreshes (no resize or redraw)");
            var learnType=s.Engine.GetType().GetField("copyLearnState",Flags).FieldType;
            string taken=(string)assembly.GetType("ScumMiniMap.Localization").GetMethod("Get",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic,null,new[]{typeof(string)},null).Invoke(null,new object[]{"Onb2KeyTaken"});
            Set(s.Engine,"copyLearnState",Enum.Parse(learnType,"Taken"));
            Await(()=>((TextBlock)s.Find("onb2-key-status")).Text==taken,"page 1 shows the conflict");Call(s.Runtime,"Refresh");Pump(2);
            Check(keyText.Text==taken,"The card and page 1 show the same key conflict");
            s.Ready();Call(s.Runtime,"Refresh");Pump(2);
            Check(done.Visibility==Visibility.Visible,"Once page 1 is done the card says to go back to the guide");
            s.Dispose();
        } catch(Exception error) { Console.WriteLine("FAIL: "+error.GetBaseException().GetType().Name+": "+error.GetBaseException().Message);Console.WriteLine(error.GetBaseException().StackTrace);failures++; }
        Console.WriteLine(failures==0?"Onboarding overlay checks passed.":failures+" onboarding overlay check(s) failed.");
        return failures==0?0:1;
    }
    // Message boxes (WpfKit.Ask) are borderless, sized to their text and owned by nothing we track.
    static IEnumerable<Window> OpenDialogs() {
        foreach(PresentationSource source in PresentationSource.CurrentSources.Cast<PresentationSource>().ToArray()) {
            var window=source.RootVisual as Window;
            if(window!=null&&window.IsVisible&&window.SizeToContent==SizeToContent.Height&&window.WindowStyle==WindowStyle.None&&window.Tag as string!="onboarding")yield return window;
        }
    }
}
