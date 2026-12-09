using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

// Editing a marker from the large map's right-click menu: saved markers (including the
// unnamed "Mark my position" ones) change name and icon; own route stops change name.
class MarkerEditTests {
    const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    const BindingFlags S=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static int failures;
    static void Check(bool ok,string message) { Console.WriteLine((ok?"PASS: ":"FAIL: ")+message);if(!ok)failures++; }
    static object Get(object o,string n) { var t=o.GetType();var f=t.GetField(n,F);return f!=null?f.GetValue(o):t.GetProperty(n,F).GetValue(o,null); }
    static void Set(object o,string n,object v) { o.GetType().GetField(n,F).SetValue(o,v); }
    static object Call(object o,string n,params object[] a) { return o.GetType().GetMethod(n,F).Invoke(o,a); }
    static IEnumerable<DependencyObject> Children(DependencyObject root) { foreach(object o in LogicalTreeHelper.GetChildren(root)) { var c=o as DependencyObject;if(c==null)continue;yield return c;foreach(var n in Children(c))yield return n; } }
    static T Tagged<T>(DependencyObject root,string tag) where T:FrameworkElement { return Children(root).OfType<T>().FirstOrDefault(c=>(c.Tag as string)==tag); }
    static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
    static object[] Markers(object engine) { return ((IEnumerable)Call(engine,"WpfSavedMarkers")).Cast<object>().ToArray(); }
    static PointF At(object marker) { return ((PointF[])Get(marker,"Points"))[0]; }
    static MenuItem EditItem(ContextMenu menu) { return menu.Items.OfType<MenuItem>().FirstOrDefault(i=>(i.Tag as string)=="marker-edit"); }
    [STAThread]static int Main(string[] args) {
        var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));string profile=Path.GetFullPath(args[1]);Directory.CreateDirectory(profile);
        var localization=asm.GetType("ScumMiniMap.Localization");var language=asm.GetType("ScumMiniMap.AppLanguage");
        Func<int,string,string> text=(lang,key)=> { localization.GetProperty("Current",S).SetValue(null,Enum.ToObject(language,lang),null);return (string)localization.GetMethod("Get",S,null,new[]{typeof(string)},null).Invoke(null,new object[]{key}); };
        foreach(string key in new[]{"MarkerEditNamed","MarkerEditTitle","MarkerEditHelp","MarkerEditStopHelp"}) {
            string en=text(0,key),zh=text(6,key),tw=text(14,key);
            Check(en!=key&&zh!=key&&tw!=key&&en!=zh&&zh!=tw,"'"+key+"' is translated for English, Simplified and Traditional Chinese");
        }
        text(0,"MarkerEditTitle");
        Func<object> create=()=>Activator.CreateInstance(asm.GetType("ScumMiniMap.WpfFieldConsoleRuntime"),F,null,new object[]{profile,true},null);
        object runtime=create();
        try {
            var engine=Get(runtime,"engine");Call(engine,"WpfPreviewPosition","{X=-336602.375 Y=-270302.625 Z=18853.264|P=0 Y=90 R=0}");
            Check((bool)Call(engine,"WpfWaypoint","Camp",(PointF?)new PointF(.43f,.47f)),"A named marker saves");
            Check((bool)Call(engine,"WpfMarkCurrent"),"'Mark my position' saves a marker without asking for a name");
            var named=Markers(engine).First(m=>(string)Get(m,"Name")=="Camp");var quick=Markers(engine).First(m=>(string)Get(m,"Name")!="Camp");
            var tactical=(Window)Get(runtime,"tactical");tactical.ShowActivated=false;tactical.Left=tactical.Top=-32000;tactical.Width=1200;tactical.Height=900;tactical.Show();
            Call(runtime,"Refresh");tactical.UpdateLayout();
            var map=Get(runtime,"tacticalMap");
            Check(Get(map,"EditWaypointRequested")!=null&&Get(map,"EditStopRequested")!=null,"The large map's right-click menu is wired to the marker editor");

            // Right-click on a saved marker: "Edit marker" near the top; delete stays.
            var menu=(ContextMenu)Call(map,"BuildContextMenu",At(named));var edit=EditItem(menu);
            Check(edit!=null&&menu.Items.IndexOf(edit)==1&&Convert.ToString(edit.Header).Contains("Camp"),"Right-clicking a saved marker offers 'Edit marker \"Camp\"' near the top");
            Check(menu.Items.OfType<MenuItem>().Any(i=>Convert.ToString(i.Header).Contains("Camp")&&!ReferenceEquals(i,edit)),"The delete item is still there");
            var quickMenu=(ContextMenu)Call(map,"BuildContextMenu",At(quick));
            Check(EditItem(quickMenu)!=null&&Convert.ToString(EditItem(quickMenu).Header).Contains((string)Get(quick,"Name")),"A 'Mark my position' marker can be edited too");
            var empty=(ContextMenu)Call(map,"BuildContextMenu",new PointF(.9f,.12f));
            Check(EditItem(empty)==null,"Right-clicking empty map shows no edit item");

            // Editor for a saved marker: name and icon, saved at once and kept after restart.
            var window=(Window)Call(runtime,"BuildEditMarker",named,null);
            var name=Tagged<TextBox>(window,"marker-editor-name");var icons=Tagged<ListBox>(window,"marker-icon");var save=Tagged<Button>(window,"marker-editor-save");
            Check(name!=null&&name.Text=="Camp"&&icons!=null&&(string)((ListBoxItem)icons.SelectedItem).Tag=="pin"&&save!=null,"The editor opens with the marker's name and icon");
            name.Text="  ";Check(!save.IsEnabled,"A blank name cannot be saved");
            name.Text="North camp";icons.SelectedItem=icons.Items.Cast<ListBoxItem>().First(i=>(string)i.Tag=="tent");Click(save);
            Check((string)Get(named,"Name")=="North camp"&&(string)Get(named,"Icon")=="tent"&&At(named)==new PointF(.43f,.47f),"Saving changes the name and icon and keeps the position");
            var mapState=Get(map,"State");
            Check(((IEnumerable)Get(mapState,"Saved")).Cast<object>().Any(z=>(string)Get(z,"Name")=="North camp"),"The large map shows the new name right away");
            var shared=((IEnumerable)Call(engine,"WpfSharedMarkers")).Cast<object>().ToArray();
            Check(shared.Any(m=>(string)Get(m,"Name")=="North camp")&&!shared.Any(m=>(string)Get(m,"Name")=="Camp"),"Markers shared with the squad carry the new name");
            window.Close();
            window=(Window)Call(runtime,"BuildEditMarker",quick,null);name=Tagged<TextBox>(window,"marker-editor-name");name.Text="Loot house";Click(Tagged<Button>(window,"marker-editor-save"));
            Check((string)Get(quick,"Name")=="Loot house","A 'Mark my position' marker can be renamed");
            window.Close();

            // Own route stop: name only, carried on the shared route.
            var destination=Activator.CreateInstance(asm.GetType("ScumMiniMap.MapZone"));Set(destination,"Name","Stop A");Set(destination,"Points",new[]{new PointF(.62f,.31f)});
            Call(runtime,"AddSquadDestination",destination);Call(runtime,"Refresh");
            var squad=Get(runtime,"squad");var stops=((IEnumerable)Get(squad,"Stops")).Cast<object>().ToArray();
            Check(stops.Length==1&&(string)Get(stops[0],"Name")=="Stop A","A route stop was added");
            menu=(ContextMenu)Call(map,"BuildContextMenu",new PointF(.62f,.31f));edit=EditItem(menu);
            Check(edit!=null&&Convert.ToString(edit.Header).Contains("Stop A"),"Right-clicking your own route stop offers 'Edit marker'");
            window=(Window)Call(runtime,"BuildEditMarker",null,stops[0]);
            Check(Tagged<ListBox>(window,"marker-icon")==null&&Tagged<TextBox>(window,"marker-editor-name").Text=="Stop A","A route stop's editor has the name and no icon picker");
            Tagged<TextBox>(window,"marker-editor-name").Text="River crossing";Click(Tagged<Button>(window,"marker-editor-save"));window.Close();
            stops=((IEnumerable)Get(squad,"Stops")).Cast<object>().ToArray();var published=((IEnumerable)Call(squad,"Local")).Cast<object>().ToArray();
            Check(stops.Length==1&&(string)Get(stops[0],"Name")=="River crossing"&&published.Any(m=>(string)Get(m,"Name")=="River crossing"),"The renamed stop is what the squad route publishes");
            Check(!(bool)Call(squad,"RenameStop",(string)Get(stops[0],"Id"),new string('x',97)),"An overlong stop name is rejected");
            tactical.Close();
        } finally { try { ((IDisposable)runtime).Dispose(); } catch(Exception) { } }
        runtime=create();
        try {
            var names=Markers(Get(runtime,"engine")).Select(m=>(string)Get(m,"Name")).ToArray();
            Check(names.Contains("North camp")&&names.Contains("Loot house")&&Markers(Get(runtime,"engine")).Any(m=>(string)Get(m,"Icon")=="tent"),"Edited names and icons survive a restart");
        } finally { try { ((IDisposable)runtime).Dispose(); } catch(Exception) { } }
        Console.WriteLine(failures==0?"ALL MARKER EDIT CHECKS PASSED":failures+" MARKER EDIT CHECK(S) FAILED");
        return failures==0?0:1;
    }
}
