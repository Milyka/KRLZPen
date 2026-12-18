using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Core.Interop;

/// <summary>
/// High-performance GDI desktop pixel capture for the Live Cursor Zoom magnifier,
/// Blur/Redact boxes, and Quick Region Screenshots.
/// Uses SRCCOPY (never CAPTUREBLT) combined with WDA_EXCLUDEFROMCAPTURE when needed
/// to eliminate Hall-of-Mirrors recursion with zero flicker.
/// </summary>
public sealed class ScreenCaptureService : IDisposable
{
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int _bufferWidth;
    private int _bufferHeight;
    private SKBitmap? _skBitmap;
    private bool _disposed;

    public SKBitmap? CaptureAroundCursor(float lensRadiusLogical, float zoomFactor, float dpiScale)
    {
        if (_disposed)
            return null;

        if (!NativeMethods.GetCursorPos(out var cursorPhys))
            return null;

        float safeScale = float.IsFinite(dpiScale) && dpiScale > 0.2f ? dpiScale : 1f;
        float safeZoom = Math.Clamp(zoomFactor, 1.5f, 6f);
        float lensDiameterPhys = lensRadiusLogical * 2f * safeScale;
        int captureSize = Math.Clamp((int)MathF.Round(lensDiameterPhys / safeZoom), 32, 480);

        EnsureBuffers(captureSize, captureSize);
        if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero || _skBitmap is null || _skBitmap.Handle == IntPtr.Zero)
            return null;

        int srcX = cursorPhys.X - captureSize / 2;
        int srcY = cursorPhys.Y - captureSize / 2;

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return null;

        try
        {
            // Clear DIB buffer first so out-of-desktop monitor edges never smear stale pixels from prior frames
            unsafe
            {
                new Span<byte>(_dibBits.ToPointer(), captureSize * captureSize * 4).Clear();
            }

            bool ok = NativeMethods.BitBlt(
                _memDc,
                0,
                0,
                captureSize,
                captureSize,
                screenDc,
                srcX,
                srcY,
                NativeMethods.SRCCOPY);

            if (!ok)
                return null;

            CopyDibToSkBitmap(_dibBits, _skBitmap, captureSize, captureSize);
            return _skBitmap;
        }
        finally
        {
            _ = NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Captures a standalone desktop region in physical screen pixels into a newly owned SKBitmap.
    /// Caller owns and must dispose the returned SKBitmap.
    /// </summary>
    public static SKBitmap? CaptureDesktopRegion(int physX, int physY, int physWidth, int physHeight)
    {
        if (physWidth <= 1 || physHeight <= 1)
            return null;

        physWidth = Math.Clamp(physWidth, 2, 16384);
        physHeight = Math.Clamp(physHeight, 2, 8640);

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return null;

        IntPtr memDc = IntPtr.Zero;
        IntPtr dibBmp = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;

        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                return null;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = physWidth,
                    biHeight = -physHeight,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            dibBmp = NativeMethods.CreateDIBSection(memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (dibBmp == IntPtr.Zero || bits == IntPtr.Zero)
                return null;

            unsafe
            {
                long totalBytes = (long)physWidth * physHeight * 4;
                if (totalBytes <= int.MaxValue)
                    new Span<byte>(bits.ToPointer(), (int)totalBytes).Clear();
            }

            oldBmp = NativeMethods.SelectObject(memDc, dibBmp);
            bool ok = NativeMethods.BitBlt(memDc, 0, 0, physWidth, physHeight, screenDc, physX, physY, NativeMethods.SRCCOPY);
            if (!ok)
                return null;

            var result = new SKBitmap(new SKImageInfo(physWidth, physHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
            CopyDibToSkBitmap(bits, result, physWidth, physHeight);
            return result;
        }
        finally
        {
            if (memDc != IntPtr.Zero)
            {
                if (oldBmp != IntPtr.Zero) _ = NativeMethods.SelectObject(memDc, oldBmp);
                _ = NativeMethods.DeleteDC(memDc);
            }
            if (dibBmp != IntPtr.Zero) _ = NativeMethods.DeleteObject(dibBmp);
            _ = NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Creates a processed Redact SKBitmap (Pixelate Mosaic OR Frosted Gaussian Blur) from a raw screen capture.
    /// </summary>
    public static SKBitmap CreateProcessedRedactBitmap(
        SKBitmap rawCapture,
        RedactMode mode,
        RedactFreehandEffect freehandEffect,
        float strength)
    {
        bool useBlur = mode == RedactMode.FrostedBlur ||
                       (mode == RedactMode.FreehandBrush && freehandEffect == RedactFreehandEffect.FrostedBlur);

        if (useBlur)
        {
            float sigma = Math.Clamp(strength * 0.72f, 2.5f, 32f);
            int w = Math.Max(2, rawCapture.Width);
            int h = Math.Max(2, rawCapture.Height);
            var output = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(output);
            using var img = SKImage.FromBitmap(rawCapture);
            using var blurFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { ImageFilter = blurFilter, IsAntialias = true };
            canvas.DrawImage(img, new SKRect(0, 0, w, h), paint);
            return output;
        }

        int blockSize = Math.Clamp((int)MathF.Round(strength), 4, 32);
        return CreateRedactedBitmap(rawCapture, blockSize);
    }

    /// <summary>
    /// Creates a pixelated SKBitmap from a raw screen capture for the Pixelate / Mosaic Redact mode.
    /// </summary>
    public static SKBitmap CreateRedactedBitmap(SKBitmap rawCapture, int blockSize = 14)
    {
        int w = Math.Max(2, rawCapture.Width);
        int h = Math.Max(2, rawCapture.Height);
        int smallW = Math.Max(2, w / Math.Max(4, blockSize));
        int smallH = Math.Max(2, h / Math.Max(4, blockSize));

        using var downsampled = new SKBitmap(new SKImageInfo(smallW, smallH, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var cDown = new SKCanvas(downsampled))
        using (var img = SKImage.FromBitmap(rawCapture))
        {
            cDown.DrawImage(img, new SKRect(0, 0, smallW, smallH), new SKSamplingOptions(SKFilterMode.Linear));
        }

        var output = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var cOut = new SKCanvas(output))
        using (var smallImg = SKImage.FromBitmap(downsampled))
        {
            cOut.DrawImage(smallImg, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return output;
    }

    /// <summary>
    /// Converts an SKBitmap (Bgra8888) into a WPF BitmapSource and a silent metadata-tagged PNG stream,
    /// and copies both formats to the Windows clipboard so pasted/exported PNGs preserve authorship chunks.
    /// </summary>
    public static bool CopySkBitmapToClipboard(SKBitmap bitmap)
    {
        if (bitmap.Handle == IntPtr.Zero || bitmap.Width <= 0 || bitmap.Height <= 0)
            return false;

        int stride = bitmap.RowBytes;
        int bufferSize = stride * bitmap.Height;
        var source = BitmapSource.Create(
            bitmap.Width,
            bitmap.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            bitmap.GetPixels(),
            bufferSize,
            stride);
        source.Freeze();

        var dataObj = new DataObject();
        dataObj.SetImage(source);

        byte[]? pngBytes = EncodePngWithMetadata(bitmap);
        if (pngBytes is not null && pngBytes.Length > 0)
            dataObj.SetData("PNG", new MemoryStream(pngBytes, writable: false));

        // Retry clipboard lock briefly because other apps / clipboard managers can hold it momentarily
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(dataObj, copy: true);
                return true;
            }
            catch (COMException)
            {
                if (attempt < 5)
                    Thread.Sleep(25);
            }
        }

        return false;
    }

    /// <summary>
    /// Encodes an SKBitmap as a standard PNG with silent tEXt authorship metadata chunks
    /// (Software, Author, Copyright) embedded immediately before IEND — zero visible watermark.
    /// </summary>
    public static byte[]? EncodePngWithMetadata(SKBitmap bitmap)
    {
        if (bitmap.Handle == IntPtr.Zero || bitmap.Width <= 0 || bitmap.Height <= 0)
            return null;

        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        if (data is null)
            return null;

        return InjectPngTextMetadata(data.ToArray(),
        [
            ("Software", "KRLZ Pen"),
            ("Author", "KRLZ (Milyka)"),
            ("Copyright", "Copyright (c) 2026 KRLZ (Milyka)")
        ]);
    }

    public static bool SavePngWithMetadata(SKBitmap bitmap, string filePath)
    {
        byte[]? bytes = EncodePngWithMetadata(bitmap);
        if (bytes is null || bytes.Length == 0)
            return false;

        File.WriteAllBytes(filePath, bytes);
        return true;
    }

    /// <summary>
    /// Injects standard ISO-8859-1 PNG tEXt chunks (with IEEE CRC-32) right before the IEND chunk.
    /// </summary>
    public static byte[] InjectPngTextMetadata(byte[] pngBytes, IReadOnlyList<(string Keyword, string Text)> entries)
    {
        // Standard 8-byte PNG signature + at least 12-byte IEND chunk
        if (pngBytes.Length < 20 ||
            pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47)
            return pngBytes;

        int iendOffset = -1;
        int pos = 8;
        while (pos + 12 <= pngBytes.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(pos, 4));
            if (pngBytes[pos + 4] == (byte)'I' &&
                pngBytes[pos + 5] == (byte)'E' &&
                pngBytes[pos + 6] == (byte)'N' &&
                pngBytes[pos + 7] == (byte)'D')
            {
                iendOffset = pos;
                break;
            }

            long next = (long)pos + 12L + len;
            if (next <= pos || next > pngBytes.Length)
                break;
            pos = (int)next;
        }

        if (iendOffset < 0)
            return pngBytes;

        using var ms = new MemoryStream(pngBytes.Length + 256);
        ms.Write(pngBytes, 0, iendOffset);

        Span<byte> lenBuf = stackalloc byte[4];
        Span<byte> crcBuf = stackalloc byte[4];
        byte[] typeBytes = [(byte)'t', (byte)'E', (byte)'X', (byte)'t'];

        foreach (var (keyword, text) in entries)
        {
            byte[] keyBytes = Encoding.Latin1.GetBytes(keyword);
            byte[] valBytes = Encoding.Latin1.GetBytes(text);
            byte[] payload = new byte[keyBytes.Length + 1 + valBytes.Length];
            Buffer.BlockCopy(keyBytes, 0, payload, 0, keyBytes.Length);
            payload[keyBytes.Length] = 0;
            Buffer.BlockCopy(valBytes, 0, payload, keyBytes.Length + 1, valBytes.Length);

            BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)payload.Length);
            ms.Write(lenBuf);
            ms.Write(typeBytes);
            ms.Write(payload);

            uint crc = ComputePngCrc32(typeBytes, payload);
            BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
            ms.Write(crcBuf);
        }

        ms.Write(pngBytes, iendOffset, pngBytes.Length - iendOffset);
        return ms.ToArray();
    }

    private static uint ComputePngCrc32(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> payload)
    {
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, typeBytes);
        crc = UpdateCrc32(crc, payload);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc;
    }

    private static void CopyDibToSkBitmap(IntPtr dibBits, SKBitmap target, int width, int height)
    {
        unsafe
        {
            long byteCount = (long)width * height * 4;
            IntPtr dstPixels = target.GetPixels();
            if (dstPixels != IntPtr.Zero)
            {
                Buffer.MemoryCopy(dibBits.ToPointer(), dstPixels.ToPointer(), byteCount, byteCount);
                byte* ptr = (byte*)dstPixels.ToPointer();
                for (long i = 3; i < byteCount; i += 4)
                {
                    ptr[i] = 0xFF;
                }
            }
        }
        target.NotifyPixelsChanged();
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_bufferWidth == width && _bufferHeight == height && _memDc != IntPtr.Zero && _skBitmap is not null && _skBitmap.Handle != IntPtr.Zero)
            return;

        ReleaseGdiBuffers();

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return;

        try
        {
            _memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero)
                return;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            _dibBitmap = NativeMethods.CreateDIBSection(
                _memDc,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS,
                out _dibBits,
                IntPtr.Zero,
                0);

            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                ReleaseGdiBuffers();
                return;
            }

            _oldBitmap = NativeMethods.SelectObject(_memDc, _dibBitmap);
            _skBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _bufferWidth = width;
            _bufferHeight = height;
        }
        finally
        {
            _ = NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseGdiBuffers()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                _ = NativeMethods.SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }
            _ = NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        if (_dibBitmap != IntPtr.Zero)
        {
            _ = NativeMethods.DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }

        _dibBits = IntPtr.Zero;
        _skBitmap?.Dispose();
        _skBitmap = null;
        _bufferWidth = 0;
        _bufferHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleaseGdiBuffers();
    }
}
