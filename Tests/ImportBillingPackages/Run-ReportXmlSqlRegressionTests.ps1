[CmdletBinding()]
param(
    [string]$WebBin = (Join-Path $PSScriptRoot '..\..\LexEnaTrs.Web\bin'),
    [string]$ReportingBin = (Join-Path $PSScriptRoot '..\..\LexEnaReporting\bin\Debug')
)
$ErrorActionPreference = 'Stop'
$webBinPath = (Resolve-Path -LiteralPath $WebBin).Path
$reportBinPath = (Resolve-Path -LiteralPath $ReportingBin).Path
$localDbExe = (Get-Command SqlLocalDB.exe -ErrorAction Stop).Source
$instanceName = 'LexEnaReportXmlTest_' + [Guid]::NewGuid().ToString('N')
$testTempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$testDirectory = Join-Path $testTempRoot ('LexEnaReportXmlSql-' + [Guid]::NewGuid().ToString('N'))
$instanceCreated = $false
New-Item -Path $testDirectory -ItemType Directory | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
    $executable = Join-Path $testDirectory 'ReportXmlSqlRegressionTests.exe'
    $arguments = @('/nologo', '/target:exe', '/platform:anycpu', '/utf8output', ('/out:' + $executable),
        '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Data.dll',
        '/reference:System.Xml.dll', '/reference:System.Data.Entity.dll',
        ('/reference:' + (Join-Path $webBinPath 'LexEnaTrs.Web.dll')),
        (Join-Path $PSScriptRoot 'ReportXmlSqlRegressionTests.cs'))
    & $compiler @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Nie udalo sie skompilowac testu SQL raportu.' }
    [System.IO.File]::WriteAllText($executable + '.config', '<configuration />')

    # No application database or application connection string is used. This
    # disposable user instance contains only its own system databases; the test
    # supplies report snapshots through a SQL table variable, never a real table.
    & $localDbExe create $instanceName
    if ($LASTEXITCODE -ne 0) { throw 'Nie udalo sie utworzyc tymczasowej instancji LocalDB.' }
    $instanceCreated = $true
    & $localDbExe start $instanceName
    if ($LASTEXITCODE -ne 0) { throw 'Nie udalo sie uruchomic tymczasowej instancji LocalDB.' }
    & $executable $webBinPath $reportBinPath $instanceName
    if ($LASTEXITCODE -ne 0) { throw 'Test SQL kodowania XML raportu nie powiodl sie.' }
}
finally {
    if ($instanceCreated) {
        if ($instanceName -notmatch '^LexEnaReportXmlTest_[a-f0-9]{32}$') { throw 'Nieoczekiwana nazwa instancji do usuniecia.' }
        & $localDbExe stop $instanceName -k
        if ($LASTEXITCODE -ne 0) { Write-Warning ('Nie zatrzymano instancji testowej: ' + $instanceName) }
        & $localDbExe delete $instanceName
        if ($LASTEXITCODE -ne 0) { Write-Warning ('Nie usunieto instancji testowej: ' + $instanceName) }
    }
    $resolvedOutput = [System.IO.Path]::GetFullPath($testDirectory)
    if (-not $resolvedOutput.StartsWith($testTempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        [System.IO.Path]::GetFileName($resolvedOutput) -notmatch '^LexEnaReportXmlSql-[a-f0-9]{32}$') {
        throw 'Nieoczekiwana sciezka usuwania plikow testu.'
    }
    Remove-Item -LiteralPath $resolvedOutput -Recurse -Force
}
