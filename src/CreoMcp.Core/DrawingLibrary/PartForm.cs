using System.Buffers.Binary;
using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

/// <summary>Where the material of a part is, as a coarse 3D grid over its bounding box.</summary>
public sealed record RawForm
{
    /// <summary>Lowest corner of the mesh in model coordinates.</summary>
    public required double[] Min { get; init; }
    /// <summary>Size of the mesh in x, y, z.</summary>
    public required double[] Size { get; init; }
    public required double Volume { get; init; }
    /// <summary>The box in <see cref="PartGrid.N"/>^3 cells, one bit each (x fastest, then y, then z): set where the middle of the cell is in the material.</summary>
    public required byte[] Cells { get; init; }
}

/// <summary>Triangles of an exported part, nine numbers each, in model coordinates.</summary>
public static class StlMesh
{
    private const int Header = 84, Record = 50;

    /// <summary>Reads a binary STL file. The normals in the file are not used: the order of the corners gives them.</summary>
    /// <param name="toModel">Turns a point of the export's coordinate system into model coordinates.</param>
    public static double[] Read(ReadOnlySpan<byte> file, Func<Vec3, Vec3>? toModel = null)
    {
        if (file.Length < Header) throw new InvalidDataException("The file is too short for a binary STL file.");
        long count = BinaryPrimitives.ReadUInt32LittleEndian(file[80..]);
        if (file.Length < Header + count * Record) throw new InvalidDataException($"The STL file should have {count} triangles but is too short.");
        var result = new double[count * 9];
        for (var t = 0; t < count; t++)
        {
            for (var corner = 0; corner < 3; corner++)
            {
                // After the normal (12 bytes) come three points of three floats.
                var at = file[(Header + t * Record + 12 + corner * 12)..];
                var p = new Vec3(BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..]), BinaryPrimitives.ReadSingleLittleEndian(at[8..]));
                if (toModel is not null) p = toModel(p);
                (result[t * 9 + corner * 3], result[t * 9 + corner * 3 + 1], result[t * 9 + corner * 3 + 2]) = (p.X, p.Y, p.Z);
            }
        }
        return result;
    }
}

public static class PartGrid
{
    /// <summary>Cells along each side. Walls thinner than a sixteenth of the box can be missed.</summary>
    public const int N = 16;

    /// <summary>Null when the triangles do not make a solid.</summary>
    public static RawForm? Of(double[] triangles)
    {
        if (triangles.Length < 4 * 9) return null;
        double[] min = [double.MaxValue, double.MaxValue, double.MaxValue], max = [double.MinValue, double.MinValue, double.MinValue];
        for (var i = 0; i < triangles.Length; i++)
        {
            min[i % 3] = Math.Min(min[i % 3], triangles[i]);
            max[i % 3] = Math.Max(max[i % 3], triangles[i]);
        }
        double[] size = [max[0] - min[0], max[1] - min[1], max[2] - min[2]];
        if (size.Any(s => s <= 1e-9)) return null;
        // Negative when the corners run the other way round, as in a mirrored coordinate system.
        var volume = Math.Abs(Volume(triangles, min));
        if (volume < 1e-6 * size[0] * size[1] * size[2]) return null;
        return new RawForm { Min = min.Select(m => Math.Round(m, 3)).ToArray(), Size = size.Select(s => Math.Round(s, 3)).ToArray(), Volume = Math.Round(volume, 3), Cells = Cells(triangles, min, size) };
    }

    /// <summary>Whether a cell is in the material.</summary>
    public static bool Has(byte[] cells, int x, int y, int z)
    {
        var at = (z * N + y) * N + x;
        return (cells[at / 8] >> at % 8 & 1) != 0;
    }

    /// <summary>Sum of the pyramids from one point to each triangle.</summary>
    private static double Volume(double[] t, double[] from)
    {
        double sum = 0;
        for (var i = 0; i < t.Length; i += 9)
        {
            Vec3 P(int corner) => new(t[i + corner] - from[0], t[i + corner + 1] - from[1], t[i + corner + 2] - from[2]);
            Vec3 a = P(0), b = P(3), c = P(6);
            sum += a.X * (b.Y * c.Z - b.Z * c.Y) - a.Y * (b.X * c.Z - b.Z * c.X) + a.Z * (b.X * c.Y - b.Y * c.X);
        }
        return sum / 6;
    }

    private static byte[] Cells(double[] t, double[] min, double[] size)
    {
        // One line along x through the middle of each y-z cell row: material is between its crossings with the triangles.
        var crossings = new List<(double X, int Sign)>?[N * N];
        // Slightly off the middle: a line through an edge of the mesh would count both of its triangles or none.
        double Line(int i, int axis) => min[axis] + (i + 0.5 + 1.7e-5 * (axis + 1)) / N * size[axis];
        for (var i = 0; i < t.Length; i += 9)
        {
            double y0 = t[i + 1], z0 = t[i + 2], y1 = t[i + 4], z1 = t[i + 5], y2 = t[i + 7], z2 = t[i + 8];
            var area = (y1 - y0) * (z2 - z0) - (y2 - y0) * (z1 - z0);
            if (Math.Abs(area) < 1e-12) continue;
            int First(double low, int axis) => Math.Max(0, (int)Math.Floor((low - min[axis]) / size[axis] * N - 0.5));
            int Last(double high, int axis) => Math.Min(N - 1, (int)Math.Ceiling((high - min[axis]) / size[axis] * N - 0.5));
            for (int iz = First(Math.Min(z0, Math.Min(z1, z2)), 2), endZ = Last(Math.Max(z0, Math.Max(z1, z2)), 2); iz <= endZ; iz++)
                for (int iy = First(Math.Min(y0, Math.Min(y1, y2)), 1), endY = Last(Math.Max(y0, Math.Max(y1, y2)), 1); iy <= endY; iy++)
                {
                    double y = Line(iy, 1), z = Line(iz, 2);
                    var b = ((y - y0) * (z2 - z0) - (y2 - y0) * (z - z0)) / area;
                    var c = ((y1 - y0) * (z - z0) - (y - y0) * (z1 - z0)) / area;
                    if (b < 0 || c < 0 || b + c > 1) continue;
                    (crossings[iz * N + iy] ??= []).Add((t[i] + b * (t[i + 3] - t[i]) + c * (t[i + 6] - t[i]), Math.Sign(area)));
                }
        }
        var cells = new byte[N * N * N / 8];
        for (var line = 0; line < N * N; line++)
        {
            if (crossings[line] is not { } found) continue;
            found.Sort((a, b) => a.X.CompareTo(b.X));
            int depth = 0, next = 0;
            for (var ix = 0; ix < N; ix++)
            {
                for (; next < found.Count && found[next].X < Line(ix, 0); next++) depth += found[next].Sign;
                if (depth != 0) cells[(line * N + ix) / 8] |= (byte)(1 << (line * N + ix) % 8);
            }
        }
        return cells;
    }
}
