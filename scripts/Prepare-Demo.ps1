$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot/.."
New-Item .local -ItemType Directory -Force | Out-Null
foreach ($name in 'key','secret','pfxpw','pgpw','support') {
    if (!(Test-Path ".local/$name")) {
        [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) | Set-Content ".local/$name"
    }
}
if (!(Test-Path '.local/localhost.pfx')) {
    $rsa=[Security.Cryptography.RSA]::Create(2048)
    $req=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost',$rsa,'SHA256',[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names=[Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('localhost')
    $names.AddIpAddress([Net.IPAddress]::Loopback)
    $req.CertificateExtensions.Add($names.Build())
    $cert=$req.CreateSelfSigned([DateTimeOffset]::Now.AddMinutes(-5),[DateTimeOffset]::Now.AddMonths(3))
    [IO.File]::WriteAllBytes("$PWD/.local/localhost.pfx",$cert.Export('Pfx',(Get-Content .local/pfxpw)))
}
if (!(Test-Path '.env')) {
    @("POSTGRES_PASSWORD=$(Get-Content .local/pgpw)", "DEMO_KEY=$(Get-Content .local/key)", "DEMO_SECRET=$(Get-Content .local/secret)", "PFX_PASSWORD=$(Get-Content .local/pfxpw)") | Set-Content .env
}

if (!(Select-String -LiteralPath '.env' -Pattern '^SUPPORT_KEY=' -Quiet)) {
    Add-Content -LiteralPath '.env' -Value ("`nSUPPORT_KEY=" + (Get-Content -Raw .local/support).Trim())
}
