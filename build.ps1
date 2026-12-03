param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build')
)

$ErrorActionPreference = 'Stop'
$frameworkPaths = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$compiler = $frameworkPaths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) {
    throw 'Windows .NET Framework C# compiler is missing. Install .NET Framework 4.8 or later.'
}

$outputPath = (New-Item -Path $OutputDirectory -ItemType Directory -Force).FullName
$references = @(
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Net.Http.dll',
    '/r:System.Security.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.Windows.Forms.dll'
)
$source = @('Program.cs', 'MainForm.cs', 'AutoDlClient.cs', 'BillingClient.cs', 'BillingDialogs.cs', 'MonitorLogic.cs',
    'SettingsStore.cs', 'TaskbarAlert.cs', 'MarketControls.cs', 'MarketDataClient.cs', 'MarketDataPage.cs', 'MarketDataCsv.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$icon = Join-Path $PSScriptRoot 'app.ico'
$executable = Join-Path $outputPath 'AutoDLWatch.exe'
$common = @('/nologo', '/utf8output', '/codepage:65001', '/langversion:5', '/platform:anycpu', '/optimize+')
& $compiler @common @references '/target:winexe' '/main:AutoDLWatch.Program' "/win32manifest:$manifest" "/win32icon:$icon" "/out:$executable" @source
if ($LASTEXITCODE -ne 0) {
    throw "AutoDLWatch build failed: $LASTEXITCODE"
}
Write-Output $executable
