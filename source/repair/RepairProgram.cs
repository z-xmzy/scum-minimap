using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ScumMiniMap {
    internal static class RepairProgram {
        internal static string T(string zh,string en) { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh"?zh:en; }
        internal static readonly string Title=T("修复 SCUM MiniMap","Repair SCUM MiniMap");
        internal static void Error(Exception error) {
            MessageBox.Show(T("修复失败。","Repair failed.")+"\n\n"+error.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
        internal static void Start(string exe,string arguments) {
            using(var process=Process.Start(new ProcessStartInfo(exe,arguments) { UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe) }))
                if(process==null)throw new IOException(T("无法启动 ","Could not start ")+exe);
        }
        [STAThread]
        static void Main(string[] args) {
            try {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException+=(s,e)=>Error(e.Exception);
                Application.EnableVisualStyles();
                string exe=Application.ExecutablePath,root=Path.GetDirectoryName(exe);
                bool working=false,auto=false,noLaunch=false;
                for(int i=0;i<args.Length;i++) {
                    if(args[i]=="--root" && !working && i+1<args.Length) { root=Path.GetFullPath(args[++i]);working=true; }
                    else if(args[i]=="--auto")auto=true;
                    else if(args[i]=="--no-launch")noLaunch=true;
#if MINIMAP_REPAIR_LOCALSOURCE
                    else if(args[i]=="--source-dir" && i+1<args.Length) { source=Path.GetFullPath(args[++i]);args[i]=source; }
#endif
                    else throw new ArgumentException(T("无效参数 ","Invalid argument ")+args[i]);
                }
                root=new DirectoryInfo(root).FullName;
                if(!Directory.Exists(Path.Combine(root,"app")) && !IntegrityRepair.RegisteredRoot(root)) {
                    MessageBox.Show(T("请从安装目录运行修复程序。","Run the repair tool from the installation folder."),Title);return;
                }
                if(!working) {
                    string temp=Path.GetTempPath();
                    IntegrityRepair.CleanupRepairCopies(temp);
                    string folder=IntegrityRepair.RepairCopyFolder(temp,Guid.NewGuid());
                    Directory.CreateDirectory(folder);
                    string copy=Path.Combine(folder,IntegrityRepair.RepairToolName);
                    File.Copy(exe,copy);
                    Start(copy,IntegrityRepair.CopyArguments(root,args));
                    return;
                }
                using(var form=new RepairForm(root,auto,noLaunch))Application.Run(form);
            } catch(Exception ex) { Error(ex); }
        }

        internal static UpdateService Service() {
            string cache=Path.Combine(Path.GetTempPath(),"ScumMiniMap-repair-cache");
#if MINIMAP_REPAIR_LOCALSOURCE
            if(source!=null) {
                var service=new UpdateService(UpdateService.Repository,Path.Combine(cache,Guid.NewGuid().ToString("N")),(uri,limit)=> {
                    string path=LocalFile(uri);
                    if(!File.Exists(path))throw new WebException("Missing "+path);
                    if(new FileInfo(path).Length>limit)throw new InvalidDataException(path);
                    return File.ReadAllBytes(path);
                },"https://local.invalid");
                service.RangeTransport=(uri,offset,length,output,progress,cancel)=> {
                    using(var input=File.OpenRead(LocalFile(uri))) {
                        input.Position=offset;
                        byte[] bytes=new byte[81920];long done=0;
                        while(done<length) {
                            cancel.ThrowIfCancellationRequested();
                            int n=input.Read(bytes,0,(int)Math.Min(bytes.Length,length-done));
                            if(n==0)throw new EndOfStreamException();
                            output.Write(bytes,0,n);done+=n;
                            if(progress!=null)progress(done);
                        }
                    }
                };
                return service;
            }
#endif
            return new UpdateService(UpdateService.Repository,cache,null);
        }
#if MINIMAP_REPAIR_LOCALSOURCE
        internal static string source;
        static string LocalFile(Uri uri) {
            string[] parts=uri.AbsolutePath.Split('/');
            string name=parts[parts.Length-1];
            return Path.Combine(source,name=="update.txt"?"latest":parts[parts.Length-2],name);
        }
#endif
    }

    internal sealed class RepairForm:Form {
        static string T(string zh,string en) { return RepairProgram.T(zh,en); }
        readonly string root;
        readonly bool auto,noLaunch;
        readonly Label status=new Label { Location=new Point(18,16),Size=new Size(464,60),UseMnemonic=false };
        readonly ProgressBar meter=new ProgressBar { Location=new Point(18,82),Size=new Size(464,16),Maximum=1000 };
        readonly Button next=new Button { Location=new Point(180,118),Size=new Size(184,34),Visible=false };
        readonly Button cancel=new Button { Location=new Point(372,118),Size=new Size(110,34),Text=T("取消","Cancel") };
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        TaskCompletionSource<bool> choice;
        bool finished,applying;
        string warning="";
        UpdateService service=RepairProgram.Service();

        internal RepairForm(string root,bool auto,bool noLaunch) {
            this.root=root;this.auto=auto;this.noLaunch=noLaunch;
            Text=RepairProgram.Title;StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;AutoScaleMode=AutoScaleMode.Dpi;Font=SystemFonts.MessageBoxFont;ClientSize=new Size(500,170);
            Controls.AddRange(new Control[] { status,meter,next,cancel });
            next.Click+=(s,e)=> { if(choice!=null)choice.TrySetResult(true); };
            cancel.Click+=(s,e)=>Close();
            FormClosing+=(s,e)=> {
                if(finished)return;
                e.Cancel=true;
                if(applying)return;
                stop.Cancel();cancel.Enabled=false;
                if(choice!=null)BeginInvoke(new Action(()=> { if(choice!=null)choice.TrySetCanceled(); }));
            };
            Shown+=async (s,e)=> {
                try { await Run(); }
                catch(OperationCanceledException) {}
                catch(Exception ex) { if(!stop.IsCancellationRequested)RepairProgram.Error(ex); }
                finally { finished=true;Close(); }
            };
        }
        protected override void Dispose(bool disposing) { if(disposing)stop.Dispose();base.Dispose(disposing); }

        async Task Confirm(string message,string button) {
            stop.Token.ThrowIfCancellationRequested();
            status.Text=message;next.Text=button;next.Visible=button!=null;
            choice=new TaskCompletionSource<bool>();
            await choice.Task;
            choice=null;next.Visible=false;
        }
        Action<long,long> Progress(bool download) {
            int last=-1;
            meter.Value=0;
            return (done,total)=> {
                int step=total<=0?0:(int)Math.Min(1000,done*1000.0/total);
                if(step==last)return;
                last=step;
                string text=download?string.Format(T("正在下载 {0:0.0} / {1:0.0} MB","Downloading {0:0.0} / {1:0.0} MB"),done/1048576.0,total/1048576.0):
                    T("正在检查文件… ","Checking files… ")+(step/10)+"%";
                BeginInvoke(new Action(()=> { meter.Value=step;status.Text=warning+text; }));
            };
        }
        async Task<FileManifest> Manifest(CancellationToken token) {
            string version=await Task.Run(()=>IntegrityRepair.ReadInstalledVersion(root));
            token.ThrowIfCancellationRequested();
            if(version!=null)try { return await Task.Run(()=>service.CheckFiles(version,token)); }
            catch(Exception ex) {
                token.ThrowIfCancellationRequested();
                if(!(ex is WebException || ex is InvalidDataException || ex is FormatException))throw;
                warning=string.Format(T("找不到已安装版本 v{0} 的文件清单，将按最新版修复。","No file list for installed v{0}. Repair will use the latest version."),version)+"\n";
            }
            if(warning.Length>0) {
                if(!auto)await Confirm(warning,T("继续","Continue"));
                status.Text=warning+T("正在获取文件清单…","Fetching file list…");
                // A missing pinned release disables the mirror on that service. Retry COS for latest.
                service=RepairProgram.Service();
            }
            return await Task.Run(()=> {
                string latest=service.Check(true,token).VersionText;
                token.ThrowIfCancellationRequested();
                return service.CheckFiles(latest,token);
            });
        }
        async Task CloseRunning(CancellationToken token) {
            var timer=Stopwatch.StartNew();
            while(await Task.Run(()=>FileUpdate.ProcessesUnder(root),token)) {
                if(!auto || timer.ElapsedMilliseconds>=15000) {
                    await Confirm(T("小地图正在运行，关闭它并继续修复？","MiniMap is running. Close it and continue with the repair?"),T("关闭并修复","Close and repair"));
                    await Task.Run(()=>FileUpdate.StopProcessesUnder(root),token);
                    break;
                }
                status.Text=T("正在等待小地图退出…","Waiting for MiniMap to exit…");
                await Task.Delay(500,token);
            }
        }
        async Task Run() {
            var token=stop.Token;
            status.Text=T("正在获取文件清单…","Fetching file list…");
            var manifest=await Manifest(token);
            var report=Progress(false);
            var plan=await Task.Run(()=>IntegrityRepair.PlanRepair(manifest,root,report,token),token);
            token.ThrowIfCancellationRequested();
            string exe=IntegrityRepair.RestartPath(root);
            if(plan.Needed.Count==0) {
                cancel.Text=T("关闭","Close");
                await Confirm(T("全部文件正常。","All files passed the integrity check."),auto && !noLaunch?T("打开小地图","Open MiniMap"):null);
                if(auto && !noLaunch)RepairProgram.Start(exe,"");
                return;
            }
            if(!auto)await Confirm(string.Format(T("{0} 个文件缺失或损坏，需下载 {1:0.0} MB。","Missing or damaged files: {0}. Download size: {1:0.0} MB."),
                plan.Needed.Count,plan.DownloadBytes/1048576.0),T("修复","Repair"));
            await CloseRunning(token);
            string staging=Path.Combine(root,FileUpdate.StagingFolder,Guid.NewGuid().ToString("N"));
            status.Text=T("正在下载…","Downloading…");
            report=Progress(true);
            try {
                await Task.Run(()=>IntegrityRepair.Download(service,plan,staging,report,token),token);
                token.ThrowIfCancellationRequested();
            } catch { try { Directory.Delete(staging,true); } catch {} throw; }

            applying=true;cancel.Enabled=false;
            status.Text=T("正在修复文件…","Repairing files…");
            var request=new FileUpdate.Request { Root=root,Staging=staging,Version=manifest.VersionText };
            foreach(var file in plan.Needed)request.Files.Add(file.Path.Replace('\\','/'));
            string result=await Task.Run(()=>FileUpdate.ApplyFiles(request,null,FileUpdate.StopProcessesUnder,
                r=>FileUpdate.UpdateUninstallVersion(r,request.Version)));
            if(result.StartsWith(FileUpdate.Restored,StringComparison.Ordinal))
                throw new IOException(T("已恢复原文件。","Original files restored. ")+result.Substring(FileUpdate.Restored.Length));
            if(!result.StartsWith(FileUpdate.Success,StringComparison.Ordinal))
                throw new IOException(T("部分文件未能恢复，请重新安装小地图。","Some files could not be restored. Please reinstall MiniMap. ")+result.Replace(FileUpdate.Incomplete,""));
            status.Text=T("修复成功。","Repair complete. ")+"v"+request.Version;
            status.Refresh();
            await Task.Delay(900);
            if(!File.Exists(exe)) {
                MessageBox.Show(this,T("文件可能被杀毒软件删除，请把安装目录加入信任后再点修复。","Antivirus software may have removed MiniMap. Add the installation folder to trusted locations and repair again."),
                    Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            } else if(!noLaunch)RepairProgram.Start(exe,"");
        }
    }
}
