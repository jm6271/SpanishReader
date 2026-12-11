# Podcast stage 2 verification

The WinUI project, both package device families, and the shared Inno Setup script set the minimum to Windows 11 version 24H2 (build 26100). This is the earliest Windows 11 build listed in the .NET 11 support matrix for x64 and ARM64. Clean runtime verification on that build is pending. [.NET 11 supported OS versions](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md) · [Inno Setup minimum version](https://jrsoftware.org/inno-setup/documentation/topic_setup_minversion.htm)

## Build the verification installers

Run from the repository root with the .NET 11 SDK and Inno Setup 6. The `x64compatible` and `arm64` values match the release workflow. The following builds include the Stage 1 smoke command.

```powershell
dotnet build SpanishReader/SpanishReader.csproj -p:Platform=x64 -m:1 -p:UseSharedCompilation=false

$compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
$stage = Join-Path $PWD 'artifacts/podcast-stage2'
$targets = @(
    @{ Arch = 'x64'; Platform = 'x64'; Allowed = 'x64compatible' }
    @{ Arch = 'arm64'; Platform = 'ARM64'; Allowed = 'arm64' }
)
foreach ($target in $targets) {
    $rid = "win-$($target.Arch)"
    $publish = "$stage/$($target.Arch)-smoke"
    dotnet msbuild SpanishReader/SpanishReader.csproj "-p:Platform=$($target.Platform)" "-p:RuntimeIdentifier=$rid" `
        -getProperty:TargetPlatformMinVersion,SupportedOSPlatformVersion
    if ($LASTEXITCODE) { throw "MSBuild property check failed for $rid." }

    dotnet publish SpanishReader/SpanishReader.csproj -c Release -r $rid --self-contained true `
        "-p:Platform=$($target.Platform)" "-p:PublishProfile=$rid" -p:EnableWhisperSmokeTest=true `
        -m:1 -p:UseSharedCompilation=false -o $publish
    if ($LASTEXITCODE) { throw "Publish failed for $rid." }

    ./tools/Test-TrimmedLlama.ps1 -PublishDirectory $publish
    & $compiler "/DMyAppVersion=0.1.0-stage2" "/DPublishDir=$publish" `
        "/DAllowedArchitecture=$($target.Allowed)" "/O$stage/installer" "/Fspanishreader-stage2-$($target.Arch)" setup/setup.iss
    if ($LASTEXITCODE) { throw "Installer compilation failed for $rid." }
}
```

Expect both evaluated MSBuild properties and both manifest `MinVersion` values to be `10.0.26100.0`. Both installer builds must use the shared `[Setup]` directive `MinVersion=10.0.26100`.

## Verify on Windows 11 version 24H2

For each architecture, boot a clean x64 or ARM64 Windows 11 build 26100 machine or VM. Install the matching architecture's Visual C++ v14 Redistributable and copy over its verification installer and the [Stage 1 model and Spanish WAV fixtures](podcast-stage-1-verification.md#prepare-the-fixtures). Use the native installer for that machine.

```powershell
$arch = 'x64'  # Use 'arm64' on ARM64.
$installer = (Resolve-Path "./spanishreader-stage2-$arch.exe").Path
$fixtures = (Resolve-Path ./fixtures).Path
$install = Join-Path $env:LOCALAPPDATA 'SpanishReaderStage2'
$setup = Start-Process -FilePath $installer `
    -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$install`"" -PassThru -Wait
if ($setup.ExitCode) { throw "Setup exited with $($setup.ExitCode)." }

$app = Join-Path $install 'SpanishReader.exe'
Start-Process -FilePath $app -WorkingDirectory $install
# Open La casa al final del camino from the Library, then close the app.
```

Run the [Stage 1 smoke command](podcast-stage-1-verification.md#run-the-smoke-test). Replace its `$publish` and `$fixtures` assignments with `$publish = $install` and the copied fixtures path. Set `$report` to an existing directory for the logs. Expect exit code 0 and ordered, timestamped Spanish segments. Confirm that the loaded `whisper.dll` is in the installed `runtimes/win-x64` or `runtimes/win-arm64` directory. Record the OS build and revision, OS and process architectures, .NET and Visual C++ runtime versions, both Whisper package versions, and the loader path.

## Results

| Check | Result |
| --- | --- |
| Minimum version | Both evaluated MSBuild properties and both manifest device families report `10.0.26100.0`. Both release installer configurations use `MinVersion=10.0.26100` from the shared `[Setup]` section. |
| x64 app build | Succeeded with zero warnings and errors. |
| x64 and ARM64 Release verification installers | Both trimmed, self-contained publishes succeeded and passed the LLamaSharp check. All four Whisper runtime DLLs in each publish had the expected PE machine type. Both installer builds succeeded with Inno Setup 6.7.4. |
| x64 transcription from the publish directory | Windows 11 26H2 build 26320.10137, x64 OS and process, .NET 11.0.1, Visual C++ runtime DLL version 14.52.37029.0, and Whisper.NET and CPU runtime 1.9.1. The app loaded `runtimes/win-x64/whisper.dll` and returned five timed Spanish segments with exit code 0. |
| Clean x64 and ARM64 runs on build 26100 | Pending installer execution, Library launch, and transcription from the installed copy on both architectures. The available machine runs a newer x64 build, and the WinApp Sandbox diagnostic reports a pending Windows restart. |
