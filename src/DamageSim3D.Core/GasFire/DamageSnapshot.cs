using System.Numerics;
using System.Reflection;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>Options for <see cref="DamageSession.SaveSnapshot"/>.</summary>
public sealed record SnapshotOptions
{
    /// <summary>
    /// Also store the gas / fire event log (at most 512 entries with text notes; display only, never read by the physics).
    /// Off by default: a loaded session then starts with an empty event log.
    /// </summary>
    public bool IncludeGasEvents { get; init; }

    public static SnapshotOptions Default { get; } = new();
}

/// <summary>Header facts of a snapshot, readable without loading it (<see cref="DamageSnapshot.TryReadInfo"/>).</summary>
public readonly record struct SnapshotInfo(int Version, ulong ModelFingerprint, ulong ConfigFingerprint, bool Adaptive, bool HasGasEvents,
    double LastUpdatedS, int SizeBytes);

/// <summary>
/// Compact binary snapshot of one ship's damage state (see docs/snapshots.md). Little-endian:
/// <code>
/// 0  "DS3S"                      magic
/// 4  u16 format version          (refused when newer than <see cref="FormatVersion"/>)
/// 6  u16 flags                   1 adaptive gas/fire state present, 2 gas event log present, 4 body is deflate-compressed
/// 8  u64 model fingerprint       (<see cref="ModelFingerprint"/>)
/// 16 u64 gas config fingerprint  (<see cref="ConfigFingerprint"/>)
/// 24 f64 LastUpdatedS            game time the state is current to
/// 32 u32 raw body length
/// 36 u32 stored body length
/// 40 u64 FNV-1a 64 of the stored body
/// 48 body: f64 clock origin, damage state, gas / fire state (varints, raw floats/doubles)
/// </code>
/// Loading checks magic, version, lengths, checksum and both fingerprints and returns a reason instead of throwing.
/// </summary>
public static class DamageSnapshot
{
    public const int FormatVersion = 1;
    internal static ReadOnlySpan<byte> Magic => "DS3S"u8;
    internal const int HeaderSize = 48;
    internal const ushort FlagAdaptive = 1, FlagGasEvents = 2, FlagDeflate = 4;
    private const int MaxBodyBytes = 64 << 20;

    /// <summary>
    /// Fingerprint of the built ship model: spec name and dimensions, every plate (corners, kind, zone, material, thickness,
    /// and a caller-supplied material's every field and the armour layer when there are any), every module (id, category, mass,
    /// HP, box, compartment, and caller-supplied structure and contents materials when given), bulkhead stations and hull
    /// vertices, and the ship's material table sorted by key. A resolved material's hash covers the canonical content of the
    /// materials-file entry it used and every resolved or derived number (<see cref="MaterialSpec.ContentHash"/>), so a
    /// snapshot does not load with a materials file or mod that changes an entry the ship uses. A snapshot only loads into a
    /// model with the same fingerprint. Plates whose material numbers are exactly an old built-in table's (the viewer's sample
    /// file gives them) hash as the enum only (<see cref="Plate.LegacyFingerprint"/>), so such ships hash exactly as before.
    /// </summary>
    public static ulong ModelFingerprint(ShipModel ship)
    {
        var h = new Fnv();
        var s = ship.Spec;
        h.Add(s.Name); h.Add(s.LengthM); h.Add(s.BeamM);
        h.Add(ship.Plates.Count);
        foreach (var p in ship.Plates)
        {
            h.Add(p.A); h.Add(p.B); h.Add(p.C); h.Add((int)p.Kind); h.Add((int)p.Zone); h.Add((int)p.Material); h.Add(p.ThicknessMm);
            // The material's data, except for a plate whose numbers are exactly an old built-in table's (LegacyFingerprints):
            // that plate hashes as the enum only, as before Core dropped its built-in materials, so old snapshots still load.
            if (p.CustomMaterial != null && !p.LegacyFingerprint) { h.Add("mat"); h.Add(unchecked((long)p.CustomMaterial.ContentHash())); }
            if (p.LayerIndex != 0 || p.SpacedOuterLayer) { h.Add("layer"); h.Add(p.LayerIndex); h.Add(p.SpacedOuterLayer ? 1 : 0); }
        }
        h.Add(ship.Modules.Count);
        foreach (var m in ship.Modules)
        {
            h.Add(m.Id); h.Add((int)m.Category); h.Add(m.Spec.MassKg); h.Add(m.MaxHp); h.Add(m.Box.Min); h.Add(m.Box.Max); h.Add((int)m.Compartment);
            if (m.Spec.Material != null) { h.Add("mat"); h.Add(unchecked((long)m.Spec.Material.ContentHash())); }
            if (m.Spec.Contents != null) { h.Add("contents"); h.Add(unchecked((long)m.Spec.Contents.ContentHash())); }
            // Placed-ship and phase 7 data, only when given, so other ships keep their fingerprint.
            if (m.SpaceIndex >= 0) { h.Add("space"); h.Add(m.SpaceIndex); }
            if (m.Solids is { Count: > 0 } solids)
            {
                h.Add("solids"); h.Add(solids.Count);
                foreach (var so in solids)
                {
                    h.Add((int)so.Shape); h.Add(so.Centre); h.Add(so.Axis.X); h.Add(so.Axis.Y); h.Add(so.Length); h.Add(so.Width); h.Add(so.Height);
                    h.Add(so.Elliptic ? 1 : 0); h.Add(so.HollowLength); h.Add(so.HollowWidth); h.Add(so.SpanFrom); h.Add(so.SpanTo);
                    h.Add(so.IsContents ? 1 : 0); h.Add(so.MaterialKey ?? "");
                    if (so.ContentsMassKg is { } cmk) { h.Add("cmass"); h.Add(cmk); }
                    if (so.ContentsFill is { } cfl) { h.Add("cfill"); h.Add(cfl); }
                    h.Add(so.Profile?.Count ?? 0);
                    if (so.Profile != null) foreach (var q in so.Profile) { h.Add(q.X); h.Add(q.Y); }
                }
            }
            if (m.ContentsBlocks is { } blocks)
                foreach (var b in blocks) { h.Add("block"); h.Add(b.MassKg); h.Add(unchecked((long)(b.Material?.ContentHash() ?? 0))); }
            if (m.Spec.SelfOxidisedFraction is { } sof) { h.Add("sof"); h.Add(sof); }
            if (m.BurnableMassKg > 0) { h.Add("burnable"); h.Add(m.BurnableMassKg); h.Add(unchecked((long)m.BurnableMaterial!.ContentHash())); }
            if (m.BurnableBlocks is { } bbs)
                foreach (var bb in bbs) { h.Add("bblock"); h.Add(bb.SpecMassKg); h.Add(unchecked((long)(bb.Material?.ContentHash() ?? 0))); }
        }
        if (s.IsPlaced) { h.Add("spaces"); h.Add(ship.SpaceBoundsX.Count); foreach (float x in ship.SpaceBoundsX) h.Add(x); }
        h.Add(ship.BulkheadStations.Count);
        foreach (float x in ship.BulkheadStations) h.Add(x);
        h.Add(ship.HullVertices.Count);
        foreach (var v in ship.HullVertices) h.Add(v);
        // The ship's material table (only when it has one, so ships without keep their fingerprint), sorted by key so the
        // dictionary's insertion order does not matter. Resolved materials in use are already in the plate / module hashes.
        if (s.Materials is { Count: > 0 } table)
        {
            h.Add("materials"); h.Add(table.Count);
            foreach (var kv in table.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                h.Add(kv.Key);
                h.Add(unchecked((long)(kv.Value?.ContentHash() ?? 0)));
            }
        }
        return h.Value;
    }

    /// <summary>Fingerprint of every public field of a gas / fire config (sorted by name), so tuning changes are detected.</summary>
    /// <summary>Later config fields and the value at which each leaves the older model unchanged (docs/fire.md).</summary>
    private static readonly Dictionary<string, double> NeutralConfigFields = new(StringComparer.Ordinal)
    {
        ["OxygenBurnRateExponent"] = 0, ["EnrichedFlameTemperatureGain"] = 0, ["EnrichedIgnitionDrop"] = 0,
        ["MaxOxygenBurnFactor"] = 4.0, ["LeakVentBelowPressure"] = 5000, ["LeakMaxPressure"] = 3 * 101_325,
        ["MetalBurnRate"] = 0.05, ["MetalMinO2Fraction"] = 0.08, ["MetalStoichO2PerKg"] = 0.66,
    };

    public static ulong ConfigFingerprint(GasFireConfig config)
    {
        var h = new Fnv();
        foreach (var f in typeof(GasFireConfig).GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            // Fields added after the format was fixed are left out while they hold their neutral value, so a config that
            // reproduces the older model keeps its old fingerprint (and its saved snapshots load).
            if (NeutralConfigFields.TryGetValue(f.Name, out double neutral) && f.GetValue(config) is double v &&
                BitConverter.DoubleToInt64Bits(v) == BitConverter.DoubleToInt64Bits(neutral)) continue;
            h.Add(f.Name);
            switch (f.GetValue(config))
            {
                case double d: h.Add(BitConverter.DoubleToInt64Bits(d)); break;
                case float x: h.Add(x); break;
                case int i: h.Add(i); break;
                case bool b: h.Add(b ? 1 : 0); break;
                case var o: h.Add(o?.ToString() ?? ""); break;
            }
        }
        return h.Value;
    }

    /// <summary>Reads and checks the header (magic, version, lengths, checksum): fingerprints and clock without unpacking the body.</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out SnapshotInfo info, out string error)
    {
        info = default;
        if (!TryCheckHeader(data, out int version, out ushort flags, out error)) return false;
        info = new SnapshotInfo(version, BitConverter.ToUInt64(data.Slice(8, 8)), BitConverter.ToUInt64(data.Slice(16, 8)),
            (flags & FlagAdaptive) != 0, (flags & FlagGasEvents) != 0, BitConverter.ToDouble(data.Slice(24, 8)), data.Length);
        return true;
    }

    internal static bool TryCheckHeader(ReadOnlySpan<byte> data, out int version, out ushort flags, out string error)
    {
        version = 0; flags = 0;
        if (data.Length < 4 || !data[..4].SequenceEqual(Magic))
        {
            error = "not a DamageSim3D snapshot (bad magic)";
            return false;
        }
        if (data.Length < 8)
        {
            error = "snapshot is truncated (no header)";
            return false;
        }
        version = BitConverter.ToUInt16(data.Slice(4, 2));
        flags = BitConverter.ToUInt16(data.Slice(6, 2));
        if (version > FormatVersion)
        {
            error = $"snapshot format version {version} is newer than this build supports ({FormatVersion})";
            return false;
        }
        if (version < 1)
        {
            error = $"unknown snapshot format version {version}";
            return false;
        }
        if (data.Length < HeaderSize)
        {
            error = "snapshot is truncated (short header)";
            return false;
        }
        if ((flags & ~(FlagAdaptive | FlagGasEvents | FlagDeflate)) != 0)
        {
            error = $"unknown snapshot flags 0x{flags:X4}";
            return false;
        }
        uint raw = BitConverter.ToUInt32(data.Slice(32, 4)), stored = BitConverter.ToUInt32(data.Slice(36, 4));
        if (stored != data.Length - HeaderSize)
        {
            error = $"snapshot length mismatch (header says {stored} body bytes, have {data.Length - HeaderSize})";
            return false;
        }
        if (raw > MaxBodyBytes || ((flags & FlagDeflate) == 0 && raw != stored))
        {
            error = $"snapshot body length {raw} is invalid";
            return false;
        }
        if (BitConverter.ToUInt64(data.Slice(40, 8)) != Fnv.Hash(data[HeaderSize..]))
        {
            error = "snapshot checksum mismatch (corrupted data)";
            return false;
        }
        error = "";
        return true;
    }

    internal static byte[] Wrap(ushort flags, ulong model, ulong config, double lastUpdatedS, ReadOnlySpan<byte> body)
    {
        using var packed = new MemoryStream();
        using (var z = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(body);
        bool deflate = packed.Length < body.Length;
        ReadOnlySpan<byte> stored = deflate ? packed.GetBuffer().AsSpan(0, (int)packed.Length) : body;
        if (deflate) flags |= FlagDeflate;
        var buf = new byte[HeaderSize + stored.Length];
        Magic.CopyTo(buf);
        BitConverter.TryWriteBytes(buf.AsSpan(4, 2), (ushort)FormatVersion);
        BitConverter.TryWriteBytes(buf.AsSpan(6, 2), flags);
        BitConverter.TryWriteBytes(buf.AsSpan(8, 8), model);
        BitConverter.TryWriteBytes(buf.AsSpan(16, 8), config);
        BitConverter.TryWriteBytes(buf.AsSpan(24, 8), lastUpdatedS);
        BitConverter.TryWriteBytes(buf.AsSpan(32, 4), (uint)body.Length);
        BitConverter.TryWriteBytes(buf.AsSpan(36, 4), (uint)stored.Length);
        BitConverter.TryWriteBytes(buf.AsSpan(40, 8), Fnv.Hash(stored));
        stored.CopyTo(buf.AsSpan(HeaderSize));
        return buf;
    }

    /// <summary>The raw body of a snapshot whose header has been checked.</summary>
    internal static byte[] Unwrap(ReadOnlySpan<byte> data)
    {
        ushort flags = BitConverter.ToUInt16(data.Slice(6, 2));
        int raw = (int)BitConverter.ToUInt32(data.Slice(32, 4));
        var stored = data[HeaderSize..].ToArray();
        if ((flags & FlagDeflate) == 0) return stored;
        var body = new byte[raw];
        using var z = new System.IO.Compression.DeflateStream(new MemoryStream(stored), System.IO.Compression.CompressionMode.Decompress);
        int got = 0;
        while (got < raw)
        {
            int n = z.Read(body, got, raw - got);
            if (n == 0) throw new SnapshotFormatException("snapshot body is truncated");
            got += n;
        }
        if (z.Read(new byte[1], 0, 1) != 0) throw new SnapshotFormatException("snapshot body is longer than its header says");
        return body;
    }

    internal static void WriteDamageState(BinaryWriter w, ShipModel ship, ShipDamageState s)
    {
        int n = s.Hp.Length;
        SnapshotIO.WriteVarLong(w, n);
        foreach (float hp in s.Hp) w.Write(hp);
        bool maxDiffers = false;
        for (int i = 0; i < n; i++) maxDiffers |= BitConverter.SingleToInt32Bits(s.MaxHp[i]) != BitConverter.SingleToInt32Bits(ship.Modules[i].MaxHp);
        w.Write(maxDiffers);
        if (maxDiffers) foreach (float m in s.MaxHp) w.Write(m);
        SnapshotIO.WriteBits(w, s.OnFire);
        SnapshotIO.WriteBits(w, s.Leaking);
        SnapshotIO.WriteBits(w, s.Detonated);
        // Plate damage is a hit counter per plate (the model does not thin plates); stored sparsely.
        SnapshotIO.WriteVarLong(w, s.PlateHits.Length);
        int nz = s.PlateHits.Count(x => x != 0);
        SnapshotIO.WriteVarLong(w, nz);
        int last = 0;
        for (int i = 0; i < s.PlateHits.Length; i++)
        {
            if (s.PlateHits[i] == 0) continue;
            SnapshotIO.WriteVarLong(w, i - last);
            SnapshotIO.WriteVarLong(w, s.PlateHits[i]);
            last = i;
        }
        SnapshotIO.WriteVarLong(w, s.ShotsFired);
        // Phase 7 state, only for ships that have it (the model fingerprint fixes which ships do), so other blobs keep their bytes.
        if (s.ContentsKg != null)
        {
            SnapshotIO.WriteVarLong(w, s.ContentsKg.Length);
            foreach (float kg in s.ContentsKg) w.Write(kg);
            SnapshotIO.WriteBits(w, s.BlockBreached!);
            SnapshotIO.WriteVarLong(w, s.BurnableKg!.Length);
            foreach (float kg in s.BurnableKg) w.Write(kg);
            SnapshotIO.WriteBits(w, s.MetalFire!);
            // Burnable material blocks, only for ships that have them (in the model fingerprint).
            if (s.BurnableBlockKg != null)
            {
                SnapshotIO.WriteVarLong(w, s.BurnableBlockKg.Length);
                foreach (float kg in s.BurnableBlockKg) w.Write(kg);
                SnapshotIO.WriteBits(w, s.BurnableBlockFire!);
            }
        }
    }

    internal static void ReadDamageState(BinaryReader r, ShipDamageState s)
    {
        int n = SnapshotIO.ReadVarInt(r);
        if (n != s.Hp.Length) throw new SnapshotFormatException($"module count {n} does not match this ship ({s.Hp.Length})");
        for (int i = 0; i < n; i++) s.Hp[i] = r.ReadSingle();
        if (r.ReadBoolean()) for (int i = 0; i < n; i++) s.MaxHp[i] = r.ReadSingle();
        SnapshotIO.ReadBits(r, s.OnFire);
        SnapshotIO.ReadBits(r, s.Leaking);
        SnapshotIO.ReadBits(r, s.Detonated);
        int np = SnapshotIO.ReadVarInt(r);
        if (np != s.PlateHits.Length) throw new SnapshotFormatException($"plate count {np} does not match this ship ({s.PlateHits.Length})");
        int nz = SnapshotIO.ReadCount(r, np);
        int idx = 0;
        for (int k = 0; k < nz; k++)
        {
            idx += SnapshotIO.ReadVarInt(r);
            if (idx < 0 || idx >= np) throw new SnapshotFormatException("plate index out of range");
            s.PlateHits[idx] = SnapshotIO.ReadVarInt(r);
        }
        s.ShotsFired = SnapshotIO.ReadVarInt(r);
        if (s.ContentsKg != null)
        {
            int nb = SnapshotIO.ReadVarInt(r);
            if (nb != s.ContentsKg.Length) throw new SnapshotFormatException($"contents block count {nb} does not match this ship ({s.ContentsKg.Length})");
            for (int i = 0; i < nb; i++) s.ContentsKg[i] = r.ReadSingle();
            SnapshotIO.ReadBits(r, s.BlockBreached!);
            int nm = SnapshotIO.ReadVarInt(r);
            if (nm != s.BurnableKg!.Length) throw new SnapshotFormatException($"burnable module count {nm} does not match this ship ({s.BurnableKg.Length})");
            for (int i = 0; i < nm; i++) s.BurnableKg[i] = r.ReadSingle();
            SnapshotIO.ReadBits(r, s.MetalFire!);
            if (s.BurnableBlockKg != null)
            {
                int nbb = SnapshotIO.ReadVarInt(r);
                if (nbb != s.BurnableBlockKg.Length) throw new SnapshotFormatException($"burnable block count {nbb} does not match this ship ({s.BurnableBlockKg.Length})");
                for (int i = 0; i < nbb; i++) s.BurnableBlockKg[i] = r.ReadSingle();
                SnapshotIO.ReadBits(r, s.BurnableBlockFire!);
            }
        }
    }

    /// <summary>64-bit FNV-1a.</summary>
    internal struct Fnv
    {
        private const ulong Offset = 14695981039346656037UL, Prime = 1099511628211UL;
        private ulong _h;
        private bool _started;

        public readonly ulong Value => _started ? _h : Offset;

        public void Add(ReadOnlySpan<byte> bytes)
        {
            if (!_started) { _h = Offset; _started = true; }
            foreach (byte b in bytes) { _h ^= b; _h *= Prime; }
        }

        public void Add(long v) { Span<byte> b = stackalloc byte[8]; BitConverter.TryWriteBytes(b, v); Add(b); }
        public void Add(int v) { Span<byte> b = stackalloc byte[4]; BitConverter.TryWriteBytes(b, v); Add(b); }
        public void Add(float v) => Add(BitConverter.SingleToInt32Bits(v));
        public void Add(Vector3 v) { Add(v.X); Add(v.Y); Add(v.Z); }
        public void Add(string s) { Add(s.Length); Add(System.Text.Encoding.UTF8.GetBytes(s)); }

        public static ulong Hash(ReadOnlySpan<byte> data)
        {
            var f = new Fnv();
            f.Add(data);
            return f.Value;
        }
    }
}

/// <summary>Little helpers for the snapshot payload: zig-zag varints, bit sets, vectors, bounded counts.</summary>
internal static class SnapshotIO
{
    public static void WriteVarLong(BinaryWriter w, long v)
    {
        ulong z = (ulong)((v << 1) ^ (v >> 63));
        while (z >= 0x80) { w.Write((byte)(z | 0x80)); z >>= 7; }
        w.Write((byte)z);
    }

    public static long ReadVarLong(BinaryReader r)
    {
        ulong z = 0;
        for (int shift = 0; ; shift += 7)
        {
            if (shift > 63) throw new SnapshotFormatException("malformed varint");
            byte b = r.ReadByte();
            z |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) break;
        }
        return (long)(z >> 1) ^ -(long)(z & 1);
    }

    public static int ReadVarInt(BinaryReader r)
    {
        long v = ReadVarLong(r);
        if (v < int.MinValue || v > int.MaxValue) throw new SnapshotFormatException("value out of range");
        return (int)v;
    }

    public static int ReadCount(BinaryReader r, int max)
    {
        int n = ReadVarInt(r);
        if (n < 0 || n > max) throw new SnapshotFormatException($"count {n} out of range (max {max})");
        return n;
    }

    public static void WriteBits(BinaryWriter w, bool[] bits)
    {
        WriteVarLong(w, bits.Length);
        for (int i = 0; i < bits.Length; i += 8)
        {
            byte b = 0;
            for (int k = 0; k < 8 && i + k < bits.Length; k++) if (bits[i + k]) b |= (byte)(1 << k);
            w.Write(b);
        }
    }

    public static void ReadBits(BinaryReader r, bool[] bits)
    {
        int n = ReadVarInt(r);
        if (n != bits.Length) throw new SnapshotFormatException($"flag array length {n} does not match this ship ({bits.Length})");
        for (int i = 0; i < n; i += 8)
        {
            byte b = r.ReadByte();
            for (int k = 0; k < 8 && i + k < n; k++) bits[i + k] = (b & (1 << k)) != 0;
        }
    }

    public static void WriteVector(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    public static Vector3 ReadVector(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
}
