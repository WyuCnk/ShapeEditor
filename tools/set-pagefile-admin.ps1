# 需要以管理员身份运行
$ErrorActionPreference = 'Continue'
$log = 'D:\ShapezEditor\artifacts\tmp\pagefile-setup.log'
New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
Start-Transcript -Path $log -Force | Out-Null

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Host '不是管理员，正在重新以管理员身份启动……' -ForegroundColor Yellow
    Start-Process powershell -Verb RunAs -ArgumentList @(
        '-NoProfile','-ExecutionPolicy','Bypass','-File',"`"$PSCommandPath`"")
    exit
}

Write-Host '=== 1/3 停止并禁用 SQL Server 相关服务 ===' -ForegroundColor Cyan
foreach ($name in 'ReportServer','MSSQLServerOLAPService','MSSQLSERVER','MSSQLFDLauncher') {
    try {
        Stop-Service -Name $name -Force -ErrorAction Stop
        Set-Service  -Name $name -StartupType Manual -ErrorAction Stop
        Write-Host "  ✔ $name 已停止并设为手动"
    } catch {
        Write-Host "  ✘ $name : $($_.Exception.Message)" -ForegroundColor Red
    }
}

Write-Host '=== 2/3 写分页文件配置（注册表，最可靠） ===' -ForegroundColor Cyan
$mm = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management'
try {
    Set-ItemProperty -Path $mm -Name PagingFiles -Value @(
        'C:\pagefile.sys 2048 4096',
        'E:\pagefile.sys 16384 24576'
    ) -Type MultiString -ErrorAction Stop
    Write-Host '  ✔ 已写入 C: 2-4 GB + E: 16-24 GB'
} catch {
    Write-Host "  ✘ 写注册表失败: $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host '=== 3/3 当前配置 ===' -ForegroundColor Cyan
Get-ItemProperty -Path $mm -Name PagingFiles | Select-Object -ExpandProperty PagingFiles
Get-Service MSSQLSERVER,MSSQLFDLauncher,MSSQLServerOLAPService,ReportServer -ErrorAction SilentlyContinue |
    Select-Object Name,Status,StartType | Format-Table -AutoSize

Write-Host ''
Write-Host '完成。请【重启】一次分页文件才生效。' -ForegroundColor Green
Write-Host "日志：$log"
Stop-Transcript | Out-Null
Read-Host '按回车关闭'
