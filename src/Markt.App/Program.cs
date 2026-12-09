using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Velopack;

namespace Markt.App;

/// <summary>
/// The entry point (replaces the one WinUI generates; see DISABLE_XAML_GENERATED_MAIN in the project file). It is the generated one plus a
/// single line first: the installer and updater call Markt with special arguments (install, update, uninstall), and Velopack must answer
/// those before any window exists.
/// </summary>
public static class Program
{
    [DllImport("Microsoft.ui.xaml.dll")]
    private static extern void XamlCheckProcessRequirements();

    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();          // does nothing when Markt is started normally

        XamlCheckProcessRequirements();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
