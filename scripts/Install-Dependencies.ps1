[CmdletBinding()]
param([switch]$Quiet, [switch]$InstallAllUsers, [switch]$InstallSdk)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$work = Join-Path $env:TEMP "GlizzChat-Prerequisites"
New-Item -ItemType Directory -Path $work -Force | Out-Null

function Write-Step([string]$Message) {
    if (-not $Quiet) { Write-Host "[Glizz Chat] $Message" -ForegroundColor Cyan }
}

function Invoke-Installer([string]$Url, [string]$FileName, [string[]]$Arguments) {
    $path = Join-Path $work $FileName
    Write-Step "Downloading $FileName"
    Invoke-WebRequest -Uri $Url -OutFile $path -UseBasicParsing
    Write-Step "Installing $FileName"
    $process = Start-Process -FilePath $path -ArgumentList $Arguments -Wait -PassThru
    if ($process.ExitCode -notin @(0, 3010, 1641)) {
        throw "$FileName failed with exit code $($process.ExitCode)."
    }
}

function Test-DotNetDesktop10 {
    $dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $dotnet) { return $false }
    $runtimes = & $dotnet.Source --list-runtimes 2>$null
    return [bool]($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 10\.' })
}

function Test-WebView2 {
    $programFilesX86 = [Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    $roots = @(
        (Join-Path $programFilesX86 "Microsoft\EdgeWebView\Application"),
        (Join-Path $env:ProgramFiles "Microsoft\EdgeWebView\Application"),
        (Join-Path $env:LOCALAPPDATA "Microsoft\EdgeWebView\Application")
    )
    foreach ($root in $roots) {
        if (Test-Path $root) {
            $found = Get-ChildItem -Path $root -Directory -ErrorAction SilentlyContinue |
                Where-Object { Test-Path (Join-Path $_.FullName "msedgewebview2.exe") } |
                Select-Object -First 1
            if ($found) { return $true }
        }
    }
    return $false
}

function Test-PythonVersion([string]$Executable, [string[]]$Arguments) {
    if (-not $Executable) { return $false }
    $version = & $Executable @Arguments 2>&1
    return "$version" -match '^Python 3\.(1[3-9]|[2-9][0-9])\.'
}

function Test-Python313OrNewer {
    $py = Get-Command py.exe -ErrorAction SilentlyContinue
    if ($py -and (Test-PythonVersion $py.Source @("-3", "--version"))) { return $true }
    $python = Get-Command python.exe -ErrorAction SilentlyContinue
    if ($python -and (Test-PythonVersion $python.Source @("--version"))) { return $true }
    return $false
}

try {
    if (-not (Test-DotNetDesktop10)) {
        Invoke-Installer -Url "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe" -FileName "windowsdesktop-runtime-10.exe" -Arguments @("/install", "/quiet", "/norestart")
    } else { Write-Step ".NET 10 Desktop Runtime already installed." }

    if (-not (Test-WebView2)) {
        Invoke-Installer -Url "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -FileName "MicrosoftEdgeWebView2Setup.exe" -Arguments @("/silent", "/install")
    } else { Write-Step "Microsoft Edge WebView2 Runtime already installed." }

    if (-not (Test-Python313OrNewer)) {
        $allUsers = if ($InstallAllUsers) { "1" } else { "0" }
        $pathOption = if ($InstallAllUsers) { "1" } else { "0" }
        Invoke-Installer -Url "https://www.python.org/ftp/python/3.13.17/python-3.13.17-amd64.exe" -FileName "python-3.13.17-amd64.exe" -Arguments @("/quiet", "InstallAllUsers=$allUsers", "PrependPath=$pathOption", "Include_launcher=1", "Include_test=0", "Shortcuts=0")
    } else { Write-Step "Python 3.13 or newer already installed." }

    if ($InstallSdk) {
        $sdkScript = Join-Path $work "dotnet-install.ps1"
        Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $sdkScript -UseBasicParsing
        $installDir = if ($InstallAllUsers) { Join-Path $env:ProgramFiles "dotnet" } else { Join-Path $env:LOCALAPPDATA "Programs/dotnet" }
        Write-Step "Installing the .NET 10 SDK for development."
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $sdkScript -Channel "10.0" -InstallDir $installDir
        if ($LASTEXITCODE -ne 0) { throw ".NET 10 SDK installation failed." }
    }

    Write-Step "All required Glizz Chat dependencies are ready."
    exit 0
}
catch {
    Write-Error $_
    exit 1
}