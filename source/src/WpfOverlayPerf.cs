using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ScumMiniMap {
    // In-game overlays (HUD minimap, crosshair) are small layered windows that
    // sit above SCUM. With hardware rendering WPF draws them on the GPU and reads
    // every frame back for UpdateLayeredWindow, competing with the game for the
    // GPU. They are tiny and redraw a few times a second, so the CPU rasteriser
    // is cheaper overall. SCUM_MINIMAP_HUD_GPU=1 restores hardware rendering.
    internal static class OverlayRendering {
        internal static readonly bool HardwareRequested=Environment.GetEnvironmentVariable("SCUM_MINIMAP_HUD_GPU")=="1";
        internal static bool UseSoftware(bool hardwareRequested) { return !hardwareRequested; }
        internal static void Apply(Window window) {
            if(window==null||!UseSoftware(HardwareRequested))return;
            try {
                var source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.RenderMode=RenderMode.SoftwareOnly;
            } catch(Exception error) { Program.LogException("OverlaySoftwareRendering",error); }
        }
    }

    internal sealed partial class WpfFieldConsoleRuntime {
        // Test builds write one line every ten seconds so a before/after run on
        // the user's own machine can be compared without screenshots.
        long nextPerfSample;
        TimeSpan perfCpu;
        int perfGen0,perfGen1,perfGen2,perfHudRenders,perfHudTerrain;
        int perfLogBusy;
        void SampleOverlayPerf() {
            if(!Program.IsTestBuild||diagnostic)return;
            long now=refreshClock.ElapsedMilliseconds;
            if(now<nextPerfSample)return;
            bool first=nextPerfSample==0;
            nextPerfSample=now+10000;
            TimeSpan cpu;
            try { using(var self=System.Diagnostics.Process.GetCurrentProcess())cpu=self.TotalProcessorTime; } catch(Exception) { return; }
            int gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2);
            int renders=hudMap==null?0:hudMap.LiveLayerBuilds,terrainBuilds=hudMap==null?0:hudMap.TerrainLayerBuilds;
            if(!first) {
                string line=string.Format(CultureInfo.InvariantCulture,
                    "{0:o} cpu_ms_per_10s={1:F0} gc0={2} gc1={3} gc2={4} hud_renders={5} hud_terrain_builds={6} hud_visible={7} tactical_visible={8} overlay_render={9} managed_mb={10:F1}\r\n",
                    DateTime.UtcNow,(cpu-perfCpu).TotalMilliseconds,gen0-perfGen0,gen1-perfGen1,gen2-perfGen2,renders-perfHudRenders,terrainBuilds-perfHudTerrain,
                    hud!=null&&hud.IsVisible,tactical!=null&&tactical.IsVisible,OverlayRendering.HardwareRequested?"gpu":"cpu",GC.GetTotalMemory(false)/1048576.0);
                string path=Path.Combine(engine.WpfDataFolder,"overlay-perf.log");
                if(Interlocked.Exchange(ref perfLogBusy,1)==0)ThreadPool.QueueUserWorkItem(_=> {
                    try { if(!File.Exists(path)||new FileInfo(path).Length<1048576)File.AppendAllText(path,line); }
                    catch(IOException) { } catch(UnauthorizedAccessException) { }
                    finally { Interlocked.Exchange(ref perfLogBusy,0); }
                });
            }
            perfCpu=cpu;perfGen0=gen0;perfGen1=gen1;perfGen2=gen2;perfHudRenders=renders;perfHudTerrain=terrainBuilds;
        }
    }
}
