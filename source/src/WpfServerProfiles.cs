using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ScumMiniMap {
    internal sealed partial class WpfFieldConsoleRuntime {
        GameSessionWatcher gameWatcher;
        Button serverRail;
        Task<bool> squadWork;
        int squadRevision=-1;
        string squadProfileKey,squadRetryKey,squadFailedCurrent;
        volatile string squadRequestedKey;
        volatile bool serverProfilesDisposed;
        bool squadKeyKnown,squadDetached;
        DateTime nextSquadReconcile,nextSquadSwitch;
        bool serverNoticePending;
        int serverNoticeMarkers;
        bool postUpdatePending;
        string postUpdateFolder;

        void StartServerProfiles() {
            engine.WpfSquadLabelForProfile=SquadLabelFor;
            engine.WpfLegacySquadLabel=()=>ServerNoticeSquadLabel(true);
            var store=engine.WpfServerProfileStore;if(relayGroups!=null&&store!=null)relayGroups.BoundSquadLastUsed=store.SquadLastUsed;
            try {
                if(store!=null&&!store.Migrated&&!store.NoticeShown) {
                    serverNoticeMarkers=store.CountLegacyMarkers();
                    bool hasSquads=relayGroups!=null&&relayGroups.Groups.Length>0;
                    if(engine.WpfIsFirstLaunch||(serverNoticeMarkers==0&&!hasSquads))store.MarkNoticeShown();
                    else serverNoticePending=true;
                }else if(store!=null&&store.Migrated&&!store.NoticeShown) {
                    int count;string key,squad;
                    if(store.TryLoadNoticeSummary(out count,out key,out squad)) {
                        engine.WpfMigratedCount=count;engine.WpfMigratedKey=key;engine.WpfMigratedSquad=squad;
                        serverNoticePending=true;
                    }
                }
            } catch(Exception error) { Program.LogException("ServerProfileNotice",error); }
            squadProfileKey=engine.WpfLastRealProfileKey;squadKeyKnown=true;squadRevision=engine.WpfServerProfileRevision;
            try {
                var current=relayGroups!=null&&store!=null?relayGroups.Current:null;
                if(current!=null) {
                    Func<ServerProfile,bool> owns=p=>p!=null&&p.SquadConnected&&
                        string.Equals(p.SquadId,current.Id,StringComparison.OrdinalIgnoreCase);
                    if(!owns(store.Find(squadProfileKey))) {
                        var owner=store.Profiles.FirstOrDefault(owns);
                        if(owner!=null)squadProfileKey=owner.Key;
                    }
                }
            } catch(Exception error) { Program.LogException("StartServerProfiles",error); }
            if(diagnostic||serverProfilesDisposed)return;
            try {
                gameWatcher=new GameSessionWatcher(GameSessionLog.DefaultPath,session=> {
                    if(!serverProfilesDisposed)PostUi(()=> { if(!serverProfilesDisposed)OnGameSession(session); });
                });
                gameWatcher.Start();
            }
            catch(Exception error) { Program.LogException("StartServerProfiles",error);DisposeServerProfiles(); }
        }

        void OnGameSession(GameSession session) {
            try { engine.WpfApplyGameSession(session,gameWatcher!=null&&gameWatcher.LogFound);TickServerProfiles();Refresh(); }
            catch(Exception error) { Program.LogException("WpfGameSession",error); }
        }

        string SquadLabelFor(string key) {
            var store=engine.WpfServerProfileStore;if(store==null||key==null||relayGroups==null)return null;
            var profile=store.Find(key);return profile==null||!profile.SquadConnected?null:RelaySquadLabel(profile.SquadId);
        }

        string RelaySquadLabel(string id) {
            if(relayGroups==null||string.IsNullOrEmpty(id))return null;
            var group=relayGroups.GroupViews.FirstOrDefault(g=>string.Equals(g.Id,id,StringComparison.OrdinalIgnoreCase));return group==null?null:group.Label;
        }

        string ServerNoticeSquadLabel(bool legacyFirst) {
            var store=engine.WpfServerProfileStore;
            if(store==null||relayGroups==null)return null;
            var current=relayGroups.Current;
            string id=current==null?null:current.Id;
            return RelaySquadLabel(legacyFirst?(store.LegacySquadId??id):(id??store.LegacySquadId));
        }

        internal static bool ToastCanStart(bool waiting,bool dialogsOpen,bool setupOpen,bool onboarding,bool updateBusy,bool hudVisible) {
            return waiting&&!dialogsOpen&&!setupOpen&&!onboarding&&!updateBusy&&hudVisible;
        }

        internal static string FitHudToast(string text,string shortText,double width,Func<string,double,int> lineCount) {
            return shortText==null||lineCount(text,width)<=2?text:shortText;
        }

        internal static int HudToastLines(TextBlock sample,string text,double width) {
            var measure=new TextBlock {
                Text=text,FontFamily=sample.FontFamily,FontSize=sample.FontSize,FontWeight=sample.FontWeight,
                FontStyle=sample.FontStyle,FontStretch=sample.FontStretch,TextWrapping=TextWrapping.Wrap,
                LineHeight=sample.LineHeight,LineStackingStrategy=sample.LineStackingStrategy
            };
            measure.Measure(new Size(width,double.PositiveInfinity));
            return Math.Max(1,(int)Math.Round(measure.DesiredSize.Height/measure.LineHeight));
        }

        void SyncHudToast(bool active) {
            hudToast.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            hudLocationRow.Visibility=active?Visibility.Collapsed:Visibility.Visible;
            if(!active)return;
            double width=((StackPanel)hudToast.Parent).ActualWidth;
            if(width<=0)width=hud.Width-80;
            string text=engine.WpfToastText,shortText=engine.WpfToastShortText;
            if(hudToastSource==text&&hudToastShortSource==shortText&&hudToastWidth==width)return;
            hudToast.Text=FitHudToast(text,shortText,width,(value,w)=>HudToastLines(hudToast,value,w));
            hudToastSource=text;hudToastShortSource=shortText;hudToastWidth=width;
        }

        internal static bool ServerNoticeReady(bool pending,bool dialogsOpen,bool setupOpen,bool onboarding,bool updateBusy,bool gameFocused,bool mapOpen) {
            return pending&&!dialogsOpen&&!setupOpen&&!onboarding&&!updateBusy&&(mapOpen||!gameFocused);
        }

        internal static string NextDeferredDialog(bool postUpdatePending,bool noticePending,bool dialogsOpen,bool setupOpen,bool onboarding,bool updateBusy,bool gameFocused,bool mapOpen) {
            if(!ServerNoticeReady(postUpdatePending||noticePending,dialogsOpen,setupOpen,onboarding,updateBusy,gameFocused,mapOpen))return null;
            return postUpdatePending?"update":"notice";
        }

        void TryShowDeferredDialogs() {
            if(diagnostic||(!postUpdatePending&&!serverNoticePending))return;
            string next=NextDeferredDialog(postUpdatePending,serverNoticePending,dialogs.Count>0,setupWindow!=null,
                engine.WpfNeedsOnboarding,engine.WpfUpdateUiBusy,Native.GameFocused(),tactical.IsVisible);
            if(next=="update") {
                postUpdatePending=false;
                try { Program.CompletePostUpdate(postUpdateFolder,ShowPostUpdate); }
                catch(Exception error) { Program.LogException("PostUpdate",error); }
                return;
            }
            if(next!="notice")return;
            serverNoticePending=false;
            Modal(BuildServerNotice());
        }

        void AcknowledgeServerNotice() {
            try { engine.WpfServerProfileStore.MarkNoticeShown(); }
            catch(Exception error) { Program.LogException("ServerProfileNotice",error); }
        }

        void TickServerProfiles() {
            if(serverProfilesDisposed)return;
            engine.WpfRetryProfileSwitch();
            TryShowDeferredDialogs();
            if(serverProfilesDisposed)return;
            if(serverRail!=null) {
                string tip=Localization.T("ServerProfilesTooltip",engine.WpfActiveProfileName);
                if(!string.Equals(serverRail.ToolTip as string,tip,StringComparison.Ordinal))serverRail.ToolTip=tip;
            }
            var store=engine.WpfServerProfileStore;var groups=relayGroups;
            string to=engine.WpfServerProfileAuto&&engine.WpfActiveProfileDetected?engine.WpfDetectedProfileKey:null;
            squadRequestedKey=squadLeaving?null:to;
            if(squadLeaving||to==null||!squadKeyKnown||groups==null||store==null||squadWork!=null)return;
            int revision=engine.WpfServerProfileRevision;
            if(squadRevision!=revision) { squadRevision=revision;nextSquadReconcile=DateTime.MinValue; }
            string from=squadProfileKey;bool resume=squadDetached,switching=resume||from!=to;
            var now=DateTime.UtcNow;
            if(switching) { if(to==squadRetryKey&&now<nextSquadSwitch)return; }
            else { if(now<nextSquadReconcile)return;nextSquadReconcile=now.AddSeconds(3); }
            var target=new RelaySquadTarget(groups);bool started=false;
            string failedCurrent=squadFailedCurrent,after=null;
            squadWork=Task.Run(()=>groups.RunProfileOperation(()=> {
                if(serverProfilesDisposed||squadRequestedKey!=to)return false;
                started=true;
                if(!switching) {
                    if(!target.CurrentPending)ServerSquadSwitcher.Reconcile(store,target,to);
                    return true;
                }
                if(resume&&!string.Equals(failedCurrent,target.CurrentSquadId,StringComparison.OrdinalIgnoreCase))return true;
                string want;
                bool switched=resume?ServerSquadSwitcher.ApplySwitch(store,target,from,to,false,out want)
                    :ServerSquadSwitcher.TrySwitch(store,target,from,to,out want);
                after=target.CurrentSquadId;
                return switched;
            }));
            squadWork.ContinueWith(task=> {
                try {
                    bool success=task.Status==TaskStatus.RanToCompletion&&task.Result;
                    if(task.IsFaulted)Program.LogException("ServerSquadSwitch",task.Exception);
                    if(serverProfilesDisposed)return;
                    PostUi(()=> {
                        squadWork=null;
                        if(serverProfilesDisposed||!switching||!started)return;
                        if(success) {
                            squadProfileKey=to;squadDetached=false;squadRetryKey=null;squadFailedCurrent=null;
                            nextSquadReconcile=DateTime.UtcNow.AddSeconds(3);
                        }else {
                            squadFailedCurrent=after;
                            squadDetached|=target.Detached;squadRetryKey=to;nextSquadSwitch=DateTime.UtcNow.AddSeconds(5);
                        }
                        try { Refresh(); }catch(Exception error) { Program.LogException("ServerSquadRefresh",error); }
                    });
                }catch(Exception error) { Program.LogException("ServerSquadSwitch",error); }
            },TaskScheduler.Default);
        }

        sealed class RelaySquadTarget:ISquadSwitchTarget {
            readonly RelayGroupStore store;
            internal bool Detached;
            internal RelaySquadTarget(RelayGroupStore store) { this.store=store; }
            public string CurrentSquadId { get { var current=store.Current;return current==null?null:current.Id; } }
            public bool CurrentPending { get { var current=store.Current;return current!=null&&!string.IsNullOrEmpty(current.Pending); } }
            RelayMembership Find(string id) { return store.Groups.FirstOrDefault(g=>string.Equals(g.Id,id,StringComparison.OrdinalIgnoreCase)); }
            public bool SquadExists(string id) { return Find(id)!=null; }
            // Local disconnect only. Never call LeaveSquad, Delete or Rotate.
            public void Disconnect(string id) {
                var group=Find(id);if(group==null||group.Pending!="")throw new InvalidOperationException();
                store.Leave(group);Detached=true;
            }
            public void Connect(string id) {
                var group=Find(id);if(group==null||group.Pending!="")throw new InvalidOperationException();
                Detached=true;store.Connect(group);
            }
        }

        void DisposeServerProfiles() {
            serverProfilesDisposed=true;squadRequestedKey=null;squadKeyKnown=false;
            var watcher=gameWatcher;gameWatcher=null;if(watcher!=null)watcher.Dispose();
        }

        Window BuildServerNotice() {
            string title=S("ServerNoticeTitle");var window=Window(title,600,520);
            window.SizeToContent=SizeToContent.Height;
            window.MaxHeight=Math.Min(window.MaxHeight,SystemParameters.WorkArea.Height);
            var dialog=new WpfKit.Dialog(window,title);
            var body=new StackPanel { Tag="server-notice-body" };dialog.Add(body);
            Action<string> line=value=> {
                var row=new DockPanel { Margin=new Thickness(0,5,0,5) };
                var bullet=new TextBlock { Text="•",FontSize=15,Width=20,Foreground=WpfFieldTheme.Muted,VerticalAlignment=VerticalAlignment.Top };
                DockPanel.SetDock(bullet,Dock.Left);row.Children.Add(bullet);
                var text=WpfKit.Help(value,15);text.Foreground=WpfFieldTheme.Ink;text.TextWrapping=TextWrapping.Wrap;
                row.Children.Add(text);body.Children.Add(row);
            };
            line(S("ServerNoticeAuto"));
            if(engine.WpfMigratedKey!=null) {
                string name=engine.WpfProfileName(engine.WpfMigratedKey);
                if(engine.WpfMigratedCount>0)line(Localization.T("ServerNoticeMarkersDone",engine.WpfMigratedCount,name));
                if(engine.WpfMigratedSquad!=null)line(Localization.T("ServerNoticeSquadDone",engine.WpfMigratedSquad,name));
            }else {
                if(serverNoticeMarkers>0)line(Localization.T("ServerNoticeMarkers",serverNoticeMarkers));
                string squad=ServerNoticeSquadLabel(false);
                if(!string.IsNullOrEmpty(squad))line(Localization.T("ServerNoticeSquad",squad));
                line(S("ServerNoticeSingle"));
            }
            line(S("ServerNoticeZones"));
            line(S("ServerNoticeMove"));
            var open=WpfKit.Quiet(S("ServerNoticeOpen"),()=> {
                AcknowledgeServerNotice();window.Close();
                application.Dispatcher.BeginInvoke(new Action(()=>Modal(BuildServerProfiles())));
            },"server");open.Tag="server-notice-open";
            var ok=WpfKit.Primary(S("ServerNoticeOk"),()=> { AcknowledgeServerNotice();window.Close(); },"check");ok.Tag="server-notice-ok";
            dialog.AddAction(open);dialog.AddAction(ok);
            return window;
        }

        Window BuildServerProfiles() {
            var window=Window(S("ServerProfiles"),760,640);
            var dialog=new WpfKit.Dialog(window,S("ServerProfiles"),S("ServerProfilesHelp"));dialog.AddClose(S("Close"));
            var body=new StackPanel();dialog.Add(body);
            Action draw=null;Action changed=()=> { draw();Refresh(); };
            draw=()=> {
                body.Children.Clear();
                var profiles=engine.WpfServerProfileList();var active=profiles.FirstOrDefault(p=>p.IsActive);
                string activeName=engine.WpfActiveProfileName;
                var current=new StackPanel();current.Children.Add(WpfKit.Strong(activeName,17));
                string detail=engine.WpfProfileName(null);
                if(active!=null&&active.Key!=null)detail=active.IsServer?(active.Address??""):Localization.T("ServerProfileSinglePlayer",active.Profile??0);
                if(!string.Equals(detail,activeName,StringComparison.Ordinal))current.Children.Add(WpfKit.Help(detail));
                int status=engine.WpfServerProfileStatus;string detected=engine.WpfDetectedProfileKey;
                string statusText=status==2?S("ServerProfileStatusNoLog"):status!=1?S("ServerProfileStatusWatching")
                    :detected==engine.WpfActiveProfileKey?S("ServerProfileStatusDetectedCurrent")
                    :Localization.T("ServerProfileStatusDetected",engine.WpfProfileName(detected));
                current.Children.Add(WpfKit.Note(statusText,status==2?"warn":"info"));
                if(detected!=null&&engine.WpfActiveProfileKey!=detected)current.Children.Add(WpfKit.Note(S("ServerProfileViewing")));
                body.Children.Add(WpfKit.Card(current));

                var auto=WpfKit.Check(S("ServerProfileAuto"),engine.WpfServerProfileAuto,"server-profile-auto");
                RoutedEventHandler setAuto=(s,e)=> {
                    bool on=auto.IsChecked==true;engine.WpfSetServerProfileAuto(on);
                    if(on)squadRevision=-1;
                    TickServerProfiles();changed();
                };
                auto.Checked+=setAuto;auto.Unchecked+=setAuto;body.Children.Add(auto);

                var rows=new List<UIElement>();
                foreach(var profile in profiles) {
                    var p=profile;string key=p.Key;
                    var meta=new List<string>();
                    if(p.IsServer&&!string.IsNullOrEmpty(p.Address)&&!string.Equals(p.Address,p.Name,StringComparison.Ordinal))meta.Add(p.Address);
                    meta.Add(p.Deaths>0?Localization.T("ServerProfileMarkersDeath",p.Markers,p.Deaths):Localization.T("ServerProfileMarkers",p.Markers));
                    string label=RelaySquadLabel(p.SquadId);if(!string.IsNullOrEmpty(label))meta.Add(Localization.T("ServerProfileSquad",label));
                    if(p.LastEnteredUtc!=DateTime.MinValue)meta.Add(Localization.T("ServerProfileLastSeen",p.LastEnteredUtc.ToLocalTime().ToString("g",CultureInfo.CurrentCulture)));
                    Button rename=null,view=null,delete=null;
                    if(key!=null) {
                        rename=WpfKit.Quiet(S("ServerProfileRename"),()=> { Modal(BuildRenameServerProfile(p));changed(); },"pencil");
                        rename.MinHeight=32;rename.Tag="server-profile-rename:"+key;
                    }
                    if(!p.IsActive) {
                        view=WpfKit.Quiet(S("ServerProfileView"),()=> { engine.WpfViewServerProfile(key);changed(); },"eye");
                        view.MinHeight=32;view.Tag="server-profile-view:"+key;
                    }
                    if(key!=null&&!p.IsActive&&!p.IsDetected) {
                        delete=WpfKit.Quiet(S("ServerProfileDelete"),()=> {
                            int count=engine.WpfServerProfileStore.CountAllMarkers(key,true);
                            if(count!=0&&WpfKit.Ask(window,Localization.T("ServerProfileDeleteConfirm",p.Name,count<0?"?":(object)count),S("ServerProfileDelete"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                            engine.WpfDeleteServerProfile(key);changed();
                        },"trash-2");
                        delete.MinHeight=32;delete.Tag="server-profile-delete:"+key;
                    }
                    string icon=key==null?"bookmark":p.IsServer?"server":"users", title=p.Name+(p.IsActive?"  · "+S("ServerProfileCurrent"):"");
                    rows.Add(WpfKit.Row(WpfKit.IconTile(icon,null,30),title,string.Join(" · ",meta),rename,view,delete));
                }
                body.Children.Add(WpfKit.Section(S("ServerProfileList"),rows.Count==0?WpfKit.Empty(S("ServerProfileEmpty"),"server"):WpfKit.List(rows)));
            };
            draw();return window;
        }

        Window BuildRenameServerProfile(WpfServerProfileInfo profile) {
            string title=S("ServerProfileRename");var window=Window(title,560,320);var dialog=new WpfKit.Dialog(window,title,S("ServerProfileRenameHelp"));
            var name=WpfKit.Input(profile.Name,"server-profile-name",120);name.MinHeight=44;name.FontSize=16;dialog.Add(WpfKit.Field(S("ServerProfileNameLabel"),name));
            Action commit=()=> { if(engine.WpfRenameServerProfile(profile.Key,name.Text.Trim()))window.Close(); };
            dialog.AddAction(WpfKit.Quiet(S("Cancel"),()=>window.Close()));dialog.AddAction(WpfKit.Primary(S("MarkerSave"),commit,"check"));
            name.PreviewKeyDown+=(s,e)=> { if(e.Key==Key.Enter) { commit();e.Handled=true; } };
            window.ContentRendered+=(s,e)=> { name.Focus();name.SelectAll(); };
            return window;
        }

        Window BuildMoveMarker(MapZone marker,Action rebuild) {
            string title=S("MarkerMoveTitle");var window=Window(title,560,480);var dialog=new WpfKit.Dialog(window,title,marker.DisplayName);dialog.AddClose(S("Close"));
            var rows=new List<UIElement>();
            foreach(var profile in engine.WpfServerProfileList()) {
                if(profile.IsActive||profile.Key==null)continue;
                string key=profile.Key;
                var move=WpfKit.Primary(S("MarkerMoveHere"),()=> {
                    if(!engine.WpfSavedMarkers().Contains(marker)) { window.Close();rebuild();return; }
                    int n=engine.WpfMoveMarkersToProfile(new[]{marker},key);
                    if(n>0) { window.Close();rebuild();Refresh(); }
                    else WpfKit.Ask(window,engine.WpfTrackingStatus(),title,MessageBoxButton.OK,MessageBoxImage.Warning);
                },"arrow-right-left");move.Tag="marker-move-to:"+key;
                rows.Add(WpfKit.Row(WpfKit.IconTile(profile.IsServer?"server":"users",null,30),profile.Name,profile.Address,move));
            }
            dialog.Add(rows.Count==0?WpfKit.Empty(S("MarkerMoveNoTarget"),"server"):WpfKit.List(rows));return window;
        }
    }
}
