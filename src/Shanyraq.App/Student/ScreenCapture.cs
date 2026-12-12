using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Shanyraq.Student.Native;

namespace Shanyraq.Student;

/// <summary>
/// Primary-monitor capture + JPEG encode. Uses DXGI Desktop Duplication when available
/// (falls back to GDI BitBlt), keeps all bitmaps between calls, and returns the previous JPEG
/// unchanged when the desktop did not change and the same size/quality is requested.
/// </summary>
internal sealed class ScreenCapture : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ImageCodecInfo _jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    private readonly MemoryStream _out = new(1 << 20);
    private Bitmap? _full, _scaled;
    private Duplicator? _dda;
    private DateTime _ddaRetryAt = DateTime.MinValue;
    private (bool Small, int W, int Q) _lastKey;
    private byte[]? _lastJpeg;

    public string Backend => _dda is null ? "GDI" : "DXGI";

    public async Task<byte[]> CaptureAsync(bool small, int width, int quality)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return Capture(small, width, quality); }
        catch { return []; }
        finally { _gate.Release(); }
    }

    private byte[] Capture(bool small, int width, int quality)
    {
        int sw = GetSystemMetrics(SM_CXSCREEN), sh = GetSystemMetrics(SM_CYSCREEN);
        if (_full is null || _full.Width != sw || _full.Height != sh)
        {
            _full?.Dispose();
            _full = new Bitmap(sw, sh, PixelFormat.Format32bppRgb);
            _lastJpeg = null;
            _dda?.Dispose();
            _dda = null;
        }

        var changed = Grab(_full);
        var key = (small, width, quality);
        if (!changed && _lastJpeg is not null && key == _lastKey) return _lastJpeg;

        // target size and quality
        int tw = sw, th = sh, q;
        if (small)
        {
            var s = Math.Min(1.0, Math.Min(640.0 / sw, 360.0 / sh));
            (tw, th, q) = (Math.Max(1, (int)Math.Round(sw * s)), Math.Max(1, (int)Math.Round(sh * s)), 60);
        }
        else
        {
            q = Math.Clamp(quality, 30, 95);
            if (width > 0 && width < sw)
            {
                tw = Math.Max(width, 320);
                th = Math.Max(1, (int)Math.Round(sh * (double)tw / sw));
            }
        }

        var src = _full;
        if (tw != sw || th != sh)
        {
            if (_scaled is null || _scaled.Width != tw || _scaled.Height != th)
            {
                _scaled?.Dispose();
                _scaled = new Bitmap(tw, th, PixelFormat.Format32bppRgb);
            }
            using var g = Graphics.FromImage(_scaled);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark edge
            g.DrawImage(_full, new Rectangle(0, 0, tw, th), 0, 0, sw, sh, GraphicsUnit.Pixel, attrs);
            src = _scaled;
        }

        _out.SetLength(0);
        using (var p = new EncoderParameters(1))
        {
            p.Param[0] = new EncoderParameter(Encoder.Quality, (long)q);
            src.Save(_out, _jpeg, p);
        }
        _lastKey = key;
        return _lastJpeg = _out.ToArray();
    }

    /// <summary>Fills the bitmap; returns false only when DDA reports that nothing changed.</summary>
    private bool Grab(Bitmap target)
    {
        if (_dda is null && DateTime.UtcNow >= _ddaRetryAt)
        {
            try { _dda = new Duplicator(target.Width, target.Height); }
            catch { _ddaRetryAt = DateTime.UtcNow.AddSeconds(10); }
        }
        if (_dda is not null)
        {
            try
            {
                var r = _dda.Grab(target);
                if (r is not null) return r.Value;
            }
            catch
            {
                _dda.Dispose();
                _dda = null;
                _ddaRetryAt = DateTime.UtcNow.AddSeconds(2);
            }
        }
        using var g = Graphics.FromImage(target);
        g.CopyFromScreen(0, 0, 0, 0, target.Size, CopyPixelOperation.SourceCopy);
        return true;
    }

    public void Dispose()
    {
        _dda?.Dispose();
        _full?.Dispose();
        _scaled?.Dispose();
        _out.Dispose();
    }

    /// <summary>DXGI Desktop Duplication of the output at desktop (0,0).</summary>
    private sealed class Duplicator : IDisposable
    {
        private readonly ID3D11Device _dev;
        private readonly ID3D11DeviceContext _ctx;
        private readonly IDXGIOutputDuplication _dup;
        private readonly ID3D11Texture2D _staging;
        private bool _hasFrame;

        public Duplicator(int width, int height)
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            IDXGIAdapter1? adapter = null;
            IDXGIOutput? output = null;
            for (uint a = 0; output is null && factory.EnumAdapters1(a, out var ad).Success; a++)
            {
                for (uint o = 0; ad.EnumOutputs(o, out var op).Success; o++)
                {
                    var r = op.Description.DesktopCoordinates;
                    if (r.Left == 0 && r.Top == 0) { output = op; adapter = ad; break; }
                    op.Dispose();
                }
                if (output is null) ad.Dispose();
            }
            if (output is null || adapter is null) throw new InvalidOperationException("no primary output");
            using (adapter)
            using (output)
            {
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0], out _dev!, out _ctx!).CheckError();
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                _dup = output1.DuplicateOutput(_dev);
            }
            var d = _dup.Description;
            if (d.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified) || d.ModeDescription.Width != width || d.ModeDescription.Height != height)
            {
                Dispose();
                throw new NotSupportedException("rotated or size mismatch");
            }
            _staging = _dev.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read, BindFlags = BindFlags.None,
            });
        }

        /// <summary>true = new frame copied, false = unchanged, null = no frame yet (use GDI).</summary>
        public unsafe bool? Grab(Bitmap target)
        {
            var res = _dup.AcquireNextFrame(_hasFrame ? 0u : 500u, out _, out var resource);
            if (res == Vortice.DXGI.ResultCode.WaitTimeout) return _hasFrame ? false : null;
            res.CheckError();
            try
            {
                using var tex = resource!.QueryInterface<ID3D11Texture2D>();
                _ctx.CopyResource(_staging, tex);
            }
            finally
            {
                resource?.Dispose();
                _dup.ReleaseFrame();
            }
            var map = _ctx.Map(_staging, 0, MapMode.Read);
            try
            {
                var bd = target.LockBits(new Rectangle(0, 0, target.Width, target.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    var rowBytes = target.Width * 4;
                    for (var y = 0; y < target.Height; y++)
                        Buffer.MemoryCopy((byte*)map.DataPointer + (long)y * map.RowPitch, (byte*)bd.Scan0 + (long)y * bd.Stride, bd.Stride, rowBytes);
                }
                finally { target.UnlockBits(bd); }
            }
            finally { _ctx.Unmap(_staging, 0); }
            _hasFrame = true;
            return true;
        }

        public void Dispose()
        {
            _staging?.Dispose();
            _dup?.Dispose();
            _ctx?.Dispose();
            _dev?.Dispose();
        }
    }
}
