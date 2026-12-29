param([string]$HsModDir = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$HsModDir) { $HsModDir = Join-Path $root '..\HsMod\HsMod' }
$runtime = Join-Path $root ('artifacts\pause-tests-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $runtime | Out-Null
Copy-Item -Path (Join-Path $root 'artifacts\release\*') -Destination $runtime -Recurse
Copy-Item -LiteralPath (Join-Path $root 'HSCentric\App.config') -Destination (Join-Path $runtime 'AccountPauseTests.exe.config')
Copy-Item -LiteralPath (Join-Path $HsModDir 'LibHearthstone\blizzard.bgsclient.dll') -Destination $runtime
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
& $compiler /nologo /target:exe /codepage:65001 "/out:$runtime\AccountPauseTests.exe" "/reference:$runtime\HSCentric.exe" "/reference:$runtime\Newtonsoft.Json.dll" "/reference:$runtime\blizzard.bgsclient.dll" /reference:System.Configuration.dll (Join-Path $PSScriptRoot 'AccountPauseTests.cs') (Join-Path $root 'HSCentric.Probe\ProbeClient.cs') (Join-Path $root 'HSCentric.Probe\LoginObservation.cs')
if ($LASTEXITCODE -ne 0) { throw 'Account pause test compilation failed.' }
Push-Location $runtime
try {
    foreach ($stage in 'detect','restart','expiry') {
        & .\AccountPauseTests.exe $stage
        if ($LASTEXITCODE -ne 0) { throw "Account pause tests failed at $stage." }
    }
} finally { Pop-Location }
Write-Output "Isolated test runtime: $runtime"
