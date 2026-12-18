using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

class SidebarFoldTests {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static int failures;
    static object Get(object runtime,string name) { return runtime.GetType().GetField(name,Flags).GetValue(runtime); }
    static void Expect(Button toggle,bool open,string name) {
        // The window stays hidden. Visibility tracks the rail button even when IsVisible is false.
        bool ok=toggle.Visibility==(open?Visibility.Collapsed:Visibility.Visible)
            && (toggle.Tag as string)==(open?"tooltip:WpfCollapseSidebar":"tooltip:WpfExpandSidebar");
        Console.WriteLine((ok?"PASS: ":"FAIL: ")+name+(ok?"":" ["+toggle.Visibility+", "+toggle.Tag+"]"));
        if(!ok)failures++;
    }

    [STAThread]static int Main(string[] args) {
        try {
            var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            string profile=Path.GetFullPath(args[1]);Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile,"ui-theme.txt"),"tactical");
            var type=assembly.GetType("ScumMiniMap.WpfFieldConsoleRuntime",true);
            using(var runtime=(IDisposable)Activator.CreateInstance(type,Flags,null,new object[]{profile,true},null)) {
                var sync=(Action<bool,bool>)Get(runtime,"syncMapChrome");
                // The pane header has a second collapse button. Look only beside the rail's map button.
                var pages=(Dictionary<string,Button>)Get(runtime,"sidebarPageButtons");
                var rail=(Panel)pages["map"].Parent;
                var toggle=rail.Children.OfType<Button>().Single(b=>(b.Tag as string)=="tooltip:WpfCollapseSidebar"||(b.Tag as string)=="tooltip:WpfExpandSidebar");

                Expect(toggle,true,"The native map starts with the sidebar open");
                sync(false,false);
                Expect(toggle,false,"Zooming in folds the sidebar");
                sync(false,true);
                Expect(toggle,false,"Reopening while zoomed in keeps the sidebar folded");
                sync(true,false);
                Expect(toggle,true,"Zooming back to the native map restores the sidebar");

                sync(false,true);
                Expect(toggle,false,"Opening zoomed in after closing at native scale folds the sidebar");
                sync(true,true);
                Expect(toggle,true,"Reopening at native scale restores the auto-folded sidebar");

                sync(false,false);
                Expect(toggle,false,"Zooming in exposes the expand button");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(toggle,true,"Clicking the rail button opens the sidebar");
                sync(false,true);
                Expect(toggle,true,"Reopening while zoomed in respects the manual expansion");
            }
        } catch(Exception error) { Console.WriteLine("FAIL: "+error.GetBaseException());return 1; }
        return failures==0?0:1;
    }
}
