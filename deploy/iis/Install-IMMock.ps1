<#
.SYNOPSIS
    在 IIS 上安装 IMMock（ASP.NET Core 8，进程内托管）。

.DESCRIPTION
    会执行 dotnet publish，创建无托管代码的应用池与站点，并给 data 目录授予写权限。
    前提：服务器已安装 .NET 8 Hosting Bundle（含 AspNetCoreModuleV2）。

.EXAMPLE
    管理员 PowerShell:
    .\Install-IMMock.ps1 -SiteName IMMock -Port 5080 -PhysicalPath C:\inetpub\IMMock
#>
param(
    [string]$SiteName = "IMMock",
    [int]$Port = 5080,
    [string]$PhysicalPath = "C:\inetpub\IMMock",
    [string]$AppPool = "IMMockPool",
    [string]$ProjectPath = ""
)

$ErrorActionPreference = "Stop"

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "请在管理员 PowerShell 中运行本脚本。"
    }
}

Assert-Administrator
Import-Module WebAdministration

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "未找到 dotnet 命令，请先安装 .NET 8 SDK（发布用）。"
}

if ([string]::IsNullOrWhiteSpace($ProjectPath)) {
    $ProjectPath = Join-Path $PSScriptRoot "..\..\src\IMMock\IMMock.csproj"
}

$ProjectPath = [System.IO.Path]::GetFullPath($ProjectPath)
if (-not (Test-Path $ProjectPath)) {
    throw "找不到项目文件：$ProjectPath"
}

Write-Host "==> 发布到 $PhysicalPath"
New-Item -ItemType Directory -Path $PhysicalPath -Force | Out-Null
& dotnet publish $ProjectPath -c Release -o $PhysicalPath --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败。" }

Write-Host "==> 配置应用池 $AppPool"
if (-not (Test-Path "IIS:\AppPools\$AppPool")) {
    New-WebAppPool -Name $AppPool | Out-Null
}

Set-ItemProperty "IIS:\AppPools\$AppPool" -Name managedRuntimeVersion -Value ""
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name startMode -Value "AlwaysRunning"
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)

Write-Host "==> 配置数据目录权限"
$DataPath = Join-Path $PhysicalPath "data"
New-Item -ItemType Directory -Path $DataPath -Force | Out-Null
& icacls $DataPath /grant "IIS AppPool\${AppPool}:(OI)(CI)M" /T | Out-Null

Write-Host "==> 配置站点 $SiteName (端口 $Port)"
if (-not (Test-Path "IIS:\Sites\$SiteName")) {
    New-WebSite -Name $SiteName -Port $Port -PhysicalPath $PhysicalPath -ApplicationPool $AppPool | Out-Null
} else {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name physicalPath -Value $PhysicalPath
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name applicationPool -Value $AppPool
    if (-not (Get-WebBinding -Name $SiteName -Protocol http -Port $Port -ErrorAction SilentlyContinue)) {
        New-WebBinding -Name $SiteName -Protocol http -Port $Port | Out-Null
    }
}

try {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name applicationDefaults.preloadEnabled -Value $true
} catch {
    Write-Warning "未能设置站点预加载（不影响运行）：$($_.Exception.Message)"
}

Start-Website -Name $SiteName

Write-Host ""
Write-Host "安装完成： http://localhost:$Port"
Write-Host "数据目录： $DataPath"
Write-Host "如需修改 baseUrl，请把 AskForm 的 appSettings 指向该地址。"