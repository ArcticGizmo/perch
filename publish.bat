@echo off
setlocal

:: Started from a PowerShell 7 terminal, this script inherits pwsh's PSModulePath, and the Windows PowerShell
:: 5.1 calls below then can't load their own modules: Get-FileHash is "not recognized", and the checksum step
:: used to write an empty SHA256SUMS.txt and carry on. Clearing it (local to this script) lets 5.1 use its own.
set PSModulePath=

:: Usage: publish.bat [version] [arch]   - either order, both optional
::   version  defaults to the Version in the Avalonia csproj
::   arch     defaults to x64. arm64 builds the native Windows-on-ARM package, packed on Velopack's
::            "win-arm64" channel (Perch-win-arm64-Setup.exe, releases.win-arm64.json, ...). x64 stays on the
::            default "win" channel, so its file names - and every existing install's update feed - are unchanged.
set VERSION=
set ARCH=x64
:parse_args
if "%~1"=="" goto args_done
if /i "%~1"=="x64" (
    set ARCH=x64
) else if /i "%~1"=="arm64" (
    set ARCH=arm64
) else (
    set VERSION=%~1
)
shift
goto parse_args
:args_done

if "%VERSION%"=="" (
    for /f "tokens=*" %%i in ('powershell -NoProfile -Command "(Select-Xml -Path src\Perch.App\Perch.App.csproj -XPath \"//Version\").Node.InnerText"') do set VERSION=%%i
)

if "%VERSION%"=="" (
    echo Error: Could not determine version. Pass as argument: publish.bat 1.2.3
    exit /b 1
)

set RID=win-%ARCH%
if "%ARCH%"=="arm64" (
    set PACK_ARCH_ARGS=--runtime win-arm64 --channel win-arm64
) else (
    set PACK_ARCH_ARGS=
)

:: One publish dir per arch, emptied first, so a previous build of the other arch (same file names, other
:: machine code) can never be packed into this one.
set PUBDIR=publish\%RID%\
if exist "%PUBDIR%" rmdir /s /q "%PUBDIR%"

echo Building Perch v%VERSION% for %RID%...

:: No EnableCompressionInSingleFile for the tray: a compressed bundle inflates every assembly into private memory
:: for the tray's whole life, and the Velopack package is a zip anyway (44 vs 46 MB zipped). See PF11 in
:: docs\perf-review-2026-11.md. Keep release.yml in step.
dotnet publish src\Perch.App\Perch.App.csproj -c Release -f net10.0-windows10.0.19041.0 -r %RID% --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:DebugType=embedded ^
    -p:Version=%VERSION% ^
    -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo Build failed.
    exit /b %ERRORLEVEL%
)

echo Publishing perch-hook (NativeAOT) ...

:: perch-hook is the self-managed Claude Code hook binary. Publish it into the SAME dir as perch.exe
:: so Velopack packs the two together; the app copies it to a stable per-user path on launch. NativeAOT
:: gives the best hook cold-start (it fires on every tool call), but needs the Visual Studio "Desktop
:: development with C++" workload for the native linker. When that's missing (common on a fresh dev box)
:: the AOT publish can't link, so fall back to a self-contained single-file build below so LOCAL packaging
:: still works. CI releases (release.yml, on a runner that has the workload) stay AOT.
dotnet publish src\Perch.Hook\Perch.Hook.csproj -c Release -r %RID% -p:Version=%VERSION% -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo.
    echo NativeAOT publish failed - falling back to a self-contained single-file perch-hook so local
    echo packaging can proceed. This local build has a slower hook cold-start than a CI/AOT release;
    echo install the C++ workload from https://aka.ms/nativeaot-prerequisites for an AOT-equivalent build.
    echo.
    dotnet publish src\Perch.Hook\Perch.Hook.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:EnableCompressionInSingleFile=true -p:Version=%VERSION% -o %PUBDIR%
)

if %ERRORLEVEL% neq 0 (
    echo perch-hook publish failed.
    exit /b %ERRORLEVEL%
)

echo Publishing perch.com (NativeAOT) ...

:: perch.com is the console front door for perch.exe: cmd/PowerShell resolve a bare `perch` to it (PATHEXT puts
:: .COM first) and wait for it, so CLI output lands before the prompt. The project renames its binary to perch.com
:: on publish. Same AOT-or-single-file fallback as perch-hook above.
dotnet publish src\Perch.Cli\Perch.Cli.csproj -c Release -r %RID% -p:Version=%VERSION% -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo.
    echo NativeAOT publish failed - falling back to a self-contained single-file perch.com.
    echo.
    dotnet publish src\Perch.Cli\Perch.Cli.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:EnableCompressionInSingleFile=true -p:Version=%VERSION% -o %PUBDIR%
)

if %ERRORLEVEL% neq 0 (
    echo perch.com publish failed.
    exit /b %ERRORLEVEL%
)

echo Packaging ...

:: vpk is a local tool pinned in .config\dotnet-tools.json (to the app's Velopack library version), so a
:: local pack uses the same vpk as CI rather than whatever is newest on nuget.org.
dotnet tool restore
if %ERRORLEVEL% neq 0 (
    echo Could not restore the pinned vpk CLI.
    exit /b %ERRORLEVEL%
)

dotnet vpk pack --packId Perch --packTitle "Perch" --packVersion %VERSION% --packDir %PUBDIR% --mainExe perch.exe --outputDir releases\ %PACK_ARCH_ARGS%

if %ERRORLEVEL% neq 0 (
    echo Pack failed.
    exit /b %ERRORLEVEL%
)

echo Writing checksums ...

:: Mirrors the SHA256SUMS.txt that release.yml publishes, so install.ps1 can be pointed at a local pack and
:: a hand-uploaded release still ships checksums. Written LF-terminated with lower-case hex in sha256sum's
:: own format, so `sha256sum -c SHA256SUMS.txt` validates it as-is. A local releases\ accumulates older
:: versions' nupkgs (Perch-<ver>-full/delta.nupkg), unlike CI's clean per-run artifact set, so only this
:: version's nupkgs are hashed; every other file (Setup, Portable, RELEASES, the json feeds) is rewritten by
:: each pack and is always current. The manifest itself is filtered by name: -Exclude is silently ignored
:: alongside -LiteralPath in Windows PowerShell, so a second run used to hash the old manifest into the new one.
powershell -NoProfile -Command "$ErrorActionPreference = 'Stop'; $d = Resolve-Path 'releases'; $v = '%VERSION%'; $lines = Get-ChildItem -File -LiteralPath $d | Where-Object { $_.Name -ne 'SHA256SUMS.txt' -and ($_.Extension -ne '.nupkg' -or $_.Name.StartsWith('Perch-' + $v + '-', [StringComparison]::OrdinalIgnoreCase)) } | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }; [System.IO.File]::WriteAllText((Join-Path $d 'SHA256SUMS.txt'), ($lines -join [char]10) + [char]10); Write-Host ('  ' + @($lines).Count + ' files hashed')"

if %ERRORLEVEL% neq 0 (
    echo Checksum generation failed.
    exit /b %ERRORLEVEL%
)

echo.
echo Release artifacts ready in: releases\
echo Upload to: https://github.com/ArcticGizmo/perch/releases/new?tag=v%VERSION%
echo   Include SHA256SUMS.txt -- install.ps1 refuses to install a release without it.
