param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Payload,
    [Parameter(Mandatory)] [string] $OutputDir
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$compilerDir = Join-Path $env:RUNNER_TEMP 'inno-setup-6.7.3'
$compilerSetup = "$compilerDir.exe"
$compilerUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe'
$expectedHash = '9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732'
Invoke-WebRequest -Uri $compilerUrl -OutFile $compilerSetup
if ((Get-FileHash -LiteralPath $compilerSetup -Algorithm SHA256).Hash -ne $expectedHash) {
    throw 'The Inno Setup compiler checksum did not match.'
}

function Run-Setup([string] $Path, [string[]] $Flags) {
    $process = Start-Process -FilePath $Path -ArgumentList $Flags -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "Setup exited with code $($process.ExitCode)."
    }
}

$silent = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
Run-Setup $compilerSetup ($silent + '/CURRENTUSER' + "/DIR=`"$compilerDir`"")
$payloadPath = (Resolve-Path -LiteralPath $Payload).Path
$outputPath = (Resolve-Path -LiteralPath $OutputDir).Path
& "$compilerDir\ISCC.exe" "/DReleaseVersion=$Version" "/DPayloadDir=$payloadPath" "/O$outputPath" "$PSScriptRoot\installer.iss"

$installation = Join-Path $env:RUNNER_TEMP 'manga-organizer-installed'
$setupFlags = $silent + '/SP-' + "/DIR=`"$installation`""
$installedSetup = Join-Path $installation 'MangaOrganizer.Setup.exe'
$registryKey = 'HKCU:\Software\MangaOrganizer\Install'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{18826A88-F7BC-48AB-9AA5-64EE67683D2D}_is1'
$ruleHash = [System.Security.Cryptography.SHA256]::HashData([Text.Encoding]::Unicode.GetBytes($env:LOCALAPPDATA.ToLowerInvariant()))
$ruleName = 'MangaOrganizer.' + [Convert]::ToHexString($ruleHash).ToLowerInvariant()
Run-Setup "$outputPath\MangaOrganizer-Setup-win-x64.exe" $setupFlags
try {
    if ((Get-ItemProperty -LiteralPath $uninstallKey).ModifyPath -ne "`"$installedSetup`"" -or
        !(Test-Path -LiteralPath $installedSetup)) {
        throw 'Windows Installed Apps did not get a working Modify command.'
    }
    $startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Manga Organizer.lnk'
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($startMenu)
    if ($shortcut.TargetPath -ne "$installation\MangaOrganizer.exe") {
        throw 'The Start menu shortcut did not target the background launcher.'
    }
    python tests/foundation_smoke.py --app "$installation\MangaOrganizer.Server.exe"

    Run-Setup $installedSetup ($setupFlags + '/LANACCESS=1' + '/WEBPORT=18787')
    $network = Get-ItemProperty -LiteralPath $registryKey
    $rule = Get-NetFirewallRule -Name $ruleName
    $ports = Get-NetFirewallPortFilter -AssociatedNetFirewallRule $rule
    $address = Get-NetFirewallAddressFilter -AssociatedNetFirewallRule $rule
    $program = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $rule
    if ($network.Lan -ne 1 -or $network.Port -ne 18787 -or
        $rule.Profile -ne 'Private' -or $rule.Action -ne 'Allow' -or $rule.Direction -ne 'Inbound' -or
        $ports.Protocol -ne 'TCP' -or $ports.LocalPort -ne '18787' -or $address.RemoteAddress -ne 'LocalSubnet' -or
        $program.Program -ne "$installation\MangaOrganizer.Server.exe") {
        throw 'Modify did not create the scoped firewall rule and matching listener settings.'
    }

    python tests/windows_update_smoke.py --installation "$installation" --setup "$outputPath\MangaOrganizer-Setup-win-x64.exe" --port 18787
    $preserved = Get-ItemProperty -LiteralPath $registryKey
    if ($preserved.Port -ne 18787 -or $preserved.Lan -ne 1) {
        throw 'An in-app upgrade did not preserve the installed listener settings.'
    }
    Run-Setup $installedSetup ($setupFlags + '/LANACCESS=1' + '/WEBPORT=18788')
    $rules = @(Get-NetFirewallRule -Name $ruleName)
    if ($rules.Count -ne 1 -or (Get-NetFirewallPortFilter -AssociatedNetFirewallRule $rules[0]).LocalPort -ne '18788') {
        throw 'Modify did not replace the old firewall port.'
    }
} finally {
    Run-Setup "$installation\unins000.exe" $silent
}
if ((Test-Path -LiteralPath "$installation\MangaOrganizer.Server.exe") -or
    (Test-Path -LiteralPath "$installation\MangaOrganizer.exe") -or
    (Test-Path -LiteralPath $installedSetup) -or (Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue)) {
    throw 'The uninstaller left installer files or a firewall rule in place.'
}
