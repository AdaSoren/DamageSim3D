using System.Numerics;
using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.GasFire;

/// <summary>Thrown inside the snapshot reader for content that is well-formed bytes but wrong for this ship / sim.</summary>
internal sealed class SnapshotFormatException(string message) : Exception(message);

public sealed partial class GasFireSim
{
    // Fresh-construction values of every block: blocks still equal to these are written as one flag byte.
    private long[] _baseLong = Array.Empty<long>();
    private double[] _baseDouble = Array.Empty<double>();
    private const int BaseLongs = 6, BaseDoubles = 5;

    private void CaptureBaseline()
    {
        int n = _blocks.Count;
        _baseLong = new long[n * BaseLongs];
        _baseDouble = new double[n * BaseDoubles];
        for (int i = 0; i < n; i++) StoreBlock(_blocks[i], _baseLong.AsSpan(i * BaseLongs, BaseLongs), _baseDouble.AsSpan(i * BaseDoubles, BaseDoubles));
    }

    private static void StoreBlock(CoarseBlock b, Span<long> l, Span<double> d)
    {
        l[0] = b.O2; l[1] = b.Inert; l[2] = b.Fuel; l[3] = b.TotalGas; l[4] = b.TotalO2; l[5] = b.TotalFuel;
        d[0] = b.T; d[1] = b.Pressure; d[2] = b.MeanTemperature; d[3] = b.GasVolume; d[4] = b.CellGasVolume;
    }

    private bool IsBaseline(CoarseBlock b)
    {
        if (b.Touched || b.Patch != null) return false;
        Span<long> l = stackalloc long[BaseLongs];
        Span<double> d = stackalloc double[BaseDoubles];
        StoreBlock(b, l, d);
        int i = b.Index;
        if (!l.SequenceEqual(_baseLong.AsSpan(i * BaseLongs, BaseLongs))) return false;
        for (int k = 0; k < BaseDoubles; k++)
            if (BitConverter.DoubleToInt64Bits(d[k]) != BitConverter.DoubleToInt64Bits(_baseDouble[i * BaseDoubles + k])) return false;
        return true;
    }

    /// <summary>
    /// Writes everything the simulation needs to continue bit-identically: clock, ledger, step counters, every changed
    /// block (remainder + cached aggregates), fine patches cell by cell, holes with their routing caches and plumes. The
    /// event log is optional (display only). Size is bounded by the ship (block count, fine-block cap, hole count), not
    /// by the number of hits.
    /// </summary>
    internal void WriteState(BinaryWriter w, bool includeEvents)
    {
        w.Write(Time);
        w.Write(Tick);
        var l = Ledger;
        foreach (long v in new[] { l.InitialO2, l.InitialInert, l.InitialFuel, l.VentedO2, l.VentedInert, l.VentedFuel, l.BurnedFuel, l.BurnedO2, l.ProducedInert })
            SnapshotIO.WriteVarLong(w, v);
        var st = Stats;
        SnapshotIO.WriteVarLong(w, st.Steps);
        SnapshotIO.WriteVarLong(w, st.MacroSteps);
        SnapshotIO.WriteVarLong(w, st.FireMacroSteps);
        SnapshotIO.WriteVarLong(w, st.PeakActiveFineBlocks);
        SnapshotIO.WriteVarLong(w, st.Ignitions);
        SnapshotIO.WriteVarLong(w, st.Starved);
        SnapshotIO.WriteVarLong(w, st.BlownOut);
        SnapshotIO.WriteVarLong(w, st.BurnedOut);
        SnapshotIO.WriteVarLong(w, st.CapHits);
        w.Write(st.FireDamageHp);
        w.Write(_ignitionTime);
        var ign = _ignitedNow.OrderBy(x => x).ToArray();
        SnapshotIO.WriteVarLong(w, ign.Length);
        foreach (int x in ign) SnapshotIO.WriteVarLong(w, x);
        SnapshotIO.WriteBits(w, _moduleBurning);
        SnapshotIO.WriteBits(w, _moduleOpened);
        w.Write(_lastShotTime);
        SnapshotIO.WriteVarLong(w, _winTicks);
        foreach (double d in _winDamage) w.Write(d);

        SnapshotIO.WriteVarLong(w, _blocks.Count);
        foreach (var b in _blocks)
        {
            if (IsBaseline(b)) { w.Write((byte)0); continue; }
            var p = b.Patch;
            w.Write((byte)(1 | (b.Touched ? 2 : 0) | (p != null ? 4 : 0)));
            SnapshotIO.WriteVarLong(w, b.O2); SnapshotIO.WriteVarLong(w, b.Inert); SnapshotIO.WriteVarLong(w, b.Fuel);
            SnapshotIO.WriteVarLong(w, b.TotalGas); SnapshotIO.WriteVarLong(w, b.TotalO2); SnapshotIO.WriteVarLong(w, b.TotalFuel);
            w.Write(b.T); w.Write(b.Pressure); w.Write(b.MeanTemperature); w.Write(b.GasVolume); w.Write(b.CellGasVolume);
            if (p == null) continue;
            SnapshotIO.WriteVarLong(w, p.Count);
            SnapshotIO.WriteVarLong(w, p.Version);
            w.Write(p.CreatedAt);
            SnapshotIO.WriteVarLong(w, p.BurningCells);
            w.Write(p.HadFire);
            SnapshotIO.WriteVarLong(w, p.ExtinguishStarved);
            SnapshotIO.WriteVarLong(w, p.ExtinguishBlown);
            SnapshotIO.WriteVarLong(w, p.ExtinguishBurnedOut);
            SnapshotIO.WriteVarLong(w, p.WinFuel);
            SnapshotIO.WriteVarLong(w, p.WinO2);
            SnapshotIO.WriteVarLong(w, p.WinStartO2);
            for (int i = 0; i < p.Count; i++)
            {
                ref var c = ref p.Cells[i];
                SnapshotIO.WriteVarLong(w, c.IX); SnapshotIO.WriteVarLong(w, c.IY); SnapshotIO.WriteVarLong(w, c.IZ);
                SnapshotIO.WriteVarLong(w, c.O2); SnapshotIO.WriteVarLong(w, c.Inert); SnapshotIO.WriteVarLong(w, c.Fuel);
                w.Write(c.T); w.Write(c.Speed); w.Write(c.StaticPressure); w.Write(c.Burning); w.Write(c.BurnRate); w.Write(c.Kernel);
                SnapshotIO.WriteVarLong(w, c.AdjModule); w.Write(c.Exposed);
            }
        }

        SnapshotIO.WriteVarLong(w, _holes.Count);
        foreach (var h in _holes)
        {
            w.Write((byte)h.Kind);
            SnapshotIO.WriteVarLong(w, h.BlockA); SnapshotIO.WriteVarLong(w, h.BlockB);
            SnapshotIO.WriteVector(w, h.Position); SnapshotIO.WriteVector(w, h.Normal);
            w.Write(h.OpenedAt); w.Write(h.Area); w.Write(h.Active); w.Write(h.MassFlow); w.Write(h.FuelFlow); w.Write(h.ExitSpeed);
            w.Write(h.PlumeRetired);
            WriteRoute(w, h.RouteA, _blocks[h.BlockA]);
            WriteRoute(w, h.RouteB, h.BlockB >= 0 ? _blocks[h.BlockB] : null);
            var pl = h.Plume;
            w.Write(pl != null);
            if (pl == null) continue;
            SnapshotIO.WriteVector(w, pl.Origin); SnapshotIO.WriteVector(w, pl.Axis);
            SnapshotIO.WriteVarLong(w, pl.RayDirs.Length);
            foreach (var d in pl.RayDirs) SnapshotIO.WriteVector(w, d);
            SnapshotIO.WriteVarLong(w, pl.Slices);
            w.Write(pl.SliceLength); w.Write(pl.HalfAngleDeg); w.Write((sbyte)pl.Sign); w.Write(pl.CreatedAt); w.Write(pl.IntoVacuum);
            w.Write(pl.ExitSpeed);
            for (int i = 0; i < pl.O2.Length; i++)
            {
                SnapshotIO.WriteVarLong(w, pl.O2[i]); SnapshotIO.WriteVarLong(w, pl.Inert[i]); SnapshotIO.WriteVarLong(w, pl.Fuel[i]);
                w.Write(pl.T[i]);
            }
        }

        WriteMetal(w);
        if (!includeEvents) return;
        SnapshotIO.WriteVarLong(w, _events.Count);
        foreach (var e in _events)
        {
            w.Write(e.Time); w.Write((byte)e.Kind); SnapshotIO.WriteVarLong(w, e.Block); SnapshotIO.WriteVector(w, e.Position); w.Write(e.Note);
        }
    }

    private static void WriteRoute(BinaryWriter w, RouteCache rc, CoarseBlock? b)
    {
        var p = b?.Patch;
        bool root = p != null && rc.Patch == p && rc.RootVersion == p.Version;
        bool bfs = root && rc.Version == p!.Version;
        w.Write((byte)((root ? 1 : 0) | (bfs ? 2 : 0)));
        SnapshotIO.WriteVector(w, rc.MouthPos);
        w.Write(rc.MouthRadius);
        w.Write(rc.BfsMouthRadius);
        if (root) SnapshotIO.WriteVarLong(w, rc.Root);
        if (bfs) SnapshotIO.WriteVector(w, rc.BfsMouthPos);
    }

    /// <summary>Restores a state written by <see cref="WriteState"/> into a freshly constructed simulation of the same ship.</summary>
    internal void ReadState(BinaryReader r, bool includeEvents)
    {
        if (_holes.Count > 0 || _patchCount > 0 || _plumeCount > 0) throw new InvalidOperationException("ReadState needs a fresh simulation.");
        Time = r.ReadDouble();
        Tick = r.ReadInt64();
        var l = Ledger;
        l.InitialO2 = SnapshotIO.ReadVarLong(r); l.InitialInert = SnapshotIO.ReadVarLong(r); l.InitialFuel = SnapshotIO.ReadVarLong(r);
        l.VentedO2 = SnapshotIO.ReadVarLong(r); l.VentedInert = SnapshotIO.ReadVarLong(r); l.VentedFuel = SnapshotIO.ReadVarLong(r);
        l.BurnedFuel = SnapshotIO.ReadVarLong(r); l.BurnedO2 = SnapshotIO.ReadVarLong(r); l.ProducedInert = SnapshotIO.ReadVarLong(r);
        var st = Stats;
        st.Steps = SnapshotIO.ReadVarLong(r);
        st.MacroSteps = SnapshotIO.ReadVarLong(r);
        st.FireMacroSteps = SnapshotIO.ReadVarLong(r);
        st.PeakActiveFineBlocks = SnapshotIO.ReadVarInt(r);
        st.Ignitions = SnapshotIO.ReadVarInt(r);
        st.Starved = SnapshotIO.ReadVarInt(r);
        st.BlownOut = SnapshotIO.ReadVarInt(r);
        st.BurnedOut = SnapshotIO.ReadVarInt(r);
        st.CapHits = SnapshotIO.ReadVarInt(r);
        st.FireDamageHp = r.ReadDouble();
        _ignitionTime = r.ReadDouble();
        int nIgn = SnapshotIO.ReadCount(r, _blocks.Count);
        _ignitedNow.Clear();
        for (int i = 0; i < nIgn; i++) _ignitedNow.Add(SnapshotIO.ReadVarInt(r));
        SnapshotIO.ReadBits(r, _moduleBurning);
        SnapshotIO.ReadBits(r, _moduleOpened);
        _lastShotTime = r.ReadDouble();
        _winTicks = SnapshotIO.ReadVarInt(r);
        for (int i = 0; i < _winDamage.Length; i++) _winDamage[i] = r.ReadDouble();

        int nb = SnapshotIO.ReadVarInt(r);
        if (nb != _blocks.Count) throw new SnapshotFormatException($"gas block count {nb} does not match this ship ({_blocks.Count})");
        _touched.Clear();
        foreach (var b in _blocks)
        {
            byte flags = r.ReadByte();
            if (flags == 0) continue;
            if ((flags & 1) == 0 || flags > 7) throw new SnapshotFormatException($"bad block flags {flags}");
            b.O2 = SnapshotIO.ReadVarLong(r); b.Inert = SnapshotIO.ReadVarLong(r); b.Fuel = SnapshotIO.ReadVarLong(r);
            b.TotalGas = SnapshotIO.ReadVarLong(r); b.TotalO2 = SnapshotIO.ReadVarLong(r); b.TotalFuel = SnapshotIO.ReadVarLong(r);
            b.T = r.ReadDouble(); b.Pressure = r.ReadDouble(); b.MeanTemperature = r.ReadDouble(); b.GasVolume = r.ReadDouble();
            b.CellGasVolume = r.ReadDouble();
            b.Touched = (flags & 2) != 0;
            if (b.Touched) _touched.Add(b.Index);
            if ((flags & 4) == 0) continue;
            int n = SnapshotIO.ReadCount(r, Config.MaxActiveFineBlocks);
            var p = new FinePatch();
            p.Version = SnapshotIO.ReadVarInt(r);
            p.CreatedAt = r.ReadDouble();
            p.BurningCells = SnapshotIO.ReadVarInt(r);
            p.HadFire = r.ReadBoolean();
            p.ExtinguishStarved = SnapshotIO.ReadVarInt(r);
            p.ExtinguishBlown = SnapshotIO.ReadVarInt(r);
            p.ExtinguishBurnedOut = SnapshotIO.ReadVarInt(r);
            p.WinFuel = SnapshotIO.ReadVarLong(r);
            p.WinO2 = SnapshotIO.ReadVarLong(r);
            p.WinStartO2 = SnapshotIO.ReadVarLong(r);
            p.EnsureCapacity(n);
            p.Count = n;
            for (int i = 0; i < n; i++)
            {
                var c = new FineCell
                {
                    IX = SnapshotIO.ReadVarInt(r), IY = SnapshotIO.ReadVarInt(r), IZ = SnapshotIO.ReadVarInt(r),
                    O2 = SnapshotIO.ReadVarLong(r), Inert = SnapshotIO.ReadVarLong(r), Fuel = SnapshotIO.ReadVarLong(r),
                    T = r.ReadDouble(), Speed = r.ReadSingle(), StaticPressure = r.ReadSingle(), Burning = r.ReadBoolean(),
                    BurnRate = r.ReadSingle(), Kernel = r.ReadSingle(), AdjModule = checked((short)SnapshotIO.ReadVarInt(r)), Exposed = r.ReadByte(),
                };
                c.Center = CellCenter(c.IX, c.IY, c.IZ);
                if (!p.Lookup.TryAdd((c.IX, c.IY, c.IZ), i)) throw new SnapshotFormatException("duplicate fine cell");
                p.Cells[i] = c;
            }
            for (int i = 0; i < n; i++)
            {
                ref var c = ref p.Cells[i];
                for (int d = 0; d < 6; d++)
                {
                    var (dx, dy, dz) = Dirs[d];
                    p.Nbr[i * 6 + d] = p.Lookup.TryGetValue((c.IX + dx, c.IY + dy, c.IZ + dz), out int j) ? j : -1;
                }
            }
            b.Patch = p;
            _patchCount++;
            _activeFine += n;
        }
        _touched.Sort();

        int nh = SnapshotIO.ReadCount(r, 1 << 20);
        for (int k = 0; k < nh; k++)
        {
            var kind = (BreachKind)r.ReadByte();
            int ba = SnapshotIO.ReadVarInt(r), bb = SnapshotIO.ReadVarInt(r);
            if (ba < 0 || ba >= _blocks.Count || bb < -1 || bb >= _blocks.Count) throw new SnapshotFormatException("hole block index out of range");
            var h = new Hole
            {
                Id = k, Kind = kind, BlockA = ba, BlockB = bb, Position = SnapshotIO.ReadVector(r), Normal = SnapshotIO.ReadVector(r),
                OpenedAt = r.ReadDouble(),
            };
            h.Area = r.ReadDouble(); h.Active = r.ReadBoolean(); h.MassFlow = r.ReadDouble(); h.FuelFlow = r.ReadDouble(); h.ExitSpeed = r.ReadDouble();
            h.PlumeRetired = r.ReadBoolean();
            ReadRoute(r, h.RouteA, _blocks[ba]);
            ReadRoute(r, h.RouteB, bb >= 0 ? _blocks[bb] : null);
            if (h.Active) _activeHoles++;
            if (r.ReadBoolean())
            {
                var origin = SnapshotIO.ReadVector(r);
                var axis = SnapshotIO.ReadVector(r);
                int rays = SnapshotIO.ReadCount(r, 64);
                var dirs = new Vector3[rays];
                for (int i = 0; i < rays; i++) dirs[i] = SnapshotIO.ReadVector(r);
                int slices = SnapshotIO.ReadCount(r, 1024);
                int nc = rays * slices;
                var pl = new Plume
                {
                    Origin = origin, Axis = axis, RayDirs = dirs, Slices = slices, SliceLength = r.ReadSingle(), HalfAngleDeg = r.ReadSingle(),
                    Sign = r.ReadSByte(), CreatedAt = r.ReadDouble(), IntoVacuum = r.ReadBoolean(), ExitSpeed = r.ReadSingle(),
                    O2 = new long[nc], Inert = new long[nc], Fuel = new long[nc], T = new double[nc],
                };
                for (int i = 0; i < nc; i++)
                {
                    pl.O2[i] = SnapshotIO.ReadVarLong(r); pl.Inert[i] = SnapshotIO.ReadVarLong(r); pl.Fuel[i] = SnapshotIO.ReadVarLong(r);
                    pl.T[i] = r.ReadDouble();
                }
                h.Plume = pl;
                _plumeCount++;
                _activeFine += nc;
                _plumeCells += nc;
            }
            _holes.Add(h);
        }

        ReadMetal(r);
        _events.Clear();
        if (includeEvents)
        {
            int ne = SnapshotIO.ReadCount(r, MaxEvents);
            for (int i = 0; i < ne; i++)
                _events.Add(new GasFireEvent(r.ReadDouble(), (GasFireEventKind)r.ReadByte(), SnapshotIO.ReadVarInt(r), SnapshotIO.ReadVector(r), r.ReadString()));
        }
        int peak = st.PeakActiveFineBlocks;
        UpdateStats();
        st.PeakActiveFineBlocks = peak; // a statistic, kept exactly as saved
    }

    private void ReadRoute(BinaryReader r, RouteCache rc, CoarseBlock? b)
    {
        byte flags = r.ReadByte();
        var mouthPos = SnapshotIO.ReadVector(r);
        float mouthRadius = r.ReadSingle(), bfsRadius = r.ReadSingle();
        var p = b?.Patch;
        if ((flags & 1) != 0)
        {
            int root = SnapshotIO.ReadVarInt(r);
            if (p == null || root < 0 || root >= p.Count) throw new SnapshotFormatException("hole route refers to a missing fine cell");
            rc.Patch = p; rc.RootVersion = p.Version; rc.Root = root; rc.Version = -1;
            if ((flags & 2) != 0)
            {
                var bfsPos = SnapshotIO.ReadVector(r);
                rc.MouthPos = bfsPos;
                rc.MouthRadius = bfsRadius;
                EnsureRoute(rc, b!, bfsPos);
            }
        }
        rc.MouthPos = mouthPos;
        rc.MouthRadius = mouthRadius;
        rc.BfsMouthRadius = bfsRadius;
    }
}
