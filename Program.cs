using System;
using System.Threading;
using System.Windows.Forms;

namespace BluetoothKeepAlive;

internal static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    private static void Main()
    {
        // Ensure only one instance is running
        _singleInstanceMutex = new Mutex(true, @"Global\BluetoothKeepAlive_SingleInstance",
            out bool createdNew);
        if (!createdNew)
            return;

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Logger.Log("程序启动");

        using var trayApp = new TrayApplication();
        Application.Run();

        Logger.Log("程序退出");
    }
}
