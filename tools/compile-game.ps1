param([switch]$ReportOnly)

$ErrorActionPreference = 'Stop'
$logPath = [IO.Path]::GetFullPath($env:BUILD_LOG)
$timelinePath = [IO.Path]::ChangeExtension($logPath, 'timeline.log')
$clock = [Diagnostics.Stopwatch]::StartNew()

function Format-Duration([TimeSpan]$duration) {
    '{0:00}:{1:00}:{2:00}.{3:0}' -f [math]::Floor($duration.TotalHours),
        $duration.Minutes, $duration.Seconds, [math]::Floor($duration.Milliseconds / 100)
}

function Write-Timing([string]$message) {
    if ($ReportOnly) {
        Write-Host $message
        return
    }
    $line = '[{0:yyyy-MM-dd HH:mm:ss}] [+{1}] {2}' -f (Get-Date), (Format-Duration $clock.Elapsed), $message
    Write-Host $line
    $timeline.WriteLine($line)
}

function Show-BuildReport {
    $report = $null
    if (Test-Path -LiteralPath $logPath -PathType Leaf) {
        foreach ($line in [IO.File]::ReadLines($logPath)) {
            if (!$line.StartsWith('##utp:') -or !$line.Contains('"PlayerBuildInfo"')) { continue }
            try { $report = $line.Substring(6) | ConvertFrom-Json }
            catch { continue }
        }
    }
    if ($null -eq $report) {
        Write-Timing "Unity did not write a phase timing report. Review $logPath."
        return
    }
    Write-Timing ("Unity build pipeline: {0} (slowest phases first)" -f
        (Format-Duration ([TimeSpan]::FromMilliseconds($report.duration))))
    foreach ($step in $report.steps | Sort-Object duration -Descending) {
        Write-Timing ("  {0}  {1}" -f (Format-Duration ([TimeSpan]::FromMilliseconds($step.duration))), $step.description)
    }
}

if ($ReportOnly) {
    Show-BuildReport
    return
}

$timeline = [IO.StreamWriter]::new($timelinePath, $false, [Text.UTF8Encoding]::new($false))
$timeline.AutoFlush = $true
$reader = $null
$fragment = ''
$lastLogLine = ''
$lastLogTime = $null
$lastStatus = [TimeSpan]::Zero
$progressPattern = '^(?:\[Build\]|\[Menu test\]|BuildPlayer:|Building scenes|Build Finished|DisplayProgress(?:bar|Notification):|\*\*\* Tundra build|Batchmode quit|Exiting.*return code)|\berror CS\d+\b|BuildFailedException'

function Read-BuildLog {
    if ($null -eq $script:reader) {
        if (!(Test-Path -LiteralPath $logPath -PathType Leaf)) { return }
        if ((Get-Item -LiteralPath $logPath).LastWriteTimeUtc -lt $script:startedUtc) { return }
        $sharing = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($logPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, $sharing)
        $script:reader = [IO.StreamReader]::new($stream)
    }
    $chunk = $script:reader.ReadToEnd()
    if (!$chunk) { return }
    $lines = ($script:fragment + $chunk) -split '\r?\n'
    $script:fragment = $lines[-1]
    foreach ($line in $lines | Select-Object -SkipLast 1) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $script:lastLogLine = $line.Trim()
        $script:lastLogTime = $clock.Elapsed
        if ($line -match $progressPattern) {
            Write-Timing $script:lastLogLine
            $script:lastStatus = $clock.Elapsed
        }
    }
}

try {
    Write-Timing 'Starting Unity Windows build.'
    $startedUtc = [DateTime]::UtcNow
    $arguments = @('-batchmode', '-quit', '-projectPath', ('"' + $env:PROJECT + '"'),
        '-buildTarget', 'StandaloneWindows64', '-executeMethod', 'MenuPlaytest.BuildGame',
        '-brosBuildOutput', ('"' + $env:OUTPUT + '"'), '-logFile', ('"' + $logPath + '"'))
    $process = Start-Process -FilePath $env:UNITY_EXE -ArgumentList $arguments -PassThru -WindowStyle Hidden
    while (!$process.WaitForExit(500)) {
        Read-BuildLog
        if (($clock.Elapsed - $lastStatus).TotalSeconds -lt 15) { continue }
        if ($null -eq $lastLogTime) {
            Write-Timing "Unity is still running (PID $($process.Id)); waiting for its log."
        } else {
            Write-Timing ("Unity is still running; last log update {0:0}s ago: {1}" -f
                ($clock.Elapsed - $lastLogTime).TotalSeconds, $lastLogLine)
        }
        $lastStatus = $clock.Elapsed
    }
    Read-BuildLog
    Write-Timing "Unity exited with code $($process.ExitCode)."
    if ($null -ne $reader) {
        $reader.Dispose()
        $reader = $null
        Show-BuildReport
    } else {
        Write-Timing 'Unity produced no new log for this run.'
    }
    exit $process.ExitCode
} finally {
    if ($null -ne $reader) { $reader.Dispose() }
    $timeline.Dispose()
}
