using System;
using System.Drawing;

namespace ScumMiniMap {
    // Aircraft mode: while the player flies, navigation is a straight line to the
    // destination, turn-by-turn speech is muted and the player is drawn as a plane.
    // Detection uses only the sampled position (height above the shipped terrain
    // model and speed); see FlightDetector.
    public sealed partial class MapWindow {
        readonly FlightDetector flight=new FlightDetector();
        TerrainHeightField terrainHeights;
        bool terrainHeightsTried;
        internal bool Flying { get { return flight.Flying; } }
        internal TerrainHeightField WpfTerrainHeights { get { return TerrainHeights; } }
        TerrainHeightField TerrainHeights {
            get {
                if(!terrainHeightsTried) {
                    terrainHeightsTried=true;
                    terrainHeights=TerrainHeightField.OpenDefault();
                    if(terrainHeights==null) Program.LogException("Flight",new System.IO.FileNotFoundException("Terrain height model unavailable; aircraft detection is off."));
                }
                return terrainHeights;
            }
        }
        // speed: smoothed horizontal speed in m/s, NaN after a teleport.
        void ObserveFlight(double nowSec,Position p,double speed) {
            double height=InBunker?double.NaN:FlightDetector.HeightAboveGround(p,TerrainHeights);
            if(!flight.Observe(nowSec,height,speed)) return;
            lastFrameKey=null;
            if(searchTarget!=null) {
                // Drop the road route (or the straight line) so the next request
                // switches mode immediately instead of trimming the old route.
                activeRoute=null; routeGeneration++; lastRouteTarget=null;
                voiceNavigator.Reset(); StopVoice();
            }
        }
        RoadRoute StraightRoute(PointF from,MapZone target,RoadRouteMode mode) {
            PointF to=target.Centroid;
            double metres=RoadRouter.DistanceMeters(from,to);
            return new RoadRoute {
                Mode=mode,Success=true,PlayerPoint=from,RoadEntryPoint=from,RoadExitPoint=to,TargetPoint=to,
                Polyline=new[]{from,to},TotalDistanceMeters=metres,UnknownDistanceMeters=metres,
                EstimatedSeconds=metres/Math.Max(30,filteredSpeed)
            };
        }
        void DisposeTerrainHeights() {
            var field=terrainHeights;terrainHeights=null;
            if(field!=null) field.Dispose();
        }
    }
}
