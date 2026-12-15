namespace DamageSim3D.Core.Ballistics;

/// <summary>
/// NASA (Christiansen) ballistic limit equations for an all-aluminium Whipple shield: bumper, empty gap, rear wall.
/// Sources: E. L. Christiansen, "Design and performance equations for advanced meteoroid and debris shields",
/// Int. J. Impact Eng. 14 (1993); NASA TP-2003-210788, "Meteoroid/Debris Shielding" (Christiansen 2003), which collects them
/// for the MMOD handbook. Returns the critical projectile diameter d_c: spheres at least this large perforate (or detach
/// spall from) the rear wall.
/// <para>
/// This class is a YARDSTICK for the tests (and for anyone calibrating). The solver does not call it: it models the
/// debris cloud itself (<see cref="HypervelocityModel"/>).
/// </para>
/// Units inside the equations (as published): lengths cm, densities g/cm³, speed km/s, rear-wall yield σ in ksi
/// (1 ksi = 6.895 MPa; 6061-T6 ≈ 40 ksi, 2219-T87 ≈ 57 ksi), θ = impact angle from the plate normal.
/// </summary>
public static class WhippleBle
{
    /// <summary>Normal-velocity boundary between the ballistic and shatter regimes (km/s).</summary>
    public const double BallisticLimitKmS = 3.0;
    /// <summary>Normal-velocity boundary between the shatter and melt/vaporisation regimes (km/s).</summary>
    public const double HypervelocityKmS = 7.0;

    /// <summary>Which equation applies at normal velocity V·cosθ.</summary>
    public static DebrisRegime Regime(double vKmS, double angleDeg = 0)
    {
        double vn = vKmS * Math.Cos(angleDeg * Math.PI / 180.0);
        return vn <= BallisticLimitKmS ? DebrisRegime.Ballistic : vn >= HypervelocityKmS ? DebrisRegime.Melt : DebrisRegime.Shatter;
    }

    /// <summary>
    /// Critical diameter d_c (cm).
    /// <list type="bullet">
    /// <item>Ballistic, V_n ≤ 3: d_c = [ (t_w·(σ/40)^½ + t_b) / (0.6·(cosθ)^(5/3)·ρ_p^½·V^(2/3)) ]^(18/19)</item>
    /// <item>Hypervelocity, V_n ≥ 7: d_c = 3.918·t_w^(2/3)·ρ_p^(-1/3)·ρ_b^(-1/9)·(V·cosθ)^(-2/3)·S^(1/3)·(σ/70)^(1/3)</item>
    /// <item>Shatter, 3 &lt; V_n &lt; 7: linear interpolation in V_n between the two (the published form:
    /// [(t_w(σ/40)^½ + t_b)/(1.248·ρ_p^½·cosθ)]^(18/19)·(1.75 − V_n/4) + 1.071·t_w^(2/3)·ρ_p^(-1/3)·ρ_b^(-1/9)·S^(1/3)·(σ/70)^(1/3)·(V_n/4 − 0.75)).</item>
    /// </list>
    /// </summary>
    /// <param name="vKmS">Impact speed V (km/s).</param>
    /// <param name="angleDeg">Impact angle θ from the normal.</param>
    /// <param name="bumperCm">Bumper thickness t_b (cm).</param>
    /// <param name="rearWallCm">Rear wall thickness t_w (cm).</param>
    /// <param name="spacingCm">Bumper-to-rear-wall spacing S (cm).</param>
    /// <param name="rearWallYieldKsi">Rear wall yield stress σ (ksi).</param>
    /// <param name="projectileDensity">ρ_p (g/cm³).</param>
    /// <param name="bumperDensity">ρ_b (g/cm³).</param>
    public static double CriticalDiameterCm(double vKmS, double angleDeg, double bumperCm, double rearWallCm, double spacingCm,
        double rearWallYieldKsi = 40.0, double projectileDensity = 2.7, double bumperDensity = 2.7)
    {
        double cos = Math.Cos(angleDeg * Math.PI / 180.0);
        double vn = vKmS * cos;
        double tw = rearWallCm, tb = bumperCm, s = spacingCm, sig = rearWallYieldKsi, rp = projectileDensity, rb = bumperDensity;
        double hvCoeff = Math.Pow(tw, 2.0 / 3.0) * Math.Pow(rp, -1.0 / 3.0) * Math.Pow(rb, -1.0 / 9.0) * Math.Pow(s, 1.0 / 3.0) *
                         Math.Pow(sig / 70.0, 1.0 / 3.0);
        if (vn >= HypervelocityKmS)
            return 3.918 * hvCoeff * Math.Pow(vn, -2.0 / 3.0);
        double num = tw * Math.Sqrt(sig / 40.0) + tb;
        if (vn <= BallisticLimitKmS)
            return Math.Pow(num / (0.6 * Math.Pow(cos, 5.0 / 3.0) * Math.Sqrt(rp) * Math.Pow(vKmS, 2.0 / 3.0)), 18.0 / 19.0);
        double ballisticEnd = Math.Pow(num / (1.248 * Math.Sqrt(rp) * cos), 18.0 / 19.0);
        double hvStart = 1.071 * hvCoeff;
        return ballisticEnd * (1.75 - vn / 4.0) + hvStart * (vn / 4.0 - 0.75);
    }

    /// <summary>Same as <see cref="CriticalDiameterCm"/> in mm / MPa / kg·m⁻³ / m·s⁻¹ / m.</summary>
    public static double CriticalDiameterMm(double speedMs, double angleDeg, double bumperMm, double rearWallMm, double spacingM,
        double rearWallYieldMPa = 276.0, double projectileDensityKgM3 = 2700.0, double bumperDensityKgM3 = 2700.0) =>
        10.0 * CriticalDiameterCm(speedMs / 1000.0, angleDeg, bumperMm / 10.0, rearWallMm / 10.0, spacingM * 100.0,
            rearWallYieldMPa / 6.894757, projectileDensityKgM3 / 1000.0, bumperDensityKgM3 / 1000.0);

    /// <summary>
    /// Bumper thickness (cm) the hypervelocity equation assumes is present to shatter the projectile:
    /// t_b ≥ c_b·d·ρ_p/ρ_b with c_b = 0.25 for S/d &lt; 30 and 0.20 for S/d ≥ 30.
    /// </summary>
    public static double MinimumBumperCm(double projectileDiameterCm, double spacingCm, double projectileDensity = 2.7, double bumperDensity = 2.7)
    {
        double cb = spacingCm / projectileDiameterCm < 30.0 ? 0.25 : 0.20;
        return cb * projectileDiameterCm * projectileDensity / bumperDensity;
    }
}
