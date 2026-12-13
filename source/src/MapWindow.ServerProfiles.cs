using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace ScumMiniMap {
    internal sealed class WpfServerProfileInfo {
        internal string Key,Name,Address,SquadId; internal int? Profile;
        internal bool IsServer,IsActive,IsDetected; internal DateTime LastEnteredUtc; internal int Markers,Deaths;
    }

    public sealed partial class MapWindow {
        ServerProfileStore serverProfiles;
        string activeProfileKey,detectedProfileKey,lastRealProfileKey;
        bool activeProfileManual;
        bool serverProfileAuto=true;
        string pendingSwitchKey;
        bool pendingSwitchForced;
        DateTime nextSwitchRetryUtc;
        bool gameLogFound; GameSession lastGameSession;
        internal Func<string,string> WpfSquadLabelForProfile;
        internal Func<string> WpfLegacySquadLabel;
        string pendingMigrationNote;
        bool legacyWaitingToastShown;
        internal int WpfMigratedCount;
        internal string WpfMigratedKey,WpfMigratedSquad;
        internal string WpfToastText { get; private set; }
        internal string WpfToastShortText { get; private set; }
        internal int WpfToastSeconds { get; private set; }
        internal DateTime WpfToastUntilUtc { get; private set; }
        internal int WpfServerProfileRevision { get; private set; }

        static bool IsSinglePlayerProfile(string key) { return key!=null&&key.StartsWith("sp-",StringComparison.Ordinal); }

        void InitServerProfiles() {
            try {
                serverProfiles=new ServerProfileStore(dataFolder);
                string key=GameSessionLog.IsValidGroupKey(lastRealProfileKey)?lastRealProfileKey:null;
                if(key==null&&serverProfiles.Migrated&&GameSessionLog.IsValidGroupKey(serverProfiles.MigratedKey))
                    key=serverProfiles.MigratedKey;
                lastRealProfileKey=key;
                if(key!=null) {
                    mapSidecarPaths=mapSidecarPaths.WithWaypoints(ServerProfileStore.WaypointsPath(mapSidecarPaths.Folder,key));
                    customWaypointsPath=mapSidecarPaths.WaypointsPath;
                }
                activeProfileKey=key;activeProfileManual=false;
            } catch(Exception e) {
                Program.LogException("ServerProfiles",e);activeProfileKey=null;zonesLoadFailed=true;
                if(lastRealProfileKey!=null)ScheduleProfileRetry(lastRealProfileKey,true);
            }
        }

        internal void WpfApplyGameSession(GameSession session,bool logFound) {
            try {
                WpfVerifyAccess();
                gameLogFound=logFound;lastGameSession=session==null?null:session.Clone();
                string key=session==null||!logFound?null:session.GroupKey;
                if(key!=detectedProfileKey&&!pendingSwitchForced)pendingSwitchKey=null;
                detectedProfileKey=key;
                if(key==null||serverProfiles==null)return;
                try { serverProfiles.Touch(session,DateTime.UtcNow); }
                catch(Exception e) { Program.LogException("ServerProfiles",e); }
                ApplyProfileSelection();
            } catch(Exception e) { Program.LogException("ServerProfiles",e); }
        }

        void ScheduleProfileRetry(string key,bool forced) {
            pendingSwitchKey=key;pendingSwitchForced=forced;
            nextSwitchRetryUtc=DateTime.UtcNow.AddSeconds(5);
        }

        internal void WpfRetryProfileSwitch() {
            try {
                WpfVerifyAccess();
                if(serverProfiles!=null&&serverProfiles.RetryFailedReads()) {
                    if(detectedProfileKey!=null) { ApplyProfileSelection();return; }
                    if(activeProfileKey==null&&serverProfiles.Migrated&&GameSessionLog.IsValidGroupKey(serverProfiles.MigratedKey))
                        SwitchProfile(serverProfiles.MigratedKey,false,true);
                }
                if(pendingSwitchKey==null||DateTime.UtcNow<nextSwitchRetryUtc)return;
                ApplyProfileSelection();
            } catch(Exception e) {
                nextSwitchRetryUtc=DateTime.UtcNow.AddSeconds(5);
                Program.LogException("ServerProfiles",e);
            }
        }

        void ShowToast(string text,string shortText,int seconds) {
            WpfVerifyAccess();
            WpfToastText=text;WpfToastShortText=shortText;WpfToastSeconds=seconds;WpfToastUntilUtc=DateTime.MinValue;
        }

        internal void WpfStartToast() {
            WpfVerifyAccess();
            if(WpfToastSeconds<=0)return;
            WpfToastUntilUtc=DateTime.UtcNow.AddSeconds(WpfToastSeconds);WpfToastSeconds=0;
        }

        void SetMigrationNote(int count,string target) {
            string squad=null;
            try { if(WpfLegacySquadLabel!=null)squad=WpfLegacySquadLabel(); }
            catch(Exception e) { Program.LogException("ServerProfileMigrationNote",e); }
            WpfMigratedCount=count;WpfMigratedKey=target;WpfMigratedSquad=squad;
            if(count==0&&squad==null)return;
            try {
                if(!serverProfiles.NoticeShown)serverProfiles.SaveNoticeSummary(count,target,squad);
            } catch(Exception e) { Program.LogException("ServerProfileNotice",e); }
            pendingMigrationNote=count==0?Localization.Get("ServerMigratedNoteSquadOnly")
                :squad==null?Localization.T("ServerMigratedNote",count)
                :Localization.T("ServerMigratedNoteSquad",count);
            note=pendingMigrationNote;ShowToast(note,null,8);
        }

        void ApplyProfileSelection() {
            if(serverProfiles==null)return;
            if(!pendingSwitchForced)pendingMigrationNote=null;
            string key=detectedProfileKey;
            if(key!=null&&IsSinglePlayerProfile(key)&&!serverProfiles.Migrated&&!legacyWaitingToastShown) {
                try {
                    if(serverProfiles.CountLegacyMarkers()>0||(WpfLegacySquadLabel!=null&&WpfLegacySquadLabel()!=null)) {
                        ShowToast(Localization.Get("ServerLegacyWaitingNote"),Localization.Get("ServerLegacyWaitingShort"),8);
                        legacyWaitingToastShown=true;
                    }
                } catch(Exception e) { Program.LogException("ServerProfileLegacyWaiting",e); }
            }
            if(pendingSwitchKey!=null&&!pendingSwitchForced&&(!serverProfileAuto||pendingSwitchKey!=key))
                pendingSwitchKey=null;
            if(pendingSwitchKey!=null&&DateTime.UtcNow<nextSwitchRetryUtc)return;
            bool leavingLegacy=false;
            if(key!=null&&!IsSinglePlayerProfile(key)&&!serverProfiles.Migrated) {
                int moved;
                try { moved=serverProfiles.MigrateLegacy(key); }
                catch(Exception e) {
                    Program.LogException("ServerProfileMigration",e);
                    if(serverProfileAuto)ScheduleProfileRetry(key,false);
                    note=Localization.T("ServerProfileMigrationFailed",e.Message);return;
                }
                string target=serverProfiles.MigratedKey;
                if(!serverProfiles.Migrated||!GameSessionLog.IsValidGroupKey(target)) {
                    note=Localization.Get("NoteZonesLoadFail");return;
                }
                SetMigrationNote(moved,target);
                leavingLegacy=activeProfileKey==null;
                if(leavingLegacy)lastRealProfileKey=target;
                if(leavingLegacy||activeProfileKey==target) {
                    pendingSwitchKey=target;pendingSwitchForced=true;
                }
            }

            if(pendingSwitchKey!=null&&pendingSwitchForced) {
                string migration=pendingMigrationNote;
                if(!SwitchProfile(pendingSwitchKey,activeProfileKey!=null&&activeProfileManual,true)) {
                    if(leavingLegacy) { SettingsChanged();SaveSettings(); }
                    return;
                }
                // A resumed migration can target a different server from the detected one.
                if(serverProfileAuto&&key!=null&&key!=activeProfileKey)pendingMigrationNote=migration;
            }
            if(serverProfileAuto&&key!=null&&(serverProfiles.Migrated||IsSinglePlayerProfile(key)))
                SwitchProfile(key,false,false);
        }

        static List<MapZone> LoadProfileWaypoints(string path) {
            var loaded=ServerProfileStore.LoadWaypoints(path);
            return loaded;
        }

        static DateTime ProfileWaypointsWriteTime(string path) {
            try { return File.Exists(path)?File.GetLastWriteTimeUtc(path):DateTime.MinValue; }
            catch(IOException e) { Program.LogException("ServerProfiles",e); }
            catch(UnauthorizedAccessException e) { Program.LogException("ServerProfiles",e); }
            return DateTime.MinValue;
        }

        void ClearProfileWaypointTargets(ICollection<MapZone> removed) {
            if(MapSidecarStore.IsWaypoint(wpfQueuedTarget)&&(removed==null||removed.Contains(wpfQueuedTarget)))wpfQueuedTarget=null;
            bool lost=MapSidecarStore.IsWaypoint(searchTarget)&&(removed==null||removed.Contains(searchTarget));
            bool voiceLost=MapSidecarStore.IsWaypoint(voiceTarget)&&(removed==null||removed.Contains(voiceTarget));
            if(lost) { searchTarget=null;activeRoute=null;routeGeneration++;lastRouteTarget=null; }
            if(lost||voiceLost) {
                try { StopVoice(); } catch(Exception e) { Program.LogException("ServerProfiles",e); }
                voiceTarget=null;voiceNavigator.Reset();voiceStatusUntil=DateTime.MinValue;lastVoicePosition=null;lastVoiceRoute=null;
            }
        }

        bool SwitchProfile(string key,bool manual,bool force) {
            try {
                WpfVerifyAccess();
                if(manual&&!force&&!pendingSwitchForced)pendingMigrationNote=null;
                if(key==activeProfileKey&&!force&&!zonesLoadFailed&&!pendingSwitchForced) {
                    pendingSwitchKey=null;
                    if(activeProfileManual!=manual) { activeProfileManual=manual;WpfServerProfileRevision++; }
                    if(!manual&&lastRealProfileKey!=key) {
                        lastRealProfileKey=key;SettingsChanged();SaveSettings();
                    }
                    return true;
                }
                string path=ServerProfileStore.WaypointsPath(mapSidecarPaths.Folder,key);
                var paths=mapSidecarPaths.WithWaypoints(path);
                List<MapZone> next;
                if(zonesLoadFailed)next=MapSidecarStore.Reload(paths);
                else {
                    var loaded=LoadProfileWaypoints(path);
                    next=(zones??new List<MapZone>()).Where(z=>!MapSidecarStore.IsWaypoint(z)).Concat(loaded).ToList();
                }
                DateTime writeTime=ProfileWaypointsWriteTime(path);
                DateTime zonesWrite=zonesLoadFailed?ProfileWaypointsWriteTime(paths.ZonesPath):lastZonesFileWriteTimeUtc;
                ClearProfileWaypointTargets(null);
                departedDeathMarkers.Clear();recoveredDeathMarkers.Clear();
                mapSidecarPaths=paths;customWaypointsPath=path;zones=next;lastWaypointsFileWriteTimeUtc=writeTime;
                lastZonesFileWriteTimeUtc=zonesWrite;zonesLoadFailed=false;
                activeProfileKey=key;activeProfileManual=manual;WpfServerProfileRevision++;
                if(!manual)lastRealProfileKey=key;
                pendingSwitchKey=null;pendingSwitchForced=false;
                SettingsChanged();InvalidateFullMapSidebar();terrainKey=null;lastFrameKey=null;
                int count=CountProfileMarkers(next);
                string name=WpfActiveProfileName,squad=null;
                try { if(WpfSquadLabelForProfile!=null)squad=WpfSquadLabelForProfile(key); }
                catch(Exception e) { Program.LogException("ServerProfiles",e); }
                note=string.IsNullOrEmpty(squad)?Localization.T("ServerSwitched",name,count):Localization.T("ServerSwitchedSquad",name,count,squad);
                if(pendingMigrationNote!=null) { note=pendingMigrationNote;pendingMigrationNote=null; }
                SaveSettings();
                return true;
            } catch(Exception e) {
                if(force||!manual)ScheduleProfileRetry(key,force);
                if(force&&key==activeProfileKey)zonesLoadFailed=true;
                Program.LogException("ServerProfiles",e);note=Localization.T("ZeSaveZonesError",e.Message);return false;
            }
        }

        bool ProfileStorageBlocked {
            get {
                if(serverProfiles==null)return false;
                if(activeProfileKey==null&&serverProfiles.Migrated)return true;
                string migrating=serverProfiles.MigratingKey;
                return migrating!=null&&(migrating.Length==0||activeProfileKey==null||activeProfileKey==migrating);
            }
        }

        List<MapZone> EditedProfileZones(List<MapZone> edited) {
            return edited.Where(z=>!MapSidecarStore.IsWaypoint(z)).Concat(zones.Where(IsCustomWaypointZone)).ToList();
        }

        void ProfileZonesSaved(List<MapZone> edited) {
            zones=EditedProfileZones(edited);SettingsChanged();
        }

        bool SaveSwitchedProfileZones(string editorWaypoints,List<MapZone> edited) {
            if(zonesLoadFailed||ProfileStorageBlocked)throw new InvalidDataException(Localization.Get("NoteZonesLoadFail"));
            MapSidecarStore.SaveFiles(zonesPath,customWaypointsPath,EditedProfileZones(edited));
            lastZonesFileWriteTimeUtc=ProfileWaypointsWriteTime(zonesPath);
            lastWaypointsFileWriteTimeUtc=ProfileWaypointsWriteTime(customWaypointsPath);
            return true;
        }

        int CountProfileMarkers(IEnumerable<MapZone> waypoints) {
            return waypoints==null?0:waypoints.Count(z=>IsCustomWaypointZone(z)&&!z.IsDeathMarker);
        }

        internal string WpfActiveProfileKey { get { return activeProfileKey; } }
        internal string WpfLastRealProfileKey { get { return lastRealProfileKey; } }
        internal string WpfDetectedProfileKey { get { return detectedProfileKey; } }
        internal bool WpfActiveProfileDetected { get { return activeProfileKey!=null&&!activeProfileManual&&activeProfileKey==detectedProfileKey; } }
        internal string WpfActiveProfileName { get { return WpfProfileName(activeProfileKey); } }
        internal string WpfProfileName(string key) {
            try {
                if(key==null)return Localization.Get("ServerProfileLegacy");
                var profile=serverProfiles==null?null:serverProfiles.Find(key);
                return ServerProfileStore.DisplayName(profile??new ServerProfile { Key=key },Localization.Get("ServerProfileSinglePlayer"));
            } catch(Exception e) { Program.LogException("ServerProfiles",e);return key??""; }
        }
        internal int WpfServerProfileStatus { get { return !gameLogFound?2:detectedProfileKey!=null?1:0; } }
        internal GameSession WpfGameSession {
            get {
                try { return lastGameSession==null?null:lastGameSession.Clone(); }
                catch(Exception e) { Program.LogException("ServerProfiles",e);return null; }
            }
        }
        internal bool WpfServerProfileAuto { get { return serverProfileAuto; } }
        internal void WpfSetServerProfileAuto(bool on) {
            try {
                WpfVerifyAccess();serverProfileAuto=on;SettingsChanged();
                if(on)ApplyProfileSelection();
                else if(!pendingSwitchForced)pendingSwitchKey=null;
                SaveSettings();
            } catch(Exception e) { Program.LogException("ServerProfiles",e); }
        }

        internal ServerProfileStore WpfServerProfileStore { get { return serverProfiles; } }
        internal WpfServerProfileInfo[] WpfServerProfileList() {
            try {
                WpfVerifyAccess();
                var profiles=serverProfiles==null?new List<ServerProfile>():serverProfiles.Profiles.ToList();
                if(activeProfileKey!=null&&!profiles.Any(p=>p.Key==activeProfileKey))profiles.Add(new ServerProfile { Key=activeProfileKey });
                if(activeProfileKey==null||((serverProfiles==null||!serverProfiles.Migrated)&&File.Exists(ServerProfileStore.LegacyWaypointsPath(mapSidecarPaths.Folder))))
                    profiles.Add(new ServerProfile());
                var result=new List<WpfServerProfileInfo>();
                foreach(var profile in profiles) {
                    string key=profile.Key;bool active=key==activeProfileKey;int count=0,deaths=0;
                    try {
                        if(active) {
                            if(zones!=null)foreach(var zone in zones) {
                                if(!MapSidecarStore.IsWaypoint(zone))continue;
                                if(zone.IsDeathMarker)deaths++;else count++;
                            }
                        }else ServerProfileStore.CountMarkers(ServerProfileStore.WaypointsPath(mapSidecarPaths.Folder,key),out count,out deaths);
                    } catch(Exception e) { Program.LogException("ServerProfiles",e); }
                    result.Add(new WpfServerProfileInfo { Key=key,Name=WpfProfileName(key),Address=profile.Address,Profile=profile.Profile,
                        SquadId=profile.SquadId,IsServer=key!=null&&profile.IsServer,IsActive=active,IsDetected=key==detectedProfileKey,
                        LastEnteredUtc=profile.LastEnteredUtc,Markers=count,Deaths=deaths });
                }
                return result.OrderByDescending(p=>p.IsActive).ThenByDescending(p=>p.LastEnteredUtc).ToArray();
            } catch(Exception e) { Program.LogException("ServerProfiles",e);return new WpfServerProfileInfo[0]; }
        }

        internal bool WpfViewServerProfile(string key) {
            try {
                WpfVerifyAccess();
                if(serverProfiles==null)return false;
                if(key==null?serverProfiles.Migrated:!GameSessionLog.IsValidGroupKey(key)||serverProfiles.Find(key)==null)return false;
                return SwitchProfile(key,true,false);
            } catch(Exception e) { Program.LogException("ServerProfiles",e);return false; }
        }

        internal bool WpfRenameServerProfile(string key,string name) {
            try {
                WpfVerifyAccess();
                if(serverProfiles==null||key==null||!GameSessionLog.IsValidGroupKey(key)||serverProfiles.Find(key)==null)return false;
                serverProfiles.Rename(key,name);WpfServerProfileRevision++;return true;
            } catch(Exception e) { Program.LogException("ServerProfiles",e);return false; }
        }

        internal bool WpfDeleteServerProfile(string key) {
            try {
                WpfVerifyAccess();
                if(serverProfiles==null||key==null||key==activeProfileKey||key==detectedProfileKey||!GameSessionLog.IsValidGroupKey(key))return false;
                if(!serverProfiles.Delete(key))return false;
                WpfServerProfileRevision++;return true;
            } catch(Exception e) { Program.LogException("ServerProfiles",e);return false; }
        }

        static void KeepProfileWaypointTarget(List<MapZone> loaded,List<MapZone> old,MapZone target) {
            if(!MapSidecarStore.IsWaypoint(target)||!old.Contains(target))return;
            PointF point=target.Points[0];
            int index=loaded.FindIndex(z=>z.Points[0]==point&&z.Name==target.Name&&z.Layer==target.Layer
                &&z.Category==target.Category&&z.Argb==target.Argb&&z.FillArgb==target.FillArgb
                &&z.Icon==target.Icon&&z.Subtitle==target.Subtitle&&z.DeathCreatedUtc==target.DeathCreatedUtc);
            if(index>=0)loaded[index]=target;
        }

        internal int WpfMoveMarkersToProfile(IList<MapZone> markers,string targetKey) {
            try {
                WpfVerifyAccess();
                if(targetKey==null||targetKey==activeProfileKey||!GameSessionLog.IsValidGroupKey(targetKey)||markers==null||markers.Count==0)return -1;
                if(zonesLoadFailed||ProfileStorageBlocked||(serverProfiles!=null&&serverProfiles.MigratingKey==targetKey))
                    throw new InvalidDataException(Localization.Get("NoteZonesLoadFail"));
                var selected=markers.ToList();
                string targetPath=ServerProfileStore.WaypointsPath(mapSidecarPaths.Folder,targetKey);
                int moved=ServerProfileStore.MoveMarkers(customWaypointsPath,targetPath,selected);
                var loaded=LoadProfileWaypoints(customWaypointsPath);
                var old=zones??new List<MapZone>();
                if(moved>0)ClearProfileWaypointTargets(selected);
                // Retain references used by in-flight navigation for waypoints still on this map.
                KeepProfileWaypointTarget(loaded,old,searchTarget);KeepProfileWaypointTarget(loaded,old,voiceTarget);
                KeepProfileWaypointTarget(loaded,old,wpfQueuedTarget);
                zones=old.Where(z=>!MapSidecarStore.IsWaypoint(z)).Concat(loaded).ToList();
                lastWaypointsFileWriteTimeUtc=ProfileWaypointsWriteTime(customWaypointsPath);
                SettingsChanged();InvalidateFullMapSidebar();terrainKey=null;lastFrameKey=null;
                note=Localization.T("MarkerMoved",moved,WpfProfileName(targetKey));return moved;
            } catch(Exception e) { Program.LogException("ServerProfiles",e);note=Localization.T("ZeSaveZonesError",e.Message);return -1; }
        }
    }
}
