# Builds the .msixupload for the Store with x86, x64 and ARM64.
# Needs MSBuild from Visual Studio 2026 in PATH and ffmpeg.exe from build-ffmpeg.sh.
param([Parameter(Mandatory)][string]$OutputFolder)
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '../TrackMixerv2/TrackMixerv2.csproj'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFolder)
$common = '/m', '/v:m', '/nologo', '/p:Configuration=Release', '/p:Platform=x64'

msbuild $project /t:Restore @common /p:RestoreLockedMode=true
if ($LASTEXITCODE) { exit $LASTEXITCODE }
msbuild $project @common /p:AppxBundle=Always /p:UapAppxPackageBuildMode=StoreUpload `
    /p:GenerateAppxPackageOnBuild=true /p:GenerateTemporaryStoreCertificate=false "/p:AppxPackageDir=$output\"
exit $LASTEXITCODE
