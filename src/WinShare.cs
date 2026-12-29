#if !LINUX
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace BookDownloader
{
    /// <summary>
    /// Panoul „Partajare” din Windows 10/11: Partajare în apropiere, Phone Link, WhatsApp, Mail și orice aplicație instalată care primește fișiere.
    /// </summary>
    public static class WinShare
    {
        [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDataTransferManagerInterop
        {
            [return: MarshalAs(UnmanagedType.IUnknown)] object GetForWindow([In] IntPtr window, [In] ref Guid iid);
            void ShowShareUIForWindow(IntPtr window);
        }

        static readonly Guid ManagerIid = new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
        static DataTransferManager manager;
        static IntPtr managerWindow;
        static List<string> pending = new List<string>();
        static string pendingTitle = "";

        /// <summary>Deschide panoul Windows pentru fișierele date. Aruncă dacă sistemul nu îl are.</summary>
        public static void Show(IntPtr window, IList<string> paths, string title)
        {
            pending = paths.ToList();
            pendingTitle = title;
            ShowCore(window);
        }

        static void ShowCore(IntPtr window)
        {
            var factory = (IDataTransferManagerInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(DataTransferManager));
            if (manager == null || managerWindow != window)
            {
                var iid = ManagerIid;
                manager = (DataTransferManager)factory.GetForWindow(window, ref iid);
                managerWindow = window;
                manager.DataRequested += OnRequested;
            }
            factory.ShowShareUIForWindow(window);
        }

        static Task<StorageFile> OpenFile(string path)
        {
            var done = new TaskCompletionSource<StorageFile>();
            var op = StorageFile.GetFileFromPathAsync(path);
            op.Completed = (o, status) =>
            {
                try { if (status == AsyncStatus.Completed) done.TrySetResult(o.GetResults()); else done.TrySetException(o.ErrorCode ?? new IOException(path)); }
                catch (Exception ex) { done.TrySetException(ex); }
            };
            return done.Task;
        }

        static async void OnRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            var req = args.Request;
            var deferral = req.GetDeferral();
            try
            {
                req.Data.Properties.Title = pendingTitle;
                req.Data.Properties.Description = pending.Count == 1 ? Path.GetFileName(pending[0]) : pending.Count + " fișiere";
                var items = new List<IStorageItem>();
                foreach (var p in pending) items.Add(await OpenFile(p));
                req.Data.SetStorageItems(items);
                req.Data.RequestedOperation = DataPackageOperation.Copy;
            }
            catch (Exception ex) { req.FailWithDisplayText("Fișierul nu poate fi partajat: " + ex.Message); }
            finally { deferral.Complete(); }
        }
    }

    /// <summary>E-mail nou cu fișierele atașate, în programul de e-mail clasic (Outlook, Thunderbird…), prin MAPI.</summary>
    public static class WinMail
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MapiFileDescW { public int Reserved, Flags, Position; [MarshalAs(UnmanagedType.LPWStr)] public string Path; [MarshalAs(UnmanagedType.LPWStr)] public string Name; public IntPtr Type; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MapiMessageW
        {
            public int Reserved;
            [MarshalAs(UnmanagedType.LPWStr)] public string Subject;
            [MarshalAs(UnmanagedType.LPWStr)] public string Text;
            [MarshalAs(UnmanagedType.LPWStr)] public string Type;
            [MarshalAs(UnmanagedType.LPWStr)] public string Date;
            [MarshalAs(UnmanagedType.LPWStr)] public string Conversation;
            public int Flags;
            public IntPtr Originator;
            public int RecipCount;
            public IntPtr Recips;
            public int FileCount;
            public IntPtr Files;
        }

        [DllImport("mapi32.dll", CharSet = CharSet.Unicode)]
        static extern int MAPISendMailW(IntPtr session, IntPtr window, ref MapiMessageW msg, int flags, int reserved);

        /// <summary>Există un program de e-mail care știe să primească atașamente de la alte aplicații?</summary>
        public static bool HasClient()
        {
            try
            {
                foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    using (var k = root.OpenSubKey(@"SOFTWARE\Clients\Mail"))
                    {
                        string name = k == null ? null : k.GetValue(null) as string;
                        if (string.IsNullOrEmpty(name)) continue;
                        foreach (var r2 in new[] { Registry.CurrentUser, Registry.LocalMachine })
                            using (var c = r2.OpenSubKey(@"SOFTWARE\Clients\Mail\" + name))
                            {
                                if (c == null) continue;
                                if (!string.IsNullOrEmpty(c.GetValue("DLLPathEx") as string) || !string.IsNullOrEmpty(c.GetValue("DLLPath") as string) || !string.IsNullOrEmpty(c.GetValue("MSIComponentID") as string)) return true;
                            }
                    }
            }
            catch { }
            return false;
        }

        /// <summary>Deschide mesajul nou (utilizatorul alege destinatarul și apasă Trimite). false = programul de e-mail nu a pornit.</summary>
        public static Task<bool> Compose(IList<string> paths, string subject)
        {
            var done = new TaskCompletionSource<bool>();
            // MAPI ține firul ocupat cât e deschis mesajul și cere un fir STA
            var t = new Thread(() =>
            {
                IntPtr mem = IntPtr.Zero;
                int size = Marshal.SizeOf(typeof(MapiFileDescW));
                try
                {
                    mem = Marshal.AllocHGlobal(size * paths.Count);
                    for (int i = 0; i < paths.Count; i++)
                        Marshal.StructureToPtr(new MapiFileDescW { Position = -1, Path = paths[i], Name = Path.GetFileName(paths[i]) }, IntPtr.Add(mem, i * size), false);
                    var m = new MapiMessageW { Subject = subject, Text = "", FileCount = paths.Count, Files = mem };
                    int r = MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref m, 0x8 | 0x1, 0);     // MAPI_DIALOG | MAPI_LOGON_UI
                    done.TrySetResult(r == 0 || r == 1);                                     // trimis sau închis de utilizator
                }
                catch { done.TrySetResult(false); }
                finally { if (mem != IntPtr.Zero) Marshal.FreeHGlobal(mem); }
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return done.Task;
        }
    }
}
#endif
