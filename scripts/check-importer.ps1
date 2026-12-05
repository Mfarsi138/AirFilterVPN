param([string]$JavaHome = $env:JAVA_HOME)
$ErrorActionPreference = 'Stop'
if (-not $JavaHome) { throw 'Set JAVA_HOME to JDK 17 or later.' }
$projectRoot = Split-Path $PSScriptRoot -Parent
$checkDir = Join-Path $projectRoot 'build/importer-check'
New-Item -ItemType Directory -Force $checkDir | Out-Null
$jsonJar = Join-Path $checkDir 'json.jar'
Invoke-WebRequest 'https://maven-central.storage-download.googleapis.com/maven2/org/json/json/20250517/json-20250517.jar' -OutFile $jsonJar
$expectedHash = '3ea61b2a06e31edf1c91134fe9106b0ebb16628be169f3db75bc7a2b06b45796'
if ((Get-FileHash -LiteralPath $jsonJar -Algorithm SHA256).Hash -ne $expectedHash) {
    throw 'JSON dependency SHA-256 mismatch.'
}
& "$JavaHome/bin/javac" -encoding UTF-8 -cp $jsonJar -d $checkDir "$projectRoot/app/src/main/java/io/nekohasekai/sfa/simple/ConfigImporter.java" "$projectRoot/tests/ImporterCheck.java"
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
& "$JavaHome/bin/java" -cp ($checkDir + [IO.Path]::PathSeparator + $jsonJar) ImporterCheck
if ($LASTEXITCODE -ne 0) { throw 'Checks failed' }
