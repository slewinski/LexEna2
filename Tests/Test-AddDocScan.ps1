<#
Executes the current addDocScan source against in-memory contexts and the real
entity classes. It never constructs production EF contexts or connects to a DB.
Run with Windows PowerShell 5.1. This verifies orchestration and object changes;
it does not verify SQL translation, constraints, or database transaction behavior.
#>
[CmdletBinding()]
param(
    [string]$SourcePath,
    [string]$DependencyPath
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') { throw 'Use Windows PowerShell (powershell.exe).' }
$testRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $SourcePath) { $SourcePath = Join-Path $testRoot '..\LexEnaTrs.Web\Imports\ImportValidators.cs' }
if (-not $DependencyPath) { $DependencyPath = Join-Path $testRoot '..\LexEnaTrs.Web\bin' }
$DependencyPath = (Resolve-Path -LiteralPath $DependencyPath).Path
$source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $SourcePath).Path)

function Get-SourceSection([string]$start, [string]$end) {
    $first = $source.IndexOf($start, [StringComparison]::Ordinal)
    if ($first -lt 0) { throw "Missing source marker: $start" }
    $last = $source.IndexOf($end, $first + $start.Length, [StringComparison]::Ordinal)
    if ($last -lt 0) { throw "Missing source marker: $end" }
    return $source.Substring($first, $last - $first)
}

$members = @(
    [regex]::Match($source, 'public enum docTypes[^\r\n]+').Value,
    (Get-SourceSection '        enum DocType' '        private int docType2Int('),
    (Get-SourceSection '        private int docType2Int(' '        private object XmlDeserializeFromString('),
    (Get-SourceSection '        private string sygnFromDocName(' '        /*'),
    (Get-SourceSection '        private void addError(' '        private bool columnExists('),
    (Get-SourceSection '        public bool addDocScan(' '        public bool ValidateDocument(')
) -join "`r`n"
$support = [IO.File]::ReadAllText((Join-Path $testRoot 'AddDocScanRegression.cs'))

# Generate only context plumbing; the import implementation comes verbatim from
# ImportValidators.cs above, so regressions in its branches exercise the tests.
$contexts = @{
    Lexena = @('Sprawa', 'NazwaStatusu', 'StatusSprawy', 'DokOdebr', 'DokWys', 'PdfStore')
    Wiena = @('sprawa', 'firma', 'dok_odebr', 'pisma_wys', 'skan', 'spr_sadowa', 'sad',
        'naleznosc', 'ods_sprawy', 'typ_nal', 'nal_stan', 'status_spr', 'zlecenia_ksiegowe',
        'wplata', 'wplata_podz', 'spr_egz', 'vw_KosztyEgz')
}
$plumbing = ''
foreach ($context in $contexts.Keys) {
    $fields = ($contexts[$context] | ForEach-Object {
        "public FakeSet<$_> $_ = new FakeSet<$_>();"
    }) -join "`r`n"
    $properties = ($contexts[$context] | ForEach-Object {
        "public FakeSet<$_> $_ { get { return Data.$_; } }"
    }) -join "`r`n"
    $plumbing += "public class ${context}Data : ContextData { $fields }`r`n"
    $plumbing += "public partial class Fake${context}Context { public static ${context}Data Data = new ${context}Data(); $properties }`r`n"
}
$generated = $support.Replace('/* IMPORT_MEMBERS */', $members).Replace('/* CONTEXT_MEMBERS */', $plumbing)
$references = @('System.dll', 'System.Core.dll', 'System.Data.dll', 'System.Data.Entity.dll',
    'System.Xml.dll', 'System.ComponentModel.DataAnnotations.dll',
    (Join-Path $DependencyPath 'LexEnaTrs.Web.dll'),
    (Join-Path $DependencyPath 'WienaDB.dll'),
    (Join-Path $DependencyPath 'EntityFramework.dll'))

$resolver = [ResolveEventHandler]{
    param($sender, $eventArgs)
    $path = Join-Path $DependencyPath (([Reflection.AssemblyName]::new($eventArgs.Name)).Name + '.dll')
    if (Test-Path -LiteralPath $path) { return [Reflection.Assembly]::LoadFrom($path) }
    return $null
}.GetNewClosure()
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
try {
    Add-Type -TypeDefinition $generated -Language CSharp -ReferencedAssemblies $references -IgnoreWarnings
    [ImportRegression.Regression]::Run()
}
finally { [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver) }
