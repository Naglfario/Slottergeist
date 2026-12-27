param([ValidateSet("Web","ExternalSystem")][string]$Project="Web")
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot/.."
& "$PSScriptRoot/Prepare-Demo.ps1"
$env:Demo__Key=Get-Content .local/key
$env:Demo__Secret=Get-Content .local/secret
if($Project -eq "Web"){
    $env:Support__Key=Get-Content .local/support
    $env:ASPNETCORE_Kestrel__Certificates__Default__Path="$PWD/.local/localhost.pfx"
    $env:ASPNETCORE_Kestrel__Certificates__Default__Password=Get-Content .local/pfxpw
}
dotnet run --project "src/Slottergeist.$Project"
