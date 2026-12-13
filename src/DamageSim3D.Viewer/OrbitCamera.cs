using System.Numerics;

namespace DamageSim3D.Viewer;

/// <summary>Orbit camera around a target point; Z is up.</summary>
public sealed class OrbitCamera
{
    public Vector3 Target;
    public float Yaw = MathF.PI * 0.75f;   // radians around Z
    public float Pitch = 0.45f;            // radians above the XY plane
    public float Distance = 70f;
    public float FovDeg = 45f;

    private Matrix4x4 _viewProj;
    private Vector2 _vpMin, _vpSize;

    public Vector3 Eye => Target + Distance * new Vector3(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));
    public Vector3 Forward => Vector3.Normalize(Target - Eye);
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitZ));
    public Vector3 Up => Vector3.Cross(Right, Forward);

    public void SetView(float yawDeg, float pitchDeg)
    {
        Yaw = yawDeg * MathF.PI / 180f;
        Pitch = pitchDeg * MathF.PI / 180f;
    }

    public void Orbit(float dx, float dy)
    {
        Yaw -= dx * 0.008f;
        Pitch = Math.Clamp(Pitch + dy * 0.008f, -1.5f, 1.5f);
    }

    public void Pan(float dx, float dy)
    {
        float k = Distance * 0.0015f;
        Target += (-Right * dx + Up * dy) * k;
    }

    public void Zoom(float wheel) => Distance = Math.Clamp(Distance * MathF.Pow(0.88f, wheel), 2f, 600f);

    public void Update(Vector2 viewportMin, Vector2 viewportSize)
    {
        _vpMin = viewportMin;
        _vpSize = new Vector2(MathF.Max(viewportSize.X, 1), MathF.Max(viewportSize.Y, 1));
        var view = Matrix4x4.CreateLookAt(Eye, Target, MathF.Abs(MathF.Sin(Pitch)) > 0.999f ? Vector3.UnitX : Vector3.UnitZ);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(FovDeg * MathF.PI / 180f, _vpSize.X / _vpSize.Y, 0.1f, 2000f);
        _viewProj = view * proj;
    }

    /// <summary>World → screen. Returns false when the point is behind the camera. Depth grows with distance.</summary>
    public bool Project(Vector3 p, out Vector2 screen, out float depth)
    {
        var c = Vector4.Transform(new Vector4(p, 1f), _viewProj);
        depth = c.W;
        if (c.W < 0.1f) { screen = default; return false; }
        float x = c.X / c.W, y = c.Y / c.W;
        screen = new Vector2(_vpMin.X + (x * 0.5f + 0.5f) * _vpSize.X, _vpMin.Y + (1f - (y * 0.5f + 0.5f)) * _vpSize.Y);
        return true;
    }
}
