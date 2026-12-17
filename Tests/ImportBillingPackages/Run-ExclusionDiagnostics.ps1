[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$bin = Join-Path $root 'LexEnaTrs.Web\bin'
$localDb = (Get-Command SqlLocalDB.exe -ErrorAction Stop).Source
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$testId = [Guid]::NewGuid().ToString('N')
$instance = 'LexEnaEzrmTest_' + $testId
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testFolder = Join-Path $tempRoot $instance
$created = $false
New-Item -ItemType Directory -Path $testFolder | Out-Null
try {
    $exe = Join-Path $testFolder 'ExclusionDiagnostics.exe'
    $compile = @('/nologo', '/target:exe', '/platform:anycpu', '/utf8output', ('/out:' + $exe),
        '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Data.dll',
        '/reference:System.Xml.dll', '/reference:System.Runtime.Serialization.dll',
        ('/reference:' + (Join-Path $bin 'LexEnaTrs.Web.dll')),
        (Join-Path $PSScriptRoot 'ExclusionDiagnostics.cs'))
    & $compiler @compile
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed. Check the VS2015 Web build.' }

    # Both EF connections point only at tempdb on the new private instance.
    # Do not import any settings or connection strings from the application.
    $sql = "Data Source=(localdb)\$instance;Initial Catalog=tempdb;Integrated Security=True;Application Name=LexEnaEzrmTest"
    $config = [xml]'<configuration><connectionStrings><clear/></connectionStrings></configuration>'
    foreach ($model in @(
        @{name='wiena_centralEntities'; resource='WienaDB/Models.Wiena'},
        @{name='LexEnaMeritumEntities'; resource='LexEnaTrs.Web/LexEnaMeritumModel'})) {
        $metadata = ('csdl','ssdl','msl' | ForEach-Object { 'res://' + $model.resource + '.' + $_ }) -join '|'
        $entry = $config.CreateElement('add')
        $entry.SetAttribute('name', $model.name)
        $entry.SetAttribute('providerName','System.Data.EntityClient')
        $entry.SetAttribute('connectionString', ('metadata=' + $metadata + ';provider=System.Data.SqlClient;provider connection string="' + $sql + '"'))
        $null = $config.configuration.connectionStrings.AppendChild($entry)
    }
    $config.Save($exe + '.config')
    & $localDb create $instance
    if ($LASTEXITCODE -ne 0) { throw 'Could not create disposable LocalDB instance.' }
    $created = $true
    & $localDb start $instance
    if ($LASTEXITCODE -ne 0) { throw 'Could not start disposable LocalDB instance.' }
    & $exe $root $instance
    if ($LASTEXITCODE -ne 0) { throw 'EZRM diagnostics failed.' }
}
finally {
    if ($instance -notmatch '^LexEnaEzrmTest_[a-f0-9]{32}$') { throw 'Unexpected LocalDB name.' }
    if ($created) {
        & $localDb stop $instance -k
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not stop $instance." }
        & $localDb delete $instance
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not remove $instance." }
    }
    $resolved = (Resolve-Path -LiteralPath $testFolder).Path
    if ([IO.Path]::GetFullPath($resolved) -ne [IO.Path]::Combine($tempRoot, $instance)) { throw 'Unexpected test path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
