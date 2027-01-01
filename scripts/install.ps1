<#
.SYNOPSIS
Downloads the latest stalker-gamma for this computer, creates a profile and runs full-install.

.DESCRIPTION
For Windows. On Linux and macOS, use install.sh. A full install needs about 150 GB. With -Update, it
runs update apply on the install in -Dir instead.

.PARAMETER Dir
Where to install. Anomaly, GAMMA, the cache and stalker-gamma each get a folder in it.

.PARAMETER Name
The name of the profile to create.

.PARAMETER DownloadThreads
How many addons to download and extract at the same time. Defaults to 2. For a profile that's already
there, this changes its setting.

.PARAMETER Update
Update stalker-gamma and GAMMA instead, keeping user.ltx and the MCM settings.

.PARAMETER Version
The stalker-gamma release to download, e.g. 1.52.0. Defaults to the latest.

.PARAMETER Yes
Don't ask before installing.

.PARAMETER InstallArgs
The options for full-install, or for update apply with -Update. The default for full-install excludes
the folders from Windows Defender and enables long paths, which asks for administrator rights.

.EXAMPLE
.\install.ps1 -Dir D:\Games\gamma -InstallArgs '--enable-long-paths', '--use-anomaly-mirror'
#>
[CmdletBinding()]
param(
    [string]$Dir = (Join-Path $HOME 'gamma'),
    [string]$Name = 'gamma',
    [Nullable[int]]$DownloadThreads,
    [switch]$Update,
    [string]$Version,
    [switch]$Yes,
    [string[]]$InstallArgs
)

# In a script block so that a failure stops the script, but doesn't close the terminal with irm | iex
& {
    $ErrorActionPreference = 'Stop'
    # Windows PowerShell's progress bar makes downloads many times slower
    $ProgressPreference = 'SilentlyContinue'
    # Windows PowerShell can default to TLS versions GitHub doesn't accept
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $repo = 'FaithBeam/stalker-gamma-cli'

    if ([Environment]::OSVersion.Platform -ne 'Win32NT') {
        throw 'This script is for Windows. On Linux and macOS, use install.sh'
    }
    # The computer's architecture, also in a PowerShell that's emulated
    $machine = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE', 'Machine')
    $arch = switch ($machine) {
        'AMD64' { 'x64' }
        'ARM64' { 'arm64' }
        default { throw "There's no stalker-gamma for $machine" }
    }
    $asset = "stalker-gamma+win.$arch.zip"

    $Dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Dir)
    $Dir = $Dir.TrimEnd('\')
    $anomaly = Join-Path $Dir 'anomaly'
    $gamma = Join-Path $Dir 'gamma'
    $installed = (Test-Path -LiteralPath $anomaly) -and (Test-Path -LiteralPath $gamma)
    if ($Update) {
        if (-not $installed) {
            throw "GAMMA isn't installed in $Dir. Choose the install's folder with -Dir"
        }
        Write-Host "This updates stalker-gamma and GAMMA in $Dir"
        $command = @('update', 'apply', '--preserve-user-settings', '--preserve-mcm-settings')
    }
    else {
        Write-Host "This installs Anomaly and GAMMA into $Dir"
        $drive = Get-PSDrive -Name $Dir.Substring(0, 1) -PSProvider FileSystem -ErrorAction SilentlyContinue
        $free = if ($drive) { ", $([math]::Floor($drive.Free / 1e9)) GB is free" }
        Write-Host "It needs about 150 GB$free."
        if ($installed) {
            Write-Host 'Warning: GAMMA is already in this folder. Installing it again resets user.ltx and the MCM settings.'
            Write-Host "To keep them, use -Update, or -InstallArgs '--preserve-user-settings', '--preserve-mcm-settings'"
        }
        $command = @('full-install')
        if (-not $InstallArgs) {
            $InstallArgs = @('--add-folders-to-win-defender-exclusion', '--enable-long-paths')
        }
    }
    # a string even without an answer, since nothing -notmatch anything is false
    if (-not $Yes -and [string](Read-Host 'Continue? [y/N]') -notmatch '^(y|yes)$') {
        Write-Host 'Nothing was changed'
        return
    }

    # Download
    $api = if ($Version) { "https://api.github.com/repos/$repo/releases/tags/$Version" }
    else { "https://api.github.com/repos/$repo/releases/latest" }
    # GitHub allows few requests without a token from an address many share, e.g. in CI
    $headers = if ($env:GITHUB_TOKEN) { @{ Authorization = "Bearer $env:GITHUB_TOKEN" } } else { @{} }
    $release = Invoke-RestMethod -Uri $api -Headers $headers -UseBasicParsing
    $file = $release.assets | Where-Object { $_.name -eq $asset }
    if (-not $file) { throw "The release has no ${asset}: $api" }

    Write-Host "Downloading stalker-gamma $($release.tag_name) ($asset)"
    $cliDir = Join-Path $Dir 'stalker-gamma-cli'
    New-Item -ItemType Directory -Force -Path $cliDir | Out-Null
    $zip = Join-Path $cliDir 'download.zip'
    $downloaded = $false
    try {
        # Invoke-WebRequest and Expand-Archive can take [ and ] in the folder's path for a wildcard
        (New-Object Net.WebClient).DownloadFile($file.browser_download_url, $zip)
        if ("sha256:$((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)" -ne $file.digest) {
            throw "The downloaded $asset doesn't match the SHA-256 GitHub has for it, try again"
        }
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            # a folder's entry has no name
            foreach ($entry in $archive.Entries | Where-Object { $_.Name }) {
                $target = Join-Path $cliDir $entry.FullName
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
            }
        }
        finally {
            $archive.Dispose()
        }
        $downloaded = $true
    }
    finally {
        # also runs after Ctrl+C
        if (-not $downloaded) {
            Write-Host "The download didn't finish. To try again, run the script again." -ForegroundColor Yellow
        }
        Remove-Item -LiteralPath $zip -ErrorAction SilentlyContinue
    }
    $cli = Join-Path $cliDir 'stalker-gamma.exe'

    # Create the profile, except for an update, which needs one. One that's already there is only used
    # if it's for the same folder. The JSON is ASCII, so the console's code page can't change the paths.
    $output = @(& $cli config list --json)
    if ($LASTEXITCODE -ne 0) { throw "Couldn't list the profiles: $output" }
    $profiles = @(($output | ConvertFrom-Json | Where-Object { $_.type -eq 'profiles' }).profiles)
    if ($profiles | Where-Object { $_.name -ceq $Name }) {
        $active = ($profiles | Where-Object { $_.active }).name
        & $cli config use $Name | Out-Null
        $info = (& $cli config info --json | ConvertFrom-Json | Where-Object { $_.type -eq 'profile' }).profile
        if ($info.anomaly -ne $anomaly -or $info.gamma -ne $gamma) {
            if ($active) { & $cli config use $active | Out-Null }
            Write-Host "`nThe profile $Name is for another folder:" -ForegroundColor Yellow
            Write-Host "  Anomaly: $($info.anomaly)`n  Gamma: $($info.gamma)`n"
            if ($Update) {
                Write-Host "Choose that install's folder with -Dir, or the name of the profile for $Dir with -Name`n"
            }
            else {
                # a command that also works for those who ran the script with irm | iex, which can't pass options
                $url = "https://raw.githubusercontent.com/$repo/master/scripts/install.ps1"
                $options = "-Name '$("$Name-2" -replace "'", "''")' -Dir '$($Dir -replace "'", "''")'"
                Write-Host "That install wasn't changed. To install into $Dir as well, use another profile name:`n"
                Write-Host "  & ([scriptblock]::Create((irm $url))) $options`n" -ForegroundColor Cyan
                Write-Host "Add any other options you used.`n"
            }
            throw "There's already a profile named $Name for another folder. See above for what to do"
        }
        Write-Host "Using the profile $Name, which is already there"
        if ($null -ne $DownloadThreads) {
            & $cli config set downloadthreads $DownloadThreads
            if ($LASTEXITCODE -ne 0) { throw "Couldn't change the profile's download threads" }
        }
    }
    elseif ($Update) {
        throw "There's no profile named $Name to update. Choose the install's with -Name"
    }
    else {
        $threads = if ($null -ne $DownloadThreads) { $DownloadThreads } else { 2 }
        & $cli config create --name $Name --anomaly $anomaly --gamma $gamma `
            --cache (Join-Path $Dir 'cache') --download-threads $threads
        if ($LASTEXITCODE -ne 0) { throw "Couldn't create the profile $Name" }
    }

    $arguments = $command + @($InstallArgs | Where-Object { $_ })
    $what = if ($Update) { 'update' } else { 'install' }
    $exited = $false
    try {
        & $cli @arguments
        $exited = $true
    }
    finally {
        # After Ctrl+C, only this still runs
        if (-not $exited -or $LASTEXITCODE -ne 0) {
            if ($arguments -notcontains '--resume') { $arguments += '--resume' }
            $quoted = $arguments | ForEach-Object {
                if ($_ -match '^[\w./:\\=+-]+$') { $_ } else { "'$($_ -replace "'", "''")'" }
            }
            $reason = if ($exited) { "The $what failed, so GAMMA isn't ready to play. The error is above." }
            else { "The $what was cancelled, so GAMMA isn't ready to play." }
            $line = '=' * 70
            Write-Host "`n$line`n$reason`n" -ForegroundColor Yellow
            Write-Host "To continue where it stopped, run this command:`n"
            Write-Host "  & '$($cli -replace "'", "''")' $quoted`n" -ForegroundColor Cyan
            Write-Host 'Running the install script again starts from the beginning instead.'
            Write-Host "If it keeps failing, see https://github.com/$repo/wiki/Troubleshooting"
            Write-Host "$line`n" -ForegroundColor Yellow
        }
    }
    # The exit code of -File, and for scripts that run this one
    if ($LASTEXITCODE -ne 0) { throw "The $what failed. See above for how to continue it" }
}
