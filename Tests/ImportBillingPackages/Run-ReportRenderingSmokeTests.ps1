[CmdletBinding()]
param(
    [string]$ReportingBin = (Join-Path $PSScriptRoot '..\..\LexEnaReporting\bin\Debug'),
    [string]$OutputDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) 'LexEnaBillingDistributionReportPreview'),
    [string]$ExcelReaderAssembly = (Join-Path $PSScriptRoot '..\..\LexEnaTrs.Web\bin\Excel.dll')
)
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $ReportingBin).Path
$output = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -Path $output -ItemType Directory -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$executable = Join-Path $output 'BillingDistributionReport.RenderingTests.exe'
$references = @('System.dll', 'System.Core.dll', 'System.Data.dll', 'System.Data.DataSetExtensions.dll', 'System.Xml.dll')
$arguments = @('/nologo', '/target:exe', '/platform:anycpu', '/utf8output', ('/out:' + $executable))
$arguments += $references | ForEach-Object { '/reference:' + $_ }
$arguments += '/reference:' + (Resolve-Path -LiteralPath $ExcelReaderAssembly).Path
$arguments += '/reference:' + (Join-Path $bin 'LexEnaReporting.dll')
$arguments += '/reference:' + (Join-Path $bin 'Telerik.Reporting.dll')
$arguments += Join-Path $PSScriptRoot 'ReportRenderingSmokeTests.cs'
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Nie udalo sie skompilowac testow renderowania raportu.' }
# AssemblyResolve loads the locally built report libraries. No production configuration
# or connection string is copied; the fixture replaces SqlDataSource entirely.
[System.IO.File]::WriteAllText($executable + '.config', '<configuration />')
& $executable $bin $output (Resolve-Path -LiteralPath $ExcelReaderAssembly).Path
if ($LASTEXITCODE -ne 0) { throw 'Testy renderowania raportu nie powiodly sie.' }
