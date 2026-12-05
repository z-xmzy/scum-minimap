using System;
using System.IO;
using ScumMiniMap;

namespace ScumMiniMap
{
    internal static class Program
    {
        internal static string UserDataDirectory = Path.GetTempPath();

        internal static void LogException(string scope, Exception error)
        {
            Console.WriteLine(scope + ": " + error.Message);
        }
    }
}

internal static class FlightDetectorTests
{
    private const double Step = 0.25;

    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("PASS: " + name);
    }

    // Includes both endpoints. A requested transition must happen on the final
    // sample only. On return, t is the timestamp of the next sample.
    private static void Hold(FlightDetector d, ref double t, double seconds,
        double height, double speed, bool finalState, string name)
    {
        bool initial = d.Flying;
        int intervals = (int)(seconds / Step);
        for (int i = 0; i <= intervals; i++)
        {
            bool expected = i == intervals ? finalState : initial;
            bool changed = d.Observe(t, height, speed);
            if (d.Flying != expected || changed != (expected != initial))
                throw new Exception(name + " at " + t + " seconds");
            t += Step;
        }
        Check(true, name);
    }

    private static FlightDetector Airborne(out double t)
    {
        t = 0;
        var d = new FlightDetector();
        Hold(d, ref t, 2.5, 300, 30, true, "establish flight");
        return d;
    }

    private static void EntryTests()
    {
        var d = new FlightDetector();
        int changes = 0;
        for (int i = 0; i <= 32; i++)
        {
            double height = Math.Min(60, i * 2.5);
            bool changed = d.Observe(i * Step, height, 30);
            if (changed) changes++;
            // First qualifying sample is tick 10. Ten more intervals make 2.5 s.
            if (d.Flying != (i >= 20) || changed != (i == 20))
                throw new Exception("takeoff at tick " + i);
        }
        Check(changes == 1, "rising takeoff changes state exactly once");

        d.Reset();
        double t = 0;
        Hold(d, ref t, 60, 1, 40, false, "fast car on ground");
        Hold(d, ref t, 2, 40, 25, false, "car jumping off cliff");
        Hold(d, ref t, 1, 1, 25, false, "car lands before entry threshold");
        Hold(d, ref t, 60, 50, 2, false, "tower climbed on foot");
        Hold(d, ref t, 20, double.NaN, 40, false, "unknown height prevents entry");

        Hold(d, ref t, 2, 25, 18, false, "entry pending at exact thresholds");
        Hold(d, ref t, 0, 25, 17.99, false, "one slow sample breaks entry");
        Hold(d, ref t, 2.5, 25, 18, true, "entry needs a fresh continuous interval");
    }

    private static void ExitTests()
    {
        double t;
        FlightDetector d = Airborne(out t);
        Hold(d, ref t, 5.5, 300, 6, true, "brief slow pass");
        Hold(d, ref t, 0, 300, 30, true, "speed recovery clears slow timer");
        Hold(d, ref t, 6, 300, 6, false, "six seconds slow at altitude");

        d = Airborne(out t);
        Hold(d, ref t, 10, 1, 20, true, "landing roll");
        Hold(d, ref t, 3, 1, 1, false, "stopped after landing");

        d = Airborne(out t);
        Hold(d, ref t, 30, 1, 15, false, "continuous ground roll");

        d = Airborne(out t);
        Check(d.Observe(t, 300, double.NaN) && !d.Flying, "teleport exits immediately");

        d = Airborne(out t);
        Hold(d, ref t, 20, double.NaN, 40, true, "fast with unknown height");
        Check(double.IsNaN(d.HeightAboveGroundM), "last height is unknown");
        Hold(d, ref t, 6, double.NaN, 6, false, "slow with unknown height");

        d = Airborne(out t);
        Hold(d, ref t, 25, 1, 15, true, "ground roll pending");
        Hold(d, ref t, 2, 1, 1, true, "stopped timer pending");
        Hold(d, ref t, 0, double.NaN, 15, true, "unknown height interrupts ground timers");
        Hold(d, ref t, 3, 1, 1, false, "stopping needs a fresh interval");
    }

    private static void TimeTests()
    {
        var d = new FlightDetector();
        double t = 0;
        Hold(d, ref t, 2, 40, 30, false, "candidate before gap");
        t += 4 - Step;
        Hold(d, ref t, 2.5, 40, 30, true, "four-second gap restarts entry");

        Hold(d, ref t, 5, 300, 6, true, "slow before gap");
        t += 4 - Step;
        Hold(d, ref t, 5, 300, 6, true, "four-second gap clears slow timer and preserves flight");

        t += 31 - Step;
        Check(d.Observe(t, 40, 30) && !d.Flying, "31-second gap resets flight");
        t += Step;
        Hold(d, ref t, 2.25, 40, 30, true, "stale-gap sample starts next candidate");

        t = -10;
        Check(d.Observe(t, 40, 30) && !d.Flying, "backwards time resets flight");
        t += Step;
        Hold(d, ref t, 2.25, 40, 30, true, "backwards sample starts next candidate");

        Check(d.Observe(double.PositiveInfinity, 70, 30) && !d.Flying &&
            d.HeightAboveGroundM == 70, "invalid time resets flight and records height");
        t = 0;
        Hold(d, ref t, 2.5, 40, 30, true, "finite time resumes after invalid time");
        d.Reset();
        Check(!d.Flying && double.IsNaN(d.HeightAboveGroundM), "explicit reset");
    }

    private static bool Near(double a, double b)
    {
        return Math.Abs(a - b) <= 1e-9;
    }

    private static void ShareTests()
    {
        double[] angles = { -180, -179.999, -90, 0, 45, 179.999, 180, 359, -359 };
        double[] normal = { 180, -179.999, -90, 0, 45, 179.999, 180, -1, 1 };
        for (int i = 0; i < angles.Length; i++)
        {
            var p = new Position { X = 1, Y = 2, Z = 3, Yaw = angles[i] };
            Position air = FlightShare.Encode(p, true);
            Position ground = FlightShare.Encode(p, false);
            double y = normal[i];
            Check(Near(FlightShare.NormalYaw(p.Yaw), y) &&
                Near(air.Yaw, y > 0 ? y - 360 : y + 360) &&
                Math.Abs(air.Yaw) <= 360 && FlightShare.IsFlying(air) &&
                Near(FlightShare.NormalYaw(air.Yaw), y) &&
                Near(ground.Yaw, y) && !FlightShare.IsFlying(ground),
                "yaw encoding " + angles[i]);
            Check(!object.ReferenceEquals(p, air) && !object.ReferenceEquals(p, ground) &&
                !object.ReferenceEquals(air, ground) && p.Yaw == angles[i] &&
                air.X == 1 && air.Y == 2 && air.Z == 3 &&
                ground.X == 1 && ground.Y == 2 && ground.Z == 3,
                "independent position copies " + angles[i]);
        }
        Check(FlightShare.Encode(null, true) == null && !FlightShare.IsFlying(null),
            "null shared position");
        Check(FlightShare.NormalYaw(double.NaN) == 0 &&
            FlightShare.NormalYaw(double.PositiveInfinity) == 0 &&
            FlightShare.NormalYaw(double.NegativeInfinity) == 0, "non-finite yaw");
    }

    private static void GroundAt(TerrainHeightField field, double x, double y,
        double expected, string name)
    {
        double ground;
        Check(field.TryGroundCm(x, y, out ground) && Near(ground, expected), name);
    }

    private static void LayerCell(TerrainHeightField field, int size, int col, int row,
        double expected, string name)
    {
        double x = 617718 - (col + 0.5) * 1521618 / size;
        double y = 618618 - (row + 0.5) * 1523618 / size;
        GroundAt(field, x, y, expected, name);
    }

    private static void TerrainTests()
    {
        float[] terrain = { 10, 30, 50, 110 };
        var field = TerrainHeightField.FromArrays(terrain, 2, null, null, 1);
        var p = new Position { X = 619200 - 0.25 * 150, Y = 619200 - 0.5 * 150, Z = 235 };
        using (field)
        {
            GroundAt(field, p.X, p.Y, 35, "lower landscape triangle");
            GroundAt(field, 619200 - 0.75 * 150, p.Y, 55, "upper landscape triangle");
            GroundAt(field, 700000, 700000, 10, "terrain clamps to first corner");
            GroundAt(field, -1000000, -1000000, 110 - 140 * 0.00001,
                "terrain clamps inside final cell");
            Check(Near(FlightDetector.HeightAboveGround(p, field), 2),
                "height above ground in metres");
            double ignored;
            Check(!field.TryGroundCm(double.NaN, 0, out ignored) &&
                !field.TryGroundCm(0, double.PositiveInfinity, out ignored),
                "non-finite coordinates");
        }
        Check(double.IsNaN(FlightDetector.HeightAboveGround(p, field)) &&
            double.IsNaN(FlightDetector.HeightAboveGround(null, field)) &&
            double.IsNaN(FlightDetector.HeightAboveGround(p, null)), "unavailable height");

        const int size = 5;
        float[] water = new float[size * size], deck = new float[size * size];
        for (int i = 0; i < water.Length; i++)
            water[i] = deck[i] = float.NegativeInfinity;
        water[3 * size] = 125;
        water[1 * size + 3] = 175;
        deck[2 * size + 4] = 260;
        deck[0 * size + 2] = 200;
        float[] seabed = { -40, -40, -40, -40 };
        using (var layers = TerrainHeightField.FromArrays(seabed, 2, water, deck, size))
        {
            LayerCell(layers, size, 0, 3, 125, "water raises ground");
            LayerCell(layers, size, 0, 4, 0, "water stays in its own cell");
            LayerCell(layers, size, 3, 1, 260, "highest neighbouring deck wins over water");
            LayerCell(layers, size, 4, 3, 260, "deck neighbourhood clipped at right edge");
            LayerCell(layers, size, 0, 0, 0, "absent layers leave seabed at sea level");
            LayerCell(layers, size, 5, 2, 0, "outside layer ignores nearby edge deck");
        }

        string missing = Path.Combine(Path.GetTempPath(), "MiniMap-missing-" + Guid.NewGuid());
        Check(TerrainHeightField.Open(missing) == null, "missing world folder");
    }

    private static void PeerTests()
    {
        // Flat ground at 0 cm everywhere.
        var flat = TerrainHeightField.FromArrays(new float[] { 0, 0, 0, 0 }, 2, null, null, 1);
        var start = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        Func<double, double, double, double, Position> at = (x, z, yaw, unused) => new Position { X = x, Y = 0, Z = z, Yaw = yaw };

        // An older version sends the game's raw yaw; 250 is outside (-180,180] while standing in a house.
        var filter = new PeerFlightFilter();
        bool any = false;
        for (int i = 0; i < 20; i++)
            any |= filter.Flying("old", at(0, 600, 250, 0), start.AddSeconds(i), flat);
        Check(!any, "standing teammate with out-of-range raw yaw is not a plane");

        filter = new PeerFlightFilter();
        Position air = FlightShare.Encode(at(0, 30000, 90, 0), true);
        Check(!filter.Flying("pilot", air, start, flat), "first update alone cannot prove flight");
        bool flying = false;
        for (int i = 1; i <= 5; i++)
            flying = filter.Flying("pilot", FlightShare.Encode(at(i * 4000, 30000, 90, 0), true), start.AddSeconds(i), flat);
        Check(flying, "flag plus 40 m/s at 300 m shows a plane");
        for (int i = 6; i <= 12; i++)
            flying = filter.Flying("pilot", FlightShare.Encode(at(20000, 30000, 90, 0), true), start.AddSeconds(i), flat);
        Check(flying, "a few seconds without movement keeps the plane");
        flying = filter.Flying("pilot", FlightShare.Encode(at(20000, 30000, 90, 0), true), start.AddSeconds(14), flat);
        Check(!flying, "a stationary flag stops showing a plane after the hold");

        filter = new PeerFlightFilter();
        for (int i = 0; i <= 5; i++)
            flying = filter.Flying("car", FlightShare.Encode(at(i * 3000, 150, 90, 0), true), start.AddSeconds(i), flat);
        Check(!flying, "flag while fast but on the ground is not a plane");

        filter = new PeerFlightFilter();
        for (int i = 0; i <= 5; i++)
            flying = filter.Flying("plain", at(i * 4000, 30000, 90, 0), start.AddSeconds(i), flat);
        Check(!flying, "fast and high without the flag is not a plane");

        filter = new PeerFlightFilter();
        for (int i = 0; i <= 20; i++)
            flying = filter.Flying("rapid", FlightShare.Encode(at(i * 400, 30000, 90, 0), true), start.AddSeconds(i * 0.1), flat);
        Check(flying, "updates every 0.1 s still measure flight speed");

        filter = new PeerFlightFilter();
        filter.Flying("jump", air, start, flat);
        flying = filter.Flying("jump", FlightShare.Encode(at(500000, 30000, 90, 0), true), start.AddSeconds(1), flat);
        Check(!flying, "a teleport-sized jump is not flight speed");

        filter = new PeerFlightFilter();
        for (int i = 0; i <= 3; i++)
            flying = filter.Flying("noterrain", FlightShare.Encode(at(i * 4000, 150, 90, 0), true), start.AddSeconds(i), null);
        Check(flying, "without terrain data the speed test alone decides");

        filter.Forget(start.AddSeconds(1000));
        Check(!filter.Flying("noterrain", FlightShare.Encode(at(20000, 150, 90, 0), true), start.AddSeconds(1001), null),
            "forgotten tracks start over");
        Check(!filter.Flying(null, air, start, flat) && !filter.Flying("x", null, start, flat), "missing id or position");
    }
    private static int Main()
    {
        try
        {
            EntryTests();
            ExitTests();
            TimeTests();
            ShareTests();
            TerrainTests();
            PeerTests();
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("FAIL: " + e.Message);
            return 1;
        }
    }
}
