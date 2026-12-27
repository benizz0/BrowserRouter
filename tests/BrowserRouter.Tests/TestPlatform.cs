namespace BrowserRouter.Tests;

/// <summary>Test Windows seulement (registre, Win32, .lnk) : ignoré sur les autres OS.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Windows seulement.";
    }
}

/// <summary>Théorie Windows seulement (registre, Win32, .lnk) : ignorée sur les autres OS.</summary>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Windows seulement.";
    }
}

/// <summary>Test Linux seulement (/proc, droits d'exécution) : ignoré sur les autres OS.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Linux seulement.";
    }
}

/// <summary>Test macOS seulement (libproc, Objective-C, bundles) : ignoré sur les autres OS.</summary>
public sealed class MacFactAttribute : FactAttribute
{
    public MacFactAttribute()
    {
        if (!OperatingSystem.IsMacOS())
            Skip = "macOS seulement.";
    }
}

/// <summary>OS sans implémentation (ni Windows, ni Linux, ni macOS) : ignoré sinon.</summary>
public sealed class UnsupportedOsFactAttribute : FactAttribute
{
    public UnsupportedOsFactAttribute()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Skip = "OS sans implémentation seulement.";
    }
}

/// <summary>Test du comportement hors Windows (commandes non prises en charge…) : ignoré sous Windows.</summary>
public sealed class NonWindowsFactAttribute : FactAttribute
{
    public NonWindowsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "Hors Windows seulement.";
    }
}
