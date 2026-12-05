using System;
using System.IO;

namespace ScumMiniMap
{
    internal sealed class TerrainHeightField : IDisposable
    {
        private readonly int heightSize;
        private readonly int layerSize;
        private readonly object sync = new object();
        private readonly byte[] bytes = new byte[12];
        private readonly float[] samples = new float[3];

        private FileStream heightFile, waterFile, deckFile;
        private float[] heightArray, waterArray, deckArray;
        private bool disposed;

        private TerrainHeightField(int heightSize, int layerSize)
        {
            this.heightSize = heightSize;
            this.layerSize = layerSize;
        }

        internal static TerrainHeightField OpenDefault()
        {
            try
            {
                string appDir = Path.GetDirectoryName(typeof(TerrainHeightField).Assembly.Location);
                return Open(Path.Combine(appDir, "fine", "world"));
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static TerrainHeightField Open(string worldFolder)
        {
            var field = new TerrainHeightField(10161, 3804);
            try
            {
                field.heightFile = OpenGrid(worldFolder, "height.f32", field.heightSize);
                if (field.heightFile == null)
                    return null;

                field.waterFile = OpenGrid(worldFolder, "water.f32", field.layerSize);
                field.deckFile = OpenGrid(worldFolder, "deck-used.f32", field.layerSize);
                return field;
            }
            catch (Exception)
            {
                field.Dispose();
                return null;
            }
        }

        private static FileStream OpenGrid(string folder, string name, int size)
        {
            FileStream stream = null;
            try
            {
                stream = new FileStream(Path.Combine(folder, name), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                if (stream.Length != (long)size * size * sizeof(float))
                    return null;

                FileStream result = stream;
                stream = null; // Ownership passes to the field.
                return result;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            finally
            {
                if (stream != null)
                    stream.Dispose();
            }
        }

        internal static TerrainHeightField FromArrays(float[] height, int heightSize,
            float[] water, float[] deck, int layerSize)
        {
            if (heightSize < 2 || height == null || height.LongLength != (long)heightSize * heightSize)
                throw new ArgumentException("Height must be a square grid at least two samples wide.");

            long cells = (long)layerSize * layerSize;
            if (layerSize < 1 || (water != null && water.LongLength != cells) ||
                (deck != null && deck.LongLength != cells))
                throw new ArgumentException("Each supplied layer must match layerSize.");

            var field = new TerrainHeightField(heightSize, layerSize);
            field.heightArray = height;
            field.waterArray = water;
            field.deckArray = deck;
            return field;
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        // Read adjacent samples into the shared scratch row. The caller holds sync.
        private void ReadRow(FileStream stream, float[] array, int size, int row, int col, int count)
        {
            long index = (long)row * size + col;
            if (array != null)
            {
                Array.Copy(array, index, samples, 0L, count);
                return;
            }

            stream.Seek(index * sizeof(float), SeekOrigin.Begin);
            int length = count * sizeof(float);
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(bytes, offset, length - offset);
                if (read == 0)
                    throw new EndOfStreamException();
                offset += read;
            }

            for (int n = 0; n < count; n++)
                samples[n] = BitConverter.ToSingle(bytes, n * sizeof(float));
        }

        private double TerrainCm(double x, double y)
        {
            // For fractional column a and row b, X = 619200 - a*150, Y = 619200 - b*150.
            // Array-backed fields retain the 150 cm spacing and clamp to their own extent.
            double limit = heightSize - 1 - 0.00001;
            double a = Math.Max(0, Math.Min(limit, (619200 - x) / 150));
            double b = Math.Max(0, Math.Min(limit, (619200 - y) / 150));
            int i = (int)a, j = (int)b;
            double fx = a - i, fy = b - j;

            ReadRow(heightFile, heightArray, heightSize, j, i, 2);
            double p = samples[0], q = samples[1];
            ReadRow(heightFile, heightArray, heightSize, j + 1, i, 2);
            double r = samples[0], s = samples[1];
            return fx + fy <= 1
                ? p + fx * (q - p) + fy * (r - p)
                : s + (1 - fx) * (r - s) + (1 - fy) * (q - s);
        }

        private double GroundCm(double x, double y)
        {
            double ground = Math.Max(0, TerrainCm(x, y));

            // col = floor((617718-X)/1521618 * layerSize), likewise for row below.
            // Cell centres are X = 617718 - (col+.5)*1521618/layerSize and
            // Y = 618618 - (row+.5)*1523618/layerSize.
            double colIndex = Math.Floor((617718 - x) / 1521618 * layerSize);
            double rowIndex = Math.Floor((618618 - y) / 1523618 * layerSize);
            if (colIndex < 0 || colIndex >= layerSize || rowIndex < 0 || rowIndex >= layerSize)
                return ground;

            int col = (int)colIndex, row = (int)rowIndex;
            if (waterFile != null || waterArray != null)
            {
                ReadRow(waterFile, waterArray, layerSize, row, col, 1);
                if (Finite(samples[0]))
                    ground = Math.Max(ground, samples[0]);
            }

            if (deckFile != null || deckArray != null)
            {
                int firstCol = Math.Max(0, col - 1);
                int count = Math.Min(layerSize - 1, col + 1) - firstCol + 1;
                int lastRow = Math.Min(layerSize - 1, row + 1);
                for (int j = Math.Max(0, row - 1); j <= lastRow; j++)
                {
                    ReadRow(deckFile, deckArray, layerSize, j, firstCol, count);
                    for (int n = 0; n < count; n++)
                        if (Finite(samples[n]))
                            ground = Math.Max(ground, samples[n]);
                }
            }
            return ground;
        }

        internal bool TryGroundCm(double worldX, double worldY, out double groundCm)
        {
            groundCm = double.NaN;
            lock (sync)
            {
                if (disposed || !Finite(worldX) || !Finite(worldY))
                    return false;
                try
                {
                    groundCm = GroundCm(worldX, worldY);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed)
                    return;
                disposed = true;
                if (heightFile != null) heightFile.Dispose();
                if (waterFile != null) waterFile.Dispose();
                if (deckFile != null) deckFile.Dispose();
            }
        }
    }

    internal sealed class FlightDetector
    {
        // Both clearance and speed must persist to exclude cars, short jumps and towers.
        internal const double EnterHeightM = 25;
        internal const double EnterSpeedMps = 18;
        internal const double EnterSeconds = 2.5;
        internal const double LandedHeightM = 8;
        internal const double StoppedSpeedMps = 3;
        internal const double StoppedSeconds = 3;
        internal const double GroundRollSeconds = 30;
        internal const double SlowSpeedMps = 8;
        internal const double SlowSeconds = 6;
        internal const double GapSeconds = 3;
        internal const double StaleSeconds = 30;

        private double lastTime, candidateSince, stoppedSince, groundSince, slowSince;

        internal bool Flying { get; private set; }
        internal double HeightAboveGroundM { get; private set; }

        internal FlightDetector()
        {
            Reset();
        }

        private void ClearTimers()
        {
            candidateSince = stoppedSince = groundSince = slowSince = double.NaN;
        }

        internal void Reset()
        {
            Flying = false;
            HeightAboveGroundM = double.NaN;
            lastTime = double.NaN;
            ClearTimers();
        }

        private static bool Held(bool condition, double now, double seconds, ref double since)
        {
            if (!condition)
            {
                since = double.NaN;
                return false;
            }
            if (double.IsNaN(since))
                since = now;
            return now - since >= seconds;
        }

        internal bool Observe(double nowSec, double heightAboveGroundM, double speedMps)
        {
            bool wasFlying = Flying;
            if (double.IsNaN(speedMps))
            {
                Reset();
                return wasFlying;
            }

            if (double.IsInfinity(nowSec))
                nowSec = double.NaN;
            double gap = nowSec - lastTime;
            if (double.IsNaN(nowSec) || gap < 0 || gap > StaleSeconds)
                Reset();
            else if (gap > GapSeconds)
                ClearTimers();

            // A sample without a timestamp can update height but cannot anchor a timer.
            lastTime = nowSec;
            HeightAboveGroundM = heightAboveGroundM;
            if (!Flying)
            {
                if (Held(heightAboveGroundM >= EnterHeightM && speedMps >= EnterSpeedMps,
                    nowSec, EnterSeconds, ref candidateSince))
                {
                    Flying = true;
                    ClearTimers();
                }
            }
            else
            {
                // NaN height breaks both ground timers. Slow flight uses speed alone.
                bool low = heightAboveGroundM < LandedHeightM;
                bool stopped = Held(low && speedMps < StoppedSpeedMps,
                    nowSec, StoppedSeconds, ref stoppedSince);
                bool groundRoll = Held(low, nowSec, GroundRollSeconds, ref groundSince);
                bool slow = Held(speedMps < SlowSpeedMps, nowSec, SlowSeconds, ref slowSince);
                if (stopped || groundRoll || slow)
                {
                    Flying = false;
                    ClearTimers();
                }
            }
            return Flying != wasFlying;
        }

        internal static double HeightAboveGround(Position p, TerrainHeightField field)
        {
            double ground;
            if (p == null || field == null || !field.TryGroundCm(p.X, p.Y, out ground))
                return double.NaN;
            return (p.Z - ground) / 100.0;
        }
    }

    internal static class FlightShare
    {
        internal static double NormalYaw(double yaw)
        {
            if (double.IsNaN(yaw) || double.IsInfinity(yaw))
                return 0;
            yaw %= 360;
            if (yaw <= -180) return yaw + 360;
            if (yaw > 180) return yaw - 360;
            return yaw;
        }

        internal static Position Encode(Position p, bool flying)
        {
            if (p == null)
                return null;
            double yaw = NormalYaw(p.Yaw);
            // One full turn preserves rotation on old clients and stays within their parser limit.
            if (flying)
                yaw = yaw > 0 ? yaw - 360 : yaw + 360;
            return new Position { X = p.X, Y = p.Y, Z = p.Z, Yaw = yaw };
        }

        internal static bool IsFlying(Position p)
        {
            return p != null && (p.Yaw > 180 || p.Yaw <= -180);
        }
    }

    // Decides whether to draw a teammate as a plane. The flag itself is the yaw
    // shift from FlightShare, but older versions send the game's raw yaw, and the
    // game can report it outside (-180,180] while the player stands still (a
    // teammate on 2.7.x in a base showed as a plane). So the flag only counts while
    // the teammate is actually moving like an aircraft: fast between updates and
    // high above the ground.
    internal sealed class PeerFlightFilter
    {
        internal const double FastMps = 12;          // a plane in the air never flies slower
        internal const double ImplausibleMps = 150;  // faster than any aircraft: a teleport
        internal const double FastHoldSeconds = 8;   // keep the plane through slow updates
        internal const double MinHeightM = 15;       // a car on the road is about 1 m up
        internal const double ForgetSeconds = 300;

        private sealed class Track
        {
            internal double X, Y;
            internal DateTime Seen, LastFast = DateTime.MinValue;
            internal bool High;
        }

        private readonly System.Collections.Generic.Dictionary<string, Track> tracks =
            new System.Collections.Generic.Dictionary<string, Track>(StringComparer.Ordinal);

        internal bool Flying(string id, Position p, DateTime updatedUtc, TerrainHeightField terrain)
        {
            if (id == null || p == null)
                return false;
            Track track;
            if (!tracks.TryGetValue(id, out track))
            {
                track = new Track { X = p.X, Y = p.Y, Seen = updatedUtc, High = IsHigh(p, terrain) };
                tracks[id] = track;
            }
            // Measure over at least 0.2 s so frequent updates still add up to a distance.
            else if ((updatedUtc - track.Seen).TotalSeconds >= 0.2)
            {
                double dt = (updatedUtc - track.Seen).TotalSeconds;
                double dx = p.X - track.X, dy = p.Y - track.Y;
                double speed = Math.Sqrt(dx * dx + dy * dy) / 100.0 / dt;
                if (dt <= 10 && speed >= FastMps && speed < ImplausibleMps)
                    track.LastFast = updatedUtc;
                else if (speed >= ImplausibleMps)
                    track.LastFast = DateTime.MinValue;
                track.X = p.X;
                track.Y = p.Y;
                track.Seen = updatedUtc;
                track.High = IsHigh(p, terrain);
            }
            return FlightShare.IsFlying(p) && track.High &&
                (updatedUtc - track.LastFast).TotalSeconds <= FastHoldSeconds;
        }

        // Without terrain data the height test is skipped (speed still applies).
        private static bool IsHigh(Position p, TerrainHeightField terrain)
        {
            double height = FlightDetector.HeightAboveGround(p, terrain);
            return double.IsNaN(height) || height >= MinHeightM;
        }

        internal void Forget(DateTime nowUtc)
        {
            var stale = new System.Collections.Generic.List<string>();
            foreach (var pair in tracks)
                if ((nowUtc - pair.Value.Seen).TotalSeconds > ForgetSeconds)
                    stale.Add(pair.Key);
            foreach (string key in stale)
                tracks.Remove(key);
        }
    }
}