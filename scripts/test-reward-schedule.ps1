param([switch]$Live)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root ('artifacts\reward-tests-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $runtime | Out-Null
Copy-Item -Path (Join-Path $root 'artifacts\release\*') -Destination $runtime -Recurse
$locator = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
& $compiler /nologo /target:exe /codepage:65001 "/out:$runtime\RewardScheduleTests.exe" "/reference:$runtime\HSCentric.exe" "/reference:$runtime\Newtonsoft.Json.dll" /reference:System.Configuration.dll (Join-Path $PSScriptRoot 'RewardScheduleTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Reward test compilation failed.' }
$extra = @()
if ($Live) { $extra += '--live' }
& "$runtime\RewardScheduleTests.exe" @extra
if ($LASTEXITCODE -ne 0) { throw 'Reward schedule tests failed.' }
