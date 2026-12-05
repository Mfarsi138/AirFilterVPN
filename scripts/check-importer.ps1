param([string]$JavaHome = $env:JAVA_HOME)
$ErrorActionPreference = 'Stop'
if (-not $JavaHome) { throw 'Set JAVA_HOME to JDK 17 or later.' }
$projectRoot = Split-Path $PSScriptRoot -Parent
$checkDir = Join-Path $projectRoot 'build/importer-check'
New-Item -ItemType Directory -Force $checkDir | Out-Null
$jsonJar = Join-Path $checkDir 'json.jar'
Invoke-WebRequest 'https://repo.maven.apache.org/maven2/org/json/json/20250517/json-20250517.jar' -OutFile $jsonJar
& "$JavaHome/bin/javac" -encoding UTF-8 -cp $jsonJar -d $checkDir "$projectRoot/app/src/main/java/io/nekohasekai/sfa/simple/ConfigImporter.java" "$projectRoot/tests/ImporterCheck.java"
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
& "$JavaHome/bin/java" -cp ($checkDir + [IO.Path]::PathSeparator + $jsonJar) ImporterCheck
if ($LASTEXITCODE -ne 0) { throw 'Checks failed' }
