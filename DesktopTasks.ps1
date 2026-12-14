function Register-ReconnectDesktopTasks {
    param($Target, [string]$Exe, [string]$User, [string]$Prefix, [switch]$Foreground)
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited
    $options = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    $name = "$Prefix$($Target.id)"
    $argsStart = if ($Foreground) { '--foreground-desktop' } else { '--desktop' }
    $argsStop = if ($Foreground) { '--foreground-stop' } else { '--desktop-stop' }
    $params = @{ Principal = $principal; Settings = $options; Force = !$Foreground }
    $folder = if ($Foreground) { $PSScriptRoot } else { Split-Path -Parent $Exe }
    $action = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $folder -Argument "$argsStart $($Target.id)"
    if (!$Foreground -and $Target.mode -eq 'both') {
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $User
        Register-ScheduledTask -TaskName $name -Action $action -Trigger $trigger @params | Out-Null
    } else {
        Register-ScheduledTask -TaskName $name -Action $action @params | Out-Null
    }
    if ($Target.mode -eq 'both') {
        $stop = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $folder -Argument "$argsStop $($Target.id)"
        Register-ScheduledTask -TaskName "$name.stop" -Action $stop @params | Out-Null
    }
}
