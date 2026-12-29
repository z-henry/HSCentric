# Test the real logging facade without starting the controller or any games.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root ('artifacts\logging-tests-' + [guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $work | Out-Null
$locator = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$compiler = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
$manifest = [xml](Get-Content (Join-Path $root 'HSCentric\packages.config') -Raw)
$expected = $manifest.SelectSingleNode("//package[@id='log4net']").version + '.0'
$source = Join-Path $work 'LoggingTest.cs'
@'
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HSCentric;

class LoggingTest
{
    static int Main(string[] args)
    {
        if (args[1] == "verify")
        {
            // Use the same Windows code page as the .NET Framework file appender.
            var lines = Directory.GetFiles("Logs", "hscentric@????-??-??.log")
                .SelectMany(path => File.ReadAllLines(path, Encoding.Default)).ToArray();
            foreach (var run in new[] { "first", "second" })
                foreach (var level in new[] { "INFO", "DEBUG", "ERROR" })
                    if (lines.Count(line => Regex.IsMatch(line, level + @"\s+- " + run + " \u4e2d\u6587$")) != 1)
                        throw new InvalidDataException("Missing or duplicate " + level + " on " + run + " run");
            return 0;
        }
        string marker = args[1] + " \u4e2d\u6587";
        var received = new System.Collections.Generic.List<string>();
        Out.Logged += (level, message) => received.Add(level + ":" + message);
        Out.Info(marker);
        Out.Debug(marker);
        Out.Error(marker);
        var dll = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "log4net");
        Console.WriteLine("Loaded " + dll.GetName().FullName);
        if (dll.GetName().Version.ToString() != args[0]) return 1;
        return received.SequenceEqual(new[] { "Info:" + marker, "Debug:" + marker, "Error:" + marker }) ? 0 : 2;
    }
}
'@ | Set-Content -LiteralPath $source -Encoding UTF8

foreach ($build in 'artifacts\release','default_runtime\HSCentric') {
    $dir = Join-Path $work (Split-Path $build -Leaf)
    New-Item -ItemType Directory -Path $dir | Out-Null
    foreach ($file in 'HSCentric.exe','log4net.dll') {
        Copy-Item -LiteralPath (Join-Path $root "$build\$file") -Destination $dir
    }
    # The legacy executable was built against 3.0.3. Exercise its shipped binding redirect too.
    Copy-Item -LiteralPath (Join-Path $root "$build\HSCentric.exe.config") -Destination "$dir\LoggingTest.exe.config"
    & $compiler /nologo /target:exe "/out:$dir\LoggingTest.exe" "/reference:$dir\HSCentric.exe" $source
    if ($LASTEXITCODE -ne 0) { throw 'Logging test compilation failed' }
    Push-Location $dir
    try {
        foreach ($run in 'first','second','verify') {
            & '.\LoggingTest.exe' $expected $run
            if ($LASTEXITCODE -ne 0) { throw "Logging test failed in $build (exit $LASTEXITCODE)" }
        }
        Write-Output "PASS $build - log4net $expected, callbacks, Chinese text, dated files and append on restart"
    } finally { Pop-Location }
}
