#if !LINUX
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BookDownloader
{
    public sealed class BluetoothDevice
    {
        public ulong Address;
        public string Name = "";
        public bool Paired, Connected;
        public uint Class;
        /// <summary>Clasa majoră Bluetooth: 1 calculator, 2 telefon, 4 audio, 5 periferic (mouse, tastatură), 7 ceas…</summary>
        public int Major { get { return (int)((Class >> 8) & 0x1F); } }
        /// <summary>Căștile, boxele, mouse-ul și tastatura nu primesc fișiere.</summary>
        public bool CanReceiveFiles { get { return Major != 4 && Major != 5 && Major != 7; } }
        /// <summary>Calculator de birou, server sau laptop (o tabletă e tot „calculator”, dar poate avea aplicația).</summary>
        public bool IsPc { get { int minor = (int)((Class >> 2) & 0x3F); return Major == 1 && minor >= 1 && minor <= 3; } }
        public string Kind { get { return Major == 2 ? "telefon" : IsPc ? "calculator" : Major == 1 ? "tabletă" : "dispozitiv"; } }
        public string AddressText
        {
            get
            {
                var h = Address.ToString("X12");
                return string.Join(":", new[] { h.Substring(0, 2), h.Substring(2, 2), h.Substring(4, 2), h.Substring(6, 2), h.Substring(8, 2), h.Substring(10, 2) });
            }
        }
    }

    /// <summary>Bluetooth clasic prin funcțiile Windows (bthprops.cpl și Winsock), fără alte biblioteci.</summary>
    public static class BluetoothWin
    {
        /// <summary>Serviciul aplicației Book Downloader de pe telefon (același UUID în Transfer.kt).</summary>
        public static readonly Guid AppService = new Guid("7c1d5a3e-2b94-4f0e-9a61-3d8e5b0c7841");
        /// <summary>Serviciul standard „Object Push”, prezent pe orice telefon Android și pe calculatoare.</summary>
        public static readonly Guid ObjectPush = new Guid("00001105-0000-1000-8000-00805f9b34fb");

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct SOCKADDR_BTH { public ushort Family; public ulong Addr; public Guid Service; public uint Port; }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEMTIME { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Ms; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVICE_INFO
        {
            public uint Size;
            public ulong Address;
            public uint Class;
            [MarshalAs(UnmanagedType.Bool)] public bool Connected;
            [MarshalAs(UnmanagedType.Bool)] public bool Remembered;
            [MarshalAs(UnmanagedType.Bool)] public bool Authenticated;
            public SYSTEMTIME LastSeen, LastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SEARCH
        {
            public uint Size;
            [MarshalAs(UnmanagedType.Bool)] public bool Authenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool Remembered;
            [MarshalAs(UnmanagedType.Bool)] public bool Unknown;
            [MarshalAs(UnmanagedType.Bool)] public bool Connected;
            [MarshalAs(UnmanagedType.Bool)] public bool Inquiry;
            public byte Timeout;
            public IntPtr Radio;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RADIO_PARAMS { public uint Size; }

        [DllImport("bthprops.cpl", SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref RADIO_PARAMS p, out IntPtr radio);
        [DllImport("bthprops.cpl")] static extern bool BluetoothFindRadioClose(IntPtr h);
        [DllImport("bthprops.cpl", SetLastError = true)] static extern IntPtr BluetoothFindFirstDevice(ref SEARCH s, ref DEVICE_INFO d);
        [DllImport("bthprops.cpl", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool BluetoothFindNextDevice(IntPtr h, ref DEVICE_INFO d);
        [DllImport("bthprops.cpl")] static extern bool BluetoothFindDeviceClose(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        [DllImport("ws2_32.dll", SetLastError = true)] static extern int WSAStartup(ushort version, byte[] data);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern IntPtr socket(int af, int type, int protocol);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern int connect(IntPtr s, ref SOCKADDR_BTH name, int len);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern int send(IntPtr s, IntPtr buf, int len, int flags);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern int recv(IntPtr s, IntPtr buf, int len, int flags);
        [DllImport("ws2_32.dll", SetLastError = true)] static extern int closesocket(IntPtr s);

        /// <summary>Calculatorul are Bluetooth și e pornit?</summary>
        public static bool Available()
        {
            try
            {
                var p = new RADIO_PARAMS { Size = 4 };
                IntPtr radio;
                IntPtr h = BluetoothFindFirstRadio(ref p, out radio);
                if (h == IntPtr.Zero) return false;
                CloseHandle(radio);
                BluetoothFindRadioClose(h);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Dispozitivele știute (inquiry = false, imediat) sau și cele din jur (inquiry = true, ~10 secunde).</summary>
        public static List<BluetoothDevice> Devices(bool inquiry)
        {
            var list = new List<BluetoothDevice>();
            var s = new SEARCH
            {
                Size = (uint)Marshal.SizeOf(typeof(SEARCH)), Authenticated = true, Remembered = true, Connected = true,
                Unknown = inquiry, Inquiry = inquiry, Timeout = (byte)(inquiry ? 8 : 1), Radio = IntPtr.Zero
            };
            var d = NewInfo();
            IntPtr h = BluetoothFindFirstDevice(ref s, ref d);
            if (h == IntPtr.Zero) return list;
            try
            {
                do
                {
                    list.Add(new BluetoothDevice { Address = d.Address, Name = string.IsNullOrWhiteSpace(d.Name) ? "" : d.Name.Trim(), Paired = d.Authenticated, Connected = d.Connected, Class = d.Class });
                    d = NewInfo();
                } while (BluetoothFindNextDevice(h, ref d));
            }
            finally { BluetoothFindDeviceClose(h); }
            return list;
        }

        static DEVICE_INFO NewInfo() { return new DEVICE_INFO { Size = (uint)Marshal.SizeOf(typeof(DEVICE_INFO)) }; }

        static int started;

        /// <summary>Deschide legătura cu un serviciu al dispozitivului; null dacă serviciul nu există sau dispozitivul nu răspunde.</summary>
        public static Stream Connect(ulong address, Guid service, out int error)
        {
            error = 0;
            if (Interlocked.Exchange(ref started, 1) == 0) WSAStartup(0x0202, new byte[1024]);
            IntPtr s = socket(32, 1, 3);           // AF_BTH, SOCK_STREAM, RFCOMM
            if (s == new IntPtr(-1)) { error = Marshal.GetLastWin32Error(); return null; }
            var a = new SOCKADDR_BTH { Family = 32, Addr = address, Service = service, Port = 0 };
            if (connect(s, ref a, Marshal.SizeOf(typeof(SOCKADDR_BTH))) == 0) return new BtStream(s);
            error = Marshal.GetLastWin32Error();
            closesocket(s);
            return null;
        }

        /// <summary>Explicația unei legături nereușite (coduri Winsock).</summary>
        public static string Explain(int error, string name)
        {
            switch (error)
            {
                case 10049: case 10108: return "„" + name + "” nu primește fișiere prin Bluetooth.";
                case 10060: case 10064: case 10065: case 10051: return "„" + name + "” nu răspunde. Pornește Bluetooth pe el, ține-l aproape și cu ecranul aprins.";
                case 10013: case 10061: return "„" + name + "” a refuzat legătura. Împerechează-l întâi cu acest calculator (Setări → Bluetooth).";
                case 10047: case 10050: return "Bluetooth e oprit pe acest calculator.";
                default: return "Nu m-am putut lega la „" + name + "” (" + new Win32Exception(error).Message.TrimEnd('.') + ").";
            }
        }

        /// <summary>Caută telefonul cu aplicația deschisă pe „Primește”: întâi dispozitivele știute, apoi cele din jur.</summary>
        public static void SearchApp(IEnumerable<string> firstAddresses, Action<FoundPhone> found, CancellationToken ct)
        {
            var tried = new HashSet<ulong>();
            Func<ulong, string, bool> attempt = (addr, name) =>
            {
                if (ct.IsCancellationRequested || !tried.Add(addr)) return false;
                int err;
                var st = Connect(addr, AppService, out err);
                if (st == null) return false;
                if (ct.IsCancellationRequested) { st.Dispose(); return true; }
                found(new FoundPhone { Id = "", Name = name, Channel = "Bluetooth", Bluetooth = addr.ToString("X12"), Ready = st });
                return true;
            };
            for (int round = 0; round < 6 && !ct.IsCancellationRequested; round++)
            {
                tried.Clear();
                foreach (bool look in new[] { false, true })
                {
                    List<BluetoothDevice> list;
                    try { list = Devices(look); } catch { return; }
                    // întâi telefoanele cu care am mai lucrat, apoi celelalte telefoane; niciodată căști sau tastaturi
                    var first = new HashSet<string>(firstAddresses, StringComparer.OrdinalIgnoreCase);
                    list.RemoveAll(d => !d.CanReceiveFiles || d.IsPc);
                    list.Sort((x, y) => (first.Contains(y.Address.ToString("X12")) ? 2 : y.Major == 2 ? 1 : 0) - (first.Contains(x.Address.ToString("X12")) ? 2 : x.Major == 2 ? 1 : 0));
                    foreach (var d in list)
                    {
                        if (ct.IsCancellationRequested) return;
                        if (attempt(d.Address, d.Name.Length > 0 ? d.Name : d.AddressText)) return;
                    }
                }
            }
        }

        sealed class BtStream : Stream
        {
            readonly IntPtr sock;
            int closed;
            public BtStream(IntPtr s) { sock = s; }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long o, SeekOrigin w) { throw new NotSupportedException(); }
            public override void SetLength(long v) { throw new NotSupportedException(); }
            public override void Flush() { }

            public override int Read(byte[] b, int off, int count)
            {
                if (closed != 0) throw new IOException("Legătura Bluetooth s-a închis.");
                var pin = GCHandle.Alloc(b, GCHandleType.Pinned);
                try
                {
                    int n = recv(sock, new IntPtr(pin.AddrOfPinnedObject().ToInt64() + off), count, 0);
                    if (n < 0) throw new IOException("Legătura Bluetooth s-a întrerupt.");
                    return n;
                }
                finally { pin.Free(); }
            }

            public override void Write(byte[] b, int off, int count)
            {
                var pin = GCHandle.Alloc(b, GCHandleType.Pinned);
                try
                {
                    int done = 0;
                    while (done < count)
                    {
                        if (closed != 0) throw new IOException("Legătura Bluetooth s-a închis.");
                        int n = send(sock, new IntPtr(pin.AddrOfPinnedObject().ToInt64() + off + done), Math.Min(count - done, 32 * 1024), 0);
                        if (n <= 0) throw new IOException("Legătura Bluetooth s-a întrerupt.");
                        done += n;
                    }
                }
                finally { pin.Free(); }
            }

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref closed, 1) == 0) closesocket(sock);
                base.Dispose(disposing);
            }
        }
    }
}
#endif
