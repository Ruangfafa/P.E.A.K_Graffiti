$ErrorActionPreference = 'Stop'
$dll = Join-Path $PSScriptRoot 'artifacts\bin\P.E.A.K_Graffiti\release\ruangfafa.peakgraffiti.dll'
$type = [Reflection.Assembly]::LoadFrom($dll).GetType('PeakGraffiti.SprayLifetime', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$ctor = $type.GetConstructors($flags)[0]
$opacity = $type.GetMethod('Opacity', $flags)
$fading = $type.GetProperty('Fading', $flags)

function Assert-SprayOpacity($timer, [double]$now, [float]$seconds, [bool]$overflow, [float]$expected) {
    $alpha = $opacity.Invoke($timer, @($now, $seconds, $overflow))
    if ([Math]::Abs($expected - $alpha) -gt 0.0001) {
        throw "At $now expected $expected but received $alpha"
    }
}

$timer = $ctor.Invoke(@([double]10))
Assert-SprayOpacity $timer 69.99 60 $false 1
if ($fading.GetValue($timer)) { throw 'Faded before expiry' }
Assert-SprayOpacity $timer 70 60 $false 1
if (!$fading.GetValue($timer)) { throw 'Missed expiry' }
Assert-SprayOpacity $timer 72.5 60 $true 0.5
Assert-SprayOpacity $timer 75 60 $false 0

$timer = $ctor.Invoke(@([double]10))
Assert-SprayOpacity $timer 11 60 $true 1
Assert-SprayOpacity $timer 12 60 $true 0.8
Assert-SprayOpacity $timer 14 60 $false 0.4
Assert-SprayOpacity $timer 16 60 $false 0

$timer = $ctor.Invoke(@([double]10))
Assert-SprayOpacity $timer 15 3 $false 0.6
Assert-SprayOpacity $timer 20 3 $false 0
Write-Output 'PASS expiry, overflow, fade duration and missed frames'
