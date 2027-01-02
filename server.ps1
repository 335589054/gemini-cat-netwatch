param(
    [int]$Port = 0,
    [switch]$NoBrowser,
    [switch]$NoTray,
    [switch]$NoPet,
    [switch]$AllowMultiple
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# Single-instance guard: prevent duplicate launches, wake existing healthy pet, and auto-recover hung instances
$singleInstanceMutex = $null
if (-not $AllowMultiple) {
    $mutexName = "Local\GeminiNetWatch_SingleInstance_v1"
    $singleInstanceMutex = New-Object System.Threading.Mutex($false, $mutexName)
    $acquired = $false
    try {
        $acquired = $singleInstanceMutex.WaitOne(0, $false)
    }
    catch [System.Threading.AbandonedMutexException] {
        # Previous instance crashed/terminated abruptly; take over ownership safely
        $acquired = $true
    }

    if (-not $acquired) {
        $targetPort = 8787
        $cfgFile = Join-Path $scriptDir "config.json"
        if (Test-Path $cfgFile) {
            try {
                $parsed = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($parsed.port -ge 1024 -and $parsed.port -le 65535) { $targetPort = [int]$parsed.port }
            } catch {}
        }
        if ($Port -gt 0) { $targetPort = $Port }

        $wokeHealthy = $false
        $stalePid = 0
        $activePort = $targetPort
        for ($p = $targetPort; $p -lt ($targetPort + 5); $p++) {
            try {
                $resp = Invoke-RestMethod -Uri ("http://127.0.0.1:{0}/api/wake-pet" -f $p) -Method Post -TimeoutSec 3 -ErrorAction Stop
                $activePort = $p
                if ($resp.PSObject.Properties['pid'] -and $resp.pid) { $stalePid = [int]$resp.pid }
                # Require explicit petAlive=true (new version) to confirm WPF UI thread is genuinely responsive
                if ($resp.ok -eq $true -and $resp.PSObject.Properties['petAlive'] -and $resp.petAlive -eq $true) {
                    $wokeHealthy = $true
                }
                break
            } catch {}
        }

        if ($wokeHealthy) {
            try { $singleInstanceMutex.Dispose() } catch {}
            Write-Host "Gemini NetWatch 与猫猫桌宠已在运行中（已防止重复启动）。" -ForegroundColor Yellow
            Write-Host ("已唤醒现有猫猫桌宠，面板地址: http://127.0.0.1:{0}/" -f $activePort) -ForegroundColor Cyan
            if (-not $NoBrowser) {
                try { Start-Process ("http://127.0.0.1:{0}/" -f $activePort) } catch {}
            }
            exit 0
        }

        # Existing instance is hung, dead-UI, or an older unresponsive instance -> auto-recover cleanly!
        Write-Host "检测到已有桌宠实例异常卡死或界面无响应，正在自动清理并重新启动..." -ForegroundColor Yellow
        $killedAny = $false
        if ($stalePid -gt 0 -and $stalePid -ne $PID) {
            try { Stop-Process -Id $stalePid -Force -ErrorAction SilentlyContinue; $killedAny = $true } catch {}
        }
        try {
            $normScript = [System.IO.Path]::GetFullPath((Join-Path $scriptDir "server.ps1")).ToLowerInvariant()
            Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue | ForEach-Object {
                if ($_.ProcessId -ne $PID -and $_.CommandLine) {
                    $cmdLow = $_.CommandLine.ToLowerInvariant()
                    $isRunningScript = ($cmdLow -match '(^|\s)-file\s+"?[^"]*server\.ps1')
                    if ($isRunningScript -and ($cmdLow.Contains($normScript) -or $cmdLow.Contains($scriptDir.ToLowerInvariant()))) {
                        try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue; $killedAny = $true } catch {}
                    }
                }
            }
        } catch {}

        if ($killedAny) {
            for ($retry = 0; $retry -lt 10; $retry++) {
                Start-Sleep -Milliseconds 250
                try {
                    if ($singleInstanceMutex.WaitOne(0, $false)) {
                        $acquired = $true
                        break
                    }
                }
                catch [System.Threading.AbandonedMutexException] {
                    $acquired = $true
                    break
                }
            }
        }

        if (-not $acquired) {
            try { $singleInstanceMutex.Dispose() } catch {}
            try {
                Add-Type -AssemblyName System.Windows.Forms
                [System.Windows.Forms.MessageBox]::Show(
                    "检测到 Gemini 猫猫桌宠已在后台运行但未能自动唤醒，请从系统托盘或任务管理器关闭旧进程后重试。",
                    "Gemini 猫猫桌宠",
                    [System.Windows.Forms.MessageBoxButtons]::OK,
                    [System.Windows.Forms.MessageBoxIcon]::Information
                ) | Out-Null
            } catch {}
            exit 0
        }
    }
}

$engineCsPath = Join-Path $scriptDir "MonitorEngine.cs"
$petCsPath = Join-Path $scriptDir "DesktopPet.cs"
$spriteDir = Join-Path $scriptDir "assets\pet"

if (-not (Test-Path $engineCsPath)) {
    Write-Error "未找到 MonitorEngine.cs: $engineCsPath"
    exit 1
}

Add-Type -AssemblyName System.Web.Extensions
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName System.Xaml

# Lightweight native DestroyIcon helper for tray icon creation
$helperCode = @'
using System;
using System.Runtime.InteropServices;

namespace GeminiNetWatchHost
{
    public static class NativeHelper
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
'@

if (-not ([System.Management.Automation.PSTypeName]'GeminiNetWatch.MonitorEngine').Type) {
    $csFiles = @($engineCsPath)
    $refs = @('System.Web.Extensions')
    if (Test-Path $petCsPath) {
        $csFiles += $petCsPath
        $refs += @('System.Windows.Forms', 'System.Drawing', 'PresentationFramework', 'PresentationCore', 'WindowsBase', 'System.Xaml')
    }
    Add-Type -Path $csFiles -ReferencedAssemblies $refs
}
if (-not ([System.Management.Automation.PSTypeName]'GeminiNetWatchHost.NativeHelper').Type) {
    Add-Type -TypeDefinition $helperCode
}

function New-StatusIcon {
    param([string]$Status)
    $bmp = New-Object System.Drawing.Bitmap 32, 32
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $fillColor = switch ($Status) {
        "ok"       { [System.Drawing.Color]::FromArgb(16, 185, 129) }  # Emerald
        "degraded" { [System.Drawing.Color]::FromArgb(245, 158, 11) }  # Amber
        "down"     { [System.Drawing.Color]::FromArgb(239, 68, 68) }   # Red
        "paused"   { [System.Drawing.Color]::FromArgb(148, 163, 184) } # Slate
        default    { [System.Drawing.Color]::FromArgb(167, 139, 250) } # Lavender checking
    }

    $ringBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 15, 23, 42))
    $dotBrush  = New-Object System.Drawing.SolidBrush $fillColor
    $hiBrush   = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(90, 255, 255, 255))

    $g.FillEllipse($ringBrush, 2, 2, 28, 28)
    $g.FillEllipse($dotBrush, 5, 5, 22, 22)
    $g.FillEllipse($hiBrush, 9, 8, 8, 6)

    $hIcon = $bmp.GetHicon()
    $icon = [System.Drawing.Icon]::FromHandle($hIcon).Clone()
    [GeminiNetWatchHost.NativeHelper]::DestroyIcon($hIcon) | Out-Null

    $hiBrush.Dispose()
    $dotBrush.Dispose()
    $ringBrush.Dispose()
    $g.Dispose()
    $bmp.Dispose()
    return $icon
}

function Send-WinRtToast {
    param(
        [string]$Title,
        [string]$Message
    )
    try {
        [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
        [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
        $safeTitle = [System.Security.SecurityElement]::Escape($Title)
        $safeMsg = [System.Security.SecurityElement]::Escape($Message)
        $xmlStr = "<toast><visual><binding template=`"ToastText02`"><text id=`"1`">$safeTitle</text><text id=`"2`">$safeMsg</text></binding></visual></toast>"
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $xml.LoadXml($xmlStr)
        $toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
        $appId = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
        $notifier = [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($appId)
        $notifier.Show($toast)
        return $true
    }
    catch {
        return $false
    }
}

$engine = New-Object GeminiNetWatch.MonitorEngine($scriptDir, $Port)
$engine.Start()
$actualPort = $engine.ActualPort
$dashboardUrl = "http://127.0.0.1:$actualPort/"

Write-Host ""
Write-Host "========================================================" -ForegroundColor Cyan
Write-Host "  Gemini NetWatch + Gemini 猫猫桌宠 已启动" -ForegroundColor Green
Write-Host "  监控详情网页: $dashboardUrl" -ForegroundColor White
Write-Host "  单击猫猫可互动 · 拖近屏幕边缘自动趴屏 · 右键打开菜单" -ForegroundColor Magenta
Write-Host "  按 Ctrl+C 或通过猫猫右键 / 系统托盘菜单退出" -ForegroundColor DarkGray
Write-Host "========================================================" -ForegroundColor Cyan
Write-Host ""

$notifyIcon = $null
$iconCache = @{}
$script:exitRequested = $false
$petHost = $null

# Launch WPF Floating Desktop Pet
if (-not $NoPet -and ([System.Management.Automation.PSTypeName]'GeminiNetWatchPet.DesktopPetHost').Type) {
    try {
        $exitCb = [System.Action]{ $script:exitRequested = $true }
        $petHost = New-Object GeminiNetWatchPet.DesktopPetHost($engine, $spriteDir, $dashboardUrl, $exitCb)
        $petHost.Start()
        if (-not $petHost.IsReady) {
            Write-Warning ("Gemini 猫猫桌宠初始化异常: " + $petHost.InitError)
            $petHost = $null
        }
    }
    catch {
        Write-Warning ("无法启动 Gemini 猫猫桌宠: " + $_.Exception.Message)
        $petHost = $null
    }
}

function Send-SystemAlert {
    param($Alert)

    $title = $Alert.title
    $msg = $Alert.message
    $level = $Alert.level
    $mode = $Alert.mode
    $handledByPet = $false

    # Primary: Cat Dialog Box + Hissing Pose + Synthesized Cat Hiss/Alert Sound (replaces system popup!)
    if ($null -ne $petHost -and $mode -ne "toast_only") {
        try {
            $petHost.ShowCatAlert($Alert)
            $handledByPet = $true
        }
        catch {
            $handledByPet = $false
        }
    }

    # Optional Windows toast banner (if user chose pet_toast, toast_only, or pet is unavailable)
    $sendToast = ($mode -eq "pet_toast" -or $mode -eq "toast_only" -or -not $handledByPet)
    if ($sendToast) {
        if (-not $handledByPet -and $Alert.playSound) {
            try {
                if ($level -eq "error") { [System.Media.SystemSounds]::Hand.Play() }
                elseif ($level -eq "warning") { [System.Media.SystemSounds]::Exclamation.Play() }
                else { [System.Media.SystemSounds]::Asterisk.Play() }
            } catch {}
        }

        $shown = $false
        if ($null -ne $notifyIcon) {
            try {
                $tipIcon = switch ($level) {
                    "error"   { [System.Windows.Forms.ToolTipIcon]::Error }
                    "warning" { [System.Windows.Forms.ToolTipIcon]::Warning }
                    default   { [System.Windows.Forms.ToolTipIcon]::Info }
                }
                $notifyIcon.BalloonTipTitle = $title
                $notifyIcon.BalloonTipText = $msg
                $notifyIcon.BalloonTipIcon = $tipIcon
                $notifyIcon.ShowBalloonTip(7000)
                $shown = $true
            } catch {
                $shown = $false
            }
        }
        if (-not $shown) {
            [void](Send-WinRtToast -Title $title -Message $msg)
        }
    }

    Write-Host ("[{0}] [猫猫提醒:{1}] {2} - {3}" -f $Alert.timestamp, $mode, $title, ($msg -replace "`r?`n", " | ")) -ForegroundColor Yellow
}

if (-not $NoTray) {
    try {
        foreach ($st in @("ok", "degraded", "down", "paused", "checking")) {
            $iconCache[$st] = New-StatusIcon -Status $st
        }

        $notifyIcon = New-Object System.Windows.Forms.NotifyIcon
        $notifyIcon.Icon = $iconCache["checking"]
        $notifyIcon.Text = "Gemini NetWatch - 猫猫监控中..."
        $notifyIcon.Visible = $true

        $menu = New-Object System.Windows.Forms.ContextMenuStrip

        $itemOpen = New-Object System.Windows.Forms.ToolStripMenuItem("🌐 打开检测详情网页 ($dashboardUrl)")
        $itemOpen.Add_Click({ Start-Process $dashboardUrl })
        [void]$menu.Items.Add($itemOpen)

        if ($null -ne $petHost) {
            $itemTogglePet = New-Object System.Windows.Forms.ToolStripMenuItem("🐱 显示 / 隐藏 Gemini 猫猫桌宠")
            $itemTogglePet.Add_Click({ $petHost.ToggleVisible() })
            [void]$menu.Items.Add($itemTogglePet)

            $itemToggleBubble = New-Object System.Windows.Forms.ToolStripMenuItem("💬 显示 / 隐藏常驻状态气泡")
            $itemToggleBubble.Add_Click({ $petHost.ToggleBubble() })
            [void]$menu.Items.Add($itemToggleBubble)

            $itemToggleMinimal = New-Object System.Windows.Forms.ToolStripMenuItem("✨ 切换极简 / 标准气泡模式")
            $itemToggleMinimal.Add_Click({ $petHost.ToggleMinimalMode() })
            [void]$menu.Items.Add($itemToggleMinimal)

            $itemToggleTheme = New-Object System.Windows.Forms.ToolStripMenuItem("🌗 切换日间 / 夜间主题（同步网页）")
            $itemToggleTheme.Add_Click({ $petHost.ToggleTheme() })
            [void]$menu.Items.Add($itemToggleTheme)

            $itemPetSettings = New-Object System.Windows.Forms.ToolStripMenuItem("⚙️ 桌宠与气泡显示项设置...")
            $itemPetSettings.Add_Click({ $petHost.OpenSettings() })
            [void]$menu.Items.Add($itemPetSettings)

            [void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
        }

        $itemCheck = New-Object System.Windows.Forms.ToolStripMenuItem("🔍 立即检测一次")
        $itemCheck.Add_Click({ $engine.TriggerCheckNow($false) })
        [void]$menu.Items.Add($itemCheck)

        $itemIp = New-Object System.Windows.Forms.ToolStripMenuItem("🔄 刷新当前出口 IP")
        $itemIp.Add_Click({ $engine.TriggerIpRefresh() })
        [void]$menu.Items.Add($itemIp)

        $itemTest = New-Object System.Windows.Forms.ToolStripMenuItem("😾 测试猫猫哈气告警")
        $itemTest.Add_Click({ $engine.EnqueueTestNotification() })
        [void]$menu.Items.Add($itemTest)

        [void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))

        $itemPause = New-Object System.Windows.Forms.ToolStripMenuItem("⏸️ 暂停 / 继续监控")
        $itemPause.Add_Click({ [void]$engine.TogglePause() })
        [void]$menu.Items.Add($itemPause)

        $itemExit = New-Object System.Windows.Forms.ToolStripMenuItem("🚪 退出监控与桌宠")
        $itemExit.Add_Click({ $script:exitRequested = $true })
        [void]$menu.Items.Add($itemExit)

        $notifyIcon.ContextMenuStrip = $menu
        $notifyIcon.Add_DoubleClick({ Start-Process $dashboardUrl })
        $notifyIcon.Add_BalloonTipClicked({ Start-Process $dashboardUrl })
    }
    catch {
        Write-Warning ("系统托盘初始化失败，将以无托盘模式运行: " + $_.Exception.Message)
        $notifyIcon = $null
    }
}

if (-not $NoBrowser) {
    try {
        Start-Process $dashboardUrl
    } catch {}
}

$lastTrayStatus = ""
$lastTrayUpdate = [DateTime]::MinValue
$lastPetWatchdog = [DateTime]::Now
$petWatchdogFails = 0

try {
    while ($engine.IsRunning -and -not $script:exitRequested) {
        # Drain queued notifications and dispatch to Gemini Cat Pet!
        $alertRef = $null
        while ($engine.AlertQueue.TryDequeue([ref]$alertRef)) {
            if ($null -ne $alertRef) {
                Send-SystemAlert -Alert $alertRef
            }
        }

        # Self-healing UI watchdog: if WPF pet thread ever dies or freezes, auto-restart it cleanly
        if (-not $NoPet -and $null -ne $petHost -and (([DateTime]::Now - $lastPetWatchdog).TotalSeconds -ge 12)) {
            $lastPetWatchdog = [DateTime]::Now
            if ($petHost.IsHealthy()) {
                $petWatchdogFails = 0
            } else {
                $petWatchdogFails++
                if ($petWatchdogFails -ge 2) {
                    $petWatchdogFails = 0
                    Write-Warning "检测到猫猫桌宠 UI 线程无响应，正在自动重启桌宠界面..."
                    try { $petHost.Dispose() } catch {}
                    try {
                        $exitCb = [System.Action]{ $script:exitRequested = $true }
                        $petHost = New-Object GeminiNetWatchPet.DesktopPetHost($engine, $spriteDir, $dashboardUrl, $exitCb)
                        $petHost.Start()
                    } catch {
                        Write-Warning ("自动重启桌宠失败: " + $_.Exception.Message)
                    }
                }
            }
        }

        # Update tray icon & tooltip every ~1 second
        if ($null -ne $notifyIcon -and (([DateTime]::Now - $lastTrayUpdate).TotalMilliseconds -ge 1000)) {
            $lastTrayUpdate = [DateTime]::Now
            $summary = $engine.GetTraySummary()
            $metrics = $engine.GetSystemMetrics()
            $st = [string]$summary["status"]
            $tName = if ($summary.ContainsKey("activeTargetName") -and $summary["activeTargetName"]) { [string]$summary["activeTargetName"] } else { "Gemini" }
            if ($st -ne $lastTrayStatus -and $iconCache.ContainsKey($st)) {
                $notifyIcon.Icon = $iconCache[$st]
                $lastTrayStatus = $st
            }
            $label = switch ($st) {
                "ok"       { "$tName 正常 ($($summary['apiMs'])ms)" }
                "degraded" { "$tName 轻微波动" }
                "down"     { "$tName 无法访问!" }
                "paused"   { "监控已暂停" }
                default    { "检测中..." }
            }
            $tip = ("Gemini 猫猫`n{0}`nCPU {1:0}% GPU {2:0}%" -f $label, $metrics.cpuPercent, $metrics.gpuPercent)
            if ($tip.Length -gt 63) { $tip = $tip.Substring(0, 63) }
            $notifyIcon.Text = $tip
        }

        if ($null -ne $notifyIcon) {
            [System.Windows.Forms.Application]::DoEvents()
        }
        Start-Sleep -Milliseconds 80
    }
}
finally {
    Write-Host "正在停止 Gemini NetWatch 与猫猫桌宠..." -ForegroundColor DarkGray
    if ($null -ne $petHost) {
        try { $petHost.Dispose() } catch {}
    }
    $engine.Stop()
    $engine.Dispose()
    if ($null -ne $notifyIcon) {
        try {
            $notifyIcon.Visible = $false
            $notifyIcon.Dispose()
        } catch {}
    }
    foreach ($ic in $iconCache.Values) {
        try { $ic.Dispose() } catch {}
    }
    if ($null -ne $singleInstanceMutex) {
        try { $singleInstanceMutex.ReleaseMutex() } catch {}
        try { $singleInstanceMutex.Dispose() } catch {}
    }
}
