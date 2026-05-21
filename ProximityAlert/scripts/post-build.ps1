param([string]$NuGetPackageRoot, [string]$ProjectDir);

If ($Env:OS -ne "" -and $Env:OS -ne $null -and $Env:OS.ToLower().Contains("windows")) {
    $makensis = Join-Path $NuGetPackageRoot "nsis-tool\3.0.8\tools\makensis.exe"
    $nsiFile = Join-Path $ProjectDir "scripts\installer.nsi"
    & $makensis $nsiFile
}
else {
    makensis "$ProjectDir/scripts/installer.nsi"
}