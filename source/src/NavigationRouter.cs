using System;
using System.Drawing;

namespace ScumMiniMap {
    internal enum JunctionAction { None, Left, Right, Straight, UTurn }
    internal sealed class JunctionInfo {
        internal int Arms;
        internal JunctionAction Action;
        internal bool Crossroads;
        // Another road leaves close to straight ahead, so "straight" would be ambiguous.
        internal bool Fork;
        // Unit vectors (metres, map orientation) of the arms, for diagnostics.
        internal double[][] ArmDirections;
    }

    // All route modes share the embedded SCUM world navigation layers.
    internal static class NavigationRouter {
        static readonly object gate = new object();
        static volatile bool ready;

        internal static bool Ready { get { return ready; } }

        internal static void Initialize() {
            lock (gate) {
                GridRouter grid = gridInstance;
                if (grid == null) {
                    grid = new GridRouter();
                    gridInstance = grid;
                }
                // The legacy RoadRouter graph is no longer loaded here: GridRouter serves every
                // mode, so loading roads.bin only cost start-up time and memory.
                if (!grid.IsLoaded) grid.InitializeFromResource();
                ready = grid.IsLoaded;
            }
        }

        static GridRouter gridInstance;

        internal static RoadRoute FindRoute(PointF playerPt, PointF targetPt, RoadRouteMode mode) {
            return FindCurrentRoute(playerPt,targetPt,mode,null);
        }

        internal static RoadRoute FindCurrentRoute(PointF playerPt,PointF targetPt,RoadRouteMode mode,Func<bool> current) {
            GridRouter grid = gridInstance;
            if (ready && grid != null && grid.IsLoaded) {
                // Grid loaded: it is the authoritative router for all four modes.  No
                // legacy fallback here - a failed terrain-aware route must stay a failure
                // (or be rescued inside GridRouter) instead of silently switching to a
                // road-graph route that ignores terrain, cliffs and the dam wall.
                return grid.FindCurrentRoute(playerPt,targetPt,mode,current);
            }
            // No valid world layers are available.
            return new RoadRoute { Mode=mode, PlayerPoint=playerPt, TargetPoint=targetPt, Polyline=new PointF[0] };
        }

        // The route's decision at a junction (left/right/straight, crossroads), or null when the
        // point is not a real junction for this route or the world layers are not loaded.
        internal static JunctionInfo DescribeJunction(PointF before, PointF at, PointF after, int layer) {
            GridRouter grid = gridInstance;
            if (!ready || grid == null) return null;
            try { return grid.DescribeJunction(before, at, after, layer); }
            catch (Exception ex) { Program.LogException("DescribeJunction", ex); return null; }
        }

        internal static double[] BridgeHeights(PointF p) { return Ready?gridInstance.BridgeHeights(p):new double[0]; }
        internal static int SurfaceGroup(PointF p,double? z) { return Ready?gridInstance.SurfaceGroup(p,z):0; }
        internal static bool SameSurface(PointF p,double? z,PointF q,double? targetZ) {
            int a=SurfaceGroup(p,z),b=SurfaceGroup(q,targetZ);
            return a==b;
        }
        internal static RoadRoute FindAtHeight(PointF a,PointF b,RoadRouteMode mode,Func<bool> current,double? z,double? targetZ) {
            return Ready?gridInstance.FindAtHeight(a,b,mode,current,z,targetZ):FindCurrentRoute(a,b,mode,current);
        }
        internal static RoadRoute FindRoute(PointF playerPt, PointF targetPt) {
            return FindRoute(playerPt, targetPt, RoadRouteMode.Shortest);
        }

        const double TrimMaxOffsetMeters = 20.0, TrimSearchMeters = 400.0;

        // Cuts the travelled part off a route the player is still following, so a position update
        // does not need a new search. Returns null when the player is not within 20 m of the first
        // 400 m of the route (or is on another surface there); the caller then searches again.
        internal static RoadRoute TrimToPlayer(RoadRoute route, PointF player, int surfaceGroup) {
            if (route == null || !route.Success || route.Polyline == null || route.Polyline.Length < 2) return null;
            PointF[] line = route.Polyline;
            int[] layers = route.BridgeLayers;
            if (layers != null && layers.Length != line.Length) return null;
            if (layers == null && surfaceGroup != 0) return null;
            int best = -1;
            double bestOffset = double.MaxValue, bestT = 0, bestArc = 0, arc = 0;
            for (int i = 0; i + 1 < line.Length && arc <= TrimSearchMeters; i++) {
                double ax = line[i].X * GridRouter.MapScaleX, ay = line[i].Y * GridRouter.MapScaleY;
                double dx = line[i + 1].X * GridRouter.MapScaleX - ax, dy = line[i + 1].Y * GridRouter.MapScaleY - ay;
                double length2 = dx * dx + dy * dy, length = Math.Sqrt(length2);
                double px = player.X * GridRouter.MapScaleX - ax, py = player.Y * GridRouter.MapScaleY - ay;
                double t = length2 <= 1e-9 ? 0 : Math.Max(0, Math.Min(1, (px * dx + py * dy) / length2));
                double ox = px - t * dx, oy = py - t * dy, offset = Math.Sqrt(ox * ox + oy * oy);
                bool sameSurface = layers == null || (layers[i] == surfaceGroup && layers[i + 1] == surfaceGroup);
                if (sameSurface && offset < bestOffset) { bestOffset = offset; best = i; bestT = t; bestArc = arc + t * length; }
                arc += length;
            }
            if (best < 0 || bestOffset > TrimMaxOffsetMeters) return null;
            PointF projection = new PointF(
                (float)(line[best].X + (line[best + 1].X - line[best].X) * bestT),
                (float)(line[best].Y + (line[best + 1].Y - line[best].Y) * bestT));
            // The projection replaces every vertex before it; drop it when it sits on the next vertex.
            bool keepProjection = RoadRouter.DistanceMeters(projection, line[best + 1]) >= 0.5;
            int first = best + 1, shift = keepProjection ? best : best + 1;
            int count = line.Length - first + (keepProjection ? 1 : 0);
            if (count < 2) return null;
            var polyline = new PointF[count];
            int[] trimmedLayers = layers == null ? null : new int[count];
            int at = 0;
            if (keepProjection) { polyline[0] = projection; if (trimmedLayers != null) trimmedLayers[0] = layers[best]; at = 1; }
            Array.Copy(line, first, polyline, at, line.Length - first);
            if (trimmedLayers != null) Array.Copy(layers, first, trimmedLayers, at, line.Length - first);
            var cues = new System.Collections.Generic.List<int>();
            if (route.JunctionIndices != null)
                foreach (int index in route.JunctionIndices) {
                    int moved = index - shift;
                    if (index >= first && moved > 0 && moved < count - 1) cues.Add(moved);
                }
            double oldLength = 0, newLength = 0;
            for (int i = 1; i < line.Length; i++) oldLength += RoadRouter.DistanceMeters(line[i - 1], line[i]);
            for (int i = 1; i < count; i++) newLength += RoadRouter.DistanceMeters(polyline[i - 1], polyline[i]);
            // Distances and time shrink with the remaining geometry until the next full search.
            double ratio = oldLength > 1e-6 ? Math.Min(1.0, newLength / oldLength) : 1.0;
            double entry = Math.Max(0, route.EntryDistanceMeters - bestArc);
            // Surface runs keep their places: shift them by the cut length; the run under the player starts at 0.
            double cut = bestArc + (keepProjection ? 0 : RoadRouter.DistanceMeters(projection, line[best + 1]));
            var surfaceArcs = new System.Collections.Generic.List<double>();
            var surfaceKinds = new System.Collections.Generic.List<RoadSurface>();
            if (route.SurfaceArcs != null && route.SurfaceKinds != null && route.SurfaceArcs.Length == route.SurfaceKinds.Length)
                for (int k = 0; k < route.SurfaceArcs.Length; k++) {
                    double moved = route.SurfaceArcs[k] - cut;
                    if (moved <= 0) { surfaceArcs.Clear(); surfaceKinds.Clear(); moved = 0; }
                    surfaceArcs.Add(moved); surfaceKinds.Add(route.SurfaceKinds[k]);
                }
            return new RoadRoute {
                Mode = route.Mode,
                Success = true,
                PlayerPoint = player,
                TargetPoint = route.TargetPoint,
                Polyline = polyline,
                BridgeLayers = trimmedLayers,
                JunctionIndices = cues.ToArray(),
                SurfaceArcs = surfaceArcs.ToArray(),
                SurfaceKinds = surfaceKinds.ToArray(),
                TotalDistanceMeters = route.TotalDistanceMeters * ratio,
                EstimatedSeconds = route.EstimatedSeconds * ratio,
                PavedDistanceMeters = route.PavedDistanceMeters * ratio,
                DirtDistanceMeters = route.DirtDistanceMeters * ratio,
                UnknownDistanceMeters = route.UnknownDistanceMeters * ratio,
                RoadDistanceMeters = route.RoadDistanceMeters * ratio,
                EntryDistanceMeters = entry,
                ExitDistanceMeters = Math.Min(route.ExitDistanceMeters, newLength),
                RoadEntryPoint = entry > 0 ? route.RoadEntryPoint : polyline[0],
                RoadExitPoint = route.RoadExitPoint
            };
        }
    }
}
