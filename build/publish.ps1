<#
.SYNOPSIS
  Builds a portable FbToAudio folder that runs on a clean Windows x64 machine:
  self-contained .NET app + embeddable Python with torch (CPU) + Silero model.
  The Vosk model (about 940 MB) is downloaded by the app on first use unless -IncludeVoskModel is given.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -Zip
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -IncludeVoskModel -Zip
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot "..\artifacts\FbToAudio"),
    [string]$PythonVersion = "3.15.3",
    [string]$TorchIndexUrl = "https://download.pytorch.org/whl/cpu",
    [string]$ModelUrl = "https://models.silero.ai/models/tts/ru/v5_6_ru.pt",
    [string]$VoskModelName = "vosk-model-tts-ru-0.9-multi",
    [switch]$SkipModel,
    [switch]$IncludeVoskModel,
    [switch]$Zip
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$Output = [IO.Path]::GetFullPath($Output)
$cache = Join-Path $root "artifacts\cache"
New-Item -ItemType Directory -Force -Path $Output, $cache | Out-Null

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

Write-Host "== Publishing app to $Output"
Invoke-Checked "dotnet" @("publish", (Join-Path $root "src\FbToAudio.App\FbToAudio.App.csproj"),
    "-c", "Release", "-r", "win-x64", "--self-contained", "true", "-o", $Output)

# CC BY-NC-SA requires attribution and the license reference wherever the Silero model is redistributed.
$notices = Join-Path $Output "THIRD-PARTY-NOTICES.txt"
Copy-Item (Join-Path $PSScriptRoot "THIRD-PARTY-NOTICES.txt") $notices -Force
Copy-Item (Join-Path $root "LICENSE.txt") $Output -Force
Copy-Item (Join-Path $PSScriptRoot "licenses") $Output -Recurse -Force

$python = Join-Path $Output "python"
$pythonExe = Join-Path $python "python.exe"
if (-not (Test-Path $pythonExe)) {
    Write-Host "== Installing embeddable Python $PythonVersion"
    $zipName = "python-$PythonVersion-embed-amd64.zip"
    $zipPath = Join-Path $cache $zipName
    if (-not (Test-Path $zipPath)) {
        Invoke-Checked "curl.exe" @("-L", "--fail", "--retry", "3", "-o", $zipPath, "https://www.python.org/ftp/python/$PythonVersion/$zipName")
    }
    Expand-Archive -Path $zipPath -DestinationPath $python -Force

    # The embeddable distribution ignores site-packages until "import site" is enabled in its ._pth file.
    $pth = Get-ChildItem $python -Filter "python*._pth" | Select-Object -First 1
    $lines = (Get-Content $pth.FullName) -replace "^#\s*import site", "import site"
    if ($lines -notcontains "Lib\site-packages") { $lines += "Lib\site-packages" }
    Set-Content -Path $pth.FullName -Value $lines -Encoding ascii

    $getPip = Join-Path $cache "get-pip.py"
    if (-not (Test-Path $getPip)) {
        Invoke-Checked "curl.exe" @("-L", "--fail", "--retry", "3", "-o", $getPip, "https://bootstrap.pypa.io/get-pip.py")
    }
    Invoke-Checked $pythonExe @($getPip, "--no-warn-script-location")
}

Write-Host "== Installing torch (CPU) and numpy"
Invoke-Checked $pythonExe @("-m", "pip", "install", "--no-warn-script-location", "--upgrade",
    "torch", "numpy", "--index-url", $TorchIndexUrl, "--extra-index-url", "https://pypi.org/simple")

# torch needs the MSVC C++ runtime; ship it app-locally so a clean Windows works without the VC++ redistributable.
foreach ($dll in "msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll", "vcruntime140.dll", "vcruntime140_1.dll", "concrt140.dll") {
    $source = Join-Path $env:WINDIR "System32\$dll"
    if ((Test-Path $source) -and -not (Test-Path (Join-Path $python $dll))) { Copy-Item $source $python }
}

Write-Host "== Checking that torch loads"
Invoke-Checked $pythonExe @("-c", "import torch, numpy; print('torch', torch.__version__)")

Write-Host "== Listing Python package licenses"
Invoke-Checked $pythonExe @("-X", "utf8", (Join-Path $PSScriptRoot "list_python_licenses.py"), $notices)

if (-not $SkipModel) {
    $models = Join-Path $Output "models"
    $model = Join-Path $models "v5_6_ru.pt"
    New-Item -ItemType Directory -Force -Path $models | Out-Null
    if (-not (Test-Path $model)) {
        $cachedModel = Join-Path $cache "v5_6_ru.pt"
        if (-not (Test-Path $cachedModel)) {
            Write-Host "== Downloading Silero model"
            Invoke-Checked "curl.exe" @("-L", "--fail", "--retry", "3", "-o", "$cachedModel.part", $ModelUrl)
            Move-Item "$cachedModel.part" $cachedModel
        }
        Copy-Item $cachedModel $model
    }
}

if ($IncludeVoskModel) {
    $voskTarget = Join-Path $Output "models\$VoskModelName"
    if (-not (Test-Path (Join-Path $voskTarget "model.onnx"))) {
        $voskZip = Join-Path $cache "$VoskModelName.zip"
        if (-not (Test-Path $voskZip)) {
            Write-Host "== Downloading Vosk model"
            Invoke-Checked "curl.exe" @("-L", "--fail", "--retry", "3", "-o", "$voskZip.part", "https://alphacephei.com/vosk/models/$VoskModelName.zip")
            Move-Item "$voskZip.part" $voskZip
        }
        Write-Host "== Unpacking Vosk model"
        Expand-Archive -Path $voskZip -DestinationPath (Join-Path $Output "models") -Force
    }
    $int8 = Join-Path $voskTarget "bert\model.int8.onnx"
    $made = Join-Path $PSScriptRoot "..\samples\bert-int8\bert.int8.onnx"
    if ((Test-Path $made) -and -not (Test-Path $int8)) {
        Write-Host "== Copying int8 BERT"
        Copy-Item $made $int8
    }
}

$sizeMb = [math]::Round((Get-ChildItem $Output -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
Write-Host "== Done: $Output ($sizeMb MB)"

if ($Zip) {
    $zipOut = "$Output.zip"
    Write-Host "== Packing $zipOut"
    if (Test-Path $zipOut) { Remove-Item $zipOut }
    Compress-Archive -Path (Join-Path $Output "*") -DestinationPath $zipOut -CompressionLevel Optimal
}
