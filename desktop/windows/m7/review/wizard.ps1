param([string]$Version,[string]$Old='1.6.7',[switch]$Fresh,[switch]$Reinstall)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot\..\..\..\..").Path
if (!$Version) { $Version=(Get-Content "$project\package.json" -Raw | ConvertFrom-Json).version }
$baseline=Join-Path $project '.artifacts\windows-m4'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
# PowerShell may reset SynchronizationContext between separate script statements.
Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @'
using System.Threading;
using System.Windows.Forms;
public static class WizardTest {
    public static void Start(Button install) {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        install.PerformClick();
    }
}
'@
$root=(Resolve-Path "$PSScriptRoot\..\..\..\..\.artifacts\windows-m7").Path
$output=Join-Path $root 'wizard-review'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$env:PPM_SETUP_TEST_ID=[guid]::NewGuid().ToString('N')
$id=$env:PPM_SETUP_TEST_ID
$homeDir=Join-Path $env:LOCALAPPDATA "Proxy Port Manager M4\qa-m4\$id"
$program=Join-Path $homeDir 'Programs\Proxy Port Manager'
$env:PPM_SETUP_TEST_DESTINATION=$null
$env:PPM_SETUP_TEST_DESKTOP=$null
$prefix='Upgrade'
if($Fresh){
    $prefix='Fresh'
    $program=Join-Path $homeDir 'My Programs\Proxy Port Manager'
}else{
    $legacy=Start-Process -FilePath "$baseline\ProxyPortManager-$Old-Setup.exe" -WindowStyle Hidden -Wait -PassThru
    if($legacy.ExitCode -ne 0){throw 'Legacy install failed'}
    if($Reinstall){
        $prefix='Reinstall'
        $data=Join-Path $homeDir 'Proxy Port Manager M4\desktop-m4'
        $oldId=(Get-Content "$data\activation.json" -Raw|ConvertFrom-Json).Current.Id
        Set-Content -LiteralPath "$data\profiles\$oldId\sample.txt" -Value 'saved-config'
        $remove=Start-Process -FilePath "$homeDir\Programs\Proxy Port Manager M4\ProxyPortManager.exe" -ArgumentList '--uninstall' -WindowStyle Hidden -Wait -PassThru
        if($remove.ExitCode -ne 0){throw 'Legacy uninstall failed'}
    }
}
$app=[Reflection.Assembly]::LoadFrom("$root\ProxyPortManager-$Version-Setup.exe")
$installer=$app.GetType('ProxyPortManager.Installer')
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$installer.GetField('action',$flags).SetValue($null,'install')
$package=$app.GetType('ProxyPortManager.Package').GetMethod('Read',$flags).Invoke($null,@($app.GetManifestResourceStream('Desktop.ppm')))
$installer.GetField('embedded',$flags).SetValue($null,$package)
$form=[Activator]::CreateInstance($app.GetType('ProxyPortManager.Installer+Wizard'),$true)
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
function Save-Wizard([string]$Step) {
    [Windows.Forms.Application]::DoEvents()
    $bitmap=[Drawing.Bitmap]::new($form.Width,$form.Height)
    try {
        $form.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height))
        $bitmap.Save("$output\$prefix$Step.png",[Drawing.Imaging.ImageFormat]::Png)
    } finally {$bitmap.Dispose()}
    Write-Output $Step
}
try {
    $form.StartPosition='Manual'
    $form.Location=[Drawing.Point]::new(-15000,-15000)
    $form.ShowInTaskbar=$false
    $form.Show()
    if($form.GetType().GetField('folder',$instance).GetValue($form).Text -ne "$homeDir\Programs\Proxy Port Manager"){throw 'Unexpected default folder'}
    $next=$form.GetType().GetField('next',$instance).GetValue($form)
    $back=$form.GetType().GetField('back',$instance).GetValue($form)
    foreach($step in 'Welcome','Folder','Tasks'){
        if($Fresh -and $step -eq 'Folder'){$form.GetType().GetField('folder',$instance).GetValue($form).Text=$program}
        Save-Wizard $step
        $next.PerformClick()
    }
    Save-Wizard 'Ready'
    $back.PerformClick()
    $back.PerformClick()
    if($form.GetType().GetField('current',$instance).GetValue($form).ToString() -ne 'Folder'){throw 'Wizard navigation failed'}
    $current=$form.GetType().GetField('current',$instance)
    $next.PerformClick()
    $next.PerformClick()
    [WizardTest]::Start($next)
    if($current.GetValue($form).ToString() -ne 'Working'){throw 'Install button failed'}
    Save-Wizard 'Working'
    $limit=[DateTime]::UtcNow.AddSeconds(90)
    while($current.GetValue($form).ToString() -eq 'Working' -and [DateTime]::UtcNow -lt $limit){
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 100
    }
    if($current.GetValue($form).ToString() -ne 'Finished'){
        Save-Wizard 'Failed'
        throw 'Wizard failed to complete'
    }
    Save-Wizard 'Finished'
    $form.GetType().GetField('launch',$instance).GetValue($form).Checked=$false
    $next.PerformClick()
    $key=Get-ItemProperty -LiteralPath "HKCU:\Software\ProxyPortManagerQA\$id"
    if($Reinstall){
        $newId=(Get-Content "$data\activation.json" -Raw|ConvertFrom-Json).Current.Id
        if((Get-Content "$data\profiles\$newId\sample.txt") -ne 'saved-config'){throw 'Lost configuration'}
    }
    if($key.DisplayName -ne 'Proxy Port Manager' -or !(Test-Path "$homeDir\Desktop\Proxy Port Manager.lnk")){throw 'Unexpected product name'}
    if($key.DisplayVersion -ne $Version -or $key.InstallLocation -ne $program -or $form.Visible){throw 'Unexpected wizard result'}
} finally {$form.Dispose()}
$proc=Start-Process -FilePath "$program\ProxyPortManager.exe" -ArgumentList '--uninstall' -WorkingDirectory $program -WindowStyle Hidden -Wait -PassThru
if($proc.ExitCode -ne 0 -or (Test-Path $program)){throw 'Cleanup failed'}
if($id -match '^[0-9a-f]{32}$' -and (Resolve-Path -LiteralPath $homeDir).Path -eq (Join-Path $env:LOCALAPPDATA "Proxy Port Manager M4\qa-m4\$id")){
    Remove-Item -LiteralPath $homeDir -Recurse -Force
}
Write-Output "PASS $prefix wizard"
