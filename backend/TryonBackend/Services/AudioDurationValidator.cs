using System.Text;

namespace TryonBackend.Services;

public static class AudioDurationValidator
{
    public static TimeSpan MaximumDuration { get; } = TimeSpan.FromSeconds(30);

    public static TimeSpan? TryGetWaveDuration(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return null;
        }

        var originalPosition = stream.Position;
        try
        {
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            var riffHeader = reader.ReadBytes(4);
            if (riffHeader.Length != 4 || Encoding.ASCII.GetString(riffHeader) != "RIFF")
            {
                return null;
            }

            _ = reader.ReadUInt32();
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "WAVE")
            {
                return null;
            }

            uint? bytesPerSecond = null;
            uint? audioDataSize = null;

            while (stream.Position + 8 <= stream.Length)
            {
                var chunkIdBytes = reader.ReadBytes(4);
                if (chunkIdBytes.Length != 4)
                {
                    break;
                }

                var chunkId = Encoding.ASCII.GetString(chunkIdBytes);
                var chunkSize = reader.ReadUInt32();
                var chunkStart = stream.Position;
                if (chunkSize > stream.Length - chunkStart)
                {
                    return null;
                }

                if (chunkId == "fmt " && chunkSize >= 12)
                {
                    stream.Position = chunkStart + 8;
                    bytesPerSecond = reader.ReadUInt32();
                }
                else if (chunkId == "data")
                {
                    audioDataSize = chunkSize;
                }

                stream.Position = chunkStart + chunkSize + (chunkSize & 1);
                if (bytesPerSecond.HasValue && audioDataSize.HasValue)
                {
                    return bytesPerSecond.Value == 0
                        ? null
                        : TimeSpan.FromSeconds(
                            audioDataSize.Value / (double)bytesPerSecond.Value);
                }
            }

            return null;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        finally
        {
            stream.Position = originalPosition;
        }
    }
}
