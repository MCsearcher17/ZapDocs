using System.Diagnostics;
using ZapDocs.Core;

namespace ZapDocs.App.Services;

/// <summary>Opens files and folders in Windows Explorer / the default app. Each method returns an error message or null.</summary>
public static class ShellService
{
    /// <summary>Opens a file with its default application.</summary>
    public static string? OpenFile(string path) =>
        Run(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));

    /// <summary>Opens Explorer with the file selected.</summary>
    public static string? SelectInExplorer(string path) =>
        Run(() => Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }));

    /// <summary>Opens a folder in Explorer.</summary>
    public static string? OpenFolder(string folder) =>
        Run(() => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }));

    private static string? Run(Func<Process?> start)
    {
        try
        {
            start()?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("Shell launch failed: " + ex.Message);
            return ex.Message;
        }
    }
}
