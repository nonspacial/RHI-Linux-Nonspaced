using System.Runtime.CompilerServices;

namespace RHI.Core.Tests;

/// <summary>#322 S16: the restore's store loaders, registered as the app registers them at start.</summary>
internal static class RestoreLoadChecksForTests
{
    [ModuleInitializer]
    internal static void Register() => RHI.Desktop.Tune.TunePresetFile.RegisterRestoreCheck();
}
