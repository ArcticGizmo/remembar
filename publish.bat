@echo off
setlocal

:: Started from a PowerShell 7 terminal, this script inherits pwsh's PSModulePath, and the Windows PowerShell 5.1
:: call below then can't load its own modules (Get-FileHash is "not recognized"). Clearing it lets 5.1 use its own.
set PSModulePath=

:: Usage: publish.bat [version] [arch]   - either order, both optional
::   version  defaults to the Version in src\Remembar.App\Remembar.App.csproj
::   arch     x64 (default) packs on Velopack's default "win" channel (Remembar-win-Setup.exe, releases.win.json).
::            arm64 packs the native Windows-on-ARM build on the "win-arm64" channel (Remembar-win-arm64-Setup.exe,
::            releases.win-arm64.json). The two never share file names, so both can sit in releases\ together.
::
:: Output: releases\ holds the Setup.exe to install from, the portable zip, and the update feed. Installing a newer
:: Setup.exe over an older install updates it in place (same Velopack app id), keeping the to-do list.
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
    for /f "tokens=*" %%i in ('powershell -NoProfile -Command "(Select-Xml -Path src\Remembar.App\Remembar.App.csproj -XPath \"//Version\").Node.InnerText"') do set VERSION=%%i
)
if "%VERSION%"=="" (
    echo Error: Could not determine version. Pass it as an argument: publish.bat 1.2.3
    exit /b 1
)

set RID=win-%ARCH%
if "%ARCH%"=="arm64" (
    set PACK_ARCH_ARGS=--runtime win-arm64 --channel win-arm64
) else (
    set PACK_ARCH_ARGS=
)

:: One publish dir per arch, emptied first, so the other arch's files (same names, other machine code) can
:: never be packed into this one.
set PUBDIR=publish\%RID%\
if exist "%PUBDIR%" rmdir /s /q "%PUBDIR%"

echo Building Remembar v%VERSION% for %RID%...

:: No EnableCompressionInSingleFile: a compressed bundle inflates every assembly into private memory for the
:: tray's whole life, and the Velopack package is a zip anyway (perch measured this; see its PF11).
dotnet publish src\Remembar.App\Remembar.App.csproj -c Release -r %RID% --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:DebugType=embedded ^
    -p:Version=%VERSION% ^
    -o %PUBDIR%
if %ERRORLEVEL% neq 0 (
    echo Build failed.
    exit /b %ERRORLEVEL%
)

echo Publishing remembar.com (NativeAOT) ...

:: remembar.com is the command line: cmd/PowerShell resolve a bare `remembar` to it (PATHEXT puts .COM first) and wait
:: for it, so its output lands before the prompt. The project renames its binary to remembar.com on publish, into the
:: same dir as remembar.exe so Velopack packs the two together. NativeAOT links with the C++ build tools; without them,
:: fall back to a self-contained single file that behaves the same, only larger and slower to start.
dotnet publish src\Remembar.Cli\Remembar.Cli.csproj -c Release -r %RID% -p:Version=%VERSION% -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo.
    echo NativeAOT publish failed - falling back to a self-contained single-file remembar.com.
    echo Install the C++ workload from https://aka.ms/nativeaot-prerequisites for an AOT build.
    echo.
    dotnet publish src\Remembar.Cli\Remembar.Cli.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:EnableCompressionInSingleFile=true -p:Version=%VERSION% -o %PUBDIR%
)

if %ERRORLEVEL% neq 0 (
    echo remembar.com publish failed.
    exit /b %ERRORLEVEL%
)

echo Packaging ...

:: vpk is pinned in .config\dotnet-tools.json (to the app's Velopack library version), so a local pack uses the
:: same vpk as CI will.
dotnet tool restore
if %ERRORLEVEL% neq 0 (
    echo Could not restore the pinned vpk CLI.
    exit /b %ERRORLEVEL%
)

dotnet vpk pack --packId Remembar --packTitle "Remembar" --packVersion %VERSION% --packDir %PUBDIR% --mainExe remembar.exe --icon src\Remembar.App\Assets\icon.ico --outputDir releases\ %PACK_ARCH_ARGS%
if %ERRORLEVEL% neq 0 (
    echo Pack failed.
    exit /b %ERRORLEVEL%
)

echo Writing checksums ...

:: SHA256SUMS.txt in sha256sum's own format (LF, lower-case hex), as perch's install.ps1 expects; M4's one-liner
:: installer verifies against it. Only this version's nupkgs are hashed (a local releases\ accumulates old ones);
:: everything else is rewritten by each pack.
powershell -NoProfile -Command "$ErrorActionPreference = 'Stop'; $d = Resolve-Path 'releases'; $v = '%VERSION%'; $lines = Get-ChildItem -File -LiteralPath $d | Where-Object { $_.Name -ne 'SHA256SUMS.txt' -and ($_.Extension -ne '.nupkg' -or $_.Name.StartsWith('Remembar-' + $v + '-', [StringComparison]::OrdinalIgnoreCase)) } | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }; [System.IO.File]::WriteAllText((Join-Path $d 'SHA256SUMS.txt'), ($lines -join [char]10) + [char]10); Write-Host ('  ' + @($lines).Count + ' files hashed')"
if %ERRORLEVEL% neq 0 (
    echo Checksum generation failed.
    exit /b %ERRORLEVEL%
)

echo.
echo Release artifacts ready in: releases\
if "%ARCH%"=="arm64" (
    echo Install with: releases\Remembar-win-arm64-Setup.exe
) else (
    echo Install with: releases\Remembar-win-Setup.exe
)
