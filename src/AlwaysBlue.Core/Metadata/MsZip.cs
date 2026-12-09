// AlwaysBlue.Core: MSZIP, the compression of winget's CDN files (*.mszyml), through
// the Windows Compression API in cabinet.dll - the same API winget uses. Windows 8
// and later ship it; nothing is installed.
using System.Runtime.InteropServices;

namespace AlwaysBlue.Metadata;

public static class MsZip
{
    private const uint CompressAlgorithmMsZip = 2;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>Largest unpacked size accepted: a versionData file is a few KB, so anything near this is not one.</summary>
    public const int MaxUnpacked = 16 * 1024 * 1024;

    public static byte[] Decompress(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MSZIP needs the Windows Compression API");
        if (!CreateDecompressor(CompressAlgorithmMsZip, IntPtr.Zero, out var handle))
            throw new InvalidDataException($"MSZIP: CreateDecompressor failed ({Marshal.GetLastPInvokeError()})");
        try
        {
            // The first call reports the unpacked size.
            if (!Decompress(handle, data, (nuint)data.Length, null, 0, out var size) && Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
                throw new InvalidDataException($"MSZIP: the data cannot be unpacked ({Marshal.GetLastPInvokeError()})");
            if (size > MaxUnpacked) throw new InvalidDataException($"MSZIP: unpacked size {size} is too large");
            var output = new byte[(int)size];
            if (!Decompress(handle, data, (nuint)data.Length, output, size, out size))
                throw new InvalidDataException($"MSZIP: the data cannot be unpacked ({Marshal.GetLastPInvokeError()})");
            return size == (nuint)output.Length ? output : output[..(int)size];
        }
        finally { CloseDecompressor(handle); }
    }

    /// <summary>The reverse, for tests that lay out a CDN folder.</summary>
    public static byte[] Compress(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MSZIP needs the Windows Compression API");
        if (!CreateCompressor(CompressAlgorithmMsZip, IntPtr.Zero, out var handle))
            throw new InvalidOperationException($"MSZIP: CreateCompressor failed ({Marshal.GetLastPInvokeError()})");
        try
        {
            Compress(handle, data, (nuint)data.Length, null, 0, out var size);
            var output = new byte[(int)size];
            if (!Compress(handle, data, (nuint)data.Length, output, size, out size))
                throw new InvalidOperationException($"MSZIP: compression failed ({Marshal.GetLastPInvokeError()})");
            return output[..(int)size];
        }
        finally { CloseCompressor(handle); }
    }

    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool CreateDecompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);

    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool Decompress(IntPtr handle, byte[] compressed, nuint compressedSize, byte[]? uncompressed, nuint uncompressedSize, out nuint uncompressedDataSize);

    [DllImport("cabinet.dll")]
    private static extern bool CloseDecompressor(IntPtr handle);

    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool CreateCompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);

    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool Compress(IntPtr handle, byte[] uncompressed, nuint uncompressedSize, byte[]? compressed, nuint compressedSize, out nuint compressedDataSize);

    [DllImport("cabinet.dll")]
    private static extern bool CloseCompressor(IntPtr handle);
}
