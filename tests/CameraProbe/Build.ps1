param(
    [string]$Sdk = $(if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { "$env:LOCALAPPDATA\Android\Sdk" }),
    [string]$JavaHome = $(if ($env:JAVA_HOME) { $env:JAVA_HOME } else { "$env:ProgramFiles\Android\Android Studio\jbr" }),
    [string]$BuildToolsVersion = '36.0.0',
    [string]$Platform = 'android-37.0',
    [string]$Output = (Join-Path $PSScriptRoot '..\obj\camera-probe\camera-probe.apk')
)

$ErrorActionPreference = 'Stop'
$env:JAVA_HOME = $JavaHome
$tools = Join-Path $Sdk "build-tools\$BuildToolsVersion"
$androidJar = Join-Path $Sdk "platforms\$Platform\android.jar"
$Output = [IO.Path]::GetFullPath($Output)
$build = Split-Path -Parent $Output
$classes = Join-Path $build 'classes'
New-Item -ItemType Directory -Force -Path $build, $classes | Out-Null
$unsigned = Join-Path $build 'unsigned.apk'
$key = Join-Path $build 'probe.jks'

function Invoke-Checked([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Executable exited with code $LASTEXITCODE." }
}

Invoke-Checked "$JavaHome\bin\javac.exe" @('--release', '8', '-cp', $androidJar, '-d', $classes, "$PSScriptRoot\CameraProbeActivity.java")
$inputs = @(Get-ChildItem $classes -Filter '*.class' -Recurse | Select-Object -ExpandProperty FullName)
Invoke-Checked "$tools\d8.bat" (@('--lib', $androidJar, '--min-api', '23', '--output', $build) + $inputs)
Invoke-Checked "$tools\aapt2.exe" @('link', '-I', $androidJar, '--manifest', "$PSScriptRoot\AndroidManifest.xml", '-o', $unsigned)

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($unsigned, [IO.Compression.ZipArchiveMode]::Update)
try {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $build 'classes.dex'), 'classes.dex') | Out-Null
} finally { $archive.Dispose() }

if (-not (Test-Path -LiteralPath $key)) {
    Invoke-Checked "$JavaHome\bin\keytool.exe" @('-genkeypair', '-keystore', $key, '-storepass', 'android',
        '-keypass', 'android', '-alias', 'probe', '-keyalg', 'RSA', '-validity', '3650', '-dname', 'CN=Image Camera Probe')
}
Invoke-Checked "$tools\apksigner.bat" @('sign', '--ks', $key, '--ks-pass', 'pass:android', '--out', $Output, $unsigned)
Write-Output $Output
