param(
    [switch]$SelfContained
)

$publishArgs = @(
    'publish', 'DroneCam\DroneCam.csproj',
    '-c', 'Release',
    '-r', 'win-x64',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-o', 'artifacts\publish\win-x64'
)

if ($SelfContained) { $publishArgs += '--self-contained'; } else { $publishArgs += '--no-self-contained'; }

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
