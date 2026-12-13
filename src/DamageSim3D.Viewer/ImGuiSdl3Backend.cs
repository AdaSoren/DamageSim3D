using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using SDL3;

namespace DamageSim3D.Viewer;

/// <summary>
/// Minimal ImGui platform + renderer backend on SDL3's 2D renderer (SDL_RenderGeometry), in the spirit of
/// imgui_impl_sdl3 + imgui_impl_sdlrenderer3 and Pulsar4X's ImGuiSDL3Renderer, for ImGui.NET 1.91.x.
/// </summary>
public sealed unsafe class ImGuiSdl3Backend : IDisposable
{
    private readonly nint _window;
    private readonly nint _renderer;
    private nint _fontTexture;
    private SDL.Vertex[] _verts = new SDL.Vertex[4096];
    private int[] _indices = new int[8192];
    private readonly ulong _freq = SDL.GetPerformanceFrequency();
    private ulong _lastCounter;

    public ImGuiSdl3Backend(nint window, nint renderer)
    {
        _window = window;
        _renderer = renderer;
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        CreateFontTexture();
        _lastCounter = SDL.GetPerformanceCounter();
    }

    private void CreateFontTexture()
    {
        var io = ImGui.GetIO();
        io.Fonts.GetTexDataAsRGBA32(out nint pixels, out int w, out int h, out int bpp);
        _fontTexture = SDL.CreateTexture(_renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Static, w, h);
        SDL.UpdateTexture(_fontTexture, IntPtr.Zero, pixels, w * bpp);
        SDL.SetTextureBlendMode(_fontTexture, SDL.BlendMode.Blend);
        SDL.SetTextureScaleMode(_fontTexture, SDL.ScaleMode.Linear);
        io.Fonts.SetTexID(_fontTexture);
        io.Fonts.ClearTexData();
    }

    public void NewFrame()
    {
        var io = ImGui.GetIO();
        SDL.GetWindowSize(_window, out int w, out int h);
        SDL.GetWindowSizeInPixels(_window, out int pw, out int ph);
        io.DisplaySize = new Vector2(w, h);
        if (w > 0 && h > 0) io.DisplayFramebufferScale = new Vector2((float)pw / w, (float)ph / h);
        ulong now = SDL.GetPerformanceCounter();
        io.DeltaTime = MathF.Max((float)((now - _lastCounter) / (double)_freq), 1e-4f);
        _lastCounter = now;
    }

    public void ProcessEvent(in SDL.Event e)
    {
        var io = ImGui.GetIO();
        switch ((SDL.EventType)e.Type)
        {
            case SDL.EventType.MouseMotion:
                io.AddMousePosEvent(e.Motion.X, e.Motion.Y);
                break;
            case SDL.EventType.MouseWheel:
                io.AddMouseWheelEvent(-e.Wheel.X, e.Wheel.Y);
                break;
            case SDL.EventType.MouseButtonDown:
            case SDL.EventType.MouseButtonUp:
            {
                int b = e.Button.Button switch { 1 => 0, 3 => 1, 2 => 2, _ => -1 };
                if (b >= 0) io.AddMouseButtonEvent(b, (SDL.EventType)e.Type == SDL.EventType.MouseButtonDown);
                break;
            }
            case SDL.EventType.TextInput:
                ImGuiNative.ImGuiIO_AddInputCharactersUTF8(io.NativePtr, (byte*)e.Text.Text);
                break;
            case SDL.EventType.KeyDown:
            case SDL.EventType.KeyUp:
            {
                bool down = (SDL.EventType)e.Type == SDL.EventType.KeyDown;
                var mod = e.Key.Mod;
                io.AddKeyEvent(ImGuiKey.ModCtrl, (mod & SDL.Keymod.Ctrl) != 0);
                io.AddKeyEvent(ImGuiKey.ModShift, (mod & SDL.Keymod.Shift) != 0);
                io.AddKeyEvent(ImGuiKey.ModAlt, (mod & SDL.Keymod.Alt) != 0);
                var key = MapKey(e.Key.Key);
                if (key != ImGuiKey.None) io.AddKeyEvent(key, down);
                break;
            }
            case SDL.EventType.WindowFocusGained:
                io.AddFocusEvent(true);
                break;
            case SDL.EventType.WindowFocusLost:
                io.AddFocusEvent(false);
                break;
        }
    }

    private static ImGuiKey MapKey(SDL.Keycode k) => k switch
    {
        SDL.Keycode.Tab => ImGuiKey.Tab,
        SDL.Keycode.Left => ImGuiKey.LeftArrow,
        SDL.Keycode.Right => ImGuiKey.RightArrow,
        SDL.Keycode.Up => ImGuiKey.UpArrow,
        SDL.Keycode.Down => ImGuiKey.DownArrow,
        SDL.Keycode.Home => ImGuiKey.Home,
        SDL.Keycode.End => ImGuiKey.End,
        SDL.Keycode.Delete => ImGuiKey.Delete,
        SDL.Keycode.Backspace => ImGuiKey.Backspace,
        SDL.Keycode.Return => ImGuiKey.Enter,
        SDL.Keycode.Escape => ImGuiKey.Escape,
        SDL.Keycode.Space => ImGuiKey.Space,
        SDL.Keycode.A => ImGuiKey.A,
        SDL.Keycode.C => ImGuiKey.C,
        SDL.Keycode.V => ImGuiKey.V,
        SDL.Keycode.X => ImGuiKey.X,
        SDL.Keycode.Y => ImGuiKey.Y,
        SDL.Keycode.Z => ImGuiKey.Z,
        _ => ImGuiKey.None,
    };

    public void Render(ImDrawDataPtr drawData)
    {
        if (drawData.CmdListsCount == 0) return;
        var scale = drawData.FramebufferScale;
        SDL.SetRenderScale(_renderer, scale.X, scale.Y);
        SDL.SetRenderDrawBlendMode(_renderer, SDL.BlendMode.Blend);
        var clipOff = drawData.DisplayPos;
        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            var list = drawData.CmdLists[n];
            var vtx = (ImDrawVert*)list.VtxBuffer.Data;
            var idx = (ushort*)list.IdxBuffer.Data;
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                if (cmd.UserCallback != IntPtr.Zero || cmd.ElemCount == 0) continue;
                var cr = cmd.ClipRect;
                var rect = new SDL.Rect
                {
                    X = (int)(cr.X - clipOff.X), Y = (int)(cr.Y - clipOff.Y),
                    W = (int)(cr.Z - cr.X), H = (int)(cr.W - cr.Y),
                };
                if (rect.W <= 0 || rect.H <= 0) continue;
                SDL.SetRenderClipRect(_renderer, rect);

                int elem = (int)cmd.ElemCount;
                ushort* ip = idx + cmd.IdxOffset;
                ImDrawVert* vp = vtx + cmd.VtxOffset;
                int minV = int.MaxValue, maxV = 0;
                for (int i = 0; i < elem; i++) { int v = ip[i]; if (v < minV) minV = v; if (v > maxV) maxV = v; }
                int nv = maxV - minV + 1;
                if (_verts.Length < nv) _verts = new SDL.Vertex[Math.Max(nv, _verts.Length * 2)];
                if (_indices.Length < elem) _indices = new int[Math.Max(elem, _indices.Length * 2)];
                const float inv = 1f / 255f;
                for (int i = 0; i < nv; i++)
                {
                    var s = vp + minV + i;
                    uint col = s->col;
                    _verts[i] = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = s->pos.X - clipOff.X, Y = s->pos.Y - clipOff.Y },
                        Color = new SDL.FColor { R = (col & 0xFF) * inv, G = ((col >> 8) & 0xFF) * inv, B = ((col >> 16) & 0xFF) * inv, A = (col >> 24) * inv },
                        TexCoord = new SDL.FPoint { X = s->uv.X, Y = s->uv.Y },
                    };
                }
                for (int i = 0; i < elem; i++) _indices[i] = ip[i] - minV;
                SDL.RenderGeometry(_renderer, cmd.TextureId, _verts, nv, _indices, elem);
            }
        }
        SDL.SetRenderClipRect(_renderer, IntPtr.Zero);
        SDL.SetRenderScale(_renderer, 1f, 1f);
    }

    public void Dispose()
    {
        if (_fontTexture != 0) SDL.DestroyTexture(_fontTexture);
        _fontTexture = 0;
    }
}
