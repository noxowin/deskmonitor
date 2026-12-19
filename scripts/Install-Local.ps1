# Run in Windows PowerShell 5.1 against an existing installation. No plugin or data replacement.
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory=$true)][string]$Package,
    [Parameter(Mandatory=$true)][string]$Installation,
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use Windows PowerShell 5.1 (powershell.exe).' }
$source = (Resolve-Path -LiteralPath $Package).Path
$folder = (Resolve-Path -LiteralPath $Installation).Path
$target = Join-Path $folder 'DeskMonitor.exe'
$settings = Join-Path $folder 'settings.yaml'
$sentinel = Join-Path $folder 'shutdown.sentinel'
if ($target -eq $source) { throw 'Choose an executable outside the installation.' }
foreach ($path in @($source,$folder,$target)) {
    if ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing a linked path: $path"
    }
}
foreach ($path in @($source,$target)) {
    if ([Reflection.AssemblyName]::GetAssemblyName($path).Name -ne 'DeskMonitor') { throw "Unexpected assembly: $path" }
}
$library = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\src\InstallBackups.cs')).Path
if (-not ('deskmonitor.InstallBackups' -as [type])) {
    Add-Type -TypeDefinition ([IO.File]::ReadAllText($library,[Text.Encoding]::UTF8)) -Language CSharp
}
$expected = [deskmonitor.InstallBackups]::Digest($source)
if ($expected -eq [deskmonitor.InstallBackups]::Digest($target)) { 'Already installed.'; return }
if (!$PSCmdlet.ShouldProcess($target,'Back up and replace the local DeskMonitor build')) { return }

function Test-HostReleased {
    try {
        [IO.File]::Open($target,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None).Dispose()
        return $true
    } catch [IO.IOException] {
        if (($_.Exception.HResult -band 65535) -notin 32,33) { throw }
        return $false
    }
}
function Start-LocalHost {
    Start-Process -FilePath $target -WorkingDirectory $folder -WindowStyle Hidden -ErrorAction Stop
}

$token = [Guid]::NewGuid().ToString('N')
$pending = Join-Path $folder ('.new-' + $token)
$rollback = Join-Path $folder ('.rollback-' + $token)
$snapshot = $null
$stopped = $false
$swapped = $false
try {
    [IO.File]::Copy($source,$pending)
    if ([deskmonitor.InstallBackups]::Digest($pending) -ne $expected) { throw 'Staging verification failed.' }
    if (!(Test-HostReleased)) {
        if ($NoStart) { throw 'NoStart requires a stopped installation.' }
        [IO.File]::Open($sentinel,[IO.FileMode]::CreateNew).Dispose()
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while ([IO.File]::Exists($sentinel) -or !(Test-HostReleased)) {
            if ([DateTime]::UtcNow -ge $deadline) {
                if ([IO.File]::Exists($sentinel)) { [IO.File]::Delete($sentinel) }
                throw 'Timed out waiting for graceful shutdown. No replacement was attempted.'
            }
            Start-Sleep -Milliseconds 250
        }
        $stopped = $true
    }
    $acl = [IO.File]::GetAccessControl($target,[Security.AccessControl.AccessControlSections]::Access)
    $descriptor = $acl.GetSecurityDescriptorBinaryForm()
    $snapshot = [deskmonitor.InstallBackups]::Capture($folder,$target,$settings,[DateTime]::UtcNow)
    [IO.File]::Replace($pending,$target,$rollback)
    $swapped = $true
    $acl.SetSecurityDescriptorBinaryForm($descriptor,[Security.AccessControl.AccessControlSections]::Access)
    [IO.File]::SetAccessControl($target,$acl)
    if ([deskmonitor.InstallBackups]::Digest($target) -ne $expected) { throw 'Installation verification failed.' }
    if (!$NoStart) { Start-LocalHost }
} catch {
    $failure = $_
    if ($swapped -or [IO.File]::Exists($rollback)) {
        if ([IO.File]::Exists($target)) { [IO.File]::Replace($rollback,$target,$pending) }
        else { [IO.File]::Move($rollback,$target) }
        $acl.SetSecurityDescriptorBinaryForm($descriptor,[Security.AccessControl.AccessControlSections]::Access)
        [IO.File]::SetAccessControl($target,$acl)
    }
    if ($stopped) { Start-LocalHost }
    if ($snapshot) { [deskmonitor.InstallBackups]::Discard($folder,$snapshot) }
    throw $failure
} finally {
    if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) }
}
try {
    [IO.File]::Delete($rollback)
    [deskmonitor.InstallBackups]::Prune($folder)
} catch { Write-Warning "Installed, but backup cleanup failed: $_" }
"Installed $target. Rollback: $snapshot"
