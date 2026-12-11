using System.Buffers.Binary;
using Pace.Application.Accounts;
using SkiaSharp;

namespace Pace.Infrastructure.Storage;

internal sealed class ProfilePictureProcessor : IProfilePictureProcessor, IDisposable
{
    private const int MaxDimension = 4096;
    private const long MaxPixels = 12_000_000;
    private const int OutputDimension = 512;
    private readonly SemaphoreSlim decoders = new(2);

    public async Task<ProcessedPicture> ProcessAsync(Stream source, CancellationToken cancellationToken)
    {
        if (!await decoders.WaitAsync(0, cancellationToken))
        {
            return new(PictureStatus.Busy);
        }

        try
        {
            var bytes = new byte[ProfilePictureService.MaxUploadBytes + 1];
            var size = await source.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            if (size > ProfilePictureService.MaxUploadBytes)
            {
                return new(PictureStatus.TooLarge);
            }
            if (size == 0)
            {
                return new(PictureStatus.Invalid);
            }

            return Decode(bytes, size, cancellationToken);
        }
        finally
        {
            decoders.Release();
        }
    }

    private static ProcessedPicture Decode(byte[] bytes, int length, CancellationToken cancellationToken)
    {
        var data = bytes.AsSpan(0, length);
        var format = Detect(data);
        if (format is null)
        {
            return new(PictureStatus.Unsupported);
        }
        var metadataOrigin = SKEncodedOrigin.TopLeft;
        var container = format switch
        {
            SKEncodedImageFormat.Png => InspectPng(data, out metadataOrigin),
            SKEncodedImageFormat.Webp => InspectWebp(data, out metadataOrigin),
            _ => data.EndsWith(new byte[] { 0xff, 0xd9 }) ? PictureStatus.Success : PictureStatus.Invalid
        };
        if (container != PictureStatus.Success)
        {
            return new(container);
        }

        using var input = new MemoryStream(bytes, 0, length, writable: false);
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.EncodedFormat != format)
        {
            return new(PictureStatus.Invalid);
        }
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (!AcceptDimensions(width, height))
        {
            return new(PictureStatus.TooLarge);
        }
        if (codec.FrameCount > 1)
        {
            return new(PictureStatus.Unsupported);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var pixels = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
        {
            return new(PictureStatus.Invalid);
        }

        var origin = metadataOrigin != SKEncodedOrigin.TopLeft ? metadataOrigin : codec.EncodedOrigin;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var orientedWidth = swap ? height : width;
        var orientedHeight = swap ? width : height;
        var scale = Math.Min(1d, OutputDimension / (double)Math.Max(width, height));
        var targetWidth = Math.Max(1, (int)Math.Round(orientedWidth * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(orientedHeight * scale));
        using var surface = SKSurface.Create(new SKImageInfo(targetWidth, targetHeight));
        using var original = SKImage.FromBitmap(pixels);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale((float)targetWidth / orientedWidth, (float)targetHeight / orientedHeight);
        surface.Canvas.Concat(Orientation(origin, width, height));
        surface.Canvas.DrawImage(original, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        using var normalized = surface.Snapshot();
        using var output = normalized.Encode(SKEncodedImageFormat.Png, 100);
        return output is null ? new(PictureStatus.Invalid) : new(PictureStatus.Success, output.ToArray());
    }

    private static SKMatrix Orientation(SKEncodedOrigin origin, int width, int height) => origin switch
    {
        SKEncodedOrigin.TopRight => new(-1, 0, width, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new(-1, 0, width, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new(1, 0, 0, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new(0, -1, height, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new(0, -1, height, -1, 0, width, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new(0, 1, 0, -1, 0, width, 0, 0, 1),
        _ => SKMatrix.Identity
    };

    private static SKEncodedImageFormat? Detect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return SKEncodedImageFormat.Png;
        if (data.StartsWith(new byte[] { 0xff, 0xd8 })) return SKEncodedImageFormat.Jpeg;
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
            return SKEncodedImageFormat.Webp;
        return null;
    }

    private static PictureStatus InspectPng(ReadOnlySpan<byte> data, out SKEncodedOrigin origin)
    {
        origin = SKEncodedOrigin.TopLeft;
        if (data.Length < 33 || BinaryPrimitives.ReadUInt32BigEndian(data[8..]) != 13 || !data[12..16].SequenceEqual("IHDR"u8))
            return PictureStatus.Invalid;
        if (!AcceptDimensions(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..])))
            return PictureStatus.TooLarge;
        var remaining = data[8..];
        while (remaining.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(remaining);
            if (length > remaining.Length - 12) return PictureStatus.Invalid;
            var type = remaining[4..8];
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
                return PictureStatus.Unsupported;
            if (type.SequenceEqual("eXIf"u8))
                origin = ReadExifOrientation(remaining.Slice(8, (int)length));
            if (type.SequenceEqual("IEND"u8))
                return length == 0 && remaining.Length == 12 ? PictureStatus.Success : PictureStatus.Invalid;
            remaining = remaining[((int)length + 12)..];
        }
        return PictureStatus.Invalid;
    }

    private static PictureStatus InspectWebp(ReadOnlySpan<byte> data, out SKEncodedOrigin origin)
    {
        origin = SKEncodedOrigin.TopLeft;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != data.Length - 8) return PictureStatus.Invalid;
        var remaining = data[12..];
        while (remaining.Length >= 8)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(remaining[4..]);
            var total = (long)length + (length & 1) + 8;
            if (total > remaining.Length) return PictureStatus.Invalid;
            var type = remaining[..4];
            if (type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8) ||
                (type.SequenceEqual("VP8X"u8) && length > 0 && (remaining[8] & 2) != 0))
                return PictureStatus.Unsupported;
            if (type.SequenceEqual("EXIF"u8))
            {
                var exif = remaining.Slice(8, (int)length);
                origin = ReadExifOrientation(exif.StartsWith("Exif\0\0"u8) ? exif[6..] : exif);
            }
            remaining = remaining[(int)total..];
        }
        return remaining.IsEmpty ? PictureStatus.Success : PictureStatus.Invalid;
    }

    private static SKEncodedOrigin ReadExifOrientation(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !(data[..2].SequenceEqual("II"u8) || data[..2].SequenceEqual("MM"u8)))
            return SKEncodedOrigin.TopLeft;
        var little = data[0] == (byte)'I';
        if (Read16(data[2..], little) != 42) return SKEncodedOrigin.TopLeft;
        var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) : BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (offset > data.Length - 2) return SKEncodedOrigin.TopLeft;
        var entries = data[(int)offset..];
        var count = Math.Min(Read16(entries, little), (entries.Length - 2) / 12);
        entries = entries[2..];
        for (var index = 0; index < count; index++, entries = entries[12..])
        {
            if (Read16(entries, little) == 0x0112 && Read16(entries[2..], little) == 3 &&
                (little ? BinaryPrimitives.ReadUInt32LittleEndian(entries[4..]) :
                    BinaryPrimitives.ReadUInt32BigEndian(entries[4..])) == 1)
            {
                var value = Read16(entries[8..], little);
                if (value is >= 1 and <= 8) return (SKEncodedOrigin)value;
            }
        }
        return SKEncodedOrigin.TopLeft;
    }

    private static ushort Read16(ReadOnlySpan<byte> data, bool little) => little
        ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static bool AcceptDimensions(long width, long height) =>
        width is > 0 and <= MaxDimension && height is > 0 and <= MaxDimension && width * height <= MaxPixels;

    public void Dispose() => decoders.Dispose();
}
