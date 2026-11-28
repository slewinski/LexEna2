<#
Read-only regression check for the ZIP/XLSX document import.
Run in Windows PowerShell 5.1 with a compiled .NET Framework assembly:
  powershell.exe -NoProfile -File Tests\Test-ImportValidators.ps1 `
    -AssemblyPath <LexEnaTrs.Web.dll> -DependencyPath <web-bin-directory> `
    -XlsxPath <input.xlsx> -ZipPath <input.zip>

Only the XLSX parser and filename parser are invoked. No database import runs.
The expected records come from the whole Sygnatura column, including rows after
invalid values. Input files are opened read-only and are never changed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AssemblyPath,
    [Parameter(Mandatory = $true)][string]$XlsxPath,
    [Parameter(Mandatory = $true)][string]$ZipPath,
    [string]$DependencyPath
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    throw 'Run this check with Windows PowerShell (powershell.exe), not pwsh.exe.'
}
$AssemblyPath = (Resolve-Path -LiteralPath $AssemblyPath).Path
$XlsxPath = (Resolve-Path -LiteralPath $XlsxPath).Path
$ZipPath = (Resolve-Path -LiteralPath $ZipPath).Path
if (-not $DependencyPath) { $DependencyPath = Split-Path -Parent $AssemblyPath }
$DependencyPath = (Resolve-Path -LiteralPath $DependencyPath).Path
$resolveDependency = [System.ResolveEventHandler]{
    param($sender, $eventArgs)
    $name = ([System.Reflection.AssemblyName]::new($eventArgs.Name)).Name + '.dll'
    $path = Join-Path $DependencyPath $name
    if (Test-Path -LiteralPath $path) {
        return [System.Reflection.Assembly]::LoadFrom($path)
    }
    return $null
}.GetNewClosure()
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolveDependency)

try {
    [void][System.Reflection.Assembly]::LoadFrom((Join-Path $DependencyPath 'Excel.dll'))
    $assembly = [System.Reflection.Assembly]::LoadFrom($AssemblyPath)
    $type = $assembly.GetType('LexEnaTrs.Web.Imports.ImportValidators', $true)
    $flags = [System.Reflection.BindingFlags]'Instance, NonPublic'
    $validator = [Activator]::CreateInstance($type)
    $bytes = [System.IO.File]::ReadAllBytes($XlsxPath)
    $type.GetField('inXlsxDOC', $flags).SetValue($validator, [Convert]::ToBase64String($bytes))
    $items = @($type.GetMethod('parseXLSX', $flags).Invoke($validator, $null))
    $errors = @($validator.GetErrorsCollection())

    $stream = [System.IO.MemoryStream]::new($bytes, $false)
    $reader = [Excel.ExcelReaderFactory]::CreateOpenXmlReader($stream)
    try {
        $reader.IsFirstRowAsColumnNames = $false
        $sheet = $reader.AsDataSet().Tables[0]
    }
    finally {
        $reader.Close()
        $stream.Dispose()
    }

    $headerRow = -1
    $signatureColumn = -1
    for ($row = 0; $row -lt $sheet.Rows.Count -and $headerRow -lt 0; $row++) {
        for ($column = 0; $column -lt $sheet.Columns.Count; $column++) {
            if (([string]$sheet.Rows[$row][$column]).Trim() -ieq 'sygnatura') {
                $headerRow = $row
                $signatureColumn = $column
                break
            }
        }
    }
    if ($headerRow -lt 0) { throw 'The fixture must contain a Sygnatura column header.' }

    $expected = @()
    $invalid = @()
    for ($row = $headerRow + 1; $row -lt $sheet.Rows.Count; $row++) {
        $signature = ([string]$sheet.Rows[$row][$signatureColumn]).Trim()
        if ($signature -cmatch '^[A-Z][A-Za-z]{0,6}-\d{1,5}/\d{4}$') {
            $expected += $signature.ToUpperInvariant()
        }
        elseif ($signature.Length -gt 0) {
            $invalid += $signature
        }
    }
    if ($expected.Count -eq 0 -or $invalid.Count -eq 0) {
        throw 'Use a regression fixture containing both valid and invalid signatures.'
    }

    $actual = @($items | ForEach-Object { $_.sygnatura })
    $missing = @(Compare-Object -ReferenceObject $expected -DifferenceObject $actual |
        Where-Object SideIndicator -eq '<=')
    $unexpected = @(Compare-Object -ReferenceObject $expected -DifferenceObject $actual |
        Where-Object SideIndicator -eq '=>')
    $unreported = @($invalid | Where-Object {
        $badSignature = $_
        -not @($errors | Where-Object {
            $_.level.ToString() -eq 'Error' -and
            ($_.reference -eq $badSignature -or
             ([string]$_.description).Contains($badSignature))
        }).Count
    })

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    $expectedMatches = 0
    $actualMatches = 0
    try {
        $parseFilename = $type.GetMethod('sygnFromDocName', $flags)
        foreach ($entry in $archive.Entries) {
            if ([System.IO.Path]::GetExtension($entry.Name) -ine '.pdf') { continue }
            $signature = $parseFilename.Invoke($validator, @($entry.FullName))
            if ($signature -and $expected -contains $signature) { $expectedMatches++ }
            if ($signature -and $actual -contains $signature) { $actualMatches++ }
        }
    }
    finally { $archive.Dispose() }

    Write-Output ('XLSX: expected valid={0}; parsed={1}; invalid={2}; missing={3}; unexpected={4}; invalid without diagnostics={5}' -f
        $expected.Count, $actual.Count, $invalid.Count, $missing.Count, $unexpected.Count, $unreported.Count)
    Write-Output ('ZIP: PDFs with descriptions expected={0}; actual={1}' -f $expectedMatches, $actualMatches)
    if ($missing.Count -or $unexpected.Count -or $unreported.Count -or
        $expected.Count -ne $actual.Count -or $expectedMatches -ne $actualMatches) {
        throw 'FAIL: invalid XLSX signatures affect valid records or lack rejection diagnostics.'
    }
    Write-Output 'PASS: valid records remain available to the PDF import; invalid signatures are rejected with diagnostics.'
}
finally {
    [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolveDependency)
}
