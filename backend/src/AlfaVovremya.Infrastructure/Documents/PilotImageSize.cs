using System.Buffers.Binary;

namespace AlfaVovremya.Infrastructure.Documents;

internal static class PilotImageSize
{
    public static long Pixels(ReadOnlySpan<byte> image, bool png)
    {
        if (png && image.Length >= 33 && image.Slice(8, 8).SequenceEqual("\0\0\0\rIHDR"u8))
            return CheckedPixels(BinaryPrimitives.ReadUInt32BigEndian(image[16..]), BinaryPrimitives.ReadUInt32BigEndian(image[20..]));
        if (!png && image.StartsWith(new byte[] { 0xff, 0xd8 }))
        {
            // Длина сегмента JPEG включает два байта длины, но не маркер.
            var i = 2;
            while (i + 4 <= image.Length && image[i++] == 0xff)
            {
                while (i < image.Length && image[i] == 0xff) i++;
                if (i + 3 > image.Length) break;
                var marker = image[i++];
                if (marker is 0xda or 0xd9) break;
                var size = BinaryPrimitives.ReadUInt16BigEndian(image[i..]);
                if (size < 2 || size > image.Length - i) break;
                if (marker is 0xc0 or 0xc1 or 0xc2 && size >= 8)
                    return CheckedPixels(BinaryPrimitives.ReadUInt16BigEndian(image[(i + 3)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(image[(i + 5)..]));
                i += size;
            }
        }
        throw new PilotReadException("invalid_image");
    }

    public static long CheckedPixels(long width, long height)
    {
        const int limit = 12_000_000;
        if (width <= 0 || height <= 0 || width > limit / height)
            throw new PilotReadException("page_pixel_limit");
        return width * height;
    }
}
