using System.IO.Pipes;
using Avalonia;

namespace dGPU2iGPU.Desktop;

internal static class Program
{
    public const string IpcPipeName = "dGPU2iGPU.Desktop.IPC";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--toggle", StringComparison.OrdinalIgnoreCase)))
        {
            return SendIpcCommand("toggle") ? 0 : 1;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static bool SendIpcCommand(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcPipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to send '{command}' to running dGPU2iGPU instance: {ex.Message}");
            return false;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
