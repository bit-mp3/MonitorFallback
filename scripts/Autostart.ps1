[CmdletBinding(SupportsShouldProcess)]
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$taskName = 'MonitorFallback'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
$target = Join-Path $env:ProgramFiles 'MonitorFallback'
$worker = 'MonitorFallback.Background.exe'
$exe = Join-Path $target $worker
$task = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction SilentlyContinue
if ($task) {
    $owners = @($identity.Name, $identity.User.Value, $env:USERNAME)
    if (@($task.Actions).Count -ne 1 -or $task.Actions.Execute -ne $exe -or
        $task.Actions.Arguments -ne '--background' -or $task.Principal.UserId -notin $owners) {
        throw 'A different task already uses the name MonitorFallback.'
    }
}

function Stop-MonitorTask {
    Stop-ScheduledTask -TaskName $taskName -TaskPath '\'
    for ($i = 0; $i -lt 40; $i++) {
        $current = Get-ScheduledTask -TaskName $taskName -TaskPath '\'
        if ($current.State -ne 'Running' -and !(Get-Process 'MonitorFallback.Background' -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'The worker is still running.'
}

if (!$Remove) {
    function Get-PackageFileHash([string]$Path) {
        $sha = [Security.Cryptography.SHA256]::Create()
        $stream = [IO.File]::OpenRead($Path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose(); $sha.Dispose() }
    }
    $files = @($worker, 'driver\MttVDD.inf', 'driver\MttVDD.dll', 'driver\mttvdd.cat', 'driver\LICENSE.txt')
    $manifest = Get-Content -LiteralPath "$PSScriptRoot\checksums.json" -Raw | ConvertFrom-Json
    foreach ($file in $files) {
        $path = Join-Path $PSScriptRoot $file
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-PackageFileHash $path) -ne $manifest.$file) {
            throw "Missing or damaged file: $file"
        }
    }
    foreach ($file in 'driver\MttVDD.dll', 'driver\mttvdd.cat') {
        if ((Get-AuthenticodeSignature -LiteralPath (Join-Path $PSScriptRoot $file)).Status -ne 'Valid') {
            throw "Invalid driver signature: $file"
        }
    }
}
if ($WhatIfPreference) {
    Write-Output 'Preflight complete.'
    return
}
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"'
    if ($Remove) { $arguments += ' -Remove' }
    $elevated = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
        -ArgumentList $arguments -Verb RunAs -PassThru -Wait -WindowStyle Hidden
    exit $elevated.ExitCode
}
if ($Remove) {
    if ($task -and $PSCmdlet.ShouldProcess($taskName, 'Remove logon task')) {
        Stop-MonitorTask
        Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
    }
    return
}
$action = New-ScheduledTaskAction -Execute $exe -Argument '--background' -WorkingDirectory $target
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $identity.Name
$taskPrincipal = New-ScheduledTaskPrincipal -UserId $identity.User.Value -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
if (!$PSCmdlet.ShouldProcess($identity.Name, 'Install and start MonitorFallback')) { return }

$stage = Join-Path $env:ProgramFiles ('MonitorFallback.stage.' + [guid]::NewGuid().ToString('N'))
$backup = Join-Path $env:ProgramFiles ('MonitorFallback.backup.' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$stage\driver" -Force | Out-Null
foreach ($file in $files) {
    $dest = Join-Path $stage $file
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $dest
    if ((Get-FileHash -LiteralPath $dest).Hash -ne $manifest.$file) { throw "Copy failed: $file" }
}

$previousXml = if ($task) { Export-ScheduledTask -TaskName $taskName -TaskPath '\' }
$wasRunning = $task -and $task.State -eq 'Running'
$swapped = $false
$registered = $false
try {
    if ($wasRunning) { Stop-MonitorTask }
    if (Test-Path -LiteralPath $target) {
        $old = Get-Item -LiteralPath $target
        if ($old.LinkType -or !(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Unexpected installation directory.' }
        Rename-Item -LiteralPath $target -NewName (Split-Path $backup -Leaf)
    }
    Rename-Item -LiteralPath $stage -NewName 'MonitorFallback'
    $swapped = $true
    Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Action $action -Trigger $trigger `
        -Principal $taskPrincipal -Settings $settings -Force | Out-Null
    $registered = $true
    Start-ScheduledTask -TaskName $taskName -TaskPath '\'
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        if ($i -ge 10 -and (Get-ScheduledTask -TaskName $taskName -TaskPath '\').State -eq 'Running' -and
            (Get-Process 'MonitorFallback.Background' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
            Write-Output 'MonitorFallback is running.'
            return
        }
    }
    throw 'Worker failed to start.'
} catch {
    $failure = $_
    if ($registered) { Stop-MonitorTask }
    if ($swapped) { Rename-Item -LiteralPath $target -NewName (Split-Path $stage -Leaf) }
    if (Test-Path -LiteralPath $backup) { Rename-Item -LiteralPath $backup -NewName 'MonitorFallback' }
    if ($previousXml) {
        if ($registered) { Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Xml $previousXml -Force | Out-Null }
        if ($wasRunning) { Start-ScheduledTask -TaskName $taskName -TaskPath '\' }
    } elseif ($registered) {
        Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
    }
    throw $failure
}
