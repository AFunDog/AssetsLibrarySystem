using System;
using System.Buffers.Binary;
using System.IO;

namespace AssetsLibrarySystem.Application.Services.AssetLibrary;

internal static class ImageDimensionReader
{
    public static (int Width, int Height)? TryRead(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 24)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24)
            {
                return null;
            }

            if (header[0] == 0x89 && header[1] == (byte)'P' && header[2] == (byte)'N' && header[3] == (byte)'G')
            {
                var width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
                var height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
                return width > 0 && height > 0 ? (width, height) : null;
            }

            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                stream.Position = 2;
                return TryReadJpeg(stream);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static (int Width, int Height)? TryReadJpeg(Stream stream)
    {
        Span<byte> marker = stackalloc byte[4];
        while (stream.Read(marker[..2]) == 2)
        {
            if (marker[0] != 0xFF)
            {
                return null;
            }

            var type = marker[1];
            while (type == 0xFF)
            {
                if (stream.Read(marker[1..2]) != 1)
                {
                    return null;
                }

                type = marker[1];
            }

            if (type == 0xD9 || type == 0xDA)
            {
                return null;
            }

            if (stream.Read(marker[2..4]) != 2)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(marker[2..4]);
            if (length < 2)
            {
                return null;
            }

            var isSof = type is >= 0xC0 and <= 0xCF
                && type is not 0xC4 and not 0xC8 and not 0xCC;
            if (isSof)
            {
                Span<byte> sof = stackalloc byte[5];
                if (stream.Read(sof) < 5)
                {
                    return null;
                }

                var height = BinaryPrimitives.ReadUInt16BigEndian(sof[1..3]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(sof[3..5]);
                return width > 0 && height > 0 ? (width, height) : null;
            }

            stream.Seek(length - 2, SeekOrigin.Current);
        }

        return null;
    }
}
