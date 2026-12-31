# Installs Imara on Windows: the program into ~/.imara, and the extension into VS Code if you have it.
# Run it again to update. Nothing here needs administrator rights.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue' # Without this, Windows PowerShell downloads very slowly.
    $version = '0.1.4'
    $from = "https://github.com/nerdcules/Imara/releases/download/v$version"
    $folder = if ($env:IMARA_HOME) { $env:IMARA_HOME } else { Join-Path $HOME '.imara' }
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    # The computer's own processor: a program run by emulation is told another.
    $cpu = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
    $cpu = if ($cpu -eq 'ARM64') { 'arm64' } else { 'x64' }

    $work = Join-Path ([IO.Path]::GetTempPath()) "imara-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory $work | Out-Null
    try {
        Invoke-WebRequest -UseBasicParsing "$from/SHA256SUMS" -OutFile "$work\SHA256SUMS"
        function Get-Checked($name) {
            Write-Host "Downloading $name"
            Invoke-WebRequest -UseBasicParsing "$from/$name" -OutFile "$work\$name"
            $line = Get-Content "$work\SHA256SUMS" | Where-Object { $_ -match "^(\w+) [ *]$([regex]::Escape($name))$" }
            # .NET itself: Windows PowerShell started from PowerShell 7 does not find Get-FileHash or Expand-Archive.
            $hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes("$work\$name"))).Replace('-', '')
            if (-not $line -or $line.Split(' ')[0] -ne $hash) { throw "$name is not the file that was released. Nothing was installed from it." }
            "$work\$name"
        }

        $zip = Get-Checked "imara-win-$cpu.zip"
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$work\new")
        $bin = Join-Path $folder 'bin'
        New-Item -ItemType Directory -Force $folder | Out-Null
        if (Test-Path $bin) {
            # Up to 0.1.3 the program was imara.dll.
            if (-not ((Test-Path "$bin\imara-check.dll") -or (Test-Path "$bin\imara.dll"))) { throw "$bin holds something other than Imara, so it was left alone." }
            Remove-Item -Recurse -Force $bin
        }
        Move-Item "$work\new\imara-win-$cpu" $bin
        Write-Host "Installed the program: $bin\imara.exe"

        $code = Get-Command code -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($code) {
            $vsix = Get-Checked "imara-vscode-win-$cpu.vsix"
            # VS Code writes notes about itself to the error stream; Windows PowerShell would take them for a failure.
            $ErrorActionPreference = 'Continue'
            & $code.Source --install-extension $vsix --force 2>&1 | Where-Object { $_ -is [string] } | Out-Host
            $failed = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            if ($failed) { throw "VS Code did not install the extension (exit code $failed)." }
            Write-Host 'Installed the VS Code extension. In VS Code, open a project, press Ctrl+Shift+P and choose "Imara: Open Live View".'
        }
        else {
            Write-Host 'The "code" command was not found, so the VS Code extension was not installed.'
        }

        if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Write-Warning 'Imara needs git: https://git-scm.com' }
        $runtimes = if (Get-Command dotnet -ErrorAction SilentlyContinue) { dotnet --list-runtimes } else { @() }
        if (-not ($runtimes -match '^Microsoft\.NETCore\.App [1-9]\d\.')) { Write-Host 'Finding repeated code works now. To find C# methods that can hang, also install the .NET SDK, 10 or newer: https://dotnet.microsoft.com/download' }
    }
    finally {
        Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
    }
}
