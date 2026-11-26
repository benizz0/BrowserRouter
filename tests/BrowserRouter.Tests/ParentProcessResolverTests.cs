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
    public void GetChain_ChildProcess_StartsWithCurrentProcess_AndRespectsDepth()
    {
        using var child = StartIdleChild();
        try
        {
            List<ProcessInfo> chain = ParentProcessResolver.GetChain(child.Id, maxDepth: 2);

            Assert.InRange(chain.Count, 1, 2);
            Assert.Equal(Environment.ProcessId, chain[0].Pid);
            Assert.Equal(chain.Count, chain.Select(p => p.Pid).Distinct().Count());
            Assert.DoesNotContain(chain, p => p.Pid == child.Id);
        }
        finally
        {
            child.Kill();
        }
    }

    [Fact]
    public void GetChain_ZeroDepth_IsEmpty()
    {
        Assert.Empty(ParentProcessResolver.GetChain(Environment.ProcessId, maxDepth: 0));
    }

    private static Process StartIdleChild() =>
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;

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
