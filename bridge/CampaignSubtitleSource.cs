using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class CampaignSubtitleSource : IDisposable
    {
        private const string Name = @"Local\Crysis2-XR-Subtitles-v1";
        private const int Version = 0, Drawn = 8, Acknowledged = 16, Text = 24;
        private const int Capacity = 1024;
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(Name, Text + Capacity * 2);
        private readonly MemoryMappedViewAccessor view;
        private readonly ushort[] text = new ushort[Capacity];
        private long version;
        private string previous = "";

        public CampaignSubtitleSource() => view = map.CreateViewAccessor();

        public string Read(long now)
        {
            long tick = view.ReadInt64(Drawn);
            if (tick <= 0 || tick > now || now - tick > 250) return "";
            long next = view.ReadInt64(Version);
            if (next == version || (next & 1) != 0) return previous;

            view.ReadArray(Text, text, 0, text.Length);
            if (view.ReadInt64(Version) != next) return previous;
            int end = Array.IndexOf(text, (ushort)0);
            previous = new string(MemoryMarshal.Cast<ushort, char>(text.AsSpan(0, end < 0 ? text.Length : end)));
            version = next;
            return previous;
        }

        public void Acknowledge(bool displayed, long now) =>
            view.Write(Acknowledged, displayed ? now : 0L);

        public void Dispose()
        {
            Acknowledge(false, 0);
            view.Dispose();
            map.Dispose();
        }
    }
}
