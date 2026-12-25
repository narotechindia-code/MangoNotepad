param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$CertPath = "",
    [string]$CertPassword = "",
    [switch]$CreateTestCert
)

$ErrorActionPreference = "Stop"

$env:NUGET_PACKAGES = "X:\NaroLibSpace\nuget"
$env:DOTNET_CLI_HOME = "X:\NaroLibSpace\.dotnet"

$dotnet = "X:\NaroLibSpace\dotnet\dotnet.exe"
$winSdkBin = "C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64"
$makeAppx = Join-Path $winSdkBin "makeappx.exe"
$makePri = Join-Path $winSdkBin "makepri.exe"
$signTool = Join-Path $winSdkBin "signtool.exe"

$root = "X:\NaroDeskSpace\MangoNotepad"
$appProj = Join-Path $root "src\MangoNotepad.App\MangoNotepad.App.csproj"
$manifestSrc = Join-Path $root "src\MangoNotepad.App\Package.appxmanifest"

$releaseDir = Join-Path $root "Release"
$portableOutDir = Join-Path $releaseDir "Portable\MangoNotepad-Portable"
$portableZip = Join-Path $releaseDir "Portable\MangoNotepad-Portable.zip"
$installerDir = Join-Path $releaseDir "Installer"
$msixPath = Join-Path $installerDir "MangoNotepad-Setup.msix"

$stageBase = Join-Path $env:TEMP "MangoNotepad-BuildStage"
$publishDir = Join-Path $stageBase "publish"
$msixStage = Join-Path $stageBase "msix"

Write-Host "=== Cleaning staging directories ===" -ForegroundColor Cyan
if (Test-Path $stageBase) { Remove-Item $stageBase -Recurse -Force }
New-Item -ItemType Directory -Force -Path $publishDir, $msixStage, $installerDir, (Split-Path $portableOutDir) | Out-Null

# 1. Publish self-contained win-x64 build (single source of truth for BOTH Portable & MSIX)
Write-Host "=== Publishing self-contained WinUI 3 win-x64 build ===" -ForegroundColor Cyan
& $dotnet publish $appProj `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -o $publishDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# Remove debug symbols (.pdb) from end-user distribution to stay lightweight
Get-ChildItem $publishDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# 2. Build Portable Edition
Write-Host "=== Building Portable Edition ===" -ForegroundColor Cyan
if (Test-Path $portableOutDir) { Remove-Item $portableOutDir -Recurse -Force }
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }

Copy-Item $publishDir $portableOutDir -Recurse -Force
Set-Content -Path (Join-Path $portableOutDir "portable.marker") -Value "MangoNotepad Portable Edition by NaroTech Studio`r`nKeep this file beside MangoNotepad.exe to store settings & data inside .\Data\" -Encoding UTF8
New-Item -ItemType Directory -Force -Path (Join-Path $portableOutDir "Data") | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($portableOutDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$portableSizeMb = [Math]::Round((Get-Item $portableZip).Length / 1MB, 2)
Write-Host "Created Portable ZIP: $portableZip ($portableSizeMb MB)" -ForegroundColor Green

# 3. Build MSIX Installer Edition
Write-Host "=== Building MSIX Installer Edition ===" -ForegroundColor Cyan
Copy-Item "$publishDir\*" $msixStage -Recurse -Force
Copy-Item $manifestSrc (Join-Path $msixStage "AppxManifest.xml") -Force

# Remove portable.marker if somehow present
$markerInMsix = Join-Path $msixStage "portable.marker"
if (Test-Path $markerInMsix) { Remove-Item $markerInMsix -Force }

# Ensure MSIX has resources.pri (WinUI 3 emits <AssemblyName>.pri for unpackaged publish)
$priOut = Join-Path $msixStage "resources.pri"
$appPri = Join-Path $msixStage "MangoNotepad.pri"
if (-not (Test-Path $priOut)) {
    if (Test-Path $appPri) {
        Write-Host "Copying MangoNotepad.pri to resources.pri for MSIX package..."
        Copy-Item $appPri $priOut -Force
    }
    elseif (Test-Path $makePri) {
        Write-Host "Generating resources.pri via makepri.exe..."
        $priConfig = Join-Path $stageBase "priconfig.xml"
        & $makePri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
        & $makePri new /pr $msixStage /cf $priConfig /of $priOut /o | Out-Null
    }
}

if (Test-Path $msixPath) { Remove-Item $msixPath -Force }
Write-Host "Packing MSIX via makeappx.exe..."
& $makeAppx pack /d $msixStage /p $msixPath /o
if ($LASTEXITCODE -ne 0) {
    throw "makeappx failed with exit code $LASTEXITCODE"
}

# 4. Sign MSIX (Production PFX if provided; optional self-signed test cert stored in X:\NaroLibSpace\keystores)
if (-not [string]::IsNullOrWhiteSpace($CertPath) -and (Test-Path $CertPath)) {
    Write-Host "Signing MSIX with provided certificate: $CertPath" -ForegroundColor Cyan
    $signArgs = @("sign", "/fd", "SHA256", "/f", $CertPath)
    if (-not [string]::IsNullOrWhiteSpace($CertPassword)) {
        $signArgs += @("/p", $CertPassword)
    }
    $signArgs += $msixPath
    & $signTool @signArgs
    if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }
    Write-Host "MSIX signed with provided certificate." -ForegroundColor Green
}
elseif ($CreateTestCert) {
    $keystoreDir = "X:\NaroLibSpace\keystores"
    New-Item -ItemType Directory -Force -Path $keystoreDir | Out-Null
    $testPfx = Join-Path $keystoreDir "MangoNotepad-TestSign.pfx"
    $testCer = Join-Path $installerDir "MangoNotepad-TestCert.cer"
    $testPwd = ConvertTo-SecureString -String "MangoTestDev!2026" -Force -AsPlainText

    Write-Host "Creating self-signed DEVELOPMENT test certificate (NOT for public production trust)..." -ForegroundColor Yellow
    $cert = Get-ChildItem "Cert:\CurrentUser\My" | Where-Object { $_.Subject -eq "CN=NaroTech Studio" -and $_.NotAfter -gt (Get-Date).AddDays(7) } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate `
            -Type Custom `
            -Subject "CN=NaroTech Studio" `
            -KeyUsage DigitalSignature `
            -FriendlyName "MangoNotepad Dev Test Certificate" `
            -CertStoreLocation "Cert:\CurrentUser\My" `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}") `
            -NotAfter (Get-Date).AddYears(2)
    }

    Export-PfxCertificate -Cert $cert -FilePath $testPfx -Password $testPwd | Out-Null
    Export-Certificate -Cert $cert -FilePath $testCer | Out-Null

    & $signTool sign /fd SHA256 /f $testPfx /p "MangoTestDev!2026" $msixPath
    if ($LASTEXITCODE -ne 0) { throw "signtool test-signing failed with exit code $LASTEXITCODE" }
    Write-Host "MSIX signed with SELF-SIGNED DEV TEST cert (public .cer exported beside MSIX)." -ForegroundColor Yellow
}
else {
    Write-Host "MSIX created UNSIGNED (pass -CertPath for production signing or -CreateTestCert for local dev testing)." -ForegroundColor Yellow
}

$msixSizeMb = [Math]::Round((Get-Item $msixPath).Length / 1MB, 2)
Write-Host "Created MSIX: $msixPath ($msixSizeMb MB)" -ForegroundColor Green

# 4b. Build NSIS Setup EXE Installer (no certificate import or admin required)
$makeNsis = "X:\NaroLibSpace\NSIS\nsis-3.10\makensis.exe"
$nsiScript = Join-Path $root "scripts\MangoNotepad-Installer.nsi"
$exeInstallerPath = Join-Path $installerDir "MangoNotepad-Setup.exe"
if ((Test-Path $makeNsis) -and (Test-Path $nsiScript)) {
    Write-Host "=== Building NSIS Setup EXE Installer ===" -ForegroundColor Cyan
    if (Test-Path $exeInstallerPath) { Remove-Item $exeInstallerPath -Force }
    & $makeNsis /V2 "/DSOURCE_DIR=$publishDir" "/DOUTPUT_EXE=$exeInstallerPath" $nsiScript
    if ($LASTEXITCODE -ne 0) {
        throw "makensis failed with exit code $LASTEXITCODE"
    }
    $exeSizeMb = [Math]::Round((Get-Item $exeInstallerPath).Length / 1MB, 2)
    Write-Host "Created Setup EXE: $exeInstallerPath ($exeSizeMb MB)" -ForegroundColor Green
}

# 5. Hygiene cleanup
Write-Host "=== Cleaning temporary staging folder ===" -ForegroundColor Cyan
Remove-Item $stageBase -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "=== Release build complete! ===" -ForegroundColor Green
