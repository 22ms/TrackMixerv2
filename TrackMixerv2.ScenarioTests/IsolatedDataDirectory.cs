using System.Runtime.CompilerServices;
using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests;

internal static class IsolatedDataDirectory
{
    [ModuleInitializer]
    internal static void Use() =>
        Environment.SetEnvironmentVariable(
            AppPaths.DataDirectoryEnvVar,
            Path.Combine(Path.GetTempPath(), "TrackMixerScenarioTests", "data-" + Environment.ProcessId));
}
