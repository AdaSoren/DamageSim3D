using System.IO.Compression;

namespace DamageSim3D.Core.Planet;

/// <summary>
/// Headless cross-section pictures of a planet-impact run (no UI dependencies): the x–z plane through the impact point,
/// coloured by the material in each block (weighted by how full it is), with faint block edges so the octree levels show,
/// dotted lines at the original sea level and sea floor, and a 5 km scale bar. Written as PNG.
/// </summary>
public static class PlanetImage
{
    public sealed class Panel(int width, int height)
    {
        public readonly int Width = width, Height = height;
        public readonly byte[] Rgb = new byte[width * height * 3];
    }

    private static readonly (byte R, byte G, byte B)[] Colours =
    [
        (200, 150, 50),   // core
        (115, 62, 48),    // mantle
        (138, 112, 92),   // crust
        (196, 172, 118),  // sediment
        (38, 92, 200),    // water
        (255, 226, 60),   // impactor
    ];

    private static readonly (byte R, byte G, byte B) Sky = (12, 14, 24);

    /// <summary>Renders the cross-section y = 0+ (just off the block corner at the impact point).</summary>
    public static Panel CrossSection(PlanetImpactSim sim, int width = 1200, double halfWidthM = 20_000, double aboveM = 6_000, double belowM = 16_000)
    {
        double mpp = 2 * halfWidthM / width;
        int height = (int)Math.Round((aboveM + belowM) / mpp);
        var p = new Panel(width, height);
        double y = sim.ImpY + 1.0;
        var leaf = new int[(width + 1) * (height + 1)];
        for (int row = 0; row <= height; row++)
            for (int col = 0; col <= width; col++)
                leaf[row * (width + 1) + col] = sim.LeafAt(sim.ImpX - halfWidthM + (col + 0.5) * mpp, y, sim.ImpZ + aboveM - (row + 0.5) * mpp);
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
            {
                int n = leaf[row * (width + 1) + col];
                var c = n < 0 ? Sky : BlockColour(sim, n);
                // Faint edges where the next pixel right or down is in another block (blocks of 3+ pixels only).
                if (n >= 0 && sim.SizeOf(n) >= 3 * mpp && (leaf[row * (width + 1) + col + 1] != n || leaf[(row + 1) * (width + 1) + col] != n))
                    c = ((byte)(c.R * 0.75), (byte)(c.G * 0.75), (byte)(c.B * 0.75));
                Put(p, col, row, c);
            }
        // Original sea level and sea floor, dotted.
        DottedRow(p, (int)Math.Round(aboveM / mpp), (230, 230, 230));
        DottedRow(p, (int)Math.Round((aboveM + (sim.Planet.R - sim.Planet.SeaFloorR)) / mpp), (150, 150, 150));
        // 5 km scale bar, bottom left.
        int bar = (int)Math.Round(5_000 / mpp), by = height - 12;
        for (int i = 0; i < bar; i++) { Put(p, 12 + i, by, (255, 255, 255)); Put(p, 12 + i, by + 1, (255, 255, 255)); }
        for (int k = -4; k <= 4; k++) { Put(p, 12, by + k, (255, 255, 255)); Put(p, 12 + bar - 1, by + k, (255, 255, 255)); }
        return p;
    }

    private static (byte R, byte G, byte B) BlockColour(PlanetImpactSim sim, int n)
    {
        double v = Math.Pow(sim.SizeOf(n), 3);
        double r = 0, g = 0, b = 0, fill = 0;
        for (int k = 0; k < PlanetMaterials.Count; k++)
        {
            long m = sim.MassOf(n, k);
            if (m <= 0) continue;
            double f = m * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[k].Density / v;
            r += f * Colours[k].R; g += f * Colours[k].G; b += f * Colours[k].B; fill += f;
        }
        if (fill > 1) { r /= fill; g /= fill; b /= fill; fill = 1; }
        double e = 1 - fill;
        return ((byte)Math.Clamp(r + e * Sky.R, 0, 255), (byte)Math.Clamp(g + e * Sky.G, 0, 255), (byte)Math.Clamp(b + e * Sky.B, 0, 255));
    }

    private static void DottedRow(Panel p, int row, (byte, byte, byte) c)
    {
        if (row < 0 || row >= p.Height) return;
        for (int x = 0; x < p.Width; x++) if ((x / 6) % 2 == 0) Put(p, x, row, c);
    }

    private static void Put(Panel p, int x, int y, (byte R, byte G, byte B) c)
    {
        if (x < 0 || y < 0 || x >= p.Width || y >= p.Height) return;
        int i = (y * p.Width + x) * 3;
        p.Rgb[i] = c.R; p.Rgb[i + 1] = c.G; p.Rgb[i + 2] = c.B;
    }

    /// <summary>Writes the panels stacked top to bottom (same width), separated by a 4-pixel band, as a PNG file.</summary>
    public static void SavePng(string path, params Panel[] panels)
    {
        int w = panels[0].Width, gap = 4;
        int h = panels.Sum(p => p.Height) + gap * (panels.Length - 1);
        var raw = new byte[h * (w * 3 + 1)];
        int row = 0;
        for (int pi = 0; pi < panels.Length; pi++)
        {
            var p = panels[pi];
            for (int y = 0; y < p.Height; y++, row++)
                Buffer.BlockCopy(p.Rgb, y * w * 3, raw, row * (w * 3 + 1) + 1, w * 3);
            if (pi < panels.Length - 1)
                for (int k = 0; k < gap; k++, row++)
                    Array.Fill(raw, (byte)90, row * (w * 3 + 1) + 1, w * 3);
        }
        using var fs = File.Create(path);
        fs.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BeU32(ihdr, 0, (uint)w); BeU32(ihdr, 4, (uint)h);
        ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
        Chunk(fs, "IHDR", ihdr);
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            Chunk(fs, "IDAT", ms.ToArray());
        }
        Chunk(fs, "IEND", []);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BeU32(len, 0, (uint)data.Length);
        s.Write(len);
        var td = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) td[i] = (byte)type[i];
        Buffer.BlockCopy(data, 0, td, 4, data.Length);
        s.Write(td);
        var crc = new byte[4];
        BeU32(crc, 0, Crc32(td));
        s.Write(crc);
    }

    private static void BeU32(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static uint[]? _crcTable;

    private static uint Crc32(byte[] data)
    {
        var t = _crcTable ??= Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data) crc = t[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
