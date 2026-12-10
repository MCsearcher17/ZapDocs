using System.Runtime.CompilerServices;
using ZapDocs.Core;

namespace ZapDocs.Tests;

/// <summary>Runs once when the test assembly loads.</summary>
internal static class TestSetup
{
    /// <summary>
    /// Sends ZapDocs' log to &lt;repo&gt;\TestResults\logs (next to test-output.txt) so a failing or hanging run
    /// can be diagnosed from the repository folder. Falls back to the normal log folder outside the repo.
    /// </summary>
    [ModuleInitializer]
    internal static void Init()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ZapDocs.sln")))
            dir = dir.Parent;
        if (dir is not null)
            Log.Directory = Path.Combine(dir.FullName, "TestResults", "logs");
        Log.Info("==== ZapDocs test run started ====");
    }

    /// <summary>Awaits <paramref name="task"/> but fails the test instead of hanging the whole run.</summary>
    public static async Task WithTimeout(Task task, TimeSpan timeout, string what)
    {
        var finished = await Task.WhenAny(task, Task.Delay(timeout));
        if (finished != task)
        {
            Log.Error($"TEST TIMEOUT: {what} did not finish within {timeout.TotalSeconds:0} s.");
            Assert.Fail($"{what} did not finish within {timeout.TotalSeconds:0} s (see TestResults\\logs).");
        }
        await task;
    }

    /// <inheritdoc cref="WithTimeout(Task, TimeSpan, string)"/>
    public static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout, string what)
    {
        await WithTimeout((Task)task, timeout, what);
        return await task;
    }
}
