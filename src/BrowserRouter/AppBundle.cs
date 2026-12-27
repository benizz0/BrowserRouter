using System.Diagnostics;
using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// macOS : bundle BrowserRouter.app (assemblé par build/install-macos.sh), son enregistrement auprès de
/// LaunchServices, et lecture des autres applications (Info.plist, navigateur par défaut).
/// </summary>
[SupportedOSPlatform("macos")]
internal static class AppBundle
{
    /// <summary>CFBundleIdentifier de build/macos/Info.plist (un test vérifie qu'ils sont identiques).</summary>
    public const string Identifier = "io.github.benizz0.browserrouter";

    private const string LsRegister =
        "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister";

    /// <summary>Bundle qui contient ce processus (lien symbolique de la commande suivi) ; null hors d'un bundle.</summary>
    public static string? CurrentPath => new ProcessInfo(0, "", Environment.ProcessPath).BundlePath;

    /// <summary>Déclare le bundle à LaunchServices (http et https, d'après son Info.plist).</summary>
    /// <returns>OSStatus : 0 en cas de succès.</returns>
    public static int Register(string bundlePath) => WithFoundation(() => LaunchServices.LSRegisterURL(FileUrl(bundlePath), 1));

    /// <summary>
    /// Demande à macOS de choisir BrowserRouter : le système affiche sa propre confirmation, l'utilisateur décide.
    /// http suffit, https suit ; un second appel pendant la confirmation échoue (-54).
    /// </summary>
    /// <returns>OSStatus : 0 si la demande est partie, quelle que soit la réponse.</returns>
    public static int RequestDefaultBrowser() => WithFoundation(() =>
        LaunchServices.LSSetDefaultHandlerForURLScheme(ObjectiveC.String("http"), ObjectiveC.String(Identifier)));

    /// <summary>Retire le bundle de LaunchServices (pas d'API publique : outil lsregister du système).</summary>
    public static bool Unregister(string bundlePath)
    {
        var startInfo = new ProcessStartInfo(LsRegister) { UseShellExecute = false };
        startInfo.ArgumentList.Add("-u");
        startInfo.ArgumentList.Add(bundlePath);
        try
        {
            using Process? process = Process.Start(startInfo);
            process?.WaitForExit();
            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Bundle de l'application qui ouvre les liens https ; null si inconnu.</summary>
    public static string? DefaultBrowserPath() => WithFoundation(() =>
    {
        nint url = ObjectiveC.Send(ObjectiveC.Class("NSURL"), ObjectiveC.Selector("URLWithString:"),
            ObjectiveC.String("https://example.com/"));
        return PathOf(ObjectiveC.Send(Workspace, ObjectiveC.Selector("URLForApplicationToOpenURL:"), url));
    });

    public static bool IsDefaultBrowser() =>
        DefaultBrowserPath() is string path && string.Equals(ReadIdentifier(path), Identifier, StringComparison.OrdinalIgnoreCase);

    /// <summary>Bundle d'une application installée, par identifiant ; null si LaunchServices ne la connaît pas.</summary>
    public static string? FindApplication(string bundleIdentifier) => WithFoundation(() =>
        PathOf(ObjectiveC.Send(Workspace, ObjectiveC.Selector("URLForApplicationWithBundleIdentifier:"),
            ObjectiveC.String(bundleIdentifier))));

    /// <summary>CFBundleIdentifier d'un bundle ; null s'il est illisible.</summary>
    public static string? ReadIdentifier(string bundlePath) => ReadBundle(bundlePath, "bundleIdentifier");

    /// <summary>Chemin de l'exécutable d'un bundle (CFBundleExecutable) ; null s'il est illisible ou absent.</summary>
    public static string? ReadExecutable(string bundlePath) => ReadBundle(bundlePath, "executablePath");

    /// <summary>Par NSBundle : Info.plist peut être en XML ou en binaire.</summary>
    private static string? ReadBundle(string bundlePath, string property) => WithFoundation(() =>
    {
        nint bundle = ObjectiveC.Send(ObjectiveC.Class("NSBundle"), ObjectiveC.Selector("bundleWithPath:"),
            ObjectiveC.String(bundlePath));
        return bundle == 0 ? null : ObjectiveC.ToManaged(ObjectiveC.Send(bundle, ObjectiveC.Selector(property)));
    });

    private static nint Workspace => ObjectiveC.Send(ObjectiveC.Class("NSWorkspace"), ObjectiveC.Selector("sharedWorkspace"));

    private static nint FileUrl(string path) =>
        ObjectiveC.Send(ObjectiveC.Class("NSURL"), ObjectiveC.Selector("fileURLWithPath:"), ObjectiveC.String(path));

    private static string? PathOf(nint url) =>
        url == 0 ? null : ObjectiveC.ToManaged(ObjectiveC.Send(url, ObjectiveC.Selector("path")));

    /// <summary>AppKit chargé et objets temporaires libérés à la fin.</summary>
    private static T WithFoundation<T>(Func<T> action)
    {
        ObjectiveC.LoadAppKit();
        nint pool = ObjectiveC.objc_autoreleasePoolPush();
        try
        {
            return action();
        }
        finally
        {
            ObjectiveC.objc_autoreleasePoolPop(pool);
        }
    }
}
