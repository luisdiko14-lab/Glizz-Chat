[CmdletBinding()]
param([string]$Configuration = "Release")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$dotnetVersion = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $dotnetVersion -notmatch '^10\.') {
    throw "Glizz Chat builds with the .NET 10 SDK. Detected: $dotnetVersion"
}

$python = Get-Command python.exe -ErrorAction SilentlyContinue
if (-not $python) { throw "Python 3 is required for icon generation and release packaging." }
& python --version
& python -m pip install --disable-pip-version-check --quiet -r (Join-Path $root "requirements-build.txt")
if ($LASTEXITCODE -ne 0) { throw "Could not install the Python build dependencies." }

$artifacts = Join-Path $root "artifacts"
$desktopPublish = Join-Path $artifacts "publish/desktop"
$serverPublish = Join-Path $artifacts "publish/server"
$stage = Join-Path $artifacts "stage"
$dist = Join-Path $artifacts "dist"
Remove-Item $artifacts -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $desktopPublish,$serverPublish,$stage,$dist -Force | Out-Null

& python (Join-Path $root "scripts/create_icon.py") --output (Join-Path $root "assets/glizz-chat.ico")
if ($LASTEXITCODE -ne 0) { throw "Icon generation failed." }

$serverProject = Join-Path $root "src/GlizzChat.Server/GlizzChat.Server.csproj"
$desktopProject = Join-Path $root "src/GlizzChat.Desktop/GlizzChat.Desktop.csproj"

dotnet restore $serverProject
if ($LASTEXITCODE -ne 0) { throw "Server restore failed." }
dotnet restore $desktopProject
if ($LASTEXITCODE -ne 0) { throw "Desktop restore failed." }

dotnet build $serverProject -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "Server build failed." }
dotnet build $desktopProject -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "Desktop build failed." }

dotnet publish $desktopProject -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=false -o $desktopPublish
if ($LASTEXITCODE -ne 0) { throw "Desktop publish failed." }
dotnet publish $serverProject -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=false -o $serverPublish
if ($LASTEXITCODE -ne 0) { throw "Server publish failed." }

Copy-Item -Path (Join-Path $desktopPublish "*") -Destination $stage -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $stage "server"),(Join-Path $stage "scripts") -Force | Out-Null
Copy-Item -Path (Join-Path $serverPublish "*") -Destination (Join-Path $stage "server") -Recurse -Force
Copy-Item -Path (Join-Path $root "assets/glizz-chat.ico") -Destination (Join-Path $stage "glizz-chat.ico") -Force
Copy-Item -Path (Join-Path $root "assets/glizz-chat.svg") -Destination (Join-Path $stage "glizz-chat.svg") -Force
Copy-Item -Path (Join-Path $root "scripts/Install-Dependencies.ps1") -Destination (Join-Path $stage "scripts/Install-Dependencies.ps1") -Force
Copy-Item -Path (Join-Path $root "scripts/setup.bat") -Destination (Join-Path $stage "scripts/setup.bat") -Force
Copy-Item -Path (Join-Path $root "scripts/diagnose.py") -Destination (Join-Path $stage "scripts/diagnose.py") -Force
Copy-Item -Path (Join-Path $root "README.md") -Destination (Join-Path $stage "README.txt") -Force
Copy-Item -Path (Join-Path $root "LICENSE") -Destination (Join-Path $stage "LICENSE.txt") -Force

& python (Join-Path $root "scripts/package.py") --stage $stage --output $dist
if ($LASTEXITCODE -ne 0) { throw "Portable ZIP packaging failed." }

Write-Host "Glizz Chat build completed." -ForegroundColor Green
Write-Host "Publish: $artifacts/publish"
Write-Host "Staging: $stage"
Write-Host "ZIP: $dist/Glizz-Chat-win-x64.zip"