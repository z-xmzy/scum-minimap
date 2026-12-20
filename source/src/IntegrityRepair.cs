using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace ScumMiniMap {
    internal enum AssetFailureAction { ShowMessage,LaunchRepairTool,RepairInApp }

    internal static class IntegrityRepair {
        internal const string RepairToolName="MiniMapRepair.exe";
        internal const string UninstallKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F0B7C52-3E8A-4D4B-9C2E-5A1D7E3B9F41}_is1";
        const string Prefix="ScumMiniMap-repair-";

        static bool SameRoot(string location,string root) {
            try {
                return !string.IsNullOrWhiteSpace(location) && Path.IsPathRooted(location) &&
                    string.Equals(Path.GetFullPath(location).TrimEnd('\\'),Path.GetFullPath(root).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
            } catch { return false; }
        }
        internal static bool RegisteredRoot(string root) {
            try {
                using(var key=Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return key!=null && SameRoot(key.GetValue("InstallLocation") as string,root);
            } catch { return false; }
        }
        internal static string SelectInstalledVersion(string registryVersion,string registryLocation,string root,string exeFileVersion) {
            Version v;
            if(SameRoot(registryLocation,root) && Version.TryParse(registryVersion,out v) && v.Build>=0 && v.ToString(3)==registryVersion)
                return registryVersion;
            if(Version.TryParse(exeFileVersion,out v) && v.Build>=0 && v.ToString()==exeFileVersion)
                return v.ToString(3);
            return null;
        }
        internal static string ReadInstalledVersion(string root) {
            string version=null,location=null,file=null;
            try {
                using(var key=Registry.CurrentUser.OpenSubKey(UninstallKey))if(key!=null) {
                    location=key.GetValue("InstallLocation") as string;
                    version=key.GetValue("DisplayVersion") as string;
                }
            } catch {}
            try { file=FileVersionInfo.GetVersionInfo(RestartPath(root)).FileVersion; } catch {}
            return SelectInstalledVersion(version,location,root,file);
        }
        internal static FileUpdatePlan PlanRepair(FileManifest manifest,string root,Action<long,long> progress,CancellationToken cancel) {
            var plan=FileUpdate.Plan(manifest,root,progress,cancel);
            // Merge adjacent entries only. Never fetch intact files between two damaged ones.
            plan.MaxRangeGap=0;
            return plan;
        }
        internal static void Download(UpdateService service,FileUpdatePlan plan,string staging,Action<long,long> progress,CancellationToken cancel) {
            string version=plan.Manifest.VersionText;
            FileUpdate.Download(plan,staging,(o,n,s,p,c)=>service.FetchRange(version,o,n,s,p,c),progress,cancel,
                (o,n,s,p,c)=>service.FetchRangeFromOrigin(version,o,n,s,p,c));
            cancel.ThrowIfCancellationRequested();
        }
        internal static AssetFailureAction DecideAssetFailure(string executablePath,bool repairToolExists) {
            try { FileUpdate.InstallRoot(executablePath); }
            catch(InvalidOperationException) { return AssetFailureAction.ShowMessage; }
            return repairToolExists?AssetFailureAction.LaunchRepairTool:AssetFailureAction.RepairInApp;
        }
        internal static string RestartPath(string root) { return Path.Combine(Path.GetFullPath(root),"app","SkynettMiniMap.exe"); }
        internal static string RepairCopyFolder(string tempPath,Guid id) { return Path.Combine(tempPath,Prefix+id.ToString("N")); }
        internal static string CopyArguments(string root,string[] args) {
            var all=new List<string> { "--root",root };
            all.AddRange(args);
            return FileUpdate.JoinArguments(all.ToArray());
        }
        internal static void CleanupRepairCopies(string tempPath) {
            try {
                string current=Path.GetDirectoryName(typeof(IntegrityRepair).Assembly.Location);
                foreach(string folder in Directory.GetDirectories(tempPath,Prefix+"*"))try {
                    Guid id;
                    if(Guid.TryParseExact(Path.GetFileName(folder).Substring(Prefix.Length),"N",out id) && !SameRoot(folder,current) &&
                       Directory.GetLastWriteTimeUtc(folder)<DateTime.UtcNow.AddMinutes(-10))Directory.Delete(folder,true);
                } catch {}
            } catch {}
        }

        // Incremental updates don't run Inno's [Icons] section. Respect the original group and opt-out.
        internal static void EnsureRepairShortcut(string root) {
            try {
                string tool=Path.Combine(root,RepairToolName),group;
                if(!File.Exists(tool))return;
                using(var key=Registry.CurrentUser.OpenSubKey(UninstallKey)) {
                    if(key==null || !SameRoot(key.GetValue("InstallLocation") as string,root) ||
                       Convert.ToString(key.GetValue("Inno Setup: No Icons"))=="1")return;
                    group=key.GetValue("Inno Setup: Icon Group") as string;
                }
                if(string.IsNullOrWhiteSpace(group) || Path.IsPathRooted(group))return;
                string programs=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if(string.IsNullOrEmpty(programs))return;
                string folder=Path.GetFullPath(Path.Combine(programs,group));
                if(!folder.StartsWith(programs+"\\",StringComparison.OrdinalIgnoreCase))return;
                string zh=Path.Combine(folder,"修复 SCUM MiniMap.lnk"),en=Path.Combine(folder,"Repair SCUM MiniMap.lnk");
                if(File.Exists(zh) || File.Exists(en))return;
                Directory.CreateDirectory(folder);
                // Late-bound COM through reflection: some test hosts compile these sources without Microsoft.CSharp (no 'dynamic').
                const System.Reflection.BindingFlags Call=System.Reflection.BindingFlags.InvokeMethod,Set=System.Reflection.BindingFlags.SetProperty;
                object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                try {
                    object link=shell.GetType().InvokeMember("CreateShortcut",Call,null,shell,new object[] { CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh"?zh:en });
                    try {
                        Type type=link.GetType();
                        type.InvokeMember("TargetPath",Set,null,link,new object[] { tool });
                        type.InvokeMember("WorkingDirectory",Set,null,link,new object[] { root });
                        type.InvokeMember("IconLocation",Set,null,link,new object[] { RestartPath(root)+",0" });
                        type.InvokeMember("Save",Call,null,link,null);
                    } finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(link); }
                } finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
            } catch {}
        }
    }
}
