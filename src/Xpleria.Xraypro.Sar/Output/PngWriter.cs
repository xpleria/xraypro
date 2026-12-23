using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Output;

/// <summary>How an image becomes grey values.</summary>
public sealed record PngOptions
{
    /// <summary>Brightness in decibels that becomes black, with everything below it.</summary>
    public double LowestDecibels { get; init; } = -30;

    /// <summary>Brightness in decibels that becomes white, with everything above it.</summary>
    public double HighestDecibels { get; init; }

    /// <summary>16 bits for each pixel instead of 8.</summary>
    public bool SixteenBits { get; init; }

    /// <summary>
    /// Whether pixels outside the polygon are transparent; otherwise they are black. If they are, the darkest grey inside
    /// is 1 instead of 0, because 0 stands for them.
    /// </summary>
    public bool TransparentOutside { get; init; } = true;
}

/// <summary>
/// Writes one image as a PNG file while its rows arrive, with the credits of all data in its text fields. The stream
/// stays open. If the image is broken off, the file ends without its closing mark.
/// </summary>
public sealed class PngWriter : ISarImageSink
{
    private const int ChunkBytes = 1 << 16;
    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(CrcEntry)];

    private readonly Stream _stream;
    private readonly double _lowest;
    private readonly double _scale;
    private readonly int _greatest;
    private readonly int _sampleBytes;
    private readonly bool _transparent;
    private readonly MemoryStream _packed = new();
    private ZLibStream? _packer;
    private int _columns;
    private byte[] _line = [];

    /// <param name="stream">Takes the file.</param>
    /// <param name="options">How the image becomes grey values.</param>
    /// <exception cref="InvalidRequestException">The two brightness limits are not finite or not in order.</exception>
    public PngWriter(Stream stream, PngOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new PngOptions();
        if (!(double.IsFinite(options.LowestDecibels) && double.IsFinite(options.HighestDecibels)
            && options.LowestDecibels < options.HighestDecibels))
        {
            throw new InvalidRequestException(
                nameof(PngOptions.LowestDecibels), "a finite value below HighestDecibels is expected.");
        }

        _stream = stream;
        _sampleBytes = options.SixteenBits ? 2 : 1;
        _greatest = options.SixteenBits ? ushort.MaxValue : byte.MaxValue;
        _lowest = options.LowestDecibels;
        _scale = _greatest / (options.HighestDecibels - options.LowestDecibels);
        _transparent = options.TransparentOutside;
    }

    /// <summary>Writes an image that is already in memory.</summary>
    /// <param name="image">The image.</param>
    /// <param name="stream">Takes the file and stays open.</param>
    /// <param name="options">How the image becomes grey values.</param>
    /// <param name="ct">Cancels the writing.</param>
    public static async Task WriteAsync(SarImage image, Stream stream, PngOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        const int Rows = 64;
        var writer = new PngWriter(stream, options);
        int columns = image.Grid.Columns;
        await writer.BeginAsync(
            new SarImageHeader
            {
                Placement = image.Placement, Grid = image.Grid, Credits = image.Info.Credits, Notices = image.Info.Notices,
            },
            ct).ConfigureAwait(false);
        for (int row = 0; row < image.Grid.Rows; row += Rows)
        {
            int start = row * columns;
            int count = Math.Min(Rows, image.Grid.Rows - row) * columns;
            await writer.WriteRowsAsync(row, image.Intensity.Slice(start, count), image.Mask.Slice(start, count), ct).ConfigureAwait(false);
        }

        await writer.CompleteAsync(image.Info, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (_columns > 0)
        {
            throw new InvalidOperationException("A PngWriter writes one image.");
        }

        _columns = header.Columns;
        _line = new byte[1 + (_columns * _sampleBytes)];
        _packer = new ZLibStream(_packed, CompressionLevel.Fastest, leaveOpen: true);
        await _stream.WriteAsync(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }, ct).ConfigureAwait(false);

        // Grey, no interlacing.
        var size = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(size, _columns);
        BinaryPrimitives.WriteInt32BigEndian(size.AsSpan(4), header.Rows);
        size[8] = (byte)(8 * _sampleBytes);
        await ChunkAsync("IHDR", size, ct).ConfigureAwait(false);
        if (_transparent)
        {
            // Grey 0 is transparent.
            await ChunkAsync("tRNS", new byte[2], ct).ConfigureAwait(false);
        }

        await TextAsync("Description", "Synthetic radar image, calculated from map and elevation data. Not a measurement.", ct).ConfigureAwait(false);
        if (header.Credits.Count > 0)
        {
            await TextAsync("Copyright", header.Credits.ToDisplayText(), ct).ConfigureAwait(false);
            await TextAsync("Source", string.Join('\n', header.Credits.Select(Details)), ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async ValueTask WriteRowsAsync(
        int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
    {
        ZLibStream packer = _packer ?? throw new InvalidOperationException("The image has not begun.");
        for (int start = 0; start < intensity.Length; start += _columns)
        {
            Fill(intensity.Span.Slice(start, _columns), mask.Span.Slice(start, _columns));
            packer.Write(_line);
            if (_packed.Length >= ChunkBytes)
            {
                await FlushAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(info);
        ZLibStream packer = _packer ?? throw new InvalidOperationException("The image has not begun.");
        await packer.DisposeAsync().ConfigureAwait(false);
        await FlushAsync(ct).ConfigureAwait(false);
        await TextAsync("Software", "Xpleria.Xraypro " + info.LibraryVersion, ct).ConfigureAwait(false);
        await ChunkAsync("IEND", ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask AbortAsync(Exception reason)
    {
        // Frees the packer's own memory. What it still held goes into the buffer here, not to the caller's stream.
        if (_packer is not null)
        {
            await _packer.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Everything a licence asks for: text, changes, licence, and where the data are.
    private static string Details(DataCredit credit) => string.Join(" | ", new[]
    {
        credit.ChangeNote is null ? credit.AttributionText : credit.AdaptedAttributionText ?? credit.AttributionText,
        credit.ChangeNote,
        $"{credit.LicenceName} {credit.LicenceUrl}",
        $"{credit.SourceId} {credit.DatasetVersion}",
        credit.DatasetUrl?.ToString(),
        credit.RedistributionNotice,
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    // One line: the filter's number, then each byte as the difference from the pixel before (filter 1, "Sub").
    private void Fill(ReadOnlySpan<float> intensity, ReadOnlySpan<byte> mask)
    {
        _line[0] = 1;
        int darkest = _transparent ? 1 : 0;
        int before = 0;
        for (int i = 0; i < intensity.Length; i++)
        {
            int grey = mask[i] == (byte)SarPixelState.Outside
                ? 0
                : (int)Math.Clamp(Math.Round(((10 * Math.Log10(intensity[i])) - _lowest) * _scale), darkest, _greatest);
            if (_sampleBytes == 1)
            {
                _line[1 + i] = unchecked((byte)(grey - before));
            }
            else
            {
                _line[1 + (2 * i)] = unchecked((byte)((grey >> 8) - (before >> 8)));
                _line[2 + (2 * i)] = unchecked((byte)(grey - before));
            }

            before = grey;
        }
    }

    private async ValueTask FlushAsync(CancellationToken ct)
    {
        if (_packed.Length > 0)
        {
            await ChunkAsync("IDAT", _packed.GetBuffer().AsMemory(0, (int)_packed.Length), ct).ConfigureAwait(false);
            _packed.SetLength(0);
        }
    }

    // UTF-8 text, not compressed, without language.
    private ValueTask TextAsync(string keyword, string text, CancellationToken ct) =>
        ChunkAsync("iTXt", Encoding.UTF8.GetBytes(keyword + "\0\0\0\0\0" + text.Replace('\0', ' ')), ct);

    private async ValueTask ChunkAsync(string type, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var head = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
        Encoding.ASCII.GetBytes(type, head.AsSpan(4));
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, ~Crc(Crc(uint.MaxValue, head.AsSpan(4)), data.Span));
        await _stream.WriteAsync(head, ct).ConfigureAwait(false);
        await _stream.WriteAsync(data, ct).ConfigureAwait(false);
        await _stream.WriteAsync(tail, ct).ConfigureAwait(false);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint CrcEntry(int index)
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++)
        {
            value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
        }

        return value;
    }
}
