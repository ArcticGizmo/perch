<#
.SYNOPSIS
    Tests for install.ps1 - the Windows one-liner installer.

.DESCRIPTION
    install.ps1 is the primary Windows install path and can't be covered by the xUnit suite (which tests
    Perch.Core), so its logic is exercised here instead. Run it after touching install.ps1:

        powershell -NoProfile -File tools\test-install.ps1

    It loads install.ps1's functions with the entrypoint call stripped, then drives them directly. The
    download path is tested against a real loopback HttpListener serving a real artifact out of releases\ -
    no network, no mocking of the HTTP stack - so run publish.bat at least once first. Nothing here talks to
    github.com, so the live release lookup and the installer actually running are still manual checks.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$installPs1 = Join-Path $root 'install.ps1'
$src = (Get-Content $installPs1 -Raw) -replace '(?m)^Install-Perch\s+.*$', ''
# Dot-source a temp copy with the entrypoint call stripped, so its functions land in this scope without
# evaluating a string as code. A try block is not a new scope, so the functions survive it.
$loader = Join-Path ([System.IO.Path]::GetTempPath()) ("perch-install-under-test-" + [guid]::NewGuid().ToString('N') + '.ps1')
[System.IO.File]::WriteAllText($loader, $src)
try { . $loader }
finally { Remove-Item -LiteralPath $loader -Force -ErrorAction SilentlyContinue }

$pass = 0; $fail = 0
function Check($name, $cond, $detail = '') {
    if ($cond) { $script:pass++; Write-Host "  PASS  $name" -ForegroundColor Green }
    else { $script:fail++; Write-Host "  FAIL  $name  $detail" -ForegroundColor Red }
}
function CheckThrows($name, [scriptblock]$sb, [string]$expect) {
    try { & $sb; Check $name $false 'did not throw' }
    catch { Check $name ($_.Exception.Message -like "*$expect*") "message was: $($_.Exception.Message)" }
}

Write-Host "`n=== Encoding and parse (whole release pipeline) ===" -ForegroundColor Cyan
# None of these carry a BOM, so Windows PowerShell 5.1 decodes .ps1 files as the system codepage rather
# than UTF-8. A UTF-8 em dash then arrives as three Windows-1252 chars ending in 0x94 = U+201D - a curly
# closing quote, and PowerShell honours curly quotes as string delimiters. One em dash inside a "..." string
# therefore terminates it early and silently mis-parses everything after it. That actually happened here.
#
# Only the .ps1 files can break that way, but the whole pipeline is held to ASCII: it's one rule instead of
# three, and it keeps console output legible under any codepage. Use plain hyphens.
#
# The list is globbed, so a new script or workflow is covered without anyone remembering to add it: the three
# root release scripts, every script under tools\, and every workflow. (Compiled sources under tools\, like the
# Swift DMG-background generator and IconGen, aren't parsed by a shell and aren't held to it.)
$pipeline = @('install.ps1', 'publish.bat', 'publish-mac.sh') +
@(Get-ChildItem -File -LiteralPath (Join-Path $root 'tools') |
    Where-Object { $_.Extension -in '.ps1', '.sh', '.cmd', '.bat' } | ForEach-Object { "tools\$($_.Name)" }) +
@(Get-ChildItem -File -LiteralPath (Join-Path $root '.github\workflows') |
    Where-Object { $_.Extension -in '.yml', '.yaml' } | ForEach-Object { ".github\workflows\$($_.Name)" }) |
Sort-Object -Unique
foreach ($rel in $pipeline) {
    $path = Join-Path $root $rel
    if (-not (Test-Path -LiteralPath $path)) { Check "$rel exists" $false 'file not found'; continue }
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $offender = [System.IO.File]::ReadAllLines($path) |
        Where-Object { $_.ToCharArray() | Where-Object { [int]$_ -gt 127 } } | Select-Object -First 1
    $ok = @($bytes | Where-Object { $_ -gt 127 }).Count -eq 0 -and
    -not ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    Check "$rel is pure ASCII, no BOM" $ok "first offending line: $offender"

    if ($rel -like '*.ps1') {
        $perr = $null
        $null = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$perr)
        Check "$rel parses with no errors" ($perr.Count -eq 0) `
        (($perr | ForEach-Object { "line $($_.Extent.StartLineNumber): $($_.Message)" }) -join '; ')
    }
    # Shell scripts must stay LF: a CRLF shebang makes macOS/Linux fail with "bad interpreter".
    if ($rel -like '*.sh') {
        Check "$rel is LF-only (CRLF would break its shebang)" `
        (-not ([System.IO.File]::ReadAllText($path) -match "`r`n"))
    }
}

Write-Host "`n=== Get-ExpectedHash ===" -ForegroundColor Cyan
$h = 'a' * 64
# Both sha256sum output styles appear in practice: two spaces (text mode, what Linux/CI emits) and a `*`
# prefix (binary mode, what Git Bash emits locally).
$sums = @"
$h  Perch-win-Setup.exe
$('b' * 64)  Perch-win-Portable.zip
$('c' * 64) *Perch-osx-arm64.dmg
"@
Check 'finds the setup entry' ((Get-ExpectedHash -Sums $sums -Name 'Perch-win-Setup.exe' -Tag v1) -eq $h.ToUpperInvariant())
Check 'finds a binary-mode (*) entry' ((Get-ExpectedHash -Sums $sums -Name 'Perch-osx-arm64.dmg' -Tag v1) -eq ('c' * 64).ToUpperInvariant())
Check 'does not prefix-match a different asset' ((Get-ExpectedHash -Sums $sums -Name 'Perch-win-Portable.zip' -Tag v1) -eq ('b' * 64).ToUpperInvariant())
Check 'handles CRLF manifests' ((Get-ExpectedHash -Sums "$h  Perch-win-Setup.exe`r`n" -Name 'Perch-win-Setup.exe' -Tag v1) -eq $h.ToUpperInvariant())
# The fail-closed cases. A manifest we can't find our entry in must never be treated as "nothing to check".
CheckThrows 'throws when the file is absent from the manifest' { Get-ExpectedHash -Sums $sums -Name 'Nope.exe' -Tag 'v1.2.3' } 'no entry for Nope.exe'
CheckThrows 'throws on an empty manifest' { Get-ExpectedHash -Sums '' -Name 'Perch-win-Setup.exe' -Tag 'v1' } 'no entry for'
CheckThrows 'throws on an HTML error page as the manifest' { Get-ExpectedHash -Sums '<html>404</html>' -Name 'Perch-win-Setup.exe' -Tag 'v1' } 'no entry for'

Write-Host "`n=== Manifest decoding (byte[] vs string response) ===" -ForegroundColor Cyan
# GitHub serves release assets as application/octet-stream, and for a non-text content type
# Invoke-WebRequest hands back a WebResponseObject whose .Content is a byte[], not a string. That was
# confirmed on plain Windows PowerShell 5.1 against the real release, so it is the NORMAL path - the decode
# in install.ps1 is what makes the checksum lookup work at all, not defensive noise. The third check proves
# it: an undecoded byte[] stringifies to "55 49 102 ..." and matches no hash line.
function Decode($raw) { if ($raw -is [byte[]]) { [System.Text.Encoding]::UTF8.GetString($raw) } else { [string]$raw } }
$asString = "$h  Perch-win-Setup.exe`n"
$asBytes = [System.Text.Encoding]::UTF8.GetBytes($asString)
Check 'an already-decoded string parses' ((Get-ExpectedHash -Sums (Decode $asString) -Name 'Perch-win-Setup.exe' -Tag v1) -eq $h.ToUpperInvariant())
Check 'byte[] content (what GitHub actually returns) parses the same' ((Get-ExpectedHash -Sums (Decode $asBytes) -Name 'Perch-win-Setup.exe' -Tag v1) -eq $h.ToUpperInvariant())
Check 'an undecoded byte[] would have failed, so the decode is required' `
(-not (($asBytes -split "`r?`n") -match '^\s*[0-9a-fA-F]{64}\s'))

Write-Host "`n=== Get-AssetUrl ===" -ForegroundColor Cyan
$rel = [pscustomobject]@{
    tag_name = 'v9.9.9'; html_url = 'https://example/rel'
    assets   = @([pscustomobject]@{ name = 'Perch-win-Setup.exe'; browser_download_url = 'https://example/setup' })
}
Check 'resolves a present asset' ((Get-AssetUrl -Release $rel -Name 'Perch-win-Setup.exe') -eq 'https://example/setup')
CheckThrows 'explains a release with no SHA256SUMS.txt' { Get-AssetUrl -Release $rel -Name 'SHA256SUMS.txt' } 'has no SHA256SUMS.txt asset'

Write-Host "`n=== Architecture detection ===" -ForegroundColor Cyan
# The machine-wide registry value wins. The first two rows are measured on an ARM64 laptop: an x64-emulated
# PowerShell sees AMD64 in its own environment while the registry still says ARM64. Detection that trusted the
# process would install the x64 build there.
Check 'ARM64 registry value wins over an emulated x64 process' ((ConvertTo-PerchArch -Machine 'ARM64' -Wow64 '' -Process 'AMD64') -eq 'arm64')
Check 'native ARM64 PowerShell' ((ConvertTo-PerchArch -Machine 'ARM64' -Wow64 '' -Process 'ARM64') -eq 'arm64')
Check 'x64 machine' ((ConvertTo-PerchArch -Machine 'AMD64' -Wow64 '' -Process 'AMD64') -eq 'x64')
Check '32-bit PowerShell on ARM64, registry unreadable, uses PROCESSOR_ARCHITEW6432' ((ConvertTo-PerchArch -Machine '' -Wow64 'ARM64' -Process 'x86') -eq 'arm64')
Check 'registry unreadable falls back to the process' ((ConvertTo-PerchArch -Machine $null -Wow64 $null -Process 'ARM64') -eq 'arm64')
Check 'nothing known defaults to x64' ((ConvertTo-PerchArch -Machine '' -Wow64 '' -Process '') -eq 'x64')
$hostArch = Get-NativeArch
Check "Get-NativeArch on this host returns a shipped build ($hostArch)" ($hostArch -in 'x64', 'arm64')

Write-Host "`n=== Resolve-TargetArch ===" -ForegroundColor Cyan
Check 'no request takes the native arch (arm64)' ((Resolve-TargetArch -Requested '' -Native 'arm64') -eq 'arm64')
Check 'no request takes the native arch (x64)' ((Resolve-TargetArch -Requested $null -Native 'x64') -eq 'x64')
Check 'x64 can be forced on ARM64 (emulation)' ((Resolve-TargetArch -Requested 'x64' -Native 'arm64') -eq 'x64')
Check 'case and AMD64 alias are accepted' ((Resolve-TargetArch -Requested ' AMD64 ' -Native 'arm64') -eq 'x64')
Check 'arm64 on ARM64' ((Resolve-TargetArch -Requested 'ARM64' -Native 'arm64') -eq 'arm64')
CheckThrows 'refuses arm64 on an x64 machine' { Resolve-TargetArch -Requested 'arm64' -Native 'x64' } 'only runs on ARM64'
CheckThrows 'refuses an unknown arch' { Resolve-TargetArch -Requested 'x86' -Native 'x64' } "Unknown architecture 'x86'"

Write-Host "`n=== Select-SetupAsset ===" -ForegroundColor Cyan
$both = [pscustomobject]@{ tag_name = 'v2'; assets = @(
        [pscustomobject]@{ name = 'Perch-win-Setup.exe' }, [pscustomobject]@{ name = 'Perch-win-arm64-Setup.exe' }) }
$x64Only = [pscustomobject]@{ tag_name = 'v1'; assets = @([pscustomobject]@{ name = 'Perch-win-Setup.exe' }) }
$pick = Select-SetupAsset -Release $both -Arch 'arm64'
Check 'ARM64 picks the ARM64 installer' ($pick.Name -eq 'Perch-win-arm64-Setup.exe' -and $pick.Arch -eq 'arm64')
$pick = Select-SetupAsset -Release $both -Arch 'x64'
Check 'x64 keeps the original installer name' ($pick.Name -eq 'Perch-win-Setup.exe' -and $pick.Arch -eq 'x64')
$pick = Select-SetupAsset -Release $x64Only -Arch 'arm64'
Check 'ARM64 on a pre-ARM64 release falls back to x64 and says so' ($pick.Name -eq 'Perch-win-Setup.exe' -and $pick.Arch -eq 'x64')

Write-Host "`n=== Save-File + verification (real HTTP, real artifact) ===" -ForegroundColor Cyan
# Pick the largest file in releases\ so the chunked read loop and the progress throttle actually run.
$payload = Get-ChildItem -File (Join-Path $root 'releases') -ErrorAction SilentlyContinue |
    Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Length -Descending | Select-Object -First 1
if (-not $payload) {
    Write-Host '  SKIP  releases\ is empty - run publish.bat first to exercise the download path.' -ForegroundColor Yellow
}
else {
    $bytes = [System.IO.File]::ReadAllBytes($payload.FullName)
    $realHash = (Get-FileHash -LiteralPath $payload.FullName -Algorithm SHA256).Hash
    Write-Host "  serving $($payload.Name) ($('{0:N1}' -f ($bytes.Length / 1MB)) MB)" -ForegroundColor DarkGray

    $port = 18742
    $listener = [System.Net.HttpListener]::new()
    $listener.Prefixes.Add("http://localhost:$port/")
    $listener.Start()
    $server = [powershell]::Create()
    $null = $server.AddScript({
            param($listener, $bytes)
            while ($listener.IsListening) {
                try { $ctx = $listener.GetContext() } catch { break }
                if ($ctx.Request.Url.AbsolutePath -eq '/truncated') {
                    # Advertise the full length, send half, then kill the connection: the shape of a download
                    # cut short. Save-File must fail however that surfaces - reset, short read, or timeout.
                    $ctx.Response.ContentLength64 = $bytes.Length
                    $ctx.Response.OutputStream.Write($bytes, 0, [int]($bytes.Length / 2))
                    try { $ctx.Response.Abort() } catch { }
                    continue
                }
                $ctx.Response.ContentLength64 = $bytes.Length
                $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
                try { $ctx.Response.OutputStream.Close() } catch { }
                try { $ctx.Response.Close() } catch { }
            }
        }).AddArgument($listener).AddArgument($bytes)
    $null = $server.BeginInvoke()

    $tmp = Join-Path $env:TEMP ("perch-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory $tmp | Out-Null
    try {
        $out = Join-Path $tmp 'payload.bin'
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        Save-File -Uri "http://localhost:$port/ok" -OutFile $out -Label 'payload.bin'
        $sw.Stop()
        Check 'downloads the exact byte count' ((Get-Item -LiteralPath $out).Length -eq $bytes.Length) "$((Get-Item -LiteralPath $out).Length) vs $($bytes.Length)"
        Check 'downloaded bytes hash to the source hash' ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -eq $realHash)
        Write-Host ("        ({0:N1} MB in {1:N1}s)" -f ($bytes.Length / 1MB), $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray

        # The comparison install.ps1 performs, both ways round.
        Check 'verify accepts a matching hash' `
        ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -eq (Get-ExpectedHash -Sums "$realHash  payload.bin" -Name 'payload.bin' -Tag v1))
        Check 'verify rejects a tampered hash' `
        ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne (Get-ExpectedHash -Sums ("$('d' * 64)  payload.bin") -Name 'payload.bin' -Tag v1))

        $truncFile = Join-Path $tmp 't.bin'
        $threw = $false
        try { Save-File -Uri "http://localhost:$port/truncated" -OutFile $truncFile -Label 't.bin' }
        catch { $threw = $true; $truncErr = $_.Exception.Message }
        Check 'a truncated transfer never returns success' $threw
        if ($threw) { Write-Host "        (failed with: $truncErr)" -ForegroundColor DarkGray }
        Check 'and the partial file would fail the hash check regardless' `
        (-not (Test-Path -LiteralPath $truncFile) -or (Get-FileHash -LiteralPath $truncFile -Algorithm SHA256).Hash -ne $realHash)
    }
    finally {
        $listener.Stop(); $listener.Close()
        try { $server.Stop() } catch { }
        $server.Dispose()
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`n=== The real manifest publish.bat writes ===" -ForegroundColor Cyan
$localSums = Join-Path $root 'releases\SHA256SUMS.txt'
$localSetups = @(@('Perch-win-Setup.exe', 'Perch-win-arm64-Setup.exe') |
    Where-Object { Test-Path -LiteralPath (Join-Path $root "releases\$_") })
if (-not (Test-Path -LiteralPath $localSums) -or $localSetups.Count -eq 0) {
    Write-Host '  SKIP  no local SHA256SUMS.txt + Setup.exe - run publish.bat to cover this.' -ForegroundColor Yellow
}
else {
    foreach ($setupName in $localSetups) {
        $want = Get-ExpectedHash -Sums (Get-Content -LiteralPath $localSums -Raw) -Name $setupName -Tag 'local'
        Check "install.ps1 would accept the locally packed $setupName" `
        ($want -eq (Get-FileHash -LiteralPath (Join-Path $root "releases\$setupName") -Algorithm SHA256).Hash)
    }
    $raw = [System.IO.File]::ReadAllBytes($localSums)
    Check 'manifest is LF-only (so sha256sum -c accepts it)' (($raw -contains 13) -eq $false)
    Check 'manifest has no BOM' ($raw[0] -ne 0xEF)
    Check 'manifest does not list itself' (-not (Select-String -LiteralPath $localSums -Pattern 'SHA256SUMS' -Quiet))
}

Write-Host "`n$pass passed, $fail failed" -ForegroundColor $(if ($fail) { 'Red' } else { 'Green' })
if ($fail) { exit 1 }
