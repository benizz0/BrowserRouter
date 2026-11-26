using System.Diagnostics;

namespace BrowserRouter.Tests;

/// <summary>Tests d'intégration Win32 : s'exécutent sur le vrai processus de test.</summary>
public class ParentProcessResolverTests
{
    [Fact]
    public void Describe_CurrentProcess_ReturnsImagePath()
    {
        ProcessInfo self = ParentProcessResolver.Describe(Environment.ProcessId);

        Assert.Equal(Environment.ProcessPath, self.Path, ignoreCase: true);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), self.Name, ignoreCase: true);
    }

    [Fact]
    public void GetParent_CurrentProcess_FindsLiveParent()
    {
        ProcessInfo? parent = ParentProcessResolver.GetParent(Environment.ProcessId);

        Assert.NotNull(parent);
        Assert.True(parent.Pid > 0);
        Assert.NotEqual("?", parent.Name);
        using var process = Process.GetProcessById(parent.Pid);
        Assert.False(process.HasExited);
    }

    [Fact]
    public void GetParent_ChildProcess_IsCurrentProcess()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        try
        {
            ProcessInfo? parent = ParentProcessResolver.GetParent(child.Id);

            Assert.NotNull(parent);
            Assert.Equal(Environment.ProcessId, parent.Pid);
        }
        finally
        {
            child.Kill();
        }
    }
}
