# 机箱屏重新点亮：等 HID 设备回来，然后拉起无界面推流。
# 用法：pwsh -File scripts\relight.ps1 [-Theme <主题 id>] [-Fps 1]
# 不需要管理员权限。
#
# 推流器是 Aigo.Transport.exe（Aigo.Transport 的 Cli 入口）。它跑的是和 GUI 同一条链路，
# 但不开窗口 —— 面板拔插之后用它把屏幕重新点亮最省事。
param(
    [string]$Theme = '1750777436809',      # 最近使用的主题 id
    [int]$Fps = 1
)

$root  = Split-Path $PSScriptRoot -Parent
$live  = Join-Path $root 'build\out\Aigo.Transport.exe'
$store = Join-Path $env:APPDATA 'aigo\store.json'
$log   = Join-Path $env:APPDATA 'aigo\logs\relight.log'

if (-not (Test-Path $live)) { throw "找不到 $live：先 dotnet build Aigo.slnx" }
if (-not (Test-Path $store)) { throw "找不到 $store：官方客户端或编辑器还没写过 store" }

New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
function Say($m) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $m
    $line | Tee-Object -FilePath $log -Append
}

Say '开始等待机箱屏 (VID_1D6B&PID_0103) ...'
$deadline = (Get-Date).AddMinutes(10)
$found = $false
while ((Get-Date) -lt $deadline) {
    $dev = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
           Where-Object { $_.InstanceId -match 'VID_1D6B&PID_0103' }
    if ($dev) { $found = $true; break }
    Start-Sleep -Seconds 2
}

if (-not $found) { Say '10 分钟内没等到设备，退出。'; exit 1 }

Say '设备已出现，等 3 秒让固件初始化 ...'
Start-Sleep -Seconds 3

Say "拉起推流: $Theme"
$argList = @('--store', $store, '--theme', $Theme, '--background', '--frames', '-1', '--fps', "$Fps")
Start-Process -FilePath $live -ArgumentList $argList -WindowStyle Hidden
Start-Sleep -Seconds 6

$alive = Get-Process -Name 'Aigo.Transport' -ErrorAction SilentlyContinue
if ($alive) { Say "推流已启动 (pid $($alive.Id -join ','))，屏幕应已点亮。" }
else        { Say '推流进程没起来，需要手动检查。'; exit 1 }
