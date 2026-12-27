# Builds the Linux x64 deployment archive. No credentials or local database are included.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location "$PSScriptRoot/.."
$work = Join-Path $PWD ".local/publish-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
foreach ($project in 'Web', 'ExternalSystem') {
    dotnet publish "src/Slottergeist.$project/Slottergeist.$project.csproj" -c Release --no-restore -p:UseAppHost=false -o "$work/publish/$project"
}
Copy-Item -LiteralPath 'deploy/cloud/Caddyfile', 'deploy/cloud/compose.yaml', 'deploy/cloud/Dockerfile', 'deploy/cloud/.dockerignore' -Destination $work
$private = Get-ChildItem $work -Recurse -Force -File | Where-Object {
    $_.FullName -match '[/\\](uploads|\.keys|\.env|appsettings\.Local\.json|.*\.pfx|.*\.dump)([/\\]|$)'
}
if ($private) { throw 'Unexpected private files in deployment package' }
$exclude = @(Get-ChildItem "$work/publish/Web/runtimes" -Directory | Where-Object Name -ne 'linux-x64' |
    ForEach-Object { "--exclude=publish/Web/runtimes/$($_.Name)" })
tar -czf .local/slottergeist-linux-x64.tgz @exclude -C $work Caddyfile compose.yaml Dockerfile .dockerignore publish
Get-FileHash .local/slottergeist-linux-x64.tgz
