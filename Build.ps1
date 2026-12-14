param([switch]$Test)
$ErrorActionPreference = 'Stop'
$native = Join-Path $PSScriptRoot 'Native'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
if (-not (Test-Path -LiteralPath "$framework/csc.exe")) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
$references = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Xml.dll','System.Xml.Linq.dll','System.Xaml.dll','WPF/WindowsBase.dll','WPF/PresentationCore.dll','WPF/PresentationFramework.dll')
$options = @('/nologo','/optimize+','/warnaserror+','/platform:anycpu','/codepage:65001',"/resource:$native/MainWindow.xaml,SmartGpu.MainWindow.xaml")
$options += $references | ForEach-Object { "/reference:$framework/$_" }
$options += @("/reference:$framework/System.Net.Http.dll","/reference:$framework/System.Web.Extensions.dll")
$sources = @(Get-ChildItem -LiteralPath $native -Filter '*.cs' -File | ForEach-Object FullName)
$output = Join-Path $PSScriptRoot 'Smart GPU Switcher.exe'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('smart-gpu-build-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
try {
    $candidate = Join-Path $scratch 'Smart GPU Switcher.exe'
    & $compiler @options '/target:winexe' '/main:SmartGpu.Program' "/win32manifest:$native/app.manifest" "/win32icon:$native/Switcher.ico" "/out:$candidate" @sources
    if ($LASTEXITCODE -ne 0) { throw 'App compilation failed.' }
    if ($Test) {
        foreach ($suite in @('StoreChecks','CatalogChecks','ArtworkChecks','WindowChecks')) {
            $check = Join-Path $scratch "$suite.exe"
            $testSource = (Get-Item -LiteralPath (Join-Path $native "tests/$suite.cs")).FullName
            & $compiler @options '/target:exe' "/main:$suite" "/out:$check" "/win32icon:$native/Switcher.ico" @sources $testSource
            if ($LASTEXITCODE -ne 0) { throw "$suite compilation failed." }
            & $check
            if ($LASTEXITCODE -ne 0) { throw "$suite failed." }
        }
    }
    $next = "$output.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::Copy($candidate,$next)
        if ([IO.File]::Exists($output)) { [IO.File]::Replace($next,$output,[NullString]::Value) }
        else { [IO.File]::Move($next,$output) }
    } finally { if ([IO.File]::Exists($next)) { [IO.File]::Delete($next) } }
    Get-Item -LiteralPath $output | Select-Object FullName,Length
} finally {
    # The directory was created by this build and only contains its compiled executables.
    Get-ChildItem -LiteralPath $scratch -File | Remove-Item -Force
    [IO.Directory]::Delete($scratch)
}
