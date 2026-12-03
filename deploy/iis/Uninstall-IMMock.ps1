<#
.SYNOPSIS
    卸载 IIS 上的 IMMock 站点。
.EXAMPLE
    管理员 PowerShell:
    .\Uninstall-IMMock.ps1 -SiteName IMMock -AppPool IMMockPool
#>
param(
    [string]$SiteName = "IMMock",
    [string]$AppPool = "IMMockPool",
    [string]$PhysicalPath = "C:\inetpub\IMMock",
    [switch]$RemoveFiles
)

$ErrorActionPreference = "Stop"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "请在管理员 PowerShell 中运行本脚本。"
}

Import-Module WebAdministration

if (Test-Path "IIS:\Sites\$SiteName") {
    Stop-Website -Name $SiteName -ErrorAction SilentlyContinue
    Remove-Website -Name $SiteName
    Write-Host "已删除站点 $SiteName"
}

if (Test-Path "IIS:\AppPools\$AppPool") {
    Remove-WebAppPool -Name $AppPool
    Write-Host "已删除应用池 $AppPool"
}

if ($RemoveFiles -and (Test-Path $PhysicalPath)) {
    Remove-Item $PhysicalPath -Recurse -Force
    Write-Host "已删除目录 $PhysicalPath"
}