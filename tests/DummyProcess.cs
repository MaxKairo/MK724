using System.Reflection;
using System.Threading;

[assembly: AssemblyTitle("Process Limiter Test Dummy")]
[assembly: AssemblyProduct("Process Limiter Test Dummy")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal static class DummyProcess
{
    private static void Main()
    {
        Thread.Sleep(Timeout.Infinite);
    }
}
