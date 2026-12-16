namespace DamageSim3D.Core.Bodies;

/// <summary>What a hit did to the body as a whole.</summary>
public enum AsteroidHitOutcome
{
    /// <summary>No crater (a stand-off burst that only blew off a surface layer, or a contained buried burst below Q*_S).</summary>
    Intact,
    /// <summary>A crater; the body holds together.</summary>
    Cratered,
    /// <summary>
    /// Eroded: Q is above <see cref="AsteroidHitOptions.ErosionOnsetRatio"/> × Q*_D, so the disruption law takes part of the
    /// body (more than the crater ejecta), but the largest remnant keeps more than half of it.
    /// </summary>
    Eroded,
    /// <summary>A monolith fractured through (specific energy ≥ its shattering threshold Q*_S) but held by gravity: now a rubble pile.</summary>
    Shattered,
    /// <summary>Catastrophic disruption: Q ≥ Q*_D, the largest remnant holds half the mass or less.</summary>
    Disrupted,
    /// <summary>Super-catastrophic disruption: Q ≥ 1.8 Q*_D (by default), the largest remnant holds 10 % of the mass or less.</summary>
    SuperCatastrophic,
}

/// <summary>Which regime set the crater size.</summary>
public enum CraterRegime
{
    None,
    /// <summary>The target's strength stopped the crater growing (the usual case for metre-scale hits and coherent bodies).</summary>
    Strength,
    /// <summary>Gravity stopped it (weak, strengthless targets; small asteroids have very low gravity, so these craters are large).</summary>
    Gravity,
}

/// <summary>
/// Result of <see cref="AsteroidHit.Resolve"/>. Masses in kg, speeds in m/s, vectors in the body frame. Mass lost is what leaves
/// for good (above escape speed); re-accreted mass is ejecta that falls back. See docs/body-scenes.md, "Outputs".
/// </summary>
public sealed record AsteroidHitResult
{
    // ---- body
    public double BodyMassKg { get; init; }
    /// <summary>Escape speed at the hit point (m/s): √(2GM / r), point-mass gravity.</summary>
    public double EscapeSpeedMs { get; init; }
    /// <summary>Surface gravity at the hit point (m/s²): GM / r².</summary>
    public double SurfaceGravityMs2 { get; init; }
    /// <summary>Hit point on the surface and the outward normal there.</summary>
    public BodyVector HitPointM { get; init; }
    public BodyVector SurfaceNormal { get; init; }

    // ---- energy and integrity
    /// <summary>Energy that went into the body (J): ½mv² of the impactor plus the coupled share of an explosive (at a stand-off: the bulk-coupled share).</summary>
    public double CoupledEnergyJ { get; init; }
    /// <summary>Specific energy Q = <see cref="CoupledEnergyJ"/> / body mass (J/kg).</summary>
    public double SpecificEnergyJPerKg { get; init; }
    /// <summary>Catastrophic-disruption threshold Q*_D (J/kg) of this body.</summary>
    public double QStarDJPerKg { get; init; }
    /// <summary>Shattering threshold Q*_S (J/kg): the strength term of the law (the fixed Q*_D when one is given).</summary>
    public double QStarShatterJPerKg { get; init; }
    /// <summary>Q / Q*_D: ≥ 1 is a catastrophic disruption.</summary>
    public double DisruptionRatio { get; init; }
    public AsteroidHitOutcome Outcome { get; init; }
    /// <summary>
    /// Largest remnant / body mass: 1 − <see cref="MassLostKg"/> / body mass. Near and above Q*_D this is the Leinhardt &amp;
    /// Stewart (2012) law (½ at Q*_D, a power law beyond 1.8 Q*_D); for small hits it is set by the escaping ejecta.
    /// </summary>
    public double LargestRemnantFraction { get; init; }
    /// <summary>
    /// Share of the body volume fractured by this hit: the damage zone around the crater (<see cref="AsteroidHitOptions.DamageZoneRadiusFactor"/>
    /// crater radii), at least twice the share the disruption law takes, and 1 when shattered or disrupted.
    /// </summary>
    public double DamagedVolumeFraction { get; init; }
    /// <summary>1 − <see cref="DamagedVolumeFraction"/>: the share of the body left as it was.</summary>
    public double Integrity => 1 - DamagedVolumeFraction;

    // ---- crater
    /// <summary>Crater radius (m) at the surface (0 = none).</summary>
    public double CraterRadiusM { get; init; }
    /// <summary>Crater depth (m): diameter × <see cref="AsteroidHitOptions.CraterDepthToDiameter"/>.</summary>
    public double CraterDepthM { get; init; }
    public CraterRegime CraterRegime { get; init; }
    /// <summary>True when the scaled crater was larger than the body allows and was capped (a global event; trust Q/Q*_D, not the crater).</summary>
    public bool CraterLimitedByBody { get; init; }

    // ---- mass
    /// <summary>All mass thrown out of the crater (kg).</summary>
    public double EjectaMassKg { get; init; }
    /// <summary>Crater ejecta faster than the escape speed (kg).</summary>
    public double EscapingEjectaMassKg { get; init; }
    /// <summary>Surface layer blown off by a nuclear stand-off burst (kg; all of it escapes).</summary>
    public double BlowOffMassKg { get; init; }
    /// <summary>Ejecta slower than escape speed: they fall back and re-accrete (kg).</summary>
    public double ReaccretedMassKg { get; init; }
    /// <summary>
    /// Mass lost for good (kg): the larger of the escaping ejecta (plus blow-off) and the disruption law's loss (none below
    /// <see cref="AsteroidHitOptions.ErosionOnsetRatio"/> × Q*_D, ½ the body at Q*_D, Leinhardt &amp; Stewart 2012 beyond).
    /// </summary>
    public double MassLostKg { get; init; }
    /// <summary>Mass of what stays bound (kg): body − <see cref="MassLostKg"/>.</summary>
    public double RemainingMassKg => BodyMassKg - MassLostKg;

    // ---- deflection
    /// <summary>
    /// Momentum enhancement factor β of the kinetic part: 1 + (escaping ejecta momentum along the normal) / (m U_n). NaN when
    /// there is no kinetic part. A missile's warhead adds momentum on top; see <see cref="EffectiveBeta"/>.
    /// </summary>
    public double Beta { get; init; } = double.NaN;
    /// <summary>Momentum delivered along the impactor's travel direction / its own momentum (NaN without a kinetic part).</summary>
    public double EffectiveBeta { get; init; } = double.NaN;
    /// <summary>Momentum given to the body (kg m/s): impactor + ejecta recoil + blow-off.</summary>
    public BodyVector MomentumKgMs { get; init; }
    /// <summary>
    /// Velocity change (m/s) of the centre of mass of everything except the escaping ejecta and blow-off:
    /// <see cref="MomentumKgMs"/> / (body − escaping ejecta − blow-off). For a disrupted body it is the fragments' mean.
    /// </summary>
    public BodyVector DeltaVMs { get; init; }
    public double DeltaVMagnitudeMs => DeltaVMs.Length;
    /// <summary>Change of the spin vector (rad/s) from the off-centre push (principal moments of the ellipsoid).</summary>
    public BodyVector SpinChangeRadS { get; init; }

    // ---- details
    /// <summary>Impactor radius (m) as a sphere, and the angle between its path and the surface normal (degrees; 0 = head on).</summary>
    public double ImpactorRadiusM { get; init; }
    public double IncidenceDeg { get; init; }
    /// <summary>Scaled depth of burst λ = d / W^(1/3) (m kg^(−1/3)) of a contact or buried burst; NaN otherwise.</summary>
    public double ScaledBurstDepth { get; init; } = double.NaN;
    /// <summary>Energy deposited in the surface by a stand-off burst (J; 0 otherwise).</summary>
    public double StandoffDepositedEnergyJ { get; init; }
    /// <summary>Reasons the numbers are outside the fitted ranges (empty when none). Never changes a number.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Weapon hits on a small body (asteroid, comet nucleus, moonlet), closed form and deterministic: a kinetic impactor, a
/// chemical or nuclear burst at a stand-off, at contact or buried, or a missile (both). It gives the crater, the mass thrown
/// out and how much of it escapes, the momentum given to the body (β, Δv, spin), and the body's integrity against the
/// catastrophic-disruption threshold Q*_D. Microseconds per call (a nuclear stand-off: a surface integral, well under a
/// millisecond). See docs/body-scenes.md.
/// </summary>
public static class AsteroidHit
{
    /// <summary>Resolves one hit. Throws <see cref="ArgumentException"/> for an empty hit or bad geometry.</summary>
    public static AsteroidHitResult Resolve(BodySpec body, BodyHitSpec hit, AsteroidHitOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(hit);
        var o = options ?? AsteroidHitOptions.Default;
        o.Validate();
        var scaling = body.EffectiveScaling;
        scaling.Validate();
        if (!hit.HasKinetic && !hit.HasExplosive)
            throw new ArgumentException("the hit has neither a kinetic part (mass and speed > 0) nor an explosive yield", nameof(hit));
        if (hit.HasKinetic && !(hit.ImpactorDensityKgM3 > 0))
            throw new ArgumentException("a kinetic impactor needs a density > 0 kg/m³", nameof(hit));
        if (hit.HasKinetic && hit.HasExplosive && hit.BurstHeightM > 0)
            throw new ArgumentException("a missile's warhead goes off at contact or below the surface (BurstDepthM ≥ 0); use a separate stand-off hit", nameof(hit));

        var warnings = new List<string>();
        double mBody = body.MassKg, rho = body.BulkDensityKgM3;
        var p = body.SurfacePoint(hit.SurfaceDirection);
        var n = body.NormalAt(p);
        double rLocal = p.Length;
        double gm = AsteroidHitOptions.GravitationalConstant * mBody;
        double g = gm / (rLocal * rLocal), vEsc = Math.Sqrt(2 * gm / rLocal);
        double rCap = o.CraterCapRadiusFraction * rLocal;
        double sinLaunch = Math.Sin(o.EjectaLaunchAngleDeg * Math.PI / 180);

        var momentum = BodyVector.Zero;
        var torque = BodyVector.Zero;
        double coupled = 0, ejecta = 0, escaping = 0, blowOff = 0, craterVolume3 = 0, contactEquivalentR = 0, deposited = 0;
        double beta = double.NaN, effBeta = double.NaN, aImp = 0, incidence = 0, lambda = double.NaN;
        bool limited = false, contained = false;
        CraterRegime regime = CraterRegime.None;
        double regimeR = 0;

        void AddCrater(in CraterOutcome c)
        {
            ejecta += c.EjectaMassKg;
            escaping += c.EscapedMassKg;
            craterVolume3 += c.RadiusM * c.RadiusM * c.RadiusM;
            limited |= c.LimitedByBody;
            if (c.RadiusM > regimeR) { regimeR = c.RadiusM; regime = c.Regime; }
        }

        // ---- kinetic part
        if (hit.HasKinetic)
        {
            double m = hit.ImpactorMassKg, v = hit.ImpactorSpeedMs, delta = hit.ImpactorDensityKgM3;
            var dir = (hit.TravelDirection ?? -n).Normalized();
            double cosI = -BodyVector.Dot(dir, n);
            if (!(cosI > 1e-6))
                throw new ArgumentException("the impactor's travel direction does not point into the surface at the hit point", nameof(hit));
            incidence = Math.Acos(Math.Min(1, cosI)) * 180 / Math.PI;
            double un = v * cosI;
            aImp = Math.Cbrt(3 * m / (4 * Math.PI * delta));
            if (v < o.MinCraterScalingSpeedMs)
                warnings.Add(FormattableString.Invariant($"impact speed {v:G4} m/s is below the crater-scaling floor {o.MinCraterScalingSpeedMs:G4} m/s"));
            var c = Crater(m, delta, un, rho, body.StrengthPa, g, vEsc, scaling, rCap, 1, sinLaunch, o);
            AddCrater(c);
            contactEquivalentR = Math.Max(contactEquivalentR, c.RadiusM);
            coupled += 0.5 * m * v * v;
            var pImp = dir * (m * v);
            var pEj = -n * c.EjectaMomentum;
            beta = 1 + c.EjectaMomentum / (m * un);
            momentum += pImp + pEj;
            torque += BodyVector.Cross(p, pImp + pEj);
            effBeta = BodyVector.Dot(pImp + pEj, dir) / (m * v);
        }

        // ---- explosive part
        if (hit.HasExplosive)
        {
            double e = hit.ExplosiveYieldJ;
            if (hit.BurstHeightM > 0)
            {
                double h = hit.BurstHeightM;
                var burst = p + n * h;
                if (hit.Explosive == ExplosiveKind.Nuclear)
                {
                    var s = Standoff(body, burst, e, o);
                    momentum += s.Momentum;
                    torque += s.Torque;
                    blowOff += s.BlowOffKg;
                    deposited = s.DepositedJ;
                    coupled += o.StandoffBulkCoupling * s.DepositedJ;
                }
                else
                {
                    // Detonation products: the share the body intercepts (the solid angle of a sphere of the local radius) pushes it.
                    double mc = hit.ChargeMassKg ?? e / o.TntJoulesPerKg;
                    double vp = Math.Sqrt(2 * o.ChemicalProductEfficiency * e / mc);
                    double sinA = rLocal / (rLocal + h), cosA = Math.Sqrt(1 - sinA * sinA);
                    double share = 0.5 * (1 - cosA);
                    var dp = -n * (share * mc * vp * 0.5 * (1 + cosA));
                    momentum += dp;
                    torque += BodyVector.Cross(p, dp);
                    deposited = share * o.ChemicalProductEfficiency * e;
                    coupled += o.StandoffBulkCoupling * deposited;
                }
            }
            else
            {
                double depth = -hit.BurstHeightM;
                double w = e / o.TntJoulesPerKg;
                lambda = depth / Math.Cbrt(w);
                double contact = hit.Explosive == ExplosiveKind.Nuclear ? o.NuclearContactCoupling : o.ChemicalContactCoupling;
                double f = contact + (1 - contact) * Math.Min(1, lambda / o.OptimumScaledDepth);
                double ec = f * e;
                double gFactor = o.DepthOfBurstCraterFactor(lambda);
                coupled += ec;
                double u = o.ExplosionEquivalentSpeedMs, meq = 2 * ec / (u * u);
                // The crater this burst would make at contact (sizes the damage zone of a contained burst).
                var c0 = Crater(2 * contact * e / (u * u), rho, u, rho, body.StrengthPa, g, vEsc, scaling, rCap, 1, sinLaunch, o);
                contactEquivalentR = Math.Max(contactEquivalentR, c0.RadiusM);
                if (gFactor > 0)
                {
                    var c = Crater(meq, rho, u, rho, body.StrengthPa, g, vEsc, scaling, rCap, gFactor, sinLaunch, o);
                    AddCrater(c);
                    var dp = -n * c.EjectaMomentum;
                    momentum += dp;
                    torque += BodyVector.Cross(p, dp);
                }
                else contained = true;
            }
        }

        // ---- integrity
        double qStarD = body.CatastrophicDisruptionJPerKg ?? o.Disruption.QStarD(body.EquivalentRadiusM, rho);
        double qStarS = body.CatastrophicDisruptionJPerKg ?? o.Disruption.StrengthTerm(body.EquivalentRadiusM);
        double q = coupled / mBody, ratio = q / qStarD;
        // Disruption-law loss: none below the erosion onset, phased in linearly to ½ at Q*_D, then Leinhardt & Stewart.
        double lawLoss = ratio >= o.SuperCatastrophicRatio
            ? 1 - 0.5 * (2 - o.SuperCatastrophicRatio) * Math.Pow(ratio / o.SuperCatastrophicRatio, o.SuperCatastrophicExponent)
            : ratio >= 1 ? 0.5 * ratio
            : ratio <= o.ErosionOnsetRatio ? 0
            : 0.5 * ratio * (ratio - o.ErosionOnsetRatio) / (1 - o.ErosionOnsetRatio);
        lawLoss = Math.Clamp(lawLoss, 0, 1);
        double craterR = Math.Cbrt(craterVolume3);
        AsteroidHitOutcome outcome =
            ratio >= o.SuperCatastrophicRatio ? AsteroidHitOutcome.SuperCatastrophic
            : ratio >= 1 ? AsteroidHitOutcome.Disrupted
            : body.Structure == BodyStructure.Monolith && q >= qStarS ? AsteroidHitOutcome.Shattered
            : lawLoss * mBody > escaping + blowOff ? AsteroidHitOutcome.Eroded
            : craterR > 0 ? AsteroidHitOutcome.Cratered
            : AsteroidHitOutcome.Intact;
        double damaged;
        if (outcome >= AsteroidHitOutcome.Shattered) damaged = 1;
        else
        {
            double rd = o.DamageZoneRadiusFactor * (contained ? contactEquivalentR : craterR);
            // A hemisphere under the crater (a whole sphere round a contained burst).
            double vd = (contained ? 4.0 / 3.0 : 2.0 / 3.0) * Math.PI * rd * rd * rd;
            // At least twice the share the disruption law takes (so fully damaged at Q*_D).
            damaged = Math.Max(Math.Min(1, vd / body.VolumeM3), Math.Min(1, 2 * lawLoss));
        }

        double escapedTotal = Math.Min(mBody, escaping + blowOff);
        double lost = Math.Min(mBody, Math.Max(escapedTotal, lawLoss * mBody));
        double lr = Math.Clamp(1 - lost / mBody, 0, 1);
        // Δv of the centre of mass of everything that did not leave as fast ejecta or blow-off (a disrupted body's fragments
        // share it on average), and the spin change of the body that stays (moments scaled by that mass).
        double bound = mBody - escapedTotal;
        var dv = bound > 0 ? momentum * (1 / bound) : BodyVector.Zero;
        var moments = body.PrincipalMoments;
        var spin = bound > 0 ? new BodyVector(torque.X / moments.X, torque.Y / moments.Y, torque.Z / moments.Z) * (mBody / bound) : BodyVector.Zero;

        if (limited) warnings.Add("the scaled crater is larger than the body at the hit point and was capped; the hit is a global event (use the disruption ratio)");
        if (outcome >= AsteroidHitOutcome.Disrupted) warnings.Add("the body is disrupted: Δv is that of the fragments' centre of mass, the crater numbers do not apply");

        return new AsteroidHitResult
        {
            BodyMassKg = mBody, EscapeSpeedMs = vEsc, SurfaceGravityMs2 = g, HitPointM = p, SurfaceNormal = n,
            CoupledEnergyJ = coupled, SpecificEnergyJPerKg = q, QStarDJPerKg = qStarD, QStarShatterJPerKg = qStarS, DisruptionRatio = ratio,
            Outcome = outcome, LargestRemnantFraction = lr, DamagedVolumeFraction = damaged,
            CraterRadiusM = craterR, CraterDepthM = 2 * craterR * o.CraterDepthToDiameter, CraterRegime = regime, CraterLimitedByBody = limited,
            EjectaMassKg = ejecta, EscapingEjectaMassKg = escaping, BlowOffMassKg = blowOff, ReaccretedMassKg = Math.Max(0, ejecta - escaping),
            MassLostKg = lost, Beta = beta, EffectiveBeta = effBeta, MomentumKgMs = momentum, DeltaVMs = dv, SpinChangeRadS = spin,
            ImpactorRadiusM = aImp, IncidenceDeg = incidence, ScaledBurstDepth = lambda, StandoffDepositedEnergyJ = deposited,
            Warnings = warnings,
        };
    }

    /// <summary>Crater and ejecta of one point-source impact (an impactor, or an explosion's equivalent impactor).</summary>
    internal readonly record struct CraterOutcome(double RadiusM, CraterRegime Regime, bool LimitedByBody, double EjectaMassKg,
        double EscapedMassKg, double EjectaMomentum, double GravityRadiusM, double StrengthRadiusM);

    /// <summary>
    /// Housen &amp; Holsapple (2011) point-source crater and ejecta: crater radius the smaller of the gravity and strength
    /// regime values (× <paramref name="radiusFactor"/>, capped at <paramref name="rCap"/>); ejecta from n1·a to n2·R with
    /// speed v(x) = C1 U [(x/a)(ρ/δ)^ν]^(−1/μ) (1 − x/(n2 R))^p and mass M(&lt;x) = (3k m / 4π)(ρ/δ)[(x/a)³ − n1³]. The escaping
    /// part is what leaves faster than <paramref name="vEsc"/>; its momentum along the normal is integrated.
    /// </summary>
    internal static CraterOutcome Crater(double m, double delta, double u, double rho, double y, double g, double vEsc,
        EjectaScaling s, double rCap, double radiusFactor, double sinLaunch, AsteroidHitOptions o)
    {
        if (!(m > 0) || !(u > 0)) return default;
        double mu = s.Mu, nu = s.Nu;
        double a = Math.Cbrt(3 * m / (4 * Math.PI * delta));
        double ratio = rho / delta, scale = Math.Cbrt(m / rho);
        double rg = g > 0 ? s.H1 * scale * Math.Pow(ratio, (2 + mu - 6 * nu) / (3 * (2 + mu))) * Math.Pow(g * a / (u * u), -mu / (2 + mu)) : double.PositiveInfinity;
        double rs = y > 0 ? s.H2 * scale * Math.Pow(ratio, (1 - 3 * nu) / 3) * Math.Pow(y / (rho * u * u), -mu / 2) : double.PositiveInfinity;
        var regime = rs <= rg ? CraterRegime.Strength : CraterRegime.Gravity;
        double r = Math.Min(rg, rs) * radiusFactor;
        bool limited = r > rCap;
        if (limited) r = rCap;
        double x0 = s.N1 * a, x1 = s.N2For(regime == CraterRegime.Strength) * r;
        if (!(x1 > x0)) return new CraterOutcome(r, regime, limited, 0, 0, 0, rg, rs);
        double coef = 3 * s.K * m / (4 * Math.PI) * ratio;
        double n13 = s.N1 * s.N1 * s.N1;
        double MassInside(double x) { double q = x / a; return coef * (q * q * q - n13); }
        double rnu = Math.Pow(ratio, nu);
        double Speed(double x) => s.C1 * u * Math.Pow(x / a * rnu, -1 / mu) * Math.Pow(Math.Max(0, 1 - x / x1), s.P);
        double total = MassInside(x1);
        double escaped = 0, mom = 0;
        if (Speed(x0) > vEsc)
        {
            double lo = x0, hi = x1;
            for (int i = 0; i < 80; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (Speed(mid) > vEsc) lo = mid; else hi = mid;
            }
            double xe = lo;
            escaped = MassInside(xe);
            // Momentum of the escaping ejecta: ∫ v∞ sin(launch) dM, dM = 3 coef (x/a)³ d ln x (Simpson in ln x).
            int nPts = o.EjectaIntegrationPoints + (o.EjectaIntegrationPoints & 1);
            double l0 = Math.Log(x0), l1 = Math.Log(xe), hStep = (l1 - l0) / nPts, sum = 0;
            double v2 = vEsc * vEsc;
            for (int i = 0; i <= nPts; i++)
            {
                double x = Math.Exp(l0 + i * hStep), q = x / a, v = Speed(x);
                double vInf = o.UseSpeedAtInfinity ? Math.Sqrt(Math.Max(0, v * v - v2)) : v;
                double f = 3 * coef * q * q * q * vInf;
                sum += (i == 0 || i == nPts ? 1 : (i & 1) == 1 ? 4 : 2) * f;
            }
            mom = sum * hStep / 3 * sinLaunch;
        }
        return new CraterOutcome(r, regime, limited, total, escaped, mom, rg, rs);
    }

    private readonly record struct StandoffOutcome(BodyVector Momentum, BodyVector Torque, double BlowOffKg, double DepositedJ);

    /// <summary>
    /// Nuclear stand-off: the X-rays and neutrons that reach each visible surface cell (fluence E / 4πd² × cos i) heat a
    /// layer that blows off; the impulse per area is √(2 η m_b e) into the surface. Midpoint quadrature over the ellipsoid.
    /// </summary>
    private static StandoffOutcome Standoff(BodySpec body, BodyVector burst, double e, AsteroidHitOptions o)
    {
        double a = body.SemiAxisXM, b = body.SemiAxisYM, c = body.SemiAxisZM;
        int nt = o.StandoffPolarCells, np = o.StandoffAzimuthCells;
        double dt = Math.PI / nt, dp = 2 * Math.PI / np;
        var mom = BodyVector.Zero; var tor = BodyVector.Zero;
        double blow = 0, dep = 0;
        double fx = o.XRayFraction, fn = o.NeutronFraction, sx = o.XRayDepositionKgM2, sn = o.NeutronDepositionKgM2, ev = o.BlowOffEnergyJPerKg, eta = o.BlowOffEfficiency;
        for (int i = 0; i < nt; i++)
        {
            double th = (i + 0.5) * dt, st = Math.Sin(th), ct = Math.Cos(th);
            for (int j = 0; j < np; j++)
            {
                double ph = (j + 0.5) * dp, sp = Math.Sin(ph), cp = Math.Cos(ph);
                var x = new BodyVector(a * st * cp, b * st * sp, c * ct);
                // ∂X/∂θ × ∂X/∂φ: outward normal × area per unit θ, φ.
                var nA = new BodyVector(b * c * st * st * cp, a * c * st * st * sp, a * b * st * ct);
                double area = nA.Length * dt * dp;
                if (!(area > 0)) continue;
                var nrm = nA * (1 / nA.Length);
                var sv = burst - x;
                double d2 = BodyVector.Dot(sv, sv), cosI = BodyVector.Dot(nrm, sv) / Math.Sqrt(d2);
                if (!(cosI > 0)) continue;
                double fluence = e / (4 * Math.PI * d2) * cosI;
                double ex = fx * fluence, en = fn * fluence;
                double mx = Math.Min(sx, ex / ev), mn = Math.Min(sn, en / ev);
                double imp = Math.Sqrt(2 * eta * mx * ex) + Math.Sqrt(2 * eta * mn * en);
                var dpv = nrm * (-imp * area);
                mom += dpv;
                tor += BodyVector.Cross(x, dpv);
                blow += (mx + mn) * area;
                dep += (ex + en) * area;
            }
        }
        return new StandoffOutcome(mom, tor, blow, dep);
    }
}
