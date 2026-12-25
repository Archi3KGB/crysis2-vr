using System.IO.MemoryMappedFiles;
using System.Text;

internal static unsafe partial class Program
{
    private sealed record UpgradeRow(int Slot, int Price, uint Flags, string Id, string Label, string Info="")
    {
        public bool Owned => (Flags & 1) != 0;
        public bool Unlocked => (Flags & 2) != 0;
        public bool Equipped => (Flags & 4) != 0;
    }

    private sealed record UpgradeSnapshot(long Session, uint Revision, int Catalyst, int Purchases, int Progress, UpgradeRow[] Rows,
        bool IsWeapon = false, string Model = "", string Overview = "", int[] Ratings = null)
    {
        public bool CanBuy(UpgradeRow row) => !IsWeapon && !row.Owned && row.Unlocked && Purchases > 0 && Catalyst >= row.Price;
    }

    private readonly record struct UpgradeCommand(int Row, uint Kind);

    private sealed class UpgradesBridge : IDisposable
    {
        private bool artRead; private const string MapName = @"Local\Crysis2-XR-Upgrades-v1";
        private const string MutexName = @"Local\Crysis2-XR-UpgradesLock-v1";
        private const int SnapshotSize = 2536, RequestSize = 48, RowSize = 156;
        private readonly Mutex gate = new(false, MutexName);
        private MemoryMappedFile map;
        private MemoryMappedViewAccessor view;
        private UpgradeSnapshot cache;
        private long nextOpen, lastPublishedSession, serial, sampleTick;
        private bool published;
        public bool StockHidden { get; private set; }

        public UpgradeSnapshot Read(long now)
        {
            if (view == null)
            {
                if (now < nextOpen) return null;
                nextOpen = now + 250;
                try
                {
                    map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.ReadWrite);
                    view = map.CreateViewAccessor(0, 0);
                }
                catch (IOException)
                {
                    map?.Dispose();
                    map = null;
                    return null;
                }
            }
            if (!Enter()) return IsFresh(sampleTick, now) ? cache : null;
            try
            {
                long tick = view.ReadInt64(0);
                long session = view.ReadInt64(8);
                StockHidden = view.ReadUInt32(36) == 1;
                sampleTick = tick;
                if (!IsFresh(tick, now) || session <= 0)
                {
                    cache = null;
                    return null;
                }
                uint revision = view.ReadUInt32(16);
                if (cache?.Session == session && cache.Revision == revision) return cache;
                cache = null;
                int count = view.ReadInt32(20);
                if (count is < 1 or > 16) return null;
                var rows = new UpgradeRow[count];
                byte[] rowBytes = new byte[RowSize];
                for (int i = 0; i < count; ++i)
                {
                    view.ReadArray(40 + i * RowSize, rowBytes, 0, RowSize);
                    int slot = BitConverter.ToInt32(rowBytes, 0);
                    int price = BitConverter.ToInt32(rowBytes, 4);
                    string id = ReadString(rowBytes.AsSpan(12, 36));
                    string label = ReadString(rowBytes.AsSpan(48, 108));
                    if (slot is < 0 or > 3 || price < 0 || id.Length == 0 || label.Length == 0) return null;
                    rows[i] = new UpgradeRow(slot, price, BitConverter.ToUInt32(rowBytes, 8), id, label);
                }
                int progress = view.ReadInt32(32);
                if ((progress != -1 && rows.GroupBy(row => row.Slot).Any(group => group.Count() > 3)) ||
                    rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != count) return null;
                string model="", overview="";
                int[] ratings=null;
                if(progress==-1)
                {
                    // Stock Flash often omits mountedAttachment for the default sight.
                    bool alternate=rows.Any(r=>r.Slot==0 && r.Equipped && (r.Flags&8)==0);
                    for(int i=0;i<count;i++)
                        if(rows[i].Slot==0 && (rows[i].Flags&8)!=0)
                            rows[i]=rows[i] with { Flags=alternate ? rows[i].Flags&~4u : rows[i].Flags|4u };
                    const int readout=SnapshotSize+RequestSize;
                    if(view.Capacity>=readout+600 && view.ReadUInt32(readout+596)==31){
                        var bytes=new byte[576]; view.ReadArray(readout,bytes,0,bytes.Length);
                        model=ReadString(bytes.AsSpan(0,64)); overview=ReadString(bytes.AsSpan(64));
                        ratings=new int[5]; view.ReadArray(readout+576,ratings,0,5);
                    }
                }
                else if(view.Capacity>=11376){
                    if(view.Capacity>=76916 && !artRead && view.ReadInt32(11376)==49891){
                        var library=new byte[49891];
                        view.ReadArray(11380,library,0,library.Length);
                        UpgradesOverlay.ModuleArt.Load(library);
                        artRead=true;
                    }
                    var buf=new byte[512];
                    for(int i=0;i<count;i++){
                        view.ReadArray(3184+512*i,buf,0,512);
                        rows[i]=rows[i] with {Info=ReadString(buf)};
                    }
                }
                cache = new UpgradeSnapshot(session, revision, view.ReadInt32(24), view.ReadInt32(28),
                    Math.Clamp(progress, 0, 100), rows, progress == -1, model, overview, ratings);
                return cache;
            }
            finally { gate.ReleaseMutex(); }
        }

        public bool Publish(UpgradeSnapshot snapshot, UpgradeCommand? command, long now)
        {
            if (view == null || !Enter()) return false;
            try
            {
                const int start = SnapshotSize;
                if (lastPublishedSession != snapshot.Session)
                {
                    view.Write(start + 16, 0L);
                    view.Write(start + 24, 0L);
                }
                view.Write(start, now);
                view.Write(start + 8, snapshot.Session);
                if (command is UpgradeCommand intent)
                {
                    serial = Math.Max(serial + 1, now);
                    view.Write(start + 16, serial);
                    view.Write(start + 24, now);
                    view.Write(start + 32, snapshot.Revision);
                    view.Write(start + 36, intent.Row);
                    view.Write(start + 40, intent.Kind);
                    uint key = snapshot.IsWeapon && intent.Row >= 0 && intent.Row < snapshot.Rows.Length
                        ? WeaponChoiceKey(snapshot.Rows[intent.Row].Id) : 0u;
                    view.Write(start + 44, key);
                }
                published = true;
                lastPublishedSession = snapshot.Session;
                return true;
            }
            finally { gate.ReleaseMutex(); }
        }

        public void Clear()
        {
            if (!published || view == null || !Enter()) return;
            try
            {
                view.Write(SnapshotSize, 0L);
                view.Write(SnapshotSize + 16, 0L);
                view.Write(SnapshotSize + 24, 0L);
                published = false;
                lastPublishedSession = 0;
            }
            finally { gate.ReleaseMutex(); }
        }

        private static bool IsFresh(long tick, long now) => tick > 0 && tick <= now && now - tick <= 300;

        private static uint WeaponChoiceKey(string id)
        {
            uint hash = 2166136261;
            foreach (byte value in Encoding.UTF8.GetBytes(id))
                hash = unchecked((hash ^ value) * 16777619u);
            return hash == 0 ? 1u : hash;
        }

        private bool Enter()
        {
            try { return gate.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        private static string ReadString(ReadOnlySpan<byte> bytes)
        {
            int end = bytes.IndexOf((byte)0);
            return end > 0 ? Encoding.UTF8.GetString(bytes[..end]) : string.Empty;
        }

        public void Dispose()
        {
            Clear();
            view?.Dispose();
            map?.Dispose();
            gate.Dispose();
        }
    }
}

