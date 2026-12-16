$ErrorActionPreference = 'Stop'
$target = 'x86_64-pc-windows-msvc'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ('gptam-package-' + [Guid]::NewGuid())

Push-Location $root
try {
    cargo build --locked --release --target $target --bin GPTAM
    if ($LASTEXITCODE -ne 0) { throw 'Cargo release build failed.' }

    $metadata = cargo metadata --locked --format-version 1 --filter-platform $target | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'Cargo metadata failed.' }

    $licenses = Join-Path $stage 'licenses'
    New-Item -ItemType Directory -Path $licenses | Out-Null
    Copy-Item -LiteralPath 'img/OFL-Noto.txt' -Destination $licenses
    $index = foreach ($package in ($metadata.packages | Sort-Object name, version)) {
        if (-not $package.source) { continue }
        $label = "$($package.name)-$($package.version)"
        $directory = Split-Path -Parent $package.manifest_path
        $terms = @(Get-ChildItem -LiteralPath $directory -File | Where-Object {
            $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|UNLICENSE)([._-]|$)' -and $_.Extension -ne '.rs'
        })
        if ($package.license_file) {
            $license = Get-Item -LiteralPath (Join-Path $directory $package.license_file)
            if ($license.FullName -notin $terms.FullName) { $terms += $license }
        }
        if ($terms.Count) {
            $destination = Join-Path $licenses $label
            New-Item -ItemType Directory -Path $destination | Out-Null
            $terms | Copy-Item -Destination $destination
        }
        "$label`t$($package.license)`t$($package.repository)"
    }
    $index | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $licenses 'rust-dependencies.txt')
    Copy-Item -LiteralPath 'LICENSE', 'THIRD-PARTY-NOTICES.txt' -Destination $stage
    $exe = Join-Path $metadata.target_directory "$target/release/GPTAM.exe"
    Copy-Item -LiteralPath $exe -Destination $stage

    # Cargo registry files can carry Unix epoch timestamps, before ZIP's earliest date.
    $zipEpoch = [datetime]::new(1980, 1, 2)
    Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object LastWriteTime -lt $zipEpoch | ForEach-Object {
        $_.LastWriteTime = $zipEpoch
    }

    $archiveName = 'GPTAM-win-x64.zip'
    $stagedArchive = Join-Path $stage $archiveName
    Compress-Archive -LiteralPath (Join-Path $stage 'GPTAM.exe'), (Join-Path $stage 'LICENSE'), (Join-Path $stage 'THIRD-PARTY-NOTICES.txt'), $licenses -DestinationPath $stagedArchive
    $publish = Join-Path $root 'bin/publish'
    New-Item -ItemType Directory -Path $publish -Force | Out-Null
    $output = Join-Path $publish $archiveName
    Copy-Item -LiteralPath $stagedArchive -Destination $output -Force
    Get-FileHash -Algorithm SHA256 -LiteralPath $output
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $stage) { Remove-Item -Recurse -Force -LiteralPath $stage }
}
