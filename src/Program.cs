using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Book Downloader")]
[assembly: AssemblyDescription("Caută și descarcă cărți și articole; verifică disponibilitatea în librării și anticariate")]
[assembly: AssemblyProduct("Book Downloader")]
[assembly: AssemblyCopyright("MIT")]
#if !LINUX
// Versiunea aplicației: singurul loc unde se schimbă (build.ps1 o dă și installerului).
[assembly: AssemblyVersion("1.8.0.0")]
[assembly: AssemblyFileVersion("1.8.0.0")]
#endif
[assembly: ComVisible(false)]

namespace BookDownloader
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            // text clar pe ecrane cu scalare (125%, 150%): fără asta Windows mărește imaginea și textul devine neclar.
            // Manifestul cere deja același lucru; apelul de aici e o siguranță în plus.
            if (Platform.IsWindows) try { if (Environment.OSVersion.Version.Major >= 6) SetProcessDPIAware(); } catch { }
#if LINUX
            if (LinuxSelfTest.Handle(args)) return;
#endif
            bool createdNew;
            using (var mutex = new Mutex(true, "BookDownloader.SingleInstance", out createdNew))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => ShowError(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowError(e.ExceptionObject as Exception);

                Http.Init();
                LanguagePacks.Init();
                var settings = AppSettings.Load();
                Theme.Init();
                foreach (var custom in CustomSpec.ParseAll(settings.CustomTheme)) Theme.SetCustom(custom);
                Theme.Apply(settings.Theme, false);
                ProviderStats.Load();
                var main = new MainForm(settings);
                LinuxWindow.SetClass(main);
                LinuxKeyboard.Install();
                Application.Run(main);
                ProviderStats.Save(true);
            }
        }

        static void ShowError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                File.AppendAllText(Path.Combine(AppSettings.Dir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
            MessageBox.Show("A apărut o eroare neașteptată:\n\n" + ex.Message, "Book Downloader",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
