using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Alegerea unui folder cu fereastra modernă din Explorer (IFileOpenDialog cu FOS_PICKFOLDERS),
    /// în locul vechiului FolderBrowserDialog cu arbore. Dacă nu merge, revine la dialogul vechi.
    /// </summary>
    public static class FolderPicker
    {
        public static string Pick(IWin32Window owner, string title, string startFolder)
        {
            if (Platform.IsLinux)
            {
                string r;
                if (LinuxDialogs.PickFolder(title, startFolder, out r)) return r;
                using (var dlg = new FolderBrowserDialog { Description = title, SelectedPath = startFolder ?? "", ShowNewFolderButton = true })
                    return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SelectedPath : null;
            }
            try { return PickModern(owner, title, startFolder); }
            catch (Exception)
            {
                using (var dlg = new FolderBrowserDialog { Description = title, SelectedPath = startFolder ?? "", ShowNewFolderButton = true })
                    return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SelectedPath : null;
            }
        }

        /// <summary>Alegerea unui fișier de deschis (Linux: fereastra sistemului, prin zenity / kdialog, dacă există).</summary>
        public static string OpenFile(IWin32Window owner, string title, string filter, string startFolder)
        {
            string r;
            if (Platform.IsLinux && LinuxDialogs.OpenFile(title, filter, startFolder, out r)) return r;
            using (var ofd = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true })
            {
                if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder)) ofd.InitialDirectory = startFolder;
                return ofd.ShowDialog(owner) == DialogResult.OK ? ofd.FileName : null;
            }
        }

        /// <summary>Alegerea fișierului în care se salvează (Linux: fereastra sistemului, prin zenity / kdialog, dacă există).</summary>
        public static string SaveFile(IWin32Window owner, string title, string filter, string defaultExt, string fileName)
        {
            string r;
            if (Platform.IsLinux && LinuxDialogs.SaveFile(title, filter, fileName, out r))
                return r == null || string.IsNullOrEmpty(defaultExt) || r.EndsWith("." + defaultExt, StringComparison.OrdinalIgnoreCase) ? r : r + "." + defaultExt;
            using (var sfd = new SaveFileDialog { Title = title, Filter = filter, DefaultExt = defaultExt, AddExtension = true, FileName = fileName })
                return sfd.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrWhiteSpace(sfd.FileName) ? sfd.FileName : null;
        }

        const uint FOS_NOCHANGEDIR = 0x8, FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
        const uint SIGDN_FILESYSPATH = 0x80058000;
        const int ERROR_CANCELLED = unchecked((int)0x800704C7);

        static string PickModern(IWin32Window owner, string title, string startFolder)
        {
            var dialog = (IFileDialog)new FileOpenDialogRcw();
            try
            {
                uint opts;
                dialog.GetOptions(out opts);
                dialog.SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("Alege folderul");
                if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder))
                {
                    var guid = typeof(IShellItem).GUID;
                    IShellItem item;
                    if (SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref guid, out item) == 0 && item != null)
                        dialog.SetFolder(item);
                }
                int hr = dialog.Show(owner == null ? IntPtr.Zero : owner.Handle);
                if (hr == ERROR_CANCELLED) return null;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                IShellItem result;
                dialog.GetResult(out result);
                string path;
                result.GetDisplayName(SIGDN_FILESYSPATH, out path);
                return path;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogRcw { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
