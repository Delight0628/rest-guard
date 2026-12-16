param(
    [string]$At = "",
    [switch]$Uninstall,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$taskName = "RestGuard-DailyRest"
$binDir = Join-Path $root "bin"
$exe = Join-Path $binDir "RestGuard.exe"
$configPath = Join-Path $root "config.json"

if (-not (Test-Path $configPath)) { throw "缺少配置文件: $configPath" }

if ($Uninstall) {
    if (Test-Path $exe) {
        $p = Start-Process -FilePath $exe -ArgumentList "--uninstall" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "卸载失败（exit=$($p.ExitCode)）" }
    } else {
        & schtasks.exe /Delete /TN $taskName /F | Out-Null
        Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "RestGuardTray" -ErrorAction SilentlyContinue
    }
    Write-Host "已移除计划任务与开机自启动。"
    exit 0
}

$cfg = Get-Content $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $At) { $At = [string]$cfg.triggerTime }
if ($At -notmatch '^\d{2}:\d{2}$') { throw "时间格式应为 HH:mm，例如 23:45" }

# 通过 -At 指定了不同时间时写回配置
if ([string]$cfg.triggerTime -ne $At) {
    $cfg.triggerTime = $At
    ($cfg | ConvertTo-Json) | Set-Content -Path $configPath -Encoding UTF8
}

if (-not $SkipBuild) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { throw "未找到 csc.exe: $csc" }
    $icon = Join-Path $root "assets\app.ico"
    New-Item -ItemType Directory -Force -Path $binDir | Out-Null
    if (Test-Path $icon) {
        & $csc /nologo /target:winexe /optimize+ "/out:$exe" "/win32icon:$icon" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$root\RestGuard.cs"
    } else {
        & $csc /nologo /target:winexe /optimize+ "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$root\RestGuard.cs"
    }
    if ($LASTEXITCODE -ne 0) { throw "RestGuard.cs 编译失败" }
    Write-Host "编译完成: $exe"
}

if (-not (Test-Path $exe)) { throw "未找到 $exe，请先编译" }

# 注册计划任务 + 登录自启动（均由程序内部完成，与设置窗口共用同一套逻辑）
$p = Start-Process -FilePath $exe -ArgumentList "--install" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "安装失败（exit=$($p.ExitCode)），错误日志见 $root\rest-guard-error.log" }

# 启动托盘常驻（若已在运行会直接退出）
Start-Process -FilePath $exe | Out-Null

Write-Host ""
Write-Host "安装完成：计划任务 $taskName + 托盘常驻 + 登录自启动"
& schtasks.exe /Query /TN $taskName /FO LIST | Out-Host
